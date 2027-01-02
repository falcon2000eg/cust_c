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
        public async Task<IEnumerable<IssueCategory>> GetAllCategoriesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.IssueCategories
                .AsNoTracking()
                .OrderByDescending(c => c.IsActive)
                .ThenBy(c => c.CategoryName)
                .ToListAsync();
        }

        public async Task<List<IssueCategory>> GetActiveCategoriesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.IssueCategories
                .AsNoTracking()
                .Where(c => c.IsActive)
                .OrderBy(c => c.CategoryName)
                .ToListAsync();
        }

        public async Task<List<CategorySummary>> GetCategorySummariesAsync()
        {
            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var categories = await context.IssueCategories
                .AsNoTracking()
                .OrderByDescending(c => c.IsActive)
                .ThenBy(c => c.CategoryName)
                .ToListAsync();

            var counts = await context.Cases
                .AsNoTracking()
                .GroupBy(c => c.CategoryId)
                .Select(g => new { CategoryId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.CategoryId, x => x.Count);

            return categories.Select(cat => new CategorySummary
            {
                Id = cat.Id,
                CategoryName = cat.CategoryName,
                Description = cat.Description,
                ColorCode = NormalizeCategoryColorCode(cat.ColorCode),
                IsActive = cat.IsActive,
                SlaTargetDays = cat.SlaTargetDays,
                CaseCount = counts.TryGetValue(cat.Id, out var count) ? count : 0
            }).ToList();
        }

        private static string NormalizeCategoryColorCode(string? colorCode)
        {
            var trimmed = colorCode?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return DefaultCategoryColorCode;
            }

            if (!trimmed.StartsWith('#'))
            {
                trimmed = "#" + trimmed;
            }

            if (trimmed.Length == 7 &&
                trimmed.Skip(1).All(ch => Uri.IsHexDigit(ch)))
            {
                return trimmed.ToUpperInvariant();
            }

            throw new ArgumentException("كود اللون غير صالح. يرجى استخدام صيغة سداسية مثل #1D4ED8.", nameof(colorCode));
        }

        private static string SerializeCategoryAuditSnapshot(IssueCategory category)
        {
            return JsonSerializer.Serialize(new
            {
                CategoryId = category.Id,
                category.CategoryName,
                category.Description,
                category.ColorCode,
                category.IsActive,
                category.SlaTargetDays
            }, ReadableAuditJsonOptions);
        }

        private static async Task EnsureCategoryNameUniqueAsync(
            AppDbContext context,
            string trimmedName,
            int? excludeCategoryId = null)
        {
            var existingCategories = await context.IssueCategories
                .AsNoTracking()
                .Select(c => new { c.Id, c.CategoryName, c.IsActive })
                .ToListAsync();

            var conflict = existingCategories.FirstOrDefault(c =>
                (!excludeCategoryId.HasValue || c.Id != excludeCategoryId.Value) &&
                string.Equals(c.CategoryName?.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase));

            if (conflict != null)
            {
                throw new InvalidOperationException(conflict.IsActive
                    ? $"التصنيف '{trimmedName}' موجود بالفعل."
                    : $"التصنيف '{trimmedName}' موجود بالفعل (غير نشط حالياً). يمكنك إعادة تفعيله بدلاً من إضافة تصنيف مكرر.");
            }
        }

        public async Task<IssueCategory> CreateCategoryAsync(
            string categoryName,
            string? description = null,
            string? colorCode = null,
            int? actorId = null,
            int? slaTargetDays = null)
        {
            _currentUserSession?.EnsureAdmin();

            var trimmedName = categoryName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("يرجى إدخال اسم التصنيف.", nameof(categoryName));
            }

            var (slaValid, slaError) = CaseSlaHelper.ValidateSlaTargetDays(slaTargetDays);
            if (!slaValid)
            {
                throw new ArgumentException(slaError, nameof(slaTargetDays));
            }

            var normalizedDescription = NormalizeOptionalText(description);
            var normalizedColor = NormalizeCategoryColorCode(colorCode);

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                await EnsureCategoryNameUniqueAsync(context, trimmedName);

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var category = new IssueCategory
                    {
                        CategoryName = trimmedName,
                        Description = normalizedDescription,
                        ColorCode = normalizedColor,
                        IsActive = true,
                        SlaTargetDays = slaTargetDays
                    };

                    context.IssueCategories.Add(category);
                    await context.SaveChangesAsync();

                    var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
                    if (actor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "إضافة تصنيف",
                            ActionDescription = $"تمت إضافة تصنيف المشاكل '{category.CategoryName}'",
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
                            OldValues = null,
                            NewValues = SerializeCategoryAuditSnapshot(category)
                        });
                        await context.SaveChangesAsync();
                    }

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return category;
                }
                catch (Exception ex)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(CreateCategoryAsync),
                        _loggingService);
                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task<IssueCategory> UpdateCategoryAsync(
            int categoryId,
            string categoryName,
            string? description,
            string? colorCode,
            bool isActive,
            int? actorId = null,
            int? slaTargetDays = null)
        {
            _currentUserSession?.EnsureAdmin();

            var trimmedName = categoryName?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("يرجى إدخال اسم التصنيف.", nameof(categoryName));
            }

            var (slaValid, slaError) = CaseSlaHelper.ValidateSlaTargetDays(slaTargetDays);
            if (!slaValid)
            {
                throw new ArgumentException(slaError, nameof(slaTargetDays));
            }

            var normalizedDescription = NormalizeOptionalText(description);
            var normalizedColor = NormalizeCategoryColorCode(colorCode);

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var existing = await context.IssueCategories.FindAsync(categoryId)
                        ?? throw new KeyNotFoundException($"التصنيف رقم {categoryId} غير موجود.");

                    await EnsureCategoryNameUniqueAsync(context, trimmedName, excludeCategoryId: existing.Id);

                    if (existing.IsActive && !isActive)
                    {
                        var activeCount = await context.IssueCategories
                            .AsNoTracking()
                            .CountAsync(c => c.IsActive);
                        if (activeCount <= 1)
                        {
                            throw new InvalidOperationException(LastActiveCategoryGuardMessage);
                        }
                    }

                    var oldSnapshot = SerializeCategoryAuditSnapshot(existing);
                    var oldIsActive = existing.IsActive;
                    var metadataChanged =
                        !string.Equals(existing.CategoryName, trimmedName, StringComparison.Ordinal) ||
                        !string.Equals(existing.Description, normalizedDescription, StringComparison.Ordinal) ||
                        !string.Equals(existing.ColorCode, normalizedColor, StringComparison.OrdinalIgnoreCase) ||
                        existing.SlaTargetDays != slaTargetDays;

                    existing.CategoryName = trimmedName;
                    existing.Description = normalizedDescription;
                    existing.ColorCode = normalizedColor;
                    existing.IsActive = isActive;
                    existing.SlaTargetDays = slaTargetDays;

                    var newSnapshot = SerializeCategoryAuditSnapshot(existing);
                    var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);

                    if (actor != null)
                    {
                        string actionType;
                        string actionDescription;
                        if (oldIsActive != isActive && !metadataChanged)
                        {
                            actionType = isActive ? "تفعيل تصنيف" : "تعطيل تصنيف";
                            actionDescription = isActive
                                ? $"تم إعادة تفعيل التصنيف '{existing.CategoryName}'"
                                : $"تم تعطيل (أرشفة) التصنيف '{existing.CategoryName}'";
                        }
                        else
                        {
                            actionType = "تعديل تصنيف";
                            actionDescription = $"تم تعديل بيانات التصنيف '{existing.CategoryName}'";
                        }

                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = actionType,
                            ActionDescription = actionDescription,
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
                            OldValues = oldSnapshot,
                            NewValues = newSnapshot
                        });
                    }

                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return existing;
                }
                catch (Exception ex)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(UpdateCategoryAsync),
                        _loggingService);
                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task<IssueCategory> ToggleCategoryActiveAsync(int categoryId, bool isActive, int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var existing = await context.IssueCategories.FindAsync(categoryId)
                        ?? throw new KeyNotFoundException($"التصنيف رقم {categoryId} غير موجود.");

                    if (existing.IsActive == isActive)
                    {
                        return existing;
                    }

                    if (!isActive)
                    {
                        var activeCount = await context.IssueCategories
                            .AsNoTracking()
                            .CountAsync(c => c.IsActive);
                        if (activeCount <= 1)
                        {
                            throw new InvalidOperationException(LastActiveCategoryGuardMessage);
                        }
                    }

                    var oldSnapshot = SerializeCategoryAuditSnapshot(existing);
                    existing.IsActive = isActive;
                    var newSnapshot = SerializeCategoryAuditSnapshot(existing);

                    var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
                    if (actor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = isActive ? "تفعيل تصنيف" : "تعطيل تصنيف",
                            ActionDescription = isActive
                                ? $"تم إعادة تفعيل التصنيف '{existing.CategoryName}'"
                                : $"تم تعطيل (أرشفة) التصنيف '{existing.CategoryName}'",
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
                            OldValues = oldSnapshot,
                            NewValues = newSnapshot
                        });
                    }

                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return existing;
                }
                catch (Exception ex)
                {
                    await TransactionRollbackHelper.RollbackSafelyAsync(
                        transaction,
                        ex,
                        nameof(ToggleCategoryActiveAsync),
                        _loggingService);
                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task DeleteCategoryAsync(int categoryId, int? actorId = null)
        {
            _currentUserSession?.EnsureAdmin();

            string lockKey;
            await using (var probeLease = await AcquireContextAsync())
            {
                lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeLease.Context);
            }

            var dbLock = CaseDatabaseLocks.CategoryOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
            await dbLock.WaitAsync();
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var existing = await context.IssueCategories.FindAsync(categoryId)
                        ?? throw new KeyNotFoundException($"التصنيف رقم {categoryId} غير موجود.");

                    var activeLinkedCount = await context.Cases
                        .AsNoTracking()
                        .CountAsync(c => c.CategoryId == categoryId);

                    var totalLinkedCount = await context.Cases
                        .IgnoreQueryFilters()
                        .AsNoTracking()
                        .CountAsync(c => c.CategoryId == categoryId);

                    if (totalLinkedCount > 0)
                    {
                        var deletedLinkedCount = totalLinkedCount - activeLinkedCount;
                        if (activeLinkedCount == 0 && deletedLinkedCount > 0)
                        {
                            throw new InvalidOperationException(
                                $"لا يمكن حذف التصنيف '{existing.CategoryName}' لأنه مرتبط بـ {deletedLinkedCount} شكوى موجودة حالياً في سلة المحذوفات. يُنصح بتعطيله (أرشفته) أو تفريغ سلة المحذوفات أولاً.");
                        }

                        var recycleNote = deletedLinkedCount > 0
                            ? $" (منها {deletedLinkedCount} في سلة المحذوفات)"
                            : string.Empty;

                        throw new InvalidOperationException(
                            $"لا يمكن حذف التصنيف '{existing.CategoryName}' لأنه مرتبط بـ {totalLinkedCount} شكوى حالياً{recycleNote}. يُنصح بتعطيله (أرشفته) بدلاً من الحذف للحفاظ على الشكاوى القديمة.");
                    }

                    if (existing.IsActive)
                    {
                        var activeCount = await context.IssueCategories
                            .AsNoTracking()
                            .CountAsync(c => c.IsActive);
                        if (activeCount <= 1)
                        {
                            throw new InvalidOperationException(LastActiveCategoryGuardMessage);
                        }
                    }

                    var oldSnapshot = SerializeCategoryAuditSnapshot(existing);
                    var categoryName = existing.CategoryName;

                    context.IssueCategories.Remove(existing);

                    var actor = await ResolveAuditActorAsync(context, actorId ?? _currentUserSession?.CurrentUserId);
                    if (actor != null)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "حذف تصنيف",
                            ActionDescription = $"تم حذف التصنيف '{categoryName}'",
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
                            OldValues = oldSnapshot,
                            NewValues = null
                        });
                    }

                    await context.SaveChangesAsync();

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
                        nameof(DeleteCategoryAsync),
                        _loggingService);
                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

    }
}
