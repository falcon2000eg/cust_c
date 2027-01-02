using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public partial class FileManagerService
    {
        public Task<ManagedAttachmentsFolderMoveResult> MigrateManagedAttachmentsDirectoryAsync(
            string previousBasePath,
            string newBasePath,
            CancellationToken cancellationToken = default)
        {
            _currentUserSession?.EnsureAdmin();

            return Task.Run(() =>
            {
                var result = new ManagedAttachmentsFolderMoveResult();
                if (string.IsNullOrWhiteSpace(previousBasePath) || string.IsNullOrWhiteSpace(newBasePath))
                {
                    return result;
                }

                string fullPrev = Path.GetFullPath(previousBasePath.Trim());
                string fullNew = Path.GetFullPath(newBasePath.Trim());

                if (string.Equals(
                        fullPrev.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        fullNew.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return result;
                }

                if (SettingsService.IsSameOrAncestorPath(fullPrev, fullNew) ||
                    SettingsService.IsSameOrAncestorPath(fullNew, fullPrev))
                {
                    throw new InvalidOperationException(
                        "لا يمكن نقل مجلد المرفقات إلى مجلد فرعي داخله أو إلى مجلد أب يحتوي عليه.");
                }

                if (!Directory.Exists(fullPrev))
                {
                    return result;
                }

                Directory.CreateDirectory(fullNew);

                foreach (var caseDir in Directory.EnumerateDirectories(fullPrev, "Case_*", SearchOption.TopDirectoryOnly))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var caseDirName = Path.GetFileName(caseDir);
                    foreach (var srcFile in Directory.EnumerateFiles(caseDir, "*", SearchOption.AllDirectories))
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        var relativeInsideCase = Path.GetRelativePath(caseDir, srcFile);
                        var destFile = Path.Combine(fullNew, caseDirName, relativeInsideCase);
                        var destDir = Path.GetDirectoryName(destFile);
                        string? tempDestFile = null;

                        try
                        {
                            if (!string.IsNullOrWhiteSpace(destDir))
                            {
                                Directory.CreateDirectory(destDir);
                            }

                            if (File.Exists(destFile))
                            {
                                result.SkippedExistingCount++;
                                continue;
                            }

                            // Atomic same-directory .tmp -> File.Move so interrupted copies never leave truncated destination files
                            tempDestFile = Path.Combine(
                                destDir ?? fullNew,
                                $".{Path.GetFileName(destFile)}.{Guid.NewGuid():N}.tmp");
                            File.Copy(srcFile, tempDestFile, overwrite: true);
                            File.Move(tempDestFile, destFile, overwrite: false);
                            tempDestFile = null;

                            try
                            {
                                File.Delete(srcFile);
                            }
                            catch (Exception deleteEx)
                            {
                                // Destination copy succeeded; record non-fatal note if source is locked
                                result.FailedFiles.Add($"{caseDirName}/{relativeInsideCase} (تم النسخ لكن تعذر حذف النسخة القديمة: {deleteEx.Message})");
                                result.MovedFilesCount++;
                                continue;
                            }

                            result.MovedFilesCount++;
                        }
                        catch (Exception ex)
                        {
                            result.FailedFiles.Add($"{caseDirName}/{relativeInsideCase}: {ex.Message}");
                        }
                        finally
                        {
                            if (!string.IsNullOrWhiteSpace(tempDestFile) && File.Exists(tempDestFile))
                            {
                                try
                                {
                                    File.Delete(tempDestFile);
                                }
                                catch
                                {
                                    // Best-effort cleanup of temp file
                                }
                            }
                        }
                    }

                    // Remove source Case_* directory if now completely empty
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(caseDir).Any())
                        {
                            Directory.Delete(caseDir, recursive: false);
                        }
                    }
                    catch
                    {
                        // Best-effort cleanup of empty source folder
                    }
                }

                return result;
            }, cancellationToken);
        }


        public async Task<string> CopyAttachmentAsync(string sourcePath, int caseId)
        {
            return await CopyFileToCaseFolderAsync(sourcePath, caseId);
        }

        public async Task<string> CopyFileToCaseFolderAsync(
            string sourcePath,
            int caseId,
            IProgress<long>? bytesProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                return string.Empty;
            }

            cancellationToken.ThrowIfCancellationRequested();

            string caseFolder = CreateCaseFolder(caseId);
            string fileName = Path.GetFileName(sourcePath);
            string destPath = BuildCollisionSafeCaseFilePath(caseFolder, fileName);
            string tempPath = Path.Combine(caseFolder, $".{Path.GetFileName(destPath)}.{Guid.NewGuid():N}.tmp");

            try
            {
                var buffer = new byte[AsyncCopyBufferSizeBytes];
                long copiedBytes = 0;

                await using (var sourceStream = new FileStream(
                    sourcePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite,
                    bufferSize: AsyncCopyBufferSizeBytes,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var tempStream = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: AsyncCopyBufferSizeBytes,
                    FileOptions.Asynchronous))
                {
                    int bytesRead;
                    while ((bytesRead = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await tempStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                        copiedBytes += bytesRead;
                        bytesProgress?.Report(copiedBytes);
                    }

                    await tempStream.FlushAsync(cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();

                // Re-check collision just before atomic move in case another copy claimed the same name
                if (File.Exists(destPath))
                {
                    destPath = BuildCollisionSafeCaseFilePath(caseFolder, fileName);
                }

                File.Move(tempPath, destPath, overwrite: false);
                return Path.GetFullPath(destPath);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error copying file async from {sourcePath} to {destPath}: {ex.Message}");
                throw new InvalidOperationException($"فشل في نسخ الملف: {ex.Message}", ex);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch
                    {
                        // Best-effort cleanup of incomplete temp file
                    }
                }
            }
        }

        public async Task<string> SaveBytesToCaseFolderAsync(
            int caseId,
            byte[] content,
            string suggestedFileName,
            CancellationToken cancellationToken = default)
        {
            if (caseId <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(caseId), "رقم الشكوى غير صالح.");
            }

            if (content == null || content.Length == 0)
            {
                throw new ArgumentException("محتوى الملف فارغ ولا يمكن حفظه كمرفق.", nameof(content));
            }

            if (string.IsNullOrWhiteSpace(suggestedFileName))
            {
                throw new ArgumentException("اسم الملف المقترح مطلوب ولا يمكن أن يكون فارغاً.", nameof(suggestedFileName));
            }

            cancellationToken.ThrowIfCancellationRequested();

            var rawFileName = suggestedFileName.Trim();
            if (rawFileName.IndexOf('\0') >= 0 ||
                rawFileName.Contains("..", StringComparison.Ordinal) ||
                rawFileName.Contains(':', StringComparison.Ordinal) ||
                rawFileName.Contains('/', StringComparison.Ordinal) ||
                rawFileName.Contains('\\', StringComparison.Ordinal))
            {
                throw new ArgumentException("اسم الملف المقترح يحتوي على مسار أو رموز غير مسموح بها.", nameof(suggestedFileName));
            }

            if (!IsSupportedCorrespondenceScanExtension(rawFileName))
            {
                throw new ArgumentException(
                    "صيغة الملف غير مدعومة لمرفقات المراسلات. الصيغ المسموحة: JPG, JPEG, PNG, BMP, TIF, TIFF, PDF.",
                    nameof(suggestedFileName));
            }

            var extension = Path.GetExtension(rawFileName);
            var rawStem = Path.GetFileNameWithoutExtension(rawFileName);
            var invalidChars = Path.GetInvalidFileNameChars();
            var sanitizedStemChars = rawStem
                .Select(ch => Array.IndexOf(invalidChars, ch) >= 0 ? '_' : ch)
                .ToArray();
            var sanitizedStem = new string(sanitizedStemChars).Trim(' ', '.');
            if (string.IsNullOrWhiteSpace(sanitizedStem))
            {
                sanitizedStem = $"scan_{_timeProvider.GetLocalNow().DateTime:yyyyMMdd_HHmmss}";
            }

            if (sanitizedStem.Length > 100)
            {
                sanitizedStem = sanitizedStem[..100];
            }

            string safeFileName = sanitizedStem + extension.ToLowerInvariant();
            string caseFolder = CreateCaseFolder(caseId);
            string destPath = BuildCollisionSafeCaseFilePath(caseFolder, safeFileName);
            string normalizedDest = Path.GetFullPath(destPath);
            if (!IsPathInsideDirectory(normalizedDest, caseFolder))
            {
                throw new InvalidOperationException("تعذر تحديد مسار حفظ آمن داخل مجلد مرفقات الشكوى.");
            }

            string tempPath = Path.Combine(caseFolder, $".{Path.GetFileName(normalizedDest)}.{Guid.NewGuid():N}.tmp");

            try
            {
                await using (var tempStream = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: AsyncCopyBufferSizeBytes,
                    FileOptions.Asynchronous))
                {
                    await tempStream.WriteAsync(content.AsMemory(), cancellationToken);
                    await tempStream.FlushAsync(cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();

                if (File.Exists(normalizedDest))
                {
                    normalizedDest = Path.GetFullPath(BuildCollisionSafeCaseFilePath(caseFolder, safeFileName));
                    if (!IsPathInsideDirectory(normalizedDest, caseFolder))
                    {
                        throw new InvalidOperationException("تعذر تحديد مسار حفظ آمن داخل مجلد مرفقات الشكوى.");
                    }
                }

                File.Move(tempPath, normalizedDest, overwrite: false);
                return normalizedDest;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex) when (ex is not ArgumentException and not InvalidOperationException)
            {
                System.Diagnostics.Debug.WriteLine($"Error saving bytes to {normalizedDest}: {ex.Message}");
                throw new InvalidOperationException($"فشل في حفظ الملف داخل مجلد الشكوى: {ex.Message}", ex);
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch
                    {
                        // Best-effort cleanup of incomplete temp file
                    }
                }
            }
        }

        public async Task<AttachmentBatchCopyResult> CopyFilesToCaseFolderAsync(
            int caseId,
            IReadOnlyList<string> sourcePaths,
            IProgress<AttachmentCopyProgressInfo>? progress = null,
            CancellationToken cancellationToken = default,
            bool rollbackCopiedOnCancel = true)
        {
            ArgumentNullException.ThrowIfNull(sourcePaths);

            var validSources = new List<(string Path, string FileName, long SizeBytes)>(sourcePaths.Count);
            var failedItems = new List<AttachmentBatchCopyItemResult>();
            var succeededItems = new List<AttachmentBatchCopyItemResult>();

            foreach (var rawPath in sourcePaths)
            {
                var displayName = string.IsNullOrWhiteSpace(rawPath) ? "ملف غير معروف" : Path.GetFileName(rawPath);
                if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                {
                    failedItems.Add(new AttachmentBatchCopyItemResult
                    {
                        SourcePath = rawPath ?? string.Empty,
                        FileName = displayName,
                        Succeeded = false,
                        ErrorMessage = "الملف غير موجود أو تعذر الوصول إليه حالياً."
                    });
                    continue;
                }

                long sizeBytes = 0;
                try
                {
                    sizeBytes = new FileInfo(rawPath).Length;
                }
                catch
                {
                    // Keep 0 if size probe fails transiently
                }

                validSources.Add((Path.GetFullPath(rawPath), displayName, sizeBytes));
            }

            long totalBytes = validSources.Sum(s => s.SizeBytes);
            int totalFiles = validSources.Count;
            long completedFilesBytes = 0;
            bool wasCancelled = false;

            try
            {
                for (int i = 0; i < validSources.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var (srcPath, fileName, fileSizeBytes) = validSources[i];
                    int fileNumber = i + 1;

                    void ReportProgress(long currentFileBytes)
                    {
                        long totalCopied = completedFilesBytes + currentFileBytes;
                        double percentage = totalBytes > 0
                            ? Math.Clamp((totalCopied * 100.0) / totalBytes, 0, 100)
                            : Math.Clamp(((fileNumber - 1) * 100.0) / Math.Max(1, totalFiles), 0, 100);

                        progress?.Report(new AttachmentCopyProgressInfo
                        {
                            CurrentFileIndex = fileNumber,
                            TotalFiles = totalFiles,
                            CurrentFileName = fileName,
                            CurrentFileBytesCopied = currentFileBytes,
                            CurrentFileTotalBytes = fileSizeBytes,
                            TotalBytesCopied = totalCopied,
                            TotalBytes = totalBytes,
                            Percentage = percentage,
                            StageMessage = $"جاري نسخ الملف ({fileNumber} من {totalFiles}): {fileName}",
                            IsIndeterminate = false
                        });
                    }

                    ReportProgress(0);

                    try
                    {
                        var perFileProgress = new Progress<long>(ReportProgress);
                        var copiedPath = await CopyFileToCaseFolderAsync(srcPath, caseId, perFileProgress, cancellationToken);
                        if (string.IsNullOrWhiteSpace(copiedPath) || !File.Exists(copiedPath))
                        {
                            failedItems.Add(new AttachmentBatchCopyItemResult
                            {
                                SourcePath = srcPath,
                                FileName = fileName,
                                Succeeded = false,
                                ErrorMessage = "فشل نسخ الملف إلى مجلد الشكوى."
                            });
                            continue;
                        }

                        var finalSize = new FileInfo(copiedPath).Length;
                        succeededItems.Add(new AttachmentBatchCopyItemResult
                        {
                            SourcePath = srcPath,
                            DestinationPath = copiedPath,
                            StoredManagedPath = ToStoredManagedPath(copiedPath),
                            FileName = Path.GetFileName(copiedPath),
                            FileSizeBytes = finalSize,
                            Succeeded = true
                        });

                        completedFilesBytes += fileSizeBytes;
                        ReportProgress(0);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failedItems.Add(new AttachmentBatchCopyItemResult
                        {
                            SourcePath = srcPath,
                            FileName = fileName,
                            Succeeded = false,
                            ErrorMessage = ex.Message
                        });
                        completedFilesBytes += fileSizeBytes;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
                if (rollbackCopiedOnCancel)
                {
                    foreach (var item in succeededItems)
                    {
                        try
                        {
                            DeleteManagedFile(item.DestinationPath);
                        }
                        catch
                        {
                            // Best-effort rollback of unattached batch files on cancel
                        }
                    }

                    succeededItems.Clear();
                }

                throw;
            }

            if (!wasCancelled && totalFiles > 0)
            {
                progress?.Report(new AttachmentCopyProgressInfo
                {
                    CurrentFileIndex = totalFiles,
                    TotalFiles = totalFiles,
                    CurrentFileName = validSources[^1].FileName,
                    CurrentFileBytesCopied = validSources[^1].SizeBytes,
                    CurrentFileTotalBytes = validSources[^1].SizeBytes,
                    TotalBytesCopied = totalBytes,
                    TotalBytes = totalBytes,
                    Percentage = 100,
                    StageMessage = "اكتمل نسخ الملفات بنجاح.",
                    IsIndeterminate = false
                });
            }

            return new AttachmentBatchCopyResult
            {
                CaseId = caseId,
                TotalRequested = sourcePaths.Count,
                SucceededItems = succeededItems,
                FailedItems = failedItems,
                WasCancelled = wasCancelled
            };
        }


        public async Task<CaseAttachmentsZipResult> CreateCaseAttachmentsZipAsync(
            int caseId,
            IEnumerable<Attachment> attachments,
            string destinationZipPath,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(destinationZipPath))
                throw new ArgumentException("مسار حفظ الملف المضغوط غير صالح.", nameof(destinationZipPath));

            string fullDestPath = Path.GetFullPath(destinationZipPath.Trim());
            var attachmentsList = attachments?.ToList() ?? new List<Attachment>();

            if (attachmentsList.Count == 0)
            {
                return new CaseAttachmentsZipResult
                {
                    CaseId = caseId,
                    TotalAttachments = 0,
                    ArchivedCount = 0,
                    ZipPath = fullDestPath,
                    Success = false,
                    ErrorMessage = "لا توجد مرفقات مسجلة لهذه القضية للنسخ الاحتياطي."
                };
            }

            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                string tempZipPath = $"{fullDestPath}.{Guid.NewGuid():N}.tmp";
                var missingFiles = new List<string>();
                var readableCandidates = new List<(Attachment Attachment, string SourcePath)>();

                foreach (var attachment in attachmentsList)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string displayLabel = !string.IsNullOrWhiteSpace(attachment.FileName)
                        ? attachment.FileName.Trim()
                        : (attachment.FilePath?.Trim() ?? "ملف غير معروف");

                    if (string.IsNullOrWhiteSpace(attachment.FilePath))
                    {
                        missingFiles.Add(displayLabel);
                        continue;
                    }

                    string normalizedSource;
                    try
                    {
                        normalizedSource = ResolveAttachmentPath(attachment.FilePath);
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        missingFiles.Add(displayLabel);
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(normalizedSource))
                    {
                        missingFiles.Add(displayLabel);
                        continue;
                    }

                    // Skip any attachment pointing to the destination or temp ZIP path itself
                    if (string.Equals(normalizedSource, fullDestPath, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(normalizedSource, tempZipPath, StringComparison.OrdinalIgnoreCase))
                    {
                        missingFiles.Add($"{displayLabel} (تم تخطيه لأنه نفس مسار الملف المضغوط المستهدف)");
                        continue;
                    }

                    if (!File.Exists(normalizedSource))
                    {
                        missingFiles.Add(displayLabel);
                        continue;
                    }

                    readableCandidates.Add((attachment, normalizedSource));
                }

                if (readableCandidates.Count == 0)
                {
                    return new CaseAttachmentsZipResult
                    {
                        CaseId = caseId,
                        TotalAttachments = attachmentsList.Count,
                        ArchivedCount = 0,
                        MissingFiles = missingFiles,
                        ZipPath = fullDestPath,
                        Success = false,
                        ErrorMessage = "لا توجد ملفات مرفقات موجودة حالياً على الجهاز لإنشاء ملف مضغوط."
                    };
                }

                string? destDirectory = Path.GetDirectoryName(fullDestPath);
                if (!string.IsNullOrWhiteSpace(destDirectory) && !Directory.Exists(destDirectory))
                {
                    Directory.CreateDirectory(destDirectory);
                }

                int archivedCount = 0;
                var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    using (var zipStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
                    {
                        foreach (var (attachment, normalizedSource) in readableCandidates)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            FileStream sourceStream;
                            try
                            {
                                sourceStream = new FileStream(
                                    normalizedSource,
                                    FileMode.Open,
                                    FileAccess.Read,
                                    FileShare.ReadWrite);
                            }
                            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
                            {
                                string label = !string.IsNullOrWhiteSpace(attachment.FileName)
                                    ? attachment.FileName.Trim()
                                    : Path.GetFileName(normalizedSource);
                                missingFiles.Add(label);
                                continue;
                            }

                            using (sourceStream)
                            {
                                string entryName = BuildCollisionSafeZipEntryName(
                                    attachment.FileName,
                                    normalizedSource,
                                    usedEntryNames);

                                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                                try
                                {
                                    var lastWrite = File.GetLastWriteTime(normalizedSource);
                                    if (lastWrite.Year >= 1980 && lastWrite.Year <= 2107)
                                    {
                                        entry.LastWriteTime = lastWrite;
                                    }
                                }
                                catch
                                {
                                    // Keep default entry timestamp if file metadata is unavailable
                                }

                                using var entryStream = entry.Open();
                                sourceStream.CopyTo(entryStream);
                                archivedCount++;
                            }
                        }
                    }

                    if (archivedCount == 0)
                    {
                        return new CaseAttachmentsZipResult
                        {
                            CaseId = caseId,
                            TotalAttachments = attachmentsList.Count,
                            ArchivedCount = 0,
                            MissingFiles = missingFiles,
                            ZipPath = fullDestPath,
                            Success = false,
                            ErrorMessage = "تعذر قراءة أي من ملفات المرفقات لإنشاء الملف المضغوط."
                        };
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(tempZipPath, fullDestPath, overwrite: true);

                    long zipSizeBytes = new FileInfo(fullDestPath).Length;

                    return new CaseAttachmentsZipResult
                    {
                        CaseId = caseId,
                        TotalAttachments = attachmentsList.Count,
                        ArchivedCount = archivedCount,
                        MissingFiles = missingFiles,
                        ZipPath = fullDestPath,
                        ZipSizeBytes = zipSizeBytes,
                        Success = true
                    };
                }
                finally
                {
                    if (File.Exists(tempZipPath))
                    {
                        try
                        {
                            File.Delete(tempZipPath);
                        }
                        catch
                        {
                            // Best-effort temp cleanup
                        }
                    }
                }
            }, cancellationToken);
        }

        private static string BuildCollisionSafeZipEntryName(
            string? preferredFileName,
            string sourcePath,
            HashSet<string> usedEntryNames)
        {
            string rawName = !string.IsNullOrWhiteSpace(preferredFileName)
                ? Path.GetFileName(preferredFileName.Trim())
                : Path.GetFileName(sourcePath);

            if (string.IsNullOrWhiteSpace(rawName))
            {
                rawName = Path.GetFileName(sourcePath);
            }

            var invalidChars = Path.GetInvalidFileNameChars();
            string sanitized = new string(rawName
                .Select(ch => ch is '/' or '\\' || Array.IndexOf(invalidChars, ch) >= 0 ? '_' : ch)
                .ToArray())
                .Trim();

            if (string.IsNullOrWhiteSpace(sanitized) || sanitized is "." or "..")
            {
                sanitized = "attachment";
            }

            if (usedEntryNames.Add(sanitized))
            {
                return sanitized;
            }

            string nameWithoutExt = Path.GetFileNameWithoutExtension(sanitized);
            string extension = Path.GetExtension(sanitized);
            if (string.IsNullOrWhiteSpace(nameWithoutExt))
            {
                nameWithoutExt = "attachment";
            }

            int counter = 2;
            while (true)
            {
                string candidate = $"{nameWithoutExt}_{counter}{extension}";
                if (usedEntryNames.Add(candidate))
                {
                    return candidate;
                }
                counter++;
            }
        }

    }
}
