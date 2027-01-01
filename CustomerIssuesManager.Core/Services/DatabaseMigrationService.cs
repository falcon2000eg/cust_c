using CustomerIssuesManager.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class DatabaseMigrationService : IDatabaseMigrationService
{
    public const string InitialCreateMigrationId = "20250720151844_InitialCreate";
    public const string AddEnhancedCategoriesMigrationId = "20250720162632_AddEnhancedCategories";
    public const string SyncExistingSchemaMigrationSuffix = "_SyncExistingSchema";
    public const string EfCoreProductVersion = "10.0.16";
    public const int SearchBackfillBatchSize = 1_000;

    private readonly IBackupService _backupService;
    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly ILoggingService? _loggingService;

    [ActivatorUtilitiesConstructor]
    public DatabaseMigrationService(
        IBackupService backupService,
        IDbContextFactory<AppDbContext> contextFactory,
        ILoggingService? loggingService = null)
    {
        _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _loggingService = loggingService;
    }

    public DatabaseMigrationService(IBackupService backupService, ILoggingService? loggingService = null)
    {
        _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        _loggingService = loggingService;
    }

    public async Task<DatabaseMigrationResult> InitializeDatabaseAsync(
        string? backupDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (_contextFactory == null)
        {
            throw new InvalidOperationException(
                "IDbContextFactory<AppDbContext> must be configured when calling InitializeDatabaseAsync without an explicit AppDbContext.");
        }

        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
        var result = await InitializeDatabaseAsync(context, backupDirectory, cancellationToken);
        await context.Database.CloseConnectionAsync();
        return result;
    }

    public async Task<DatabaseMigrationResult> InitializeDatabaseAsync(
        AppDbContext context,
        string? backupDirectory = null,
        CancellationToken cancellationToken = default)
    {
        if (context == null)
        {
            throw new ArgumentNullException(nameof(context));
        }

        var connectionString = context.Database.GetConnectionString();
        var databasePath = DatabasePathResolver.ResolveDatabasePath(connectionString);
        DatabasePathResolver.EnsureDatabaseDirectoryExists(databasePath);

        var dbFileExists = File.Exists(databasePath) && new FileInfo(databasePath).Length > 0;

        bool hasCasesTable = false;
        bool hasMigrationsHistory = false;
        bool hasAttachmentsFileSize = false;

        if (dbFileExists)
        {
            (hasCasesTable, hasMigrationsHistory, hasAttachmentsFileSize) =
                await InspectDatabaseStateAsync(databasePath, cancellationToken);
        }

        var needsLegacyBootstrap = dbFileExists && hasCasesTable && !hasMigrationsHistory;
        var needsBackupForPendingMigrations = false;

        if (!needsLegacyBootstrap && dbFileExists && hasMigrationsHistory)
        {
            var pendingBefore = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
            needsBackupForPendingMigrations = pendingBefore.Count > 0;
            await context.Database.CloseConnectionAsync();
            SqliteConnection.ClearAllPools();
        }

        string? backupFilePath = null;
        var backupCreated = false;

        if (needsLegacyBootstrap || needsBackupForPendingMigrations)
        {
            try
            {
                await context.Database.CloseConnectionAsync();
                SqliteConnection.ClearAllPools();

                backupFilePath = await _backupService.CreatePreMigrationBackupAsync(databasePath, backupDirectory);
                backupCreated = true;
                _loggingService?.LogInformation($"Pre-migration safety backup created at: {backupFilePath}");
            }
            catch (Exception ex)
            {
                _loggingService?.LogError("Mandatory pre-migration backup failed; aborting migration.", ex);
                throw new InvalidOperationException(
                    "فشل إنشاء نسخة احتياطية إلزامية قبل تحديث قاعدة البيانات. تم إيقاف التشغيل لحماية بياناتك، يرجى التحقق من المساحة والصلاحيات ثم إعادة المحاولة.",
                    ex);
            }
        }

        if (needsLegacyBootstrap)
        {
            var syncExistingSchemaMigrationId = ResolveSyncExistingSchemaMigrationId(context);
            await BootstrapLegacyMigrationsHistoryAsync(
                databasePath,
                hasAttachmentsFileSize,
                syncExistingSchemaMigrationId,
                cancellationToken);

            _loggingService?.LogInformation(
                hasAttachmentsFileSize
                    ? $"Bootstrapped legacy database history including {syncExistingSchemaMigrationId}."
                    : "Bootstrapped legacy database history through AddEnhancedCategories.");
        }

        var pendingMigrations = (await context.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        await context.Database.MigrateAsync(cancellationToken);

        // Run batched idempotent backfill when migrations were applied (e.g., upgrading to Migration #18)
        // so normal already-up-to-date startups incur 0 ms of table-scan overhead.
        if (pendingMigrations.Count > 0 || needsLegacyBootstrap)
        {
            await BackfillNormalizedSearchColumnsIfNeededAsync(context, cancellationToken);
            await CheckpointWalAndReleasePoolsAsync(context, cancellationToken);
        }

        return new DatabaseMigrationResult
        {
            WasLegacyBootstrapped = needsLegacyBootstrap,
            BackupCreated = backupCreated,
            BackupFilePath = backupFilePath,
            AppliedMigrations = pendingMigrations
        };
    }

    private async Task CheckpointWalAndReleasePoolsAsync(
        AppDbContext context,
        CancellationToken cancellationToken)
    {
        try
        {
            var connection = context.Database.GetDbConnection();
            if (connection.State != System.Data.ConnectionState.Open)
            {
                await connection.OpenAsync(cancellationToken);
            }

            if (connection is SqliteConnection sqliteConnection)
            {
                await using var checkpointCmd = sqliteConnection.CreateCommand();
                checkpointCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                await using var reader = await checkpointCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    // Drain PRAGMA result row so SQLite completes the checkpoint cleanly
                }
            }
        }
        catch (Exception ex) when (ex is SqliteException or InvalidOperationException)
        {
            _loggingService?.LogWarning($"Post-migration WAL checkpoint skipped/failed cleanly: {ex.Message}");
        }
        finally
        {
            await context.Database.CloseConnectionAsync();
            SqliteConnection.ClearAllPools();
        }
    }

    internal static async Task<int> BackfillNormalizedSearchColumnsIfNeededAsync(
        AppDbContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);

        var connection = context.Database.GetDbConnection();
        bool openedHere = connection.State != System.Data.ConnectionState.Open;
        if (openedHere)
        {
            await connection.OpenAsync(cancellationToken);
        }

        try
        {
            if (connection is not SqliteConnection sqliteConnection)
            {
                return 0;
            }

            int totalUpdated = 0;

            if (await ColumnExistsAsync(sqliteConnection, "Cases", "NormalizedSearchText", cancellationToken) &&
                await ColumnExistsAsync(sqliteConnection, "Cases", "NormalizedSubscriberDigits", cancellationToken))
            {
                totalUpdated += await BackfillCasesNormalizedSearchAsync(sqliteConnection, cancellationToken);
            }

            if (await ColumnExistsAsync(sqliteConnection, "Correspondences", "NormalizedSearchText", cancellationToken))
            {
                totalUpdated += await BackfillCorrespondencesNormalizedSearchAsync(sqliteConnection, cancellationToken);
            }

            if (await ColumnExistsAsync(sqliteConnection, "Attachments", "NormalizedSearchText", cancellationToken))
            {
                totalUpdated += await BackfillAttachmentsNormalizedSearchAsync(sqliteConnection, cancellationToken);
            }

            return totalUpdated;
        }
        finally
        {
            if (openedHere)
            {
                await connection.CloseAsync();
            }
        }
    }

    private static async Task<int> BackfillCasesNormalizedSearchAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        int updated = 0;
        int lastId = 0;
        bool hasMeterNumber = await ColumnExistsAsync(connection, "Cases", "MeterNumber", cancellationToken);

        while (true)
        {
            var batch = new List<(int Id, string NormSearch, string NormSubDigits)>(SearchBackfillBatchSize);

            await using (var selectCmd = connection.CreateCommand())
            {
                selectCmd.CommandText = hasMeterNumber
                    ? """
                      SELECT "Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber",
                             "Phone", "Address", "ProblemDescription", "ActionsTaken", "MeterNumber"
                      FROM "Cases"
                      WHERE "Id" > $lastId
                        AND ("NormalizedSearchText" IS NULL OR "NormalizedSubscriberDigits" IS NULL)
                      ORDER BY "Id"
                      LIMIT $limit;
                      """
                    : """
                      SELECT "Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber",
                             "Phone", "Address", "ProblemDescription", "ActionsTaken"
                      FROM "Cases"
                      WHERE "Id" > $lastId
                        AND ("NormalizedSearchText" IS NULL OR "NormalizedSubscriberDigits" IS NULL)
                      ORDER BY "Id"
                      LIMIT $limit;
                      """;
                selectCmd.Parameters.AddWithValue("$lastId", lastId);
                selectCmd.Parameters.AddWithValue("$limit", SearchBackfillBatchSize);

                await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    int id = reader.GetInt32(0);
                    string? caseNumber = reader.IsDBNull(1) ? null : reader.GetString(1);
                    string? customerName = reader.IsDBNull(2) ? null : reader.GetString(2);
                    string? title = reader.IsDBNull(3) ? null : reader.GetString(3);
                    string? subscriberNumber = reader.IsDBNull(4) ? null : reader.GetString(4);
                    string? phone = reader.IsDBNull(5) ? null : reader.GetString(5);
                    string? address = reader.IsDBNull(6) ? null : reader.GetString(6);
                    string? problemDescription = reader.IsDBNull(7) ? null : reader.GetString(7);
                    string? actionsTaken = reader.IsDBNull(8) ? null : reader.GetString(8);
                    string? meterNumber = hasMeterNumber && !reader.IsDBNull(9) ? reader.GetString(9) : null;

                    batch.Add((
                        id,
                        SearchNormalizationHelper.BuildCaseNormalizedSearchText(
                            caseNumber, customerName, title, subscriberNumber, phone, address, problemDescription, actionsTaken, meterNumber),
                        SearchNormalizationHelper.BuildNormalizedSubscriberDigits(subscriberNumber)));
                    lastId = id;
                }
            }

            if (batch.Count == 0)
            {
                break;
            }

            await using var tx = await connection.BeginTransactionAsync(cancellationToken);
            await using var updateCmd = connection.CreateCommand();
            updateCmd.Transaction = (SqliteTransaction)tx;
            updateCmd.CommandText =
                """
                UPDATE "Cases"
                SET "NormalizedSearchText" = $normSearch,
                    "NormalizedSubscriberDigits" = $normSubDigits
                WHERE "Id" = $id;
                """;
            var pNormSearch = updateCmd.Parameters.Add("$normSearch", SqliteType.Text);
            var pNormSub = updateCmd.Parameters.Add("$normSubDigits", SqliteType.Text);
            var pId = updateCmd.Parameters.Add("$id", SqliteType.Integer);

            foreach (var row in batch)
            {
                pNormSearch.Value = row.NormSearch;
                pNormSub.Value = row.NormSubDigits;
                pId.Value = row.Id;
                await updateCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
            updated += batch.Count;

            if (batch.Count < SearchBackfillBatchSize)
            {
                break;
            }
        }

        return updated;
    }

    private static async Task<int> BackfillCorrespondencesNormalizedSearchAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        int updated = 0;
        int lastId = 0;

        while (true)
        {
            var batch = new List<(int Id, string NormSearch)>(SearchBackfillBatchSize);

            await using (var selectCmd = connection.CreateCommand())
            {
                selectCmd.CommandText =
                    """
                    SELECT "Id", "MessageContent", "ManualReferenceNumber", "Subject", "Receiver", "ResponseContent"
                    FROM "Correspondences"
                    WHERE "Id" > $lastId
                      AND "NormalizedSearchText" IS NULL
                    ORDER BY "Id"
                    LIMIT $limit;
                    """;
                selectCmd.Parameters.AddWithValue("$lastId", lastId);
                selectCmd.Parameters.AddWithValue("$limit", SearchBackfillBatchSize);

                await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    int id = reader.GetInt32(0);
                    string? messageContent = reader.IsDBNull(1) ? null : reader.GetString(1);
                    string? manualRef = reader.IsDBNull(2) ? null : reader.GetString(2);
                    string? subject = reader.IsDBNull(3) ? null : reader.GetString(3);
                    string? receiver = reader.IsDBNull(4) ? null : reader.GetString(4);
                    string? responseContent = reader.IsDBNull(5) ? null : reader.GetString(5);

                    batch.Add((
                        id,
                        SearchNormalizationHelper.BuildCorrespondenceNormalizedSearchText(
                            messageContent, manualRef, subject, receiver, responseContent)));
                    lastId = id;
                }
            }

            if (batch.Count == 0)
            {
                break;
            }

            await using var tx = await connection.BeginTransactionAsync(cancellationToken);
            await using var updateCmd = connection.CreateCommand();
            updateCmd.Transaction = (SqliteTransaction)tx;
            updateCmd.CommandText =
                """
                UPDATE "Correspondences"
                SET "NormalizedSearchText" = $normSearch
                WHERE "Id" = $id;
                """;
            var pNormSearch = updateCmd.Parameters.Add("$normSearch", SqliteType.Text);
            var pId = updateCmd.Parameters.Add("$id", SqliteType.Integer);

            foreach (var row in batch)
            {
                pNormSearch.Value = row.NormSearch;
                pId.Value = row.Id;
                await updateCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
            updated += batch.Count;

            if (batch.Count < SearchBackfillBatchSize)
            {
                break;
            }
        }

        return updated;
    }

    private static async Task<int> BackfillAttachmentsNormalizedSearchAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        int updated = 0;
        int lastId = 0;

        while (true)
        {
            var batch = new List<(int Id, string NormSearch)>(SearchBackfillBatchSize);

            await using (var selectCmd = connection.CreateCommand())
            {
                selectCmd.CommandText =
                    """
                    SELECT "Id", "Description", "FileName"
                    FROM "Attachments"
                    WHERE "Id" > $lastId
                      AND "NormalizedSearchText" IS NULL
                    ORDER BY "Id"
                    LIMIT $limit;
                    """;
                selectCmd.Parameters.AddWithValue("$lastId", lastId);
                selectCmd.Parameters.AddWithValue("$limit", SearchBackfillBatchSize);

                await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken))
                {
                    int id = reader.GetInt32(0);
                    string? description = reader.IsDBNull(1) ? null : reader.GetString(1);
                    string? fileName = reader.IsDBNull(2) ? null : reader.GetString(2);

                    batch.Add((id, SearchNormalizationHelper.BuildAttachmentNormalizedSearchText(description, fileName)));
                    lastId = id;
                }
            }

            if (batch.Count == 0)
            {
                break;
            }

            await using var tx = await connection.BeginTransactionAsync(cancellationToken);
            await using var updateCmd = connection.CreateCommand();
            updateCmd.Transaction = (SqliteTransaction)tx;
            updateCmd.CommandText =
                """
                UPDATE "Attachments"
                SET "NormalizedSearchText" = $normSearch
                WHERE "Id" = $id;
                """;
            var pNormSearch = updateCmd.Parameters.Add("$normSearch", SqliteType.Text);
            var pId = updateCmd.Parameters.Add("$id", SqliteType.Integer);

            foreach (var row in batch)
            {
                pNormSearch.Value = row.NormSearch;
                pId.Value = row.Id;
                await updateCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
            updated += batch.Count;

            if (batch.Count < SearchBackfillBatchSize)
            {
                break;
            }
        }

        return updated;
    }

    private static string ResolveSyncExistingSchemaMigrationId(AppDbContext context)
    {
        var migrationId = context.Database
            .GetMigrations()
            .FirstOrDefault(m => m.EndsWith(SyncExistingSchemaMigrationSuffix, StringComparison.Ordinal));

        if (string.IsNullOrWhiteSpace(migrationId))
        {
            throw new InvalidOperationException(
                "تعذر العثور على ترحيل SyncExistingSchema داخل النظام. يرجى إعادة تثبيت التطبيق.");
        }

        return migrationId;
    }

    private static async Task<(bool HasCasesTable, bool HasMigrationsHistory, bool HasAttachmentsFileSize)>
        InspectDatabaseStateAsync(string databasePath, CancellationToken cancellationToken)
    {
        var inspectionConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        try
        {
            await using var connection = new SqliteConnection(inspectionConnectionString);
            await connection.OpenAsync(cancellationToken);

            var hasCasesTable = await TableExistsAsync(connection, "Cases", cancellationToken);
            var hasMigrationsHistory = await TableExistsAsync(connection, "__EFMigrationsHistory", cancellationToken);
            var hasAttachmentsFileSize = false;

            if (hasCasesTable && !hasMigrationsHistory)
            {
                hasAttachmentsFileSize = await ColumnExistsAsync(connection, "Attachments", "FileSize", cancellationToken);
            }

            return (hasCasesTable, hasMigrationsHistory, hasAttachmentsFileSize);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static async Task BootstrapLegacyMigrationsHistoryAsync(
        string databasePath,
        bool hasAttachmentsFileSize,
        string syncExistingSchemaMigrationId,
        CancellationToken cancellationToken)
    {
        var bootstrapConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();

        try
        {
            await using var connection = new SqliteConnection(bootstrapConnectionString);
            await connection.OpenAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

            await using (var createCmd = connection.CreateCommand())
            {
                createCmd.Transaction = (SqliteTransaction)transaction;
                createCmd.CommandText = """
                    CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                        "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
                        "ProductVersion" TEXT NOT NULL
                    );
                    """;
                await createCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            var migrationsToSeed = new List<string>
            {
                InitialCreateMigrationId,
                AddEnhancedCategoriesMigrationId
            };

            if (hasAttachmentsFileSize)
            {
                migrationsToSeed.Add(syncExistingSchemaMigrationId);
            }

            foreach (var migrationId in migrationsToSeed)
            {
                await using var insertCmd = connection.CreateCommand();
                insertCmd.Transaction = (SqliteTransaction)transaction;
                insertCmd.CommandText = """
                    INSERT OR IGNORE INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                    VALUES ($migrationId, $productVersion);
                    """;
                insertCmd.Parameters.AddWithValue("$migrationId", migrationId);
                insertCmd.Parameters.AddWithValue("$productVersion", EfCoreProductVersion);
                await insertCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }

    private static async Task<bool> TableExistsAsync(
        SqliteConnection connection,
        string tableName,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $tableName LIMIT 1;";
        command.Parameters.AddWithValue("$tableName", tableName);
        var result = await command.ExecuteScalarAsync(cancellationToken);
        return result != null && result != DBNull.Value;
    }

    private static async Task<bool> ColumnExistsAsync(
        SqliteConnection connection,
        string tableName,
        string columnName,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var currentName = reader.GetString(1);
            if (string.Equals(currentName, columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
