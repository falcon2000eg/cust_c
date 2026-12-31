using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public sealed class SupportBundleResult
{
    public string ZipFilePath { get; init; } = string.Empty;
    public long SizeBytes { get; init; }
    public int IncludedLogFilesCount { get; init; }
    public int TotalEntriesCount { get; init; }
    public List<string> IncludedEntries { get; init; } = new();
    public DateTime GeneratedAtUtc { get; init; }
}

public interface ISupportBundleService
{
    Task<SupportBundleResult> CreateSupportBundleAsync(
        string destinationZipPath,
        string appVersion,
        CancellationToken cancellationToken = default);
}
