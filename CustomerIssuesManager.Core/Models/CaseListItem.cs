using System;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// Lightweight projection DTO for complaint list views (MainWindow sidebar, AllCasesWindow, Dashboard active list).
/// Avoids hydrating full navigation graphs (CreatedBy/ModifiedBy/SolvedBy/Attachments/Correspondences/AuditLogs)
/// while preserving all display, grouping, sorting, and filtering fields.
/// Full <see cref="Case"/> entities remain loaded strictly on selection/detail/edit paths via GetCaseByIdAsync.
/// </summary>
public sealed class CaseListItem
{
    public int Id { get; set; }
    public string? CaseNumber { get; set; }
    public string CustomerName { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? SubscriberNumber { get; set; }
    public int? CustomerId { get; set; }
    public string? Phone { get; set; }
    public string? MeterNumber { get; set; }
    public int CategoryId { get; set; }
    public string CategoryName { get; set; } = string.Empty;
    public string? CategoryColorCode { get; set; }
    public int? CategorySlaTargetDays { get; set; }
    public string Status { get; set; } = string.Empty;
    public string Priority { get; set; } = CasePriorities.Default;
    public DateTime? ReceivedDate { get; set; }
    public DateTime? CreatedDate { get; set; }
    public DateTime? ModifiedDate { get; set; }
    public int? ResponsibleEmployeeId { get; set; }
    public string? ResponsibleEmployeeName { get; set; }
    public string? CreatedByName { get; set; }

    /// <summary>
    /// Optional summary columns populated only for views that render them (e.g. AllCasesWindow / Dashboard active grid).
    /// Null in ultra-lean sidebar list projection.
    /// </summary>
    public string? Address { get; set; }
    public string? ProblemDescription { get; set; }

    /// <summary>
    /// Pre-normalized Arabic + digits full-text search key (matches Case.NormalizedSearchText).
    /// Enables sub-5ms sidebar search without per-row StringBuilder allocations.
    /// </summary>
    public string? NormalizedSearchText { get; set; }

    /// <summary>
    /// Pre-normalized subscriber digits/alphanumerics (slashes/dashes/spaces stripped, Arabic digits normalized).
    /// </summary>
    public string? NormalizedSubscriberDigits { get; set; }

    public bool HasResponsibleEmployee => !string.IsNullOrWhiteSpace(ResponsibleEmployeeName);

    public static CaseListItem FromCase(Case c, bool includeSummaryDetails = false)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new CaseListItem
        {
            Id = c.Id,
            CaseNumber = c.CaseNumber,
            CustomerName = c.CustomerName ?? string.Empty,
            Title = c.Title,
            SubscriberNumber = c.SubscriberNumber,
            CustomerId = c.CustomerId,
            Phone = c.Phone,
            MeterNumber = c.MeterNumber,
            CategoryId = c.CategoryId,
            CategoryName = c.Category?.CategoryName ?? string.Empty,
            CategoryColorCode = c.Category?.ColorCode,
            CategorySlaTargetDays = c.Category?.SlaTargetDays,
            Status = c.Status ?? string.Empty,
            Priority = CasePriorities.Normalize(c.Priority),
            ReceivedDate = c.ReceivedDate,
            CreatedDate = c.CreatedDate,
            ModifiedDate = c.ModifiedDate,
            ResponsibleEmployeeId = c.ResponsibleEmployeeId,
            ResponsibleEmployeeName = c.ResponsibleEmployee?.Name,
            CreatedByName = c.CreatedBy?.Name,
            Address = includeSummaryDetails ? c.Address : null,
            ProblemDescription = includeSummaryDetails ? c.ProblemDescription : null,
            NormalizedSearchText = c.NormalizedSearchText ?? Services.SearchNormalizationHelper.BuildCaseNormalizedSearchText(c),
            NormalizedSubscriberDigits = c.NormalizedSubscriberDigits ?? Services.SearchNormalizationHelper.BuildNormalizedSubscriberDigits(c.SubscriberNumber)
        };
    }
}

/// <summary>
/// SQL-aggregated counts for MainWindow quick filter chips (الكل / النشطة / عاجلة / الشهر الحالي).
/// </summary>
public sealed record QuickFilterChipCountsSummary(
    int TotalCount,
    int ActiveCount,
    int UrgentCount,
    int CurrentMonthCount);
