using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة إدارة القوائم المرجعية المُدارة بواسطة مدير النظام مع تعطيل غير تدميري وتدقيق كامل.
/// </summary>
public sealed class LookupManagementService : ILookupManagementService
{
    public const string ActionLookupCreated = "LookupItemCreated";
    public const string ActionLookupUpdated = "LookupItemUpdated";
    public const string ActionLookupActivated = "LookupItemActivated";
    public const string ActionLookupDeactivated = "LookupItemDeactivated";

    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;

    public LookupManagementService(
        IDbContextFactory<AppDbContext> contextFactory,
        ICurrentUserSession currentUserSession,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<List<LookupItemSummary>> GetLookupItemsAsync(
        LookupEntityKind kind,
        bool includeInactive = false,
        CancellationToken cancellationToken = default)
    {
        EnsureValidKind(kind);

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        List<LookupItemSummary> items = kind switch
        {
            LookupEntityKind.BusinessActivity => await QuerySummariesAsync(
                context.BusinessActivities.AsNoTracking(),
                kind,
                includeInactive,
                cancellationToken),
            LookupEntityKind.MeterCode => await QuerySummariesAsync(
                context.MeterCodes.AsNoTracking(),
                kind,
                includeInactive,
                cancellationToken),
            LookupEntityKind.MeterFaultType => await QuerySummariesAsync(
                context.MeterFaultTypes.AsNoTracking(),
                kind,
                includeInactive,
                cancellationToken),
            LookupEntityKind.TamperingType => await QuerySummariesAsync(
                context.TamperingTypes.AsNoTracking(),
                kind,
                includeInactive,
                cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "نوع القائمة المرجعية غير معروف.")
        };

        if (items.Count > 0)
        {
            Dictionary<int, int>? usageCounts = kind switch
            {
                LookupEntityKind.BusinessActivity => await context.Cases
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(c => c.BusinessActivityId.HasValue)
                    .GroupBy(c => c.BusinessActivityId!.Value)
                    .Select(g => new { Id = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.Id, x => x.Count, cancellationToken),
                LookupEntityKind.MeterCode => await context.Cases
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(c => c.MeterCodeId.HasValue)
                    .GroupBy(c => c.MeterCodeId!.Value)
                    .Select(g => new { Id = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.Id, x => x.Count, cancellationToken),
                LookupEntityKind.MeterFaultType => await context.CaseMeterFaults
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .GroupBy(f => f.FaultTypeId)
                    .Select(g => new { Id = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.Id, x => x.Count, cancellationToken),
                LookupEntityKind.TamperingType => await context.CaseMeterTamperings
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .GroupBy(t => t.TamperingTypeId)
                    .Select(g => new { Id = g.Key, Count = g.Count() })
                    .ToDictionaryAsync(x => x.Id, x => x.Count, cancellationToken),
                _ => null
            };

            if (usageCounts != null)
            {
                foreach (var item in items)
                {
                    item.UsageCount = usageCounts.GetValueOrDefault(item.Id, 0);
                }
            }
        }

        return items
            .OrderByDescending(i => i.IsActive)
            .ThenBy(i => i.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    public async Task<LookupItemSummary> CreateAsync(
        LookupEntityKind kind,
        string name,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        EnsureValidKind(kind);
        _currentUserSession.EnsureAdmin();
        var trimmedName = ValidateAndNormalizeName(kind, name);

        var dbLock = await AcquireDatabaseLockAsync(cancellationToken);
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await EnsureNameUniqueAsync(context, kind, trimmedName, excludeId: null, cancellationToken);

            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var now = _timeProvider.GetLocalNow().DateTime;
                ILookupEntity entity = kind switch
                {
                    LookupEntityKind.BusinessActivity => AddEntity(context.BusinessActivities, new BusinessActivity { Name = trimmedName, IsActive = true, CreatedDate = now }),
                    LookupEntityKind.MeterCode => AddEntity(context.MeterCodes, new MeterCode { Name = trimmedName, IsActive = true, CreatedDate = now }),
                    LookupEntityKind.MeterFaultType => AddEntity(context.MeterFaultTypes, new MeterFaultType { Name = trimmedName, IsActive = true, CreatedDate = now }),
                    LookupEntityKind.TamperingType => AddEntity(context.TamperingTypes, new TamperingType { Name = trimmedName, IsActive = true, CreatedDate = now }),
                    _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "نوع القائمة المرجعية غير معروف.")
                };

                await context.SaveChangesAsync(cancellationToken);

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    var singular = LookupEntityMetadata.GetSingularArabicTitle(kind);
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = ActionLookupCreated,
                        ActionDescription = $"تمت إضافة {singular} «{entity.Name}» إلى قائمة {LookupEntityMetadata.GetPluralArabicTitle(kind)}",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = null,
                        NewValues = SerializeLookupAuditSnapshot(kind, entity)
                    });
                    await context.SaveChangesAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);

                return ToSummary(kind, entity, usageCount: 0);
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(CreateAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<LookupItemSummary> UpdateNameAsync(
        LookupEntityKind kind,
        int itemId,
        string newName,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        EnsureValidKind(kind);
        _currentUserSession.EnsureAdmin();
        var trimmedName = ValidateAndNormalizeName(kind, newName);

        var dbLock = await AcquireDatabaseLockAsync(cancellationToken);
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var entity = await FindEntityAsync(context, kind, itemId, cancellationToken)
                    ?? throw new KeyNotFoundException($"تعذر العثور على {LookupEntityMetadata.GetSingularArabicTitle(kind)} رقم {itemId}.");

                await EnsureNameUniqueAsync(context, kind, trimmedName, excludeId: entity.Id, cancellationToken);

                var now = _timeProvider.GetLocalNow().DateTime;
                var oldSnapshot = SerializeLookupAuditSnapshot(kind, entity);

                if (!string.Equals(entity.Name, trimmedName, StringComparison.Ordinal))
                {
                    entity.Name = trimmedName;
                    entity.ModifiedDate = now;

                    var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                        context,
                        _currentUserSession,
                        actorId ?? _currentUserSession.CurrentUserId);

                    if (actor != null)
                    {
                        var singular = LookupEntityMetadata.GetSingularArabicTitle(kind);
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = ActionLookupUpdated,
                            ActionDescription = $"تم تعديل اسم {singular} إلى «{entity.Name}» في قائمة {LookupEntityMetadata.GetPluralArabicTitle(kind)}",
                            PerformedById = actor.Id,
                            PerformedBy = null!,
                            PerformedByName = actor.Name,
                            Timestamp = now,
                            OldValues = oldSnapshot,
                            NewValues = SerializeLookupAuditSnapshot(kind, entity)
                        });
                    }

                    await context.SaveChangesAsync(cancellationToken);
                }

                var usageCount = await CountUsageAsync(context, kind, entity.Id, cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return ToSummary(kind, entity, usageCount);
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(UpdateNameAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<LookupItemSummary> ToggleActiveAsync(
        LookupEntityKind kind,
        int itemId,
        bool isActive,
        int? actorId = null,
        CancellationToken cancellationToken = default)
    {
        EnsureValidKind(kind);
        _currentUserSession.EnsureAdmin();

        var dbLock = await AcquireDatabaseLockAsync(cancellationToken);
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                var entity = await FindEntityAsync(context, kind, itemId, cancellationToken)
                    ?? throw new KeyNotFoundException($"تعذر العثور على {LookupEntityMetadata.GetSingularArabicTitle(kind)} رقم {itemId}.");

                var usageCount = await CountUsageAsync(context, kind, entity.Id, cancellationToken);

                if (entity.IsActive == isActive)
                {
                    await transaction.CommitAsync(cancellationToken);
                    return ToSummary(kind, entity, usageCount);
                }

                var now = _timeProvider.GetLocalNow().DateTime;
                var oldSnapshot = SerializeLookupAuditSnapshot(kind, entity);

                entity.IsActive = isActive;
                entity.ModifiedDate = now;

                var actor = await CaseAuditSerializer.ResolveAuditActorAsync(
                    context,
                    _currentUserSession,
                    actorId ?? _currentUserSession.CurrentUserId);

                if (actor != null)
                {
                    var singular = LookupEntityMetadata.GetSingularArabicTitle(kind);
                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = isActive ? ActionLookupActivated : ActionLookupDeactivated,
                        ActionDescription = isActive
                            ? $"تمت إعادة تفعيل {singular} «{entity.Name}» في قائمة {LookupEntityMetadata.GetPluralArabicTitle(kind)}"
                            : $"تم تعطيل {singular} «{entity.Name}» في قائمة {LookupEntityMetadata.GetPluralArabicTitle(kind)} مع الاحتفاظ بالشكاوى السابقة",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = oldSnapshot,
                        NewValues = SerializeLookupAuditSnapshot(kind, entity)
                    });
                }

                await context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);

                return ToSummary(kind, entity, usageCount);
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(ToggleActiveAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    private async Task<SemaphoreSlim> AcquireDatabaseLockAsync(CancellationToken cancellationToken)
    {
        await using var probeContext = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeContext);
        return CaseDatabaseLocks.LookupOperationLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
    }

    private static void EnsureValidKind(LookupEntityKind kind)
    {
        if (!Enum.IsDefined(typeof(LookupEntityKind), kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "نوع القائمة المرجعية غير معروف.");
        }
    }

    private static string ValidateAndNormalizeName(LookupEntityKind kind, string? rawName)
    {
        var trimmed = rawName?.Trim() ?? string.Empty;
        var singular = LookupEntityMetadata.GetSingularArabicTitle(kind);
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            throw new ArgumentException($"يرجى إدخال اسم {singular}.", nameof(rawName));
        }

        if (trimmed.Length > LookupEntityMetadata.MaxNameLength)
        {
            throw new ArgumentException(
                $"اسم {singular} لا يمكن أن يزيد عن {LookupEntityMetadata.MaxNameLength} حرفاً.",
                nameof(rawName));
        }

        return trimmed;
    }

    private static T AddEntity<T>(DbSet<T> set, T entity) where T : class, ILookupEntity
    {
        set.Add(entity);
        return entity;
    }

    private static async Task<List<LookupItemSummary>> QuerySummariesAsync<T>(
        IQueryable<T> query,
        LookupEntityKind kind,
        bool includeInactive,
        CancellationToken cancellationToken)
        where T : class, ILookupEntity
    {
        if (!includeInactive)
        {
            query = query.Where(x => x.IsActive);
        }

        return await query
            .Select(x => new LookupItemSummary
            {
                Id = x.Id,
                Kind = kind,
                Name = x.Name,
                IsActive = x.IsActive,
                CreatedDate = x.CreatedDate,
                ModifiedDate = x.ModifiedDate
            })
            .ToListAsync(cancellationToken);
    }

    private static async Task<ILookupEntity?> FindEntityAsync(
        AppDbContext context,
        LookupEntityKind kind,
        int itemId,
        CancellationToken cancellationToken)
    {
        return kind switch
        {
            LookupEntityKind.BusinessActivity => await context.BusinessActivities.FirstOrDefaultAsync(x => x.Id == itemId, cancellationToken),
            LookupEntityKind.MeterCode => await context.MeterCodes.FirstOrDefaultAsync(x => x.Id == itemId, cancellationToken),
            LookupEntityKind.MeterFaultType => await context.MeterFaultTypes.FirstOrDefaultAsync(x => x.Id == itemId, cancellationToken),
            LookupEntityKind.TamperingType => await context.TamperingTypes.FirstOrDefaultAsync(x => x.Id == itemId, cancellationToken),
            _ => null
        };
    }

    private static async Task EnsureNameUniqueAsync(
        AppDbContext context,
        LookupEntityKind kind,
        string candidateTrimmedName,
        int? excludeId,
        CancellationToken cancellationToken)
    {
        var candidateNormalized = ArabicTextNormalizer.Normalize(candidateTrimmedName);

        var existingRows = kind switch
        {
            LookupEntityKind.BusinessActivity => await context.BusinessActivities.AsNoTracking()
                .Select(x => new { x.Id, x.Name }).ToListAsync(cancellationToken),
            LookupEntityKind.MeterCode => await context.MeterCodes.AsNoTracking()
                .Select(x => new { x.Id, x.Name }).ToListAsync(cancellationToken),
            LookupEntityKind.MeterFaultType => await context.MeterFaultTypes.AsNoTracking()
                .Select(x => new { x.Id, x.Name }).ToListAsync(cancellationToken),
            LookupEntityKind.TamperingType => await context.TamperingTypes.AsNoTracking()
                .Select(x => new { x.Id, x.Name }).ToListAsync(cancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "نوع القائمة المرجعية غير معروف.")
        };

        foreach (var row in existingRows)
        {
            if (excludeId.HasValue && row.Id == excludeId.Value)
            {
                continue;
            }

            var existingTrimmed = row.Name?.Trim() ?? string.Empty;
            if (string.Equals(existingTrimmed, candidateTrimmedName, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(candidateNormalized) &&
                 string.Equals(ArabicTextNormalizer.Normalize(existingTrimmed), candidateNormalized, StringComparison.Ordinal)))
            {
                throw new InvalidOperationException(
                    $"يوجد {LookupEntityMetadata.GetSingularArabicTitle(kind)} آخر بنفس الاسم «{existingTrimmed}» في قائمة {LookupEntityMetadata.GetPluralArabicTitle(kind)}.");
            }
        }
    }

    private static Task<int> CountUsageAsync(
        AppDbContext context,
        LookupEntityKind kind,
        int itemId,
        CancellationToken cancellationToken)
    {
        return kind switch
        {
            LookupEntityKind.BusinessActivity => context.Cases
                .IgnoreQueryFilters()
                .AsNoTracking()
                .CountAsync(c => c.BusinessActivityId == itemId, cancellationToken),
            LookupEntityKind.MeterCode => context.Cases
                .IgnoreQueryFilters()
                .AsNoTracking()
                .CountAsync(c => c.MeterCodeId == itemId, cancellationToken),
            LookupEntityKind.MeterFaultType => context.CaseMeterFaults
                .IgnoreQueryFilters()
                .AsNoTracking()
                .CountAsync(f => f.FaultTypeId == itemId, cancellationToken),
            LookupEntityKind.TamperingType => context.CaseMeterTamperings
                .IgnoreQueryFilters()
                .AsNoTracking()
                .CountAsync(t => t.TamperingTypeId == itemId, cancellationToken),
            _ => Task.FromResult(0)
        };
    }

    private static string SerializeLookupAuditSnapshot(LookupEntityKind kind, ILookupEntity entity)
    {
        return JsonSerializer.Serialize(new
        {
            LookupKind = kind.ToString(),
            LookupKindLabel = LookupEntityMetadata.GetPluralArabicTitle(kind),
            LookupItemId = entity.Id,
            LookupItemName = entity.Name,
            entity.IsActive,
            entity.CreatedDate,
            entity.ModifiedDate
        }, CaseAuditSerializer.ReadableAuditJsonOptions);
    }

    private static LookupItemSummary ToSummary(LookupEntityKind kind, ILookupEntity entity, int usageCount) =>
        new()
        {
            Id = entity.Id,
            Kind = kind,
            Name = entity.Name,
            IsActive = entity.IsActive,
            UsageCount = usageCount,
            CreatedDate = entity.CreatedDate,
            ModifiedDate = entity.ModifiedDate
        };
}
