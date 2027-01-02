using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// Shared audit serialization, input normalization, and session actor resolution helpers used across
/// <see cref="CaseService"/>, <see cref="CorrespondenceService"/>, <see cref="CaseExportService"/>,
/// and <see cref="RecycleBinService"/>.
/// </summary>
internal static class CaseAuditSerializer
{
    public const int MinValidDateYear = 1;
    public const int MinEffectiveYear = 1900;

    public static readonly JsonSerializerOptions ReadableAuditJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static bool IsValidDate(DateTime? value) =>
        value.HasValue && value.Value != DateTime.MinValue && value.Value.Year > MinValidDateYear;

    public static string? NormalizeOptionalText(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    public static string? NormalizeOptionalTextWithMaxLength(string? value, int maxLength, string fieldLabel)
    {
        var normalized = NormalizeOptionalText(value);
        if (normalized != null && normalized.Length > maxLength)
        {
            throw new ArgumentException($"{fieldLabel} لا يمكن أن يزيد عن {maxLength} حرف.");
        }

        return normalized;
    }

    public static DateTime? NormalizeOptionalDate(DateTime? value)
    {
        return value.HasValue && value.Value != DateTime.MinValue && value.Value.Year > MinValidDateYear
            ? value.Value
            : null;
    }

    public static int ResolveAuthenticatedActorId(ICurrentUserSession? currentUserSession, int requestedActorId)
    {
        if (currentUserSession != null)
        {
            if (!currentUserSession.IsAuthenticated || currentUserSession.CurrentUserId is not int sessionUserId)
            {
                throw new UnauthorizedAccessException("يجب تسجيل الدخول أولاً لتنفيذ هذه العملية.");
            }

            return sessionUserId;
        }

        return requestedActorId;
    }

    public static int? ResolveAuthenticatedOptionalActorId(ICurrentUserSession? currentUserSession, int? requestedActorId)
    {
        if (currentUserSession != null)
        {
            if (!currentUserSession.IsAuthenticated || currentUserSession.CurrentUserId is not int sessionUserId)
            {
                throw new UnauthorizedAccessException("يجب تسجيل الدخول أولاً لتنفيذ هذه العملية.");
            }

            return sessionUserId;
        }

        return requestedActorId;
    }

    public static async Task<Employee?> ResolveAuditActorAsync(
        AppDbContext context,
        ICurrentUserSession? currentUserSession,
        int? preferredActorId)
    {
        var sessionUser = currentUserSession?.CurrentUser;
        if (sessionUser != null)
        {
            if (sessionUser.Id > 0)
            {
                var byId = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == sessionUser.Id);
                if (byId != null)
                {
                    return byId;
                }
            }

            var trimmedPerf = sessionUser.PerformanceNumber?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedPerf))
            {
                var upperPerf = trimmedPerf.ToUpper();
                var byPerf = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.PerformanceNumber != null && e.PerformanceNumber.ToUpper() == upperPerf);
                if (byPerf != null)
                {
                    return byPerf;
                }
            }
        }

        if (preferredActorId.HasValue && preferredActorId.Value > 0)
        {
            var explicitActor = await context.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == preferredActorId.Value);
            if (explicitActor != null)
            {
                return explicitActor;
            }
        }

        var activeAdmin = await context.Employees
            .AsNoTracking()
            .Where(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == AdminGuardLock.AdminRoleUpper)
            .OrderBy(e => e.Id)
            .FirstOrDefaultAsync();
        var fallback = activeAdmin ?? await context.Employees
            .AsNoTracking()
            .OrderByDescending(e => e.IsActive)
            .ThenBy(e => e.Id)
            .FirstOrDefaultAsync();

        if (fallback == null)
        {
            return null;
        }

        // Preserve FK integrity via fallback.Id while explicitly labeling unauthenticated/system events as "النظام"
        return new Employee
        {
            Id = fallback.Id,
            Name = "النظام",
            PerformanceNumber = fallback.PerformanceNumber,
            Role = fallback.Role,
            IsActive = fallback.IsActive
        };
    }

    public static string SerializeCaseAuditSnapshot(Case caseEntity)
    {
        var snapshot = new
        {
            caseEntity.Id,
            caseEntity.CaseNumber,
            caseEntity.CustomerName,
            caseEntity.Title,
            caseEntity.SubscriberNumber,
            caseEntity.CustomerId,
            caseEntity.Phone,
            caseEntity.Address,
            caseEntity.SubscriberType,
            caseEntity.BusinessActivityId,
            caseEntity.MeterNumber,
            caseEntity.MeterCodeId,
            caseEntity.CategoryId,
            caseEntity.Status,
            Priority = CasePriorities.Normalize(caseEntity.Priority),
            caseEntity.ProblemDescription,
            caseEntity.ActionsTaken,
            caseEntity.LastMeterReading,
            caseEntity.LastReadingDate,
            caseEntity.DebtAmount,
            caseEntity.ReceivedDate,
            caseEntity.CreatedDate,
            caseEntity.CreatedById,
            caseEntity.ModifiedDate,
            caseEntity.ModifiedById,
            caseEntity.SolvedDate,
            caseEntity.SolvedById,
            caseEntity.ResponsibleEmployeeId
        };

        return JsonSerializer.Serialize(snapshot, ReadableAuditJsonOptions);
    }

    public static async Task LogSystemAuditAsync(
        IDbContextFactory<AppDbContext>? contextFactory,
        AppDbContext? sharedContext,
        ICurrentUserSession? currentUserSession,
        TimeProvider timeProvider,
        string actionType,
        string actionDescription,
        object? oldValues = null,
        object? newValues = null,
        int? caseId = null,
        int? actorId = null)
    {
        if (string.IsNullOrWhiteSpace(actionType))
            throw new ArgumentException("نوع الإجراء مطلوب.", nameof(actionType));

        await using var lease = await DbContextLease.AcquireAsync(contextFactory, sharedContext);
        var context = lease.Context;

        var actor = await ResolveAuditActorAsync(context, currentUserSession, actorId ?? currentUserSession?.CurrentUserId);
        if (actor == null)
        {
            return;
        }

        string? serializedOld = oldValues switch
        {
            null => null,
            string s => s,
            _ => JsonSerializer.Serialize(oldValues, ReadableAuditJsonOptions)
        };

        string? serializedNew = newValues switch
        {
            null => null,
            string s => s,
            _ => JsonSerializer.Serialize(newValues, ReadableAuditJsonOptions)
        };

        var auditLog = new AuditLog
        {
            CaseId = caseId,
            ActionType = actionType.Trim(),
            ActionDescription = actionDescription?.Trim(),
            PerformedById = actor.Id,
            PerformedBy = null!,
            PerformedByName = actor.Name,
            Timestamp = timeProvider.GetLocalNow().DateTime,
            OldValues = serializedOld,
            NewValues = serializedNew
        };

        context.AuditLogs.Add(auditLog);
        await context.SaveChangesAsync();
    }
}
