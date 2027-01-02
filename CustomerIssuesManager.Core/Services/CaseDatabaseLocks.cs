using CustomerIssuesManager.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// Shared per-database synchronization locks coordinated across
/// <see cref="CaseService"/>, <see cref="CorrespondenceService"/>, and <see cref="RecycleBinService"/>.
/// Callers must never acquire the same lock re-entrantly (SemaphoreSlim is non-reentrant).
/// </summary>
internal static class CaseDatabaseLocks
{
    public static ConcurrentDictionary<string, SemaphoreSlim> CorrespondenceSequenceLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, SemaphoreSlim> CaseNumberSequenceLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, SemaphoreSlim> CategoryOperationLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, SemaphoreSlim> CustomerOperationLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, SemaphoreSlim> CaseActionOperationLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, SemaphoreSlim> BulkOperationLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, SemaphoreSlim> LookupOperationLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, SemaphoreSlim> MeterFaultOperationLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, SemaphoreSlim> TechnicalDetailsOperationLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static ConcurrentDictionary<string, SemaphoreSlim> AttachmentOperationLocks { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    public static string GetDatabaseLockKey(AppDbContext context)
    {
        var connectionString = context.Database.GetConnectionString();
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            try
            {
                var builder = new SqliteConnectionStringBuilder(connectionString);
                var dataSource = builder.DataSource?.Trim();
                if (!string.IsNullOrWhiteSpace(dataSource))
                {
                    if (string.Equals(dataSource, ":memory:", StringComparison.OrdinalIgnoreCase) ||
                        dataSource.StartsWith("file::memory:", StringComparison.OrdinalIgnoreCase) ||
                        builder.Mode == SqliteOpenMode.Memory)
                    {
                        return $"memory:{context.Database.GetDbConnection().GetHashCode()}";
                    }

                    if (!dataSource.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            return Path.GetFullPath(dataSource);
                        }
                        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                        {
                            return dataSource;
                        }
                    }

                    return dataSource;
                }
            }
            catch
            {
                return connectionString.Trim();
            }
        }

        return $"connection:{context.Database.GetDbConnection().GetHashCode()}";
    }
}
