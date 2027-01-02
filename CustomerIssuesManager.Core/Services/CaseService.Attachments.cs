using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public partial class CaseService
    {
        public Task<Attachment> AddAttachmentAsync(Attachment attachment)
        {
            return AddAttachmentAsync(attachment, actorId: null, isCopiedToCaseFolder: null);
        }

        public async Task<Attachment> AddAttachmentAsync(
            Attachment attachment,
            int? actorId,
            bool? isCopiedToCaseFolder = null)
        {
            if (attachment == null)
                throw new ArgumentNullException(nameof(attachment));

            actorId = ResolveAuthenticatedOptionalActorId(actorId);

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                var targetCaseExists = await context.Cases
                    .AsNoTracking()
                    .AnyAsync(c => c.Id == attachment.CaseId);
                if (!targetCaseExists)
                {
                    throw new ArgumentException($"الشكوى رقم {attachment.CaseId} غير موجودة أو موجودة حالياً في سلة المحذوفات.", nameof(attachment));
                }

                attachment.Case = null;
                attachment.UploadedBy = null;

                var fileManager = GetFileManagerService();
                bool isManagedCopy = isCopiedToCaseFolder
                    ?? fileManager.IsManagedAttachmentPath(attachment.FilePath);

                // Normalize managed attachment paths to portable relative format (Case_{id}/{fileName})
                if (isManagedCopy && !string.IsNullOrWhiteSpace(attachment.FilePath))
                {
                    attachment.FilePath = fileManager.ToStoredManagedPath(attachment.FilePath);
                }

                context.Attachments.Add(attachment);
                await context.SaveChangesAsync();

                var resolvedActor = await ResolveAuditActorAsync(
                    context,
                    actorId ?? _currentUserSession?.CurrentUserId ?? (attachment.UploadedById > 0 ? attachment.UploadedById : null));

                if (resolvedActor != null)
                {
                    string storageMode = isManagedCopy ? "نسخ" : "ربط";

                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = attachment.CaseId,
                        ActionType = "إضافة مرفق",
                        ActionDescription = $"تمت إضافة المرفق '{attachment.FileName}' ({(isManagedCopy ? "نسخ لمجلد الشكوى" : "ربط بالملف الأصلي")})",
                        PerformedById = resolvedActor.Id,
                        PerformedBy = null!,
                        PerformedByName = resolvedActor.Name,
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
                        OldValues = null,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            AttachmentId = attachment.Id,
                            attachment.CaseId,
                            attachment.FileName,
                            attachment.FileType,
                            attachment.FileSize,
                            StorageMode = storageMode,
                            IsManagedCopy = isManagedCopy,
                            attachment.Description,
                            attachment.UploadedById
                        }, ReadableAuditJsonOptions)
                    });

                    await context.SaveChangesAsync();
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                return attachment;
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(AddAttachmentAsync),
                    _loggingService);
                throw;
            }
        }

        public async Task<Attachment> MoveAttachmentToCaseAsync(int attachmentId, int targetCaseId, int modifierId)
        {
            modifierId = ResolveAuthenticatedActorId(modifierId);

            if (attachmentId <= 0)
                throw new ArgumentException("رقم المرفق غير صالح.", nameof(attachmentId));

            if (targetCaseId <= 0)
                throw new ArgumentException("رقم الشكوى المستهدفة غير صالح.", nameof(targetCaseId));

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var attachment = await context.Attachments
                .FirstOrDefaultAsync(a => a.Id == attachmentId);
            if (attachment == null)
                throw new ArgumentException($"المرفق رقم {attachmentId} غير موجود في قاعدة البيانات.", nameof(attachmentId));

            int sourceCaseId = attachment.CaseId;
            if (sourceCaseId == targetCaseId)
                throw new InvalidOperationException("لا يمكن نقل المرفق إلى نفس الشكوى الحالية.");

            var sourceCase = await context.Cases
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == sourceCaseId);

            var targetCase = await context.Cases
                .AsNoTracking()
                .FirstOrDefaultAsync(c => c.Id == targetCaseId);
            if (targetCase == null)
                throw new ArgumentException($"الشكوى المستهدفة رقم {targetCaseId} غير موجودة.", nameof(targetCaseId));

            var modifier = await context.Employees.FindAsync(modifierId);
            if (modifier == null)
                throw new ArgumentException($"الموظف رقم {modifierId} غير موجود.", nameof(modifierId));

            var fileManager = GetFileManagerService();
            string originalPath = attachment.FilePath?.Trim() ?? string.Empty;
            string resolvedOriginalPhysicalPath = fileManager.ResolveAttachmentPath(originalPath);
            string originalFileName = !string.IsNullOrWhiteSpace(attachment.FileName)
                ? attachment.FileName.Trim()
                : Path.GetFileName(originalPath);
            bool isManagedFile = fileManager.IsManagedAttachmentPath(originalPath);

            if (isManagedFile && (string.IsNullOrWhiteSpace(resolvedOriginalPhysicalPath) || !File.Exists(resolvedOriginalPhysicalPath)))
            {
                throw new FileNotFoundException(
                    $"تعذر نقل المرفق '{originalFileName}' لأن الملف الأصلي غير موجود حالياً داخل مجلد مرفقات الشكوى.",
                    resolvedOriginalPhysicalPath);
            }

            string? movedPhysicalFilePath = null;
            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                string finalFilePath = originalPath;
                string finalFileName = originalFileName;

                if (isManagedFile)
                {
                    movedPhysicalFilePath = fileManager.MoveFileToCaseFolder(resolvedOriginalPhysicalPath, targetCaseId);
                    finalFilePath = fileManager.ToStoredManagedPath(movedPhysicalFilePath);
                    finalFileName = Path.GetFileName(movedPhysicalFilePath);
                    attachment.FilePath = finalFilePath;
                    attachment.FileName = finalFileName;
                }

                attachment.CaseId = targetCaseId;

                var now = _timeProvider.GetLocalNow().DateTime;
                string sourceCustomerName = !string.IsNullOrWhiteSpace(sourceCase?.CustomerName)
                    ? sourceCase.CustomerName
                    : $"شكوى #{sourceCaseId}";
                string targetCustomerName = !string.IsNullOrWhiteSpace(targetCase.CustomerName)
                    ? targetCase.CustomerName
                    : $"شكوى #{targetCaseId}";

                // Serialize flat anonymous DTOs only (never EF entities with navigation properties)
                string oldValuesJson = JsonSerializer.Serialize(new
                {
                    AttachmentId = attachment.Id,
                    CaseId = sourceCaseId,
                    FileName = originalFileName,
                    FilePath = originalPath,
                    IsManagedFile = isManagedFile
                }, ReadableAuditJsonOptions);

                string newValuesJson = JsonSerializer.Serialize(new
                {
                    AttachmentId = attachment.Id,
                    CaseId = targetCaseId,
                    FileName = finalFileName,
                    FilePath = finalFilePath,
                    IsManagedFile = isManagedFile
                }, ReadableAuditJsonOptions);

                var sourceAuditLog = new AuditLog
                {
                    CaseId = sourceCaseId,
                    ActionType = "نقل مرفق",
                    ActionDescription = $"تم نقل المرفق '{originalFileName}' إلى الشكوى رقم {targetCaseId} ({targetCustomerName})",
                    PerformedById = modifierId,
                    PerformedBy = modifier,
                    PerformedByName = modifier.Name,
                    Timestamp = now,
                    OldValues = oldValuesJson,
                    NewValues = newValuesJson
                };

                var targetAuditLog = new AuditLog
                {
                    CaseId = targetCaseId,
                    ActionType = "نقل مرفق",
                    ActionDescription = $"تم نقل المرفق '{finalFileName}' من الشكوى رقم {sourceCaseId} ({sourceCustomerName})",
                    PerformedById = modifierId,
                    PerformedBy = modifier,
                    PerformedByName = modifier.Name,
                    Timestamp = now,
                    OldValues = oldValuesJson,
                    NewValues = newValuesJson
                };

                context.AuditLogs.Add(sourceAuditLog);
                context.AuditLogs.Add(targetAuditLog);

                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                return attachment;
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(MoveAttachmentToCaseAsync),
                    _loggingService);

                // Restore tracked entity state if reusing a legacy shared DbContext
                if (_contextFactory == null)
                {
                    attachment.CaseId = sourceCaseId;
                    attachment.FilePath = originalPath;
                    attachment.FileName = originalFileName;
                    context.Entry(attachment).State = EntityState.Unchanged;
                }

                // Roll back physical file move if DB save or commit failed after moving on disk
                if (!string.IsNullOrWhiteSpace(movedPhysicalFilePath) &&
                    !string.IsNullOrWhiteSpace(resolvedOriginalPhysicalPath) &&
                    !string.Equals(movedPhysicalFilePath, resolvedOriginalPhysicalPath, StringComparison.OrdinalIgnoreCase) &&
                    File.Exists(movedPhysicalFilePath))
                {
                    try
                    {
                        string? originalDir = Path.GetDirectoryName(resolvedOriginalPhysicalPath);
                        if (!string.IsNullOrWhiteSpace(originalDir) && !Directory.Exists(originalDir))
                        {
                            Directory.CreateDirectory(originalDir);
                        }

                        if (!File.Exists(resolvedOriginalPhysicalPath))
                        {
                            File.Move(movedPhysicalFilePath, resolvedOriginalPhysicalPath, overwrite: false);
                        }
                    }
                    catch (Exception rollbackEx)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"Failed to roll back physical move from '{movedPhysicalFilePath}' to '{resolvedOriginalPhysicalPath}': {rollbackEx.Message}");
                    }
                }

                throw;
            }
        }



        public Task DeleteAttachmentAsync(int attachmentId)
        {
            return DeleteAttachmentAsync(attachmentId, actorId: null);
        }

        public async Task DeleteAttachmentAsync(int attachmentId, int? actorId)
        {
            actorId = ResolveAuthenticatedOptionalActorId(actorId);

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                var att = await context.Attachments.FindAsync(attachmentId);
                if (att != null)
                {
                    bool isManagedCopy = GetFileManagerService().IsManagedAttachmentPath(att.FilePath);
                    string storageMode = isManagedCopy ? "نسخ" : "ربط";

                    var oldSnapshot = JsonSerializer.Serialize(new
                    {
                        AttachmentId = att.Id,
                        att.CaseId,
                        att.FileName,
                        att.FileType,
                        att.FileSize,
                        StorageMode = storageMode,
                        IsManagedCopy = isManagedCopy,
                        att.Description,
                        att.UploadedById
                    }, ReadableAuditJsonOptions);

                    var resolvedActor = await ResolveAuditActorAsync(
                        context,
                        actorId ?? _currentUserSession?.CurrentUserId ?? (att.UploadedById > 0 ? att.UploadedById : null));

                    context.Attachments.Remove(att);

                    if (resolvedActor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = att.CaseId,
                            ActionType = "حذف مرفق",
                            ActionDescription = $"تم حذف المرفق '{att.FileName}' بواسطة {resolvedActor.Name}",
                            PerformedById = resolvedActor.Id,
                            PerformedBy = null!,
                            PerformedByName = resolvedActor.Name,
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
                            OldValues = oldSnapshot,
                            NewValues = null
                        });
                    }

                    await context.SaveChangesAsync();
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(DeleteAttachmentAsync),
                    _loggingService);
                throw;
            }
        }



        public async Task<LinkedAttachmentsMigrationResult> MigrateLinkedAttachmentsAsync(
            int? actorId = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            _currentUserSession?.EnsureAdmin();

            var fileManager = GetFileManagerService();
            var result = new LinkedAttachmentsMigrationResult();

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var allAttachments = await context.Attachments
                .IgnoreQueryFilters()
                .OrderBy(a => a.CaseId)
                .ThenBy(a => a.Id)
                .ToListAsync(cancellationToken);

            result.TotalScanned = allAttachments.Count;

            foreach (var attachment in allAttachments)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var currentStoredPath = attachment.FilePath?.Trim() ?? string.Empty;
                if (fileManager.IsManagedAttachmentPath(currentStoredPath))
                {
                    // Also normalize any legacy absolute managed path to portable relative format
                    var normalizedManaged = fileManager.ToStoredManagedPath(currentStoredPath);
                    if (!string.Equals(currentStoredPath, normalizedManaged, StringComparison.Ordinal))
                    {
                        attachment.FilePath = normalizedManaged;
                    }

                    result.AlreadyManagedCount++;
                    continue;
                }

                var label = !string.IsNullOrWhiteSpace(attachment.FileName)
                    ? attachment.FileName.Trim()
                    : currentStoredPath;

                var resolvedSource = fileManager.ResolveAttachmentPath(currentStoredPath);
                if (string.IsNullOrWhiteSpace(resolvedSource) || !File.Exists(resolvedSource))
                {
                    result.MissingOrFailedFiles.Add($"شكوى #{attachment.CaseId} — {label}: الملف الأصلي غير موجود على الجهاز ({currentStoredPath})");
                    continue;
                }

                string? copiedPhysicalPath = null;
                try
                {
                    copiedPhysicalPath = await Task.Run(
                        () => fileManager.CopyFileToCaseFolder(resolvedSource, attachment.CaseId, attachment.Description ?? string.Empty),
                        cancellationToken);

                    if (string.IsNullOrWhiteSpace(copiedPhysicalPath) || !File.Exists(copiedPhysicalPath))
                    {
                        result.MissingOrFailedFiles.Add($"شكوى #{attachment.CaseId} — {label}: فشل نسخ الملف لمجلد الشكوى.");
                        continue;
                    }

                    var originalFilePath = attachment.FilePath;
                    var originalFileName = attachment.FileName;
                    var originalFileSize = attachment.FileSize;

                    attachment.FilePath = fileManager.ToStoredManagedPath(copiedPhysicalPath);
                    attachment.FileName = Path.GetFileName(copiedPhysicalPath);
                    attachment.FileSize = new FileInfo(copiedPhysicalPath).Length;

                    try
                    {
                        await context.SaveChangesAsync(cancellationToken);
                        result.MigratedCount++;
                    }
                    catch
                    {
                        // Roll back entity fields and delete orphaned copied file on DB error or cancellation
                        attachment.FilePath = originalFilePath ?? string.Empty;
                        attachment.FileName = originalFileName ?? string.Empty;
                        attachment.FileSize = originalFileSize;
                        try
                        {
                            fileManager.DeleteManagedFile(copiedPhysicalPath);
                        }
                        catch
                        {
                            // Best-effort cleanup of orphaned copy
                        }

                        throw;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    result.MissingOrFailedFiles.Add($"شكوى #{attachment.CaseId} — {label}: {ex.Message}");
                }
            }

            if (result.MigratedCount > 0 || context.ChangeTracker.HasChanges())
            {
                var resolvedActor = await ResolveAuditActorAsync(
                    context,
                    actorId ?? _currentUserSession?.CurrentUserId);

                if (resolvedActor != null && result.MigratedCount > 0)
                {
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = "ترحيل المرفقات المربوطة",
                        ActionDescription = $"تم ترحيل {result.MigratedCount} مرفق مربوط إلى مجلد مرفقات البرنامج (المتعذر/المفقود: {result.MissingOrFailedFiles.Count})",
                        PerformedById = resolvedActor.Id,
                        PerformedBy = null!,
                        PerformedByName = resolvedActor.Name,
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
                        OldValues = null,
                        NewValues = JsonSerializer.Serialize(new
                        {
                            MigratedCount = result.MigratedCount,
                            AlreadyManagedCount = result.AlreadyManagedCount,
                            FailedCount = result.MissingOrFailedFiles.Count
                        }, ReadableAuditJsonOptions)
                    });
                }

                await context.SaveChangesAsync(cancellationToken);
            }

            return result;
        }


    }
}
