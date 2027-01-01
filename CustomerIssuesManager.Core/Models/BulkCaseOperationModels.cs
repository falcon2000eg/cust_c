using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models;

public enum BulkCaseActionKind
{
    UpdateStatus,
    AssignEmployee,
    UpdateCategory,
    UpdatePriority,
    SoftDelete
}

public sealed class BulkCaseOperationProgress
{
    public int ProcessedCount { get; init; }
    public int TotalCount { get; init; }
    public string StageMessage { get; init; } = string.Empty;
    public double Percentage => TotalCount <= 0
        ? 0
        : Math.Min(100.0, (double)ProcessedCount / TotalCount * 100.0);
}

public sealed class BulkCaseOperationResult
{
    public string BatchId { get; init; } = string.Empty;
    public BulkCaseActionKind ActionKind { get; init; }
    public string ActionArabicLabel { get; init; } = string.Empty;
    public int RequestedCount { get; init; }
    public int UpdatedCount { get; init; }
    public int SkippedCount { get; init; }
    public int NotFoundCount { get; init; }
    public string SummaryMessage { get; init; } = string.Empty;
    public List<int> AffectedCaseIds { get; init; } = new();
}
