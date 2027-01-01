using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// مجموعات الحقول المتاحة في منشئ تقارير Excel المرنة.
/// </summary>
public enum FlexibleReportFieldGroup
{
    BasicCaseInfo = 0,
    SubscriberAndMeter = 1,
    MeterFaultSummary = 2,
    MeterReadingError = 3,
    MeterTampering = 4,
    SubscriberTransfer = 5,
    AdminMetadata = 6
}

/// <summary>
/// حقل التاريخ المستخدم لتصفية النطاق الزمني في التقرير المرن.
/// </summary>
public enum FlexibleReportDateField
{
    ReceivedDate = 0,
    CreatedDate = 1
}

/// <summary>
/// تعريف حقل واحد في كتالوج تقارير Excel المرنة (مطبوع بالأنواع القوية وخاضع لصلاحيات RBAC).
/// </summary>
public sealed record FlexibleReportFieldDefinition(
    string Key,
    string ArabicHeader,
    FlexibleReportFieldGroup Group,
    string GroupArabicTitle,
    bool AdminOnly = false,
    bool IsDefaultSelected = false,
    double DefaultColumnWidth = 20D,
    bool IsCentered = false,
    bool WrapText = false);

/// <summary>
/// معايير التصفية المهيكلة (بدون أي SQL خام) لمنشئ تقارير Excel المرنة.
/// </summary>
public sealed class FlexibleReportFilterCriteria
{
    public FlexibleReportDateField DateField { get; set; } = FlexibleReportDateField.ReceivedDate;
    public DateTime? FromDate { get; set; }
    public DateTime? ToDate { get; set; }
    public string? Status { get; set; }
    public string? Priority { get; set; }
    public int? CategoryId { get; set; }
    public int? ResponsibleEmployeeId { get; set; }
    public int? SubscriberType { get; set; }
    public int? BusinessActivityId { get; set; }
    public int? MeterCodeId { get; set; }

    public bool? HasMeterFault { get; set; }
    public bool? HasOngoingMeterFault { get; set; }
    public bool? HasReadingError { get; set; }
    public bool? HasTampering { get; set; }
    public bool? HasTransfer { get; set; }

    public MeterReadingErrorDirection? ReadingErrorDirection { get; set; }
    public string? SearchText { get; set; }
}

/// <summary>
/// طلب معاينة أو تصدير تقرير Excel مرن.
/// </summary>
public sealed class FlexibleExcelReportRequest
{
    public IReadOnlyList<string> SelectedFieldKeys { get; init; } = Array.Empty<string>();
    public FlexibleReportFilterCriteria Filters { get; init; } = new();
    public bool IncludeMeterFaultsSheet { get; init; }
    public bool IncludeCaseActionsSheet { get; init; }
}

/// <summary>
/// بيانات عمود مُفعّل في نتيجة المعاينة أو التصدير بالترتيب الذي اختاره المستخدم.
/// </summary>
public sealed record FlexibleReportColumnInfo(
    string Key,
    string ArabicHeader,
    double DefaultColumnWidth,
    bool IsCentered,
    bool WrapText);

/// <summary>
/// نتيجة المعاينة الحية المحدودة (أول 200 صف كحد أقصى + إجمالي العدد الدقيق وعدادات الأوراق المرتبطة).
/// </summary>
public sealed class FlexibleReportPreviewResult
{
    public IReadOnlyList<FlexibleReportColumnInfo> Columns { get; init; } = Array.Empty<FlexibleReportColumnInfo>();
    public IReadOnlyList<string[]> Rows { get; init; } = Array.Empty<string[]>();
    public int TotalMatchingCases { get; init; }
    public int PreviewRowLimit { get; init; }
    public int MatchingMeterFaultRowsCount { get; init; }
    public int MatchingCaseActionRowsCount { get; init; }
}

/// <summary>
/// نتيجة عملية تصدير تقرير Excel المرن.
/// </summary>
public sealed class FlexibleReportExportResult
{
    public string FilePath { get; init; } = string.Empty;
    public int ExportedCasesCount { get; init; }
    public int ExportedColumnsCount { get; init; }
    public int ExportedMeterFaultRowsCount { get; init; }
    public int ExportedCaseActionRowsCount { get; init; }
    public bool UsedStreamingExport { get; init; }
}
