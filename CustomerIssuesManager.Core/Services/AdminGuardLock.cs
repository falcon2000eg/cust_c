using CustomerIssuesManager.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// Shared per-database serialization lock used by <see cref="AuthService"/> and <see cref="EmployeeService"/>
/// to prevent concurrent Last-Admin Guard races and concurrent initial-admin bootstrap races.
/// Callers must acquire this lock BEFORE starting an EF Core transaction, never call into each other
/// while holding the lock (SemaphoreSlim is non-reentrant), and invoke SessionChanged notifications
/// only AFTER releasing the lock.
/// </summary>
internal static class AdminGuardLock
{
    public const string AdminRoleUpper = "ADMIN";

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DatabaseLocks =
        new(StringComparer.OrdinalIgnoreCase);

    public static async Task<SemaphoreSlim> AcquireAsync(
        IDbContextFactory<AppDbContext>? contextFactory,
        AppDbContext? sharedContext,
        CancellationToken cancellationToken = default)
    {
        string lockKey;
        await using (var probeLease = await DbContextLease.AcquireAsync(contextFactory, sharedContext, cancellationToken))
        {
            lockKey = GetDatabaseLockKey(probeLease.Context);
        }

        var dbLock = DatabaseLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await dbLock.WaitAsync(cancellationToken);
        return dbLock;
    }

    private static string GetDatabaseLockKey(AppDbContext context)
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
