using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// مصدر الحقيقة الموحّد لحساب التاريخ الفعلي للحالة وعمرها وشرائح العمر (Aging) للحالات النشطة.
/// يستخدم نفس حدود السنوات التقويمية (AddYears(-1 / -3 / -5)) في كل من استعلامات SQL والفلاتر.
/// </summary>
public static class CaseAgingHelper
{
    public const string AllSentinel = "الكل";
    public const string UnderOneYear = "أقل من سنة";
    public const string OneToThreeYears = "1–3 سنوات";
    public const string ThreeToFiveYears = "3–5 سنوات";
    public const string OverFiveYears = "أكثر من 5 سنوات";

    public const int MinValidYear = 1900;
    public const int UnderOneYearBoundaryYears = 1;
    public const int OneToThreeYearsBoundaryYears = 3;
    public const int ThreeToFiveYearsBoundaryYears = 5;

    public static IReadOnlyList<string> AllBuckets { get; } = new[]
    {
        UnderOneYear,
        OneToThreeYears,
        ThreeToFiveYears,
        OverFiveYears
    };

    public static IReadOnlyList<string> FilterOptions { get; } = new[]
    {
        AllSentinel,
        UnderOneYear,
        OneToThreeYears,
        ThreeToFiveYears,
        OverFiveYears
    };

    public static bool IsValidCaseDate(DateTime? date) =>
        date.HasValue && date.Value != DateTime.MinValue && date.Value.Year > MinValidYear;

    public static bool IsActiveStatus(string? status) =>
        CaseStatuses.IsActive(status);

    public static bool IsActiveCase(Case? caseItem) =>
        caseItem != null && IsActiveStatus(caseItem.Status);

    /// <summary>
    /// يعيد التاريخ الفعلي للشكوى (تاريخ الاستلام إذا كان صالحاً، وإلا تاريخ الإنشاء).
    /// </summary>
    public static DateTime? GetEffectiveCaseDate(Case? caseItem)
    {
        if (caseItem == null)
        {
            return null;
        }

        return GetEffectiveCaseDate(caseItem.ReceivedDate, caseItem.CreatedDate);
    }

    public static DateTime? GetEffectiveCaseDate(DateTime? receivedDate, DateTime? createdDate)
    {
        if (IsValidCaseDate(receivedDate))
        {
            return receivedDate!.Value;
        }

        if (IsValidCaseDate(createdDate))
        {
            return createdDate!.Value;
        }

        return null;
    }

    public static (DateTime Cutoff1Year, DateTime Cutoff3Years, DateTime Cutoff5Years) GetBucketCutoffs(
        DateTime? referenceToday = null)
    {
        var today = (referenceToday ?? DateTime.Today).Date;
        return (
            today.AddYears(-UnderOneYearBoundaryYears),
            today.AddYears(-OneToThreeYearsBoundaryYears),
            today.AddYears(-ThreeToFiveYearsBoundaryYears));
    }

    /// <summary>
    /// يحسب عمر الحالة بالأيام: للحالات النشطة من التاريخ الفعلي حتى اليوم،
    /// وللحالات المحلولة/المغلقة حتى تاريخ الحل إن وجد.
    /// </summary>
    public static int ComputeCaseAgeDays(Case? caseItem, DateTime? referenceToday = null)
    {
        if (caseItem == null)
        {
            return 0;
        }

        return ComputeCaseAgeDays(
            caseItem.Status,
            caseItem.ReceivedDate,
            caseItem.CreatedDate,
            caseItem.SolvedDate,
            referenceToday);
    }

    public static int ComputeCaseAgeDays(
        string? status,
        DateTime? receivedDate,
        DateTime? createdDate,
        DateTime? solvedDate,
        DateTime? referenceToday = null)
    {
        var effective = GetEffectiveCaseDate(receivedDate, createdDate);
        if (!effective.HasValue)
        {
            return 0;
        }

        DateTime endDate;
        if (IsActiveStatus(status))
        {
            endDate = (referenceToday ?? DateTime.Today).Date;
        }
        else if (IsValidCaseDate(solvedDate))
        {
            endDate = solvedDate!.Value.Date;
        }
        else
        {
            return 0;
        }

        var days = (int)(endDate - effective.Value.Date).TotalDays;
        return days > 0 ? days : 0;
    }

    /// <summary>
    /// يحدد الشريحة العمرية للحالة النشطة فقط؛ ويعيد null للحالات المحلولة/المغلقة أو بلا تاريخ صالح.
    /// </summary>
    public static string? GetActiveCaseAgingBucket(Case? caseItem, DateTime? referenceToday = null)
    {
        if (caseItem == null)
        {
            return null;
        }

        return GetActiveCaseAgingBucket(
            caseItem.Status,
            caseItem.ReceivedDate,
            caseItem.CreatedDate,
            referenceToday);
    }

    public static string? GetActiveCaseAgingBucket(
        string? status,
        DateTime? receivedDate,
        DateTime? createdDate,
        DateTime? referenceToday = null)
    {
        if (!IsActiveStatus(status))
        {
            return null;
        }

        var effective = GetEffectiveCaseDate(receivedDate, createdDate);
        if (!effective.HasValue)
        {
            return null;
        }

        return ClassifyEffectiveDate(effective.Value, referenceToday);
    }

    public static string ClassifyEffectiveDate(DateTime effectiveDate, DateTime? referenceToday = null)
    {
        var (cutoff1, cutoff3, cutoff5) = GetBucketCutoffs(referenceToday);
        var dateOnly = effectiveDate.Date;

        if (dateOnly > cutoff1)
        {
            return UnderOneYear;
        }

        if (dateOnly > cutoff3)
        {
            return OneToThreeYears;
        }

        if (dateOnly > cutoff5)
        {
            return ThreeToFiveYears;
        }

        return OverFiveYears;
    }

    public static bool IsSpecificAgingFilter(string? agingFilter)
    {
        var trimmed = agingFilter?.Trim();
        return !string.IsNullOrEmpty(trimmed) &&
               !string.Equals(trimmed, AllSentinel, StringComparison.Ordinal);
    }

    public static bool MatchesAgingFilter(
        Case? caseItem,
        string? agingFilter,
        DateTime? referenceToday = null)
    {
        if (!IsSpecificAgingFilter(agingFilter))
        {
            return true;
        }

        var bucket = GetActiveCaseAgingBucket(caseItem, referenceToday);
        return bucket != null && string.Equals(bucket, agingFilter!.Trim(), StringComparison.Ordinal);
    }
}
