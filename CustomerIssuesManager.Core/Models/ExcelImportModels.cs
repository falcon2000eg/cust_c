using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models;

public enum ExcelImportRowStatus
{
    Valid,
    DuplicateWarning,
    Error,
    ExampleSkipped
}

public sealed class ExcelImportRowPreview
{
    public int RowNumber { get; init; }
    public ExcelImportRowStatus Status { get; set; }
    public string StatusArabic => Status switch
    {
        ExcelImportRowStatus.Valid => "صالحة",
        ExcelImportRowStatus.DuplicateWarning => "تحذير تكرار",
        ExcelImportRowStatus.Error => "خطأ",
        ExcelImportRowStatus.ExampleSkipped => "صف مثال (يُتجاهل)",
        _ => "غير محدد"
    };

    public string CustomerName { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string? SubscriberNumber { get; init; }
    public string? NormalizedSubscriberNumber { get; init; }
    public string? Phone { get; init; }
    public string? Address { get; init; }
    public string CategoryName { get; init; } = string.Empty;
    public int? ResolvedCategoryId { get; init; }
    public string CaseStatus { get; init; } = CaseStatuses.Default;
    public string Priority { get; init; } = CasePriorities.Default;
    public DateTime? ReceivedDate { get; init; }
    public string? ResponsibleEmployeeName { get; init; }
    public int? ResolvedResponsibleEmployeeId { get; init; }
    public string ProblemDescription { get; init; } = string.Empty;
    public string? ActionsTaken { get; init; }
    public decimal? LastMeterReading { get; init; }
    public DateTime? LastReadingDate { get; init; }
    public decimal? DebtAmount { get; init; }

    public bool IsInFileDuplicate { get; set; }
    public bool IsDatabaseDuplicate { get; set; }
    public List<string> Errors { get; init; } = new();
    public List<string> Warnings { get; init; } = new();

    public string NotesSummary
    {
        get
        {
            if (Status == ExcelImportRowStatus.ExampleSkipped)
            {
                return "صف مثال من القالب الرسمي — سيتم تجاهله تلقائياً أثناء الاستيراد.";
            }

            if (Errors.Count > 0)
            {
                return string.Join(" | ", Errors);
            }

            if (Warnings.Count > 0)
            {
                return string.Join(" | ", Warnings);
            }

            return "جاهزة للاستيراد";
        }
    }
}

public sealed class ExcelImportPreviewResult
{
    public string SourceFilePath { get; init; } = string.Empty;
    public string SourceFileName { get; init; } = string.Empty;
    public int TotalRows { get; init; }
    public int ValidCount { get; init; }
    public int DuplicateWarningCount { get; init; }
    public int ErrorCount { get; init; }
    public int SkippedExampleCount { get; init; }
    public List<string> FileLevelErrors { get; init; } = new();
    public List<ExcelImportRowPreview> Rows { get; init; } = new();

    public bool HasBlockingFileError => FileLevelErrors.Count > 0;
    public bool CanExecuteImport => !HasBlockingFileError && (ValidCount > 0 || DuplicateWarningCount > 0);
}

public sealed class ExcelImportExecutionOptions
{
    /// <summary>
    /// Default false: rows classified as DuplicateWarning are skipped safely unless the Admin explicitly opts in.
    /// </summary>
    public bool IncludeDuplicates { get; init; } = false;
}

public sealed class ExcelImportProgressInfo
{
    public int ProcessedRows { get; init; }
    public int TotalRows { get; init; }
    public string StageMessage { get; init; } = string.Empty;
    public bool IsIndeterminate { get; init; }
    public double Percentage => TotalRows <= 0
        ? 0
        : Math.Min(100.0, (double)ProcessedRows / TotalRows * 100.0);
}

public sealed class ExcelImportExecutionResult
{
    public bool Succeeded { get; init; }
    public string BatchId { get; init; } = string.Empty;
    public string SourceFileName { get; init; } = string.Empty;
    public string? PreImportBackupPath { get; init; }
    public string? PreImportBackupFileName { get; init; }
    public int ImportedCount { get; init; }
    public int SkippedDuplicateCount { get; init; }
    public int SkippedErrorCount { get; init; }
    public int SkippedExampleCount { get; init; }
    public string? ErrorMessage { get; init; }
    public List<int> CreatedCaseIds { get; init; } = new();
    public List<string> CreatedCaseNumbers { get; init; } = new();
}
