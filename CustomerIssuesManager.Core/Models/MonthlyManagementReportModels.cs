using System;
using System.Collections.Generic;
using System.Globalization;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// طلب بناء التقرير الإداري الشهري للشكاوى لفترة شهر تقويمي محدد [monthStart, nextMonthStart).
/// </summary>
public sealed class MonthlyReportRequest
{
    public const int MinSupportedYear = 1901;
    public const int MaxSupportedYear = 2100;

    public int Year { get; set; }
    public int Month { get; set; }
    public bool IncludeCaseDetails { get; set; } = true;
    public bool IncludePreviousMonthComparison { get; set; } = true;

    public void Validate()
    {
        if (Year < MinSupportedYear || Year > MaxSupportedYear)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Year),
                Year,
                $"السنة المطلوبة للتقرير يجب أن تكون بين {MinSupportedYear} و {MaxSupportedYear}.");
        }

        if (Month < 1 || Month > 12)
        {
            throw new ArgumentOutOfRangeException(
                nameof(Month),
                Month,
                "الشهر المطلوب للتقرير يجب أن يكون بين 1 و 12.");
        }
    }
}

/// <summary>
/// مقارنة رقمية شهرية بين الشهر المحدد والشهر السابق له (MoM).
/// </summary>
public sealed record MonthlyDeltaMetric(
    int CurrentCount,
    int PreviousCount,
    int Delta,
    double? PercentChange)
{
    public string FormattedDelta => Delta > 0
        ? string.Create(CultureInfo.InvariantCulture, $"+{Delta}")
        : Delta.ToString(CultureInfo.InvariantCulture);

    public string FormattedPercentChange => PercentChange.HasValue
        ? (PercentChange.Value > 0
            ? string.Create(CultureInfo.InvariantCulture, $"+{PercentChange.Value:F1}%")
            : string.Create(CultureInfo.InvariantCulture, $"{PercentChange.Value:F1}%"))
        : "—";
}

/// <summary>
/// مؤشرات الأداء التنفيذية للشهر التقويمي المحدد.
/// </summary>
public sealed class MonthlyExecutiveKpis
{
    public int ReceivedInMonthCount { get; set; }
    public int ResolvedInMonthCount { get; set; }
    public double MonthlyResolutionRatePercent { get; set; }
    public double OverallResolutionRatePercent { get; set; }
    public double MonthlyAverageResolutionDays { get; set; }
    public int CaseActionsInMonthCount { get; set; }
    public MonthlyDeltaMetric? ReceivedMoM { get; set; }
    public MonthlyDeltaMetric? ResolvedMoM { get; set; }
}

/// <summary>
/// لقطة المؤشرات الحالية المطابقة 100% لمؤشرات لوحة التحكم (CaseStatisticsService).
/// </summary>
public sealed class MonthlyDashboardSnapshot
{
    public int TotalCases { get; set; }
    public int ActiveCases { get; set; }
    public int NewCases { get; set; }
    public int InProgressCases { get; set; }
    public int SolvedCases { get; set; }
    public int ClosedCases { get; set; }
    public int UrgentActiveCases { get; set; }
    public int CasesThisMonth { get; set; }
    public int CasesThisYear { get; set; }
    public int OverdueSlaCasesCount { get; set; }
    public int DueSoonSlaCasesCount { get; set; }
    public int OnTrackSlaCasesCount { get; set; }
    public int PendingReplyCorrespondencesCount { get; set; }
    public int OverdueExpectedReplyCorrespondencesCount { get; set; }
    public double OverallAverageResolutionDays { get; set; }
    public int ActiveCasesUnderOneYear { get; set; }
    public int ActiveCasesOneToThreeYears { get; set; }
    public int ActiveCasesThreeToFiveYears { get; set; }
    public int ActiveCasesOverFiveYears { get; set; }
    public int ActiveCasesUnknownAge { get; set; }
    public int TotalAttachments { get; set; }
    public int TotalCorrespondences { get; set; }
    public int TotalCustomers { get; set; }
    public string MostCommonCategory { get; set; } = string.Empty;
    public string MostActiveEmployee { get; set; } = string.Empty;
    public DateTime LastCaseDate { get; set; }
}

/// <summary>
/// صف توزيع عام (حالة الشكوى أو الأولوية) يجمع الشهر المحدد مع السياق العام/النشط.
/// </summary>
public sealed class MonthlyBreakdownRow
{
    public string Label { get; set; } = string.Empty;
    public int MonthlyCount { get; set; }
    public double MonthlyPercent { get; set; }
    public int OverallOrActiveCount { get; set; }
}

/// <summary>
/// صف تفصيل الأداء والالتزام بمهلة الاستجابة (SLA) حسب التصنيف.
/// </summary>
public sealed class MonthlyCategorySlaRow
{
    public int? CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public int ReceivedInMonthCount { get; set; }
    public int ResolvedInMonthCount { get; set; }
    public int ActiveBacklogCount { get; set; }
    public int? SlaTargetDays { get; set; }
    public int ActiveSlaEvaluatedCount { get; set; }
    public int OverdueSlaCount { get; set; }
    public double? SlaCompliancePercent { get; set; }
}

