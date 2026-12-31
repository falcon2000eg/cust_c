using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class BackupRestoreTests : IDisposable
{
    private readonly string _tempRoot;

    public BackupRestoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CustomerIssuesBackupTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    [Fact]
    public async Task CreateBackupAsync_CreatesValidTransactionSafeSqliteSnapshot_EvenInWalMode()
    {
        var dbPath = Path.Combine(_tempRoot, "wal_live.db");
        var backupDir = Path.Combine(_tempRoot, "Backups");
        var backupService = new BackupService(dbPath, backupDir);

        await InitializeDatabaseAsync(dbPath, backupService, backupDir);
        await EnableWalModeAsync(dbPath);

        await using var liveContext = CreateContext(dbPath);
        await liveContext.Database.OpenConnectionAsync();
        liveContext.Cases.Add(new Case
        {
            CustomerName = "عميل اختبار النسخ",
            SubscriberNumber = "01/02/03/04/05/06/07",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2026, 5, 10),
            CreatedById = 1,
            CreatedBy = null!
        });
        await liveContext.SaveChangesAsync();

        await backupService.CreateBackupAsync();

        var backupFiles = Directory.GetFiles(backupDir, "backup_*.db");
        Assert.Single(backupFiles);

        var validation = await backupService.ValidateBackupFileAsync(backupFiles[0]);
        Assert.True(validation.IsValid, validation.ErrorMessage);

        await using var backupContext = CreateContext(backupFiles[0]);
        var backedUpCase = await backupContext.Cases.SingleAsync();
        Assert.Equal("عميل اختبار النسخ", backedUpCase.CustomerName);
        Assert.Equal("01/02/03/04/05/06/07", backedUpCase.SubscriberNumber);
    }

    [Fact]
    public async Task RestoreBackupAsync_RejectsTextFileRenamedToDb_WithoutTouchingCurrentDatabase()
    {
        var dbPath = Path.Combine(_tempRoot, "current_txt.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_txt");
        var backupService = new BackupService(dbPath, backupDir);

        await InitializeDatabaseAsync(dbPath, backupService, backupDir);
        await InsertCaseAsync(dbPath, "عميل حالي سليم");

        var fakeDbPath = Path.Combine(_tempRoot, "notes_renamed_to_backup.db");
        await File.WriteAllTextAsync(fakeDbPath, "This is just a plain text file pretending to be a SQLite database.");

        var validation = await backupService.ValidateBackupFileAsync(fakeDbPath);
        Assert.False(validation.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(validation.ErrorMessage));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => backupService.RestoreBackupAsync(fakeDbPath));
        Assert.Contains("SQLite", ex.Message);

        // Current DB untouched and no pre-restore safety backup created for rejected file
        Assert.False(Directory.Exists(backupDir) && Directory.GetFiles(backupDir, "pre_restore_*.db").Length > 0);

        await using var verifyContext = CreateContext(dbPath);
        var existingCase = await verifyContext.Cases.SingleAsync();
        Assert.Equal("عميل حالي سليم", existingCase.CustomerName);
    }

    [Fact]
    public async Task RestoreBackupAsync_RejectsCorruptedSqliteFile_WithoutTouchingCurrentDatabase()
    {
        var dbPath = Path.Combine(_tempRoot, "current_corrupt.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_corrupt");
        var backupService = new BackupService(dbPath, backupDir);

        await InitializeDatabaseAsync(dbPath, backupService, backupDir);
        await InsertCaseAsync(dbPath, "عميل سليم قبل الفحص");

        // Create a real backup then corrupt its B-tree payload while keeping the 16-byte SQLite magic header intact
        await backupService.CreateBackupAsync();
        var originalBackup = Directory.GetFiles(backupDir, "backup_*.db").Single();
        var corruptedPath = Path.Combine(_tempRoot, "corrupted_backup.db");
        File.Copy(originalBackup, corruptedPath, overwrite: true);

        var bytes = await File.ReadAllBytesAsync(corruptedPath);
        for (var i = 100; i < Math.Min(bytes.Length, 4096); i++)
        {
            bytes[i] ^= 0xFF;
        }
        await File.WriteAllBytesAsync(corruptedPath, bytes);

        var validation = await backupService.ValidateBackupFileAsync(corruptedPath);
        Assert.False(validation.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(validation.ErrorMessage));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => backupService.RestoreBackupAsync(corruptedPath));
        Assert.Contains("تالف", ex.Message);

        Assert.Empty(Directory.GetFiles(backupDir, "pre_restore_*.db"));

        await using var verifyContext = CreateContext(dbPath);
        var existingCase = await verifyContext.Cases.SingleAsync();
        Assert.Equal("عميل سليم قبل الفحص", existingCase.CustomerName);
    }

    [Fact]
    public async Task RestoreBackupAsync_RejectsValidSqliteDatabaseMissingCoreTables_WithoutTouchingCurrentDatabase()
    {
        var dbPath = Path.Combine(_tempRoot, "current_missing_tables.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_missing_tables");
        var backupService = new BackupService(dbPath, backupDir);

        await InitializeDatabaseAsync(dbPath, backupService, backupDir);
        await InsertCaseAsync(dbPath, "عميل النظام الأصلي");

        var unrelatedSqlitePath = Path.Combine(_tempRoot, "other_app.db");
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = unrelatedSqlitePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE TABLE UnrelatedNotes (Id INTEGER PRIMARY KEY, Body TEXT); INSERT INTO UnrelatedNotes (Body) VALUES ('hello');";
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var validation = await backupService.ValidateBackupFileAsync(unrelatedSqlitePath);
        Assert.False(validation.IsValid);
        Assert.Contains("Cases", validation.ErrorMessage);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => backupService.RestoreBackupAsync(unrelatedSqlitePath));

        await using var verifyContext = CreateContext(dbPath);
        var existingCase = await verifyContext.Cases.SingleAsync();
        Assert.Equal("عميل النظام الأصلي", existingCase.CustomerName);
    }

    [Fact]
    public async Task RestoreBackupAsync_RejectsSelfRestore_WithoutTouchingCurrentDatabase()
    {
        var dbPath = Path.Combine(_tempRoot, "self_restore.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_self");
        var backupService = new BackupService(dbPath, backupDir);

        await InitializeDatabaseAsync(dbPath, backupService, backupDir);
        await InsertCaseAsync(dbPath, "عميل نشط");

        var validation = await backupService.ValidateBackupFileAsync(dbPath);
        Assert.False(validation.IsValid);
        Assert.Contains("النشط", validation.ErrorMessage);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => backupService.RestoreBackupAsync(dbPath));
    }

    [Fact]
    public async Task RestoreBackupAsync_AbortsWithoutModifyingDatabase_WhenPreRestoreSafetyBackupFails()
    {
        var dbPath = Path.Combine(_tempRoot, "safety_abort.db");
        var validBackupDir = Path.Combine(_tempRoot, "ValidBackups");
        var initialBackupService = new BackupService(dbPath, validBackupDir);

        await InitializeDatabaseAsync(dbPath, initialBackupService, validBackupDir);
        await InsertCaseAsync(dbPath, "عميل قديم في النسخة");
        await initialBackupService.CreateBackupAsync();
        var validBackupFile = Directory.GetFiles(validBackupDir, "backup_*.db").Single();

        await InsertCaseAsync(dbPath, "عميل جديد يجب حمايته");

        // Block the safety backup directory by placing a regular file at that path
        var blockedBackupDir = Path.Combine(_tempRoot, "BlockedBackupsFile");
        await File.WriteAllTextAsync(blockedBackupDir, "not a directory");
        var failingBackupService = new BackupService(dbPath, blockedBackupDir);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => failingBackupService.RestoreBackupAsync(validBackupFile));
        Assert.Contains("نسخة احتياطية أمان", ex.Message);

        await using var verifyContext = CreateContext(dbPath);
        var customerNames = await verifyContext.Cases.Select(c => c.CustomerName).ToListAsync();
        Assert.Equal(2, customerNames.Count);
        Assert.Contains("عميل قديم في النسخة", customerNames);
        Assert.Contains("عميل جديد يجب حمايته", customerNames);
    }

    [Fact]
    public void CleanupOldBackups_DeletesOnlyOldRegularBackups_AndPreservesSafetyBackups()
    {
        var dbPath = Path.Combine(_tempRoot, "cleanup.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_cleanup");
        Directory.CreateDirectory(backupDir);

        for (var i = 0; i < 12; i++)
        {
            var regularPath = Path.Combine(backupDir, $"backup_2026-01-{i + 1:D2}_10-00-00.db");
            File.WriteAllText(regularPath, $"regular {i}");
            File.SetCreationTimeUtc(regularPath, new DateTime(2026, 1, i + 1, 10, 0, 0, DateTimeKind.Utc));
        }

        var preRestorePath = Path.Combine(backupDir, "pre_restore_2025-01-01_00-00-00_abc123.db");
        var preMigrationPath = Path.Combine(backupDir, "pre_migration_2025-01-01_00-00-00_def456.db");
        File.WriteAllText(preRestorePath, "safety restore");
        File.WriteAllText(preMigrationPath, "safety migration");
        File.SetCreationTimeUtc(preRestorePath, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        File.SetCreationTimeUtc(preMigrationPath, new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var backupService = new BackupService(dbPath, backupDir);
        backupService.CleanupOldBackups();

        Assert.Equal(10, Directory.GetFiles(backupDir, "backup_*.db").Length);
        Assert.True(File.Exists(preRestorePath));
        Assert.True(File.Exists(preMigrationPath));
    }

    [Fact]
    public async Task RestoreBackupAsync_EndToEnd_CreatesSafetyBackupReleasesPoolsClearsWalAndRestoresData()
    {
        var dbPath = Path.Combine(_tempRoot, "end_to_end.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_e2e");
        var backupService = new BackupService(dbPath, backupDir);

        await InitializeDatabaseAsync(dbPath, backupService, backupDir);
        await InsertCaseAsync(dbPath, "عميل النسخة الاحتياطية");

        // Take transaction-safe snapshot
        await backupService.CreateBackupAsync();
        var backupPath = Directory.GetFiles(backupDir, "backup_*.db").Single();
        var backupBytesBefore = await File.ReadAllBytesAsync(backupPath);

        // Switch active DB to WAL mode, add post-backup work, and keep an active AppDbContext open & tracking entities
        await EnableWalModeAsync(dbPath);
        await using var activeContext = CreateContext(dbPath);
        activeContext.Cases.Add(new Case
        {
            CustomerName = "عميل بعد النسخة",
            SubscriberNumber = "09/08/07/06/05/04/03",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            CreatedDate = new DateTime(2026, 6, 1),
            CreatedById = 1,
            CreatedBy = null!
        });
        await activeContext.SaveChangesAsync();

        var trackedBeforeRestore = await activeContext.Cases.ToListAsync();
        Assert.Equal(2, trackedBeforeRestore.Count);

        var releaseCallbackInvoked = false;
        var restoreResult = await backupService.RestoreBackupAsync(
            backupPath,
            releaseConnectionsAsync: async () =>
            {
                releaseCallbackInvoked = true;
                activeContext.ChangeTracker.Clear();
                await activeContext.Database.CloseConnectionAsync();
            });

        Assert.True(releaseCallbackInvoked);
        Assert.Equal(Path.GetFullPath(dbPath), restoreResult.TargetDatabasePath);
        Assert.NotNull(restoreResult.SafetyBackupPath);
        Assert.True(File.Exists(restoreResult.SafetyBackupPath));
        Assert.StartsWith("pre_restore_", Path.GetFileName(restoreResult.SafetyBackupPath!));

        // Ensure stale WAL/SHM sidecars are removed
        Assert.False(File.Exists(dbPath + "-wal"));
        Assert.False(File.Exists(dbPath + "-shm"));

        // Verify the source backup file was never mutated
        var backupBytesAfter = await File.ReadAllBytesAsync(backupPath);
        Assert.Equal(backupBytesBefore, backupBytesAfter);

        // Verify the automatic safety backup preserved BOTH pre-restore cases
        await using (var safetyContext = CreateContext(restoreResult.SafetyBackupPath!))
        {
            var safetyNames = await safetyContext.Cases.Select(c => c.CustomerName).ToListAsync();
            Assert.Equal(2, safetyNames.Count);
            Assert.Contains("عميل النسخة الاحتياطية", safetyNames);
            Assert.Contains("عميل بعد النسخة", safetyNames);
        }

        // Verify the reused activeContext (without restarting) reads ONLY the restored backup data cleanly
        activeContext.ChangeTracker.Clear();
        var casesAfterRestore = await activeContext.Cases.AsNoTracking().ToListAsync();
        Assert.Single(casesAfterRestore);
        Assert.Equal("عميل النسخة الاحتياطية", casesAfterRestore[0].CustomerName);
    }

    [Fact]
    public async Task RestoreBackupAsync_LegacyOlderSchemaBackup_RunsMigrationsAutomaticallyAfterRestore()
    {
        var dbPath = Path.Combine(_tempRoot, "current_modern.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_legacy_restore");
        var legacyBackupPath = Path.Combine(_tempRoot, "legacy_v1_backup.db");
        var backupService = new BackupService(dbPath, backupDir);

        await InitializeDatabaseAsync(dbPath, backupService, backupDir);
        await InsertCaseAsync(dbPath, "عميل حديث سيتم استبداله");

        await CreateLegacyDatabaseBackupAsync(legacyBackupPath);

        var result = await backupService.RestoreBackupAsync(legacyBackupPath);

        Assert.NotNull(result.SafetyBackupPath);
        Assert.True(File.Exists(result.SafetyBackupPath));
        Assert.NotNull(result.MigrationResult);
        Assert.True(result.MigrationResult!.WasLegacyBootstrapped);
        Assert.Contains(result.MigrationResult.AppliedMigrations, m => m.EndsWith("_SyncExistingSchema", StringComparison.Ordinal));
        Assert.Contains(result.MigrationResult.AppliedMigrations, m => m.EndsWith("_PreserveAuditLogsOnCaseDelete", StringComparison.Ordinal));

        await using var verifyContext = CreateContext(dbPath);
        var restoredCase = await verifyContext.Cases.Include(c => c.Attachments).SingleAsync();
        Assert.Equal("عميل نسخة قديمة", restoredCase.CustomerName);
        Assert.Single(restoredCase.Attachments);
        Assert.Null(restoredCase.Attachments.First().FileSize);
    }

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;

        return new AppDbContext(options);
    }

    private static async Task InitializeDatabaseAsync(string dbPath, IBackupService backupService, string backupDir)
    {
        var migrationService = new DatabaseMigrationService(backupService);
        await using var context = CreateContext(dbPath);
        await migrationService.InitializeDatabaseAsync(context, backupDir);
        await context.Database.CloseConnectionAsync();
        SqliteConnection.ClearAllPools();
    }

    private static async Task InsertCaseAsync(string dbPath, string customerName)
    {
        await using var context = CreateContext(dbPath);
        context.Cases.Add(new Case
        {
            CustomerName = customerName,
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2026, 5, 1),
            CreatedById = 1,
            CreatedBy = null!
        });
        await context.SaveChangesAsync();
        await context.Database.CloseConnectionAsync();
        SqliteConnection.ClearAllPools();
    }

    private static async Task EnableWalModeAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();

        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode=WAL;";
        await cmd.ExecuteScalarAsync();
        SqliteConnection.ClearAllPools();
    }

    private static async Task CreateLegacyDatabaseBackupAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE "Employees" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Employees" PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT NOT NULL,
                "Position" TEXT NULL,
                "PerformanceNumber" INTEGER NOT NULL,
                "CreatedDate" TEXT NOT NULL,
                "IsActive" INTEGER NOT NULL
            );
            CREATE UNIQUE INDEX "IX_Employees_PerformanceNumber" ON "Employees" ("PerformanceNumber");

            CREATE TABLE "IssueCategories" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_IssueCategories" PRIMARY KEY AUTOINCREMENT,
                "CategoryName" TEXT NOT NULL,
                "Description" TEXT NULL,
                "ColorCode" TEXT NULL
            );
            CREATE UNIQUE INDEX "IX_IssueCategories_CategoryName" ON "IssueCategories" ("CategoryName");

            CREATE TABLE "Cases" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Cases" PRIMARY KEY AUTOINCREMENT,
                "CustomerName" TEXT NOT NULL,
                "SubscriberNumber" TEXT NULL,
                "Phone" TEXT NULL,
                "Address" TEXT NULL,
                "CategoryId" INTEGER NOT NULL,
                "Status" TEXT NOT NULL,
                "ProblemDescription" TEXT NULL,
                "ActionsTaken" TEXT NULL,
                "LastMeterReading" TEXT NULL,
                "LastReadingDate" TEXT NULL,
                "DebtAmount" TEXT NULL,
                "ReceivedDate" TEXT NULL,
                "CreatedDate" TEXT NOT NULL,
                "CreatedById" INTEGER NOT NULL,
                "ModifiedDate" TEXT NULL,
                "ModifiedById" INTEGER NULL,
                "SolvedDate" TEXT NULL,
                "SolvedById" INTEGER NULL,
                CONSTRAINT "FK_Cases_Employees_CreatedById" FOREIGN KEY ("CreatedById") REFERENCES "Employees" ("Id") ON DELETE RESTRICT,
                CONSTRAINT "FK_Cases_Employees_ModifiedById" FOREIGN KEY ("ModifiedById") REFERENCES "Employees" ("Id") ON DELETE SET NULL,
                CONSTRAINT "FK_Cases_Employees_SolvedById" FOREIGN KEY ("SolvedById") REFERENCES "Employees" ("Id") ON DELETE SET NULL,
                CONSTRAINT "FK_Cases_IssueCategories_CategoryId" FOREIGN KEY ("CategoryId") REFERENCES "IssueCategories" ("Id") ON DELETE CASCADE
            );

            CREATE TABLE "Attachments" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Attachments" PRIMARY KEY AUTOINCREMENT,
                "CaseId" INTEGER NOT NULL,
                "FileName" TEXT NOT NULL,
                "FilePath" TEXT NOT NULL,
                "FileType" TEXT NULL,
                "Description" TEXT NULL,
                "UploadDate" TEXT NOT NULL,
                "UploadedById" INTEGER NOT NULL,
                CONSTRAINT "FK_Attachments_Cases_CaseId" FOREIGN KEY ("CaseId") REFERENCES "Cases" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_Attachments_Employees_UploadedById" FOREIGN KEY ("UploadedById") REFERENCES "Employees" ("Id") ON DELETE CASCADE
            );

            CREATE TABLE "AuditLogs" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_AuditLogs" PRIMARY KEY AUTOINCREMENT,
                "CaseId" INTEGER NOT NULL,
                "ActionType" TEXT NOT NULL,
                "ActionDescription" TEXT NULL,
                "PerformedById" INTEGER NOT NULL,
                "PerformedByName" TEXT NULL,
                "Timestamp" TEXT NOT NULL,
                "OldValues" TEXT NULL,
                "NewValues" TEXT NULL,
                CONSTRAINT "FK_AuditLogs_Cases_CaseId" FOREIGN KEY ("CaseId") REFERENCES "Cases" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_AuditLogs_Employees_PerformedById" FOREIGN KEY ("PerformedById") REFERENCES "Employees" ("Id") ON DELETE CASCADE
            );

            CREATE TABLE "Correspondences" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Correspondences" PRIMARY KEY AUTOINCREMENT,
                "CaseId" INTEGER NOT NULL,
                "CaseSequenceNumber" INTEGER NOT NULL,
                "YearlySequenceNumber" TEXT NOT NULL,
                "Sender" TEXT NULL,
                "MessageContent" TEXT NOT NULL,
                "SentDate" TEXT NOT NULL,
                "CreatedById" INTEGER NOT NULL,
                "CreatedDate" TEXT NOT NULL,
                CONSTRAINT "FK_Correspondences_Cases_CaseId" FOREIGN KEY ("CaseId") REFERENCES "Cases" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_Correspondences_Employees_CreatedById" FOREIGN KEY ("CreatedById") REFERENCES "Employees" ("Id") ON DELETE CASCADE
            );

            INSERT INTO "Employees" ("Id", "Name", "Position", "PerformanceNumber", "CreatedDate", "IsActive")
            VALUES (1, 'مدير النظام', 'Admin', 1, '2024-01-01 00:00:00', 1);

            INSERT INTO "IssueCategories" ("Id", "CategoryName", "Description", "ColorCode")
            VALUES (1, 'عبث بالعداد', 'التلاعب في قراءات العداد أو كسره', '#e74c3c');

            INSERT INTO "Cases" ("Id", "CustomerName", "SubscriberNumber", "CategoryId", "Status", "CreatedDate", "CreatedById")
            VALUES (5, 'عميل نسخة قديمة', '01/09/15/15/01/01/00', 1, 'جديدة', '2025-01-15 09:00:00', 1);

            INSERT INTO "Attachments" ("Id", "CaseId", "FileName", "FilePath", "UploadDate", "UploadedById")
            VALUES (9, 5, 'legacy.pdf', 'Attachments/5/legacy.pdf', '2025-01-15 09:05:00', 1);
            """;

        await cmd.ExecuteNonQueryAsync();
        SqliteConnection.ClearAllPools();
    }
}
