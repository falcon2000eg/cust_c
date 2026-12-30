using System;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// معلومات التقدم أثناء تصدير البيانات (Excel / CSV) خارج خيط الواجهة.
/// </summary>
public sealed class ExportProgressInfo
{
    public int ProcessedRows { get; init; }
    public int TotalRows { get; init; }
    public string StageMessage { get; init; } = string.Empty;
    public bool IsIndeterminate { get; init; }

    public double Percentage
    {
        get
        {
            if (TotalRows <= 0)
            {
                return IsIndeterminate ? 0.0 : 100.0;
            }

            return Math.Clamp((double)ProcessedRows / TotalRows * 100.0, 0.0, 100.0);
        }
    }
}