/// <summary>
/// صف أداء الموظف المسؤول خلال الشهر وفي الرصيد النشط الحالي.
/// </summary>
public sealed class MonthlyEmployeePerformanceRow
{
    public int? EmployeeId { get; set; }
    public string EmployeeName { get; set; } = string.Empty;
    public int AssignedInMonthCount { get; set; }
    public int ResolvedInMonthCount { get; set; }
    public int ActiveOpenCount { get; set; }
    public int OverdueSlaCount { get; set; }
}

/// <summary>
/// ملخص المراسلات خلال الشهر المحدد مع أرقام لوحة التحكم الإجمالية.
/// </summary>
public sealed class MonthlyCorrespondencesSummary
{
    public int SentInMonthCount { get; set; }
    public int AwaitingReplyInMonthCount { get; set; }
    public int OverdueReplyInMonthCount { get; set; }
    public int OverallPendingReplyCount { get; set; }
    public int OverallOverdueReplyCount { get; set; }
}

/// <summary>
/// عنصر شكوى نشطة ضمن قائمة التركيز التنفيذي (العاجلة أو المتأخرة/قريبة الانتهاء من SLA).
/// </summary>
public sealed class MonthlyFocusCaseItem
{
    public int CaseId { get; set; }
    public string CaseNumber { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string? SubscriberNumber { get; set; }
    public string Title { get; set; } = string.Empty;
    public string CategoryName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string ResponsibleEmployeeName { get; set; } = string.Empty;
    public DateTime? EffectiveDate { get; set; }
    public string SlaStatusLabel { get; set; } = string.Empty;
    public int OverdueDays { get; set; }
    public bool IsOverdueSla { get; set; }
    public bool IsDueSoonSla { get; set; }
    public bool IsUrgent { get; set; }
}

/// <summary>
/// عنصر شكوى مسقطة من الشهر المحدد لاستخدامها في ورقة «شكاوى الشهر» وملحق Word.
/// </summary>
public sealed class MonthlyReportCaseItem
{
    public int CaseId { get; set; }
    public string CaseNumber { get; set; } = string.Empty;
    public string CustomerName { get; set; } = string.Empty;
    public string? SubscriberNumber { get; set; }
    public string? Phone { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Address { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = string.Empty;
    public string ResponsibleEmployeeName { get; set; } = string.Empty;
    public DateTime? ReceivedDate { get; set; }
    public DateTime? CreatedDate { get; set; }
    public DateTime? EffectiveDate { get; set; }
    public DateTime? SolvedDate { get; set; }
    public string SlaStatusLabel { get; set; } = string.Empty;
    public decimal? DebtAmount { get; set; }
}

/// <summary>
/// نموذج البيانات الموحد للتقرير الإداري الشهري للشكاوى.
/// </summary>
public sealed class MonthlyManagementReportData
{
    public int Year { get; set; }
    public int Month { get; set; }
    public DateTime PeriodStart { get; set; }
    public DateTime PeriodEndExclusive { get; set; }
    public DateTime GeneratedAt { get; set; }
    public string PreparedByName { get; set; } = string.Empty;
    public bool IncludeCaseDetails { get; set; } = true;
    public bool IncludePreviousMonthComparison { get; set; } = true;

    public string ArabicMonthName => ArabicMonthNames.GetMonthName(Month);
    public string PeriodArabicLabel => string.Create(CultureInfo.InvariantCulture, $"{ArabicMonthName} {Year}");
    public string PeriodIsoCode => string.Create(CultureInfo.InvariantCulture, $"{Year:D4}-{Month:D2}");

    public MonthlyExecutiveKpis ExecutiveKpis { get; set; } = new();
    public MonthlyDashboardSnapshot DashboardSnapshot { get; set; } = new();
    public List<MonthlyBreakdownRow> StatusBreakdown { get; set; } = new();
    public List<MonthlyBreakdownRow> PriorityBreakdown { get; set; } = new();
    public List<MonthlyCategorySlaRow> CategoryBreakdown { get; set; } = new();
    public List<MonthlyEmployeePerformanceRow> EmployeePerformance { get; set; } = new();
    public MonthlyCorrespondencesSummary CorrespondencesSummary { get; set; } = new();
    public List<MonthlyFocusCaseItem> UrgentAndOverdueFocusCases { get; set; } = new();
    public List<MonthlyReportCaseItem> MonthlyCases { get; set; } = new();
}

/// <summary>
/// أسماء الأشهر الميلادية بالعربية الفصحى للاستخدام في التقارير الإدارية والواجهات.
/// </summary>
public static class ArabicMonthNames
{
    private static readonly string[] Names =
    {
        "يناير",
        "فبراير",
        "مارس",
        "أبريل",
        "مايو",
        "يونيو",
        "يوليو",
        "أغسطس",
        "سبتمبر",
        "أكتوبر",
        "نوفمبر",
        "ديسمبر"
    };

    public static IReadOnlyList<string> All => Names;

    public static string GetMonthName(int month) =>
        month >= 1 && month <= 12
            ? Names[month - 1]
            : month.ToString(CultureInfo.InvariantCulture);
}
