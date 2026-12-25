using CustomerIssuesManager.Core.Data;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public sealed class DatabaseMigrationResult
{
    public bool WasLegacyBootstrapped { get; init; }
    public bool BackupCreated { get; init; }
    public string? BackupFilePath { get; init; }
    public IReadOnlyList<string> AppliedMigrations { get; init; } = Array.Empty<string>();
}

public interface IDatabaseMigrationService
{
    Task<DatabaseMigrationResult> InitializeDatabaseAsync(
        string? backupDirectory = null,
        CancellationToken cancellationToken = default);

    Task<DatabaseMigrationResult> InitializeDatabaseAsync(
        AppDbContext context,
        string? backupDirectory = null,
        CancellationToken cancellationToken = default);
}
