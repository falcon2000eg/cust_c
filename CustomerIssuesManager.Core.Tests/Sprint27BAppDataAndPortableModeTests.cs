using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint27BAppDataAndPortableModeTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint27BAppDataAndPortableModeTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "CIM_Sprint27B_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                // Clear any ReadOnly attributes left by read-only simulation tests before cleanup
                foreach (var file in Directory.EnumerateFiles(_tempRoot, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }
                    catch
                    {
                        // Ignore cleanup errors
                    }
                }

                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    private (string AppBase, string LocalAppData) CreateIsolatedRoots(string scenarioName)
    {
        var root = Path.Combine(_tempRoot, scenarioName);
        var appBase = Path.Combine(root, "AppBase");
        var localAppData = Path.Combine(root, "LocalAppData");
        Directory.CreateDirectory(appBase);
        Directory.CreateDirectory(localAppData);
        return (appBase, localAppData);
    }

    private static Employee CreateAdminUser() => new()
    {
        Id = 1,
        Name = "مدير النظام",
        PerformanceNumber = "ADM1",
        Role = EmployeeRoles.Admin,
        IsActive = true
    };

    private static void CreateTestSqliteDatabase(string dbPath, params string[] items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS "SampleItems" (
                "Id" INTEGER PRIMARY KEY AUTOINCREMENT,
                "Label" TEXT NOT NULL
            );
            """;
        cmd.ExecuteNonQuery();

        foreach (var item in items)
        {
            using var insert = conn.CreateCommand();
            insert.CommandText = """INSERT INTO "SampleItems" ("Label") VALUES ($label);""";
            insert.Parameters.AddWithValue("$label", item);
            insert.ExecuteNonQuery();
        }

        SqliteConnection.ClearPool(conn);
        SqliteConnection.ClearAllPools();
    }

    private static List<string> ReadSampleItems(string dbPath)
    {
        var results = new List<string>();
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """SELECT "Label" FROM "SampleItems" ORDER BY "Id";""";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(reader.GetString(0));
        }

        SqliteConnection.ClearPool(conn);
        SqliteConnection.ClearAllPools();
        return results;
    }

    private static string RunIntegrityCheck(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        using var conn = new SqliteConnection(cs);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check;";
        var value = cmd.ExecuteScalar()?.ToString() ?? string.Empty;
        SqliteConnection.ClearPool(conn);
        SqliteConnection.ClearAllPools();
        return value;
    }

    #region 1. Storage Mode Detection & Path Resolution

    [Fact]
    public void DatabasePathResolver_StandardMode_ResolvesAllWritablePathsUnderLocalAppData_AndKeepsFontsInAppBase()
    {
        var (appBase, localAppData) = CreateIsolatedRoots("standard_mode");

        using var scope = DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);

        var expectedDataRoot = Path.GetFullPath(Path.Combine(localAppData, DatabasePathResolver.AppDataFolderName));

        Assert.False(DatabasePathResolver.IsPortableMode);
        Assert.Equal(DatabasePathResolver.StandardModeArabicLabel, DatabasePathResolver.StorageModeDisplayName);
        Assert.Equal(expectedDataRoot, DatabasePathResolver.DataRootPath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(expectedDataRoot, DatabasePathResolver.DefaultDatabaseFileName), DatabasePathResolver.DatabasePath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(expectedDataRoot, DatabasePathResolver.DefaultAttachmentsFolderName), DatabasePathResolver.AttachmentsPath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(expectedDataRoot, DatabasePathResolver.DefaultBackupsFolderName), DatabasePathResolver.BackupsPath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(expectedDataRoot, DatabasePathResolver.DefaultLogsFolderName), DatabasePathResolver.LogsPath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(expectedDataRoot, DatabasePathResolver.DefaultSettingsFileName), DatabasePathResolver.SettingsFilePath, StringComparer.OrdinalIgnoreCase);

        // Static read-only assets (QuestPDF Cairo fonts) MUST continue loading from AppContext.BaseDirectory
        var expectedFontsDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts");
        Assert.Equal(expectedFontsDir, PdfReportService.ResolveFontsDirectory(), StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain(localAppData, PdfReportService.ResolveFontsDirectory(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void DatabasePathResolver_PortableModeMarker_CaseInsensitive_ResolvesAllPathsUnderAppBase_AndRestoresNestedOverrides()
    {
        var (outerAppBase, outerLocalAppData) = CreateIsolatedRoots("outer_standard");
        var (portableAppBase, portableLocalAppData) = CreateIsolatedRoots("inner_portable");

        // Create uppercase marker file to verify case-insensitive detection on Windows
        File.WriteAllText(Path.Combine(portableAppBase, "PORTABLE.MODE"), string.Empty);

        using (DatabasePathResolver.UseTestPathOverrides(outerAppBase, outerLocalAppData))
        {
            Assert.False(DatabasePathResolver.IsPortableMode);
            var outerExpectedRoot = Path.GetFullPath(Path.Combine(outerLocalAppData, DatabasePathResolver.AppDataFolderName));
            Assert.Equal(outerExpectedRoot, DatabasePathResolver.DataRootPath, StringComparer.OrdinalIgnoreCase);

            using (DatabasePathResolver.UseTestPathOverrides(portableAppBase, portableLocalAppData))
            {
                Assert.True(DatabasePathResolver.IsPortableMode);
                Assert.Equal(DatabasePathResolver.PortableModeArabicLabel, DatabasePathResolver.StorageModeDisplayName);
                Assert.Equal(Path.GetFullPath(portableAppBase), DatabasePathResolver.DataRootPath, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(Path.Combine(portableAppBase, DatabasePathResolver.DefaultDatabaseFileName), DatabasePathResolver.DatabasePath, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(Path.Combine(portableAppBase, DatabasePathResolver.DefaultAttachmentsFolderName), DatabasePathResolver.AttachmentsPath, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(Path.Combine(portableAppBase, DatabasePathResolver.DefaultBackupsFolderName), DatabasePathResolver.BackupsPath, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(Path.Combine(portableAppBase, DatabasePathResolver.DefaultLogsFolderName), DatabasePathResolver.LogsPath, StringComparer.OrdinalIgnoreCase);
                Assert.Equal(Path.Combine(portableAppBase, DatabasePathResolver.DefaultSettingsFileName), DatabasePathResolver.SettingsFilePath, StringComparer.OrdinalIgnoreCase);
            }

            // Disposing inner scope MUST restore outer AsyncLocal overrides cleanly
            Assert.False(DatabasePathResolver.IsPortableMode);
            Assert.Equal(outerExpectedRoot, DatabasePathResolver.DataRootPath, StringComparer.OrdinalIgnoreCase);
        }
    }

    #endregion

    #region 2. First-Run Legacy Migration (WAL-Safe, Read-Only Source, Idempotent, Failure-Safe)

    [Fact]
    public void LegacyMigration_StandardModeFirstRun_WithUncheckpointedWalAndReadOnlySource_PreservesAllCommittedDataAndLeavesLegacyUntouched()
    {
        var (appBase, localAppData) = CreateIsolatedRoots("wal_readonly_migration");
        var legacyDbPath = Path.Combine(appBase, DatabasePathResolver.DefaultDatabaseFileName);

        // 1. Create a legacy DB in WAL mode with committed rows that stay ONLY in the -wal file (uncheckpointed)
        var walCs = new SqliteConnectionStringBuilder
        {
            DataSource = legacyDbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        using (var conn = new SqliteConnection(walCs))
        {
            conn.Open();
            using (var setupCmd = conn.CreateCommand())
            {
                setupCmd.CommandText = """
                    PRAGMA journal_mode = WAL;
                    PRAGMA wal_autocheckpoint = 0;
                    CREATE TABLE "SampleItems" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "Label" TEXT NOT NULL);
                    INSERT INTO "SampleItems" ("Label") VALUES ('checkpointed_row_1');
                    """;
                setupCmd.ExecuteNonQuery();
            }

            // Checkpoint first row into main .db file so -wal starts clean
            using (var cpCmd = conn.CreateCommand())
            {
                cpCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                cpCmd.ExecuteNonQuery();
            }

            // Write 2 more committed rows; with wal_autocheckpoint=0 and conn still open,
            // these committed frames reside STRICTLY inside -wal (not yet checkpointed into .db).
            using (var insertCmd = conn.CreateCommand())
            {
                insertCmd.CommandText = """
                    INSERT INTO "SampleItems" ("Label") VALUES ('wal_committed_row_2');
                    INSERT INTO "SampleItems" ("Label") VALUES ('wal_committed_row_3');
                    """;
                insertCmd.ExecuteNonQuery();
            }

            // Snapshot the main .db and -wal BEFORE closing conn (closing the last connection auto-checkpoints WAL)
            var walPath = legacyDbPath + "-wal";
            Assert.True(File.Exists(walPath), "Expected active -wal file containing committed frames.");
            Assert.True(new FileInfo(walPath).Length > 0, "Expected non-empty -wal file.");

            var snapshotDb = Path.Combine(appBase, "snapshot.db");
            var snapshotWal = snapshotDb + "-wal";
            using (var s1 = new FileStream(legacyDbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var d1 = new FileStream(snapshotDb, FileMode.CreateNew, FileAccess.Write))
            {
                s1.CopyTo(d1);
            }

            using (var s2 = new FileStream(walPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var d2 = new FileStream(snapshotWal, FileMode.CreateNew, FileAccess.Write))
            {
                s2.CopyTo(d2);
            }

            SqliteConnection.ClearPool(conn);
        }

        SqliteConnection.ClearAllPools();

        // Replace legacyDbPath with the exact uncheckpointed DB + WAL pair (no -shm)
        File.Delete(legacyDbPath);
        if (File.Exists(legacyDbPath + "-wal")) File.Delete(legacyDbPath + "-wal");
        if (File.Exists(legacyDbPath + "-shm")) File.Delete(legacyDbPath + "-shm");
        File.Move(Path.Combine(appBase, "snapshot.db"), legacyDbPath);
        File.Move(Path.Combine(appBase, "snapshot.db-wal"), legacyDbPath + "-wal");

        // Sanity-check proof: copying ONLY legacyDbPath without -wal would only see row 1 (confirming rows 2 & 3 live strictly in -wal)
        var proofMainOnlyPath = Path.Combine(_tempRoot, "wal_proof_main_only.db");
        File.Copy(legacyDbPath, proofMainOnlyPath, overwrite: true);
        Assert.Equal(new[] { "checkpointed_row_1" }, ReadSampleItems(proofMainOnlyPath));

        // 2. Add supporting legacy settings.json, Attachments/, and Backups/ (including a stray -wal in Backups that must be skipped)
        var legacySettingsPath = Path.Combine(appBase, DatabasePathResolver.DefaultSettingsFileName);
        var legacySettingsJson = $$"""
        {
          "AttachmentManagementMode": "CopyToFolder",
          "CustomAttachmentsFolder": "{{Path.Combine(appBase, "Attachments").Replace("\\", "\\\\")}}",
          "OrganizeByDate": true,
          "ShowNotifications": false,
          "Language": "ar",
          "AutoBackup": true,
          "BackupCount": 14,
          "BackupRetention": 45,
          "WeeklyBackupRetentionWeeks": 16,
          "SecondaryBackupFolder": "E:\\ExternalBackups",
          "DatabasePath": "{{legacyDbPath.Replace("\\", "\\\\")}}"
        }
        """;
        File.WriteAllText(legacySettingsPath, legacySettingsJson, Encoding.UTF8);

        var legacyAttDir = Path.Combine(appBase, "Attachments", "Case_10");
        Directory.CreateDirectory(legacyAttDir);
        var legacyAtt1 = Path.Combine(legacyAttDir, "invoice.pdf");
        var legacyAtt2 = Path.Combine(legacyAttDir, "note.txt");
        File.WriteAllText(legacyAtt1, "pdf-bytes-10");
        File.WriteAllText(legacyAtt2, "note-bytes-10");

        var legacyBackupsDir = Path.Combine(appBase, "Backups");
        Directory.CreateDirectory(legacyBackupsDir);
        var legacyBackupFile = Path.Combine(legacyBackupsDir, "backup_2026-01-01.db");
        var strayWalInBackups = Path.Combine(legacyBackupsDir, "orphan.db-wal");
        File.WriteAllText(legacyBackupFile, "legacy-backup-data");
        File.WriteAllText(strayWalInBackups, "should-not-be-copied");

        // Simulate read-only installation folder by marking all source files ReadOnly
        var sourceFiles = Directory.GetFiles(appBase, "*", SearchOption.AllDirectories);
        foreach (var file in sourceFiles)
        {
            File.SetAttributes(file, FileAttributes.ReadOnly);
        }

        // 3. Execute first-run legacy migration
        var result = LegacyDataMigrationService.MigrateIfNeeded(appBase, localAppData);

        Assert.True(result.Succeeded, result.ErrorMessage ?? result.TechnicalError);
        Assert.True(result.DidMigrate);
        Assert.Equal(LegacyDataMigrationStatus.MigratedDatabaseAndFiles, result.Status);
        Assert.True(result.DatabaseCopied);
        Assert.True(result.SettingsCopied);
        Assert.Equal(2, result.AttachmentsCopiedCount);
        Assert.Equal(1, result.BackupsCopiedCount);
        Assert.Empty(result.Warnings);
        Assert.False(string.IsNullOrWhiteSpace(result.UserSummaryMessage));

        var targetDataRoot = DatabasePathResolver.GetDataRootPath(appBase, localAppData);
        var targetDbPath = DatabasePathResolver.GetDefaultDatabasePath(targetDataRoot);
        var targetSettingsPath = DatabasePathResolver.GetSettingsFilePath(targetDataRoot);

        // 4. Immediately after migration (before opening SQLite again), verify no leftover .tmp, staging dirs, or -wal/-shm files
        Assert.True(File.Exists(targetDbPath));
        Assert.Empty(Directory.GetFiles(targetDataRoot, "*.tmp"));
        Assert.Empty(Directory.GetDirectories(targetDataRoot, ".legacy_migration_stage_*"));
        Assert.False(File.Exists(targetDbPath + "-wal"));
        Assert.False(File.Exists(targetDbPath + "-shm"));
        Assert.False(File.Exists(Path.Combine(targetDataRoot, "Backups", "orphan.db-wal")));

        // 5. Verify migrated DB integrity AND all committed WAL records preserved
        Assert.Equal("ok", RunIntegrityCheck(targetDbPath), StringComparer.OrdinalIgnoreCase);

        var migratedRows = ReadSampleItems(targetDbPath);
        Assert.Equal(new[] { "checkpointed_row_1", "wal_committed_row_2", "wal_committed_row_3" }, migratedRows);

        // 6. Verify migrated settings.json normalized legacy default paths while preserving custom external settings
        Assert.True(File.Exists(targetSettingsPath));
        var migratedSettings = new SettingsService(targetSettingsPath);
        Assert.Equal(DatabasePathResolver.DefaultDatabaseFileName, migratedSettings.GetDatabasePath());
        Assert.Equal(string.Empty, migratedSettings.GetCustomAttachmentsFolder());
        Assert.Equal(@"E:\ExternalBackups", migratedSettings.GetSecondaryBackupFolder());
        Assert.Equal(14, migratedSettings.GetBackupCount());
        Assert.Equal(45, migratedSettings.GetBackupRetention());
        Assert.False(migratedSettings.GetShowNotifications());

        // 7. Verify Attachments & Backups copied as normal writable files
        var migratedAtt1 = Path.Combine(targetDataRoot, "Attachments", "Case_10", "invoice.pdf");
        var migratedBackup = Path.Combine(targetDataRoot, "Backups", "backup_2026-01-01.db");
        Assert.True(File.Exists(migratedAtt1));
        Assert.Equal("pdf-bytes-10", File.ReadAllText(migratedAtt1));
        Assert.Equal(0, (int)(File.GetAttributes(migratedAtt1) & FileAttributes.ReadOnly));
        Assert.True(File.Exists(migratedBackup));
        Assert.Equal("legacy-backup-data", File.ReadAllText(migratedBackup));

        // 8. Verify ALL original legacy files in AppBase remained 100% untouched
        Assert.True(File.Exists(legacyDbPath));
        Assert.True(File.Exists(legacyDbPath + "-wal"));
        Assert.True(File.Exists(legacySettingsPath));
        Assert.True(File.Exists(legacyAtt1));
        Assert.True(File.Exists(legacyAtt2));
        Assert.True(File.Exists(legacyBackupFile));
    }

    [Fact]
    public void LegacyMigration_Idempotency_SecondRunDoesNotOverwriteTargetDbOrNewerFiles()
    {
        var (appBase, localAppData) = CreateIsolatedRoots("idempotency");
        var legacyDbPath = Path.Combine(appBase, DatabasePathResolver.DefaultDatabaseFileName);
        CreateTestSqliteDatabase(legacyDbPath, "initial_legacy_row");

        var legacyAttDir = Path.Combine(appBase, "Attachments", "Case_1");
        Directory.CreateDirectory(legacyAttDir);
        File.WriteAllText(Path.Combine(legacyAttDir, "doc.txt"), "old-version");

        // First run migrates cleanly
        var firstResult = LegacyDataMigrationService.MigrateIfNeeded(appBase, localAppData);
        Assert.True(firstResult.Succeeded);
        Assert.True(firstResult.DidMigrate);

        // User modifies active target DB and attachments in %LocalAppData%
        var targetDataRoot = DatabasePathResolver.GetDataRootPath(appBase, localAppData);
        var targetDbPath = DatabasePathResolver.GetDefaultDatabasePath(targetDataRoot);
        CreateTestSqliteDatabase(targetDbPath, "new_user_row_in_appdata");
        var targetAttFile = Path.Combine(targetDataRoot, "Attachments", "Case_1", "doc.txt");
        File.WriteAllText(targetAttFile, "newer-user-content");

        // Second run MUST skip migration and never overwrite target DB or newer files
        var secondResult = LegacyDataMigrationService.MigrateIfNeeded(appBase, localAppData);
        Assert.True(secondResult.Succeeded);
        Assert.False(secondResult.DidMigrate);
        Assert.Equal(LegacyDataMigrationStatus.SkippedTargetAlreadyExists, secondResult.Status);

        var rowsAfterSecondRun = ReadSampleItems(targetDbPath);
        Assert.Contains("new_user_row_in_appdata", rowsAfterSecondRun);
        Assert.Equal("newer-user-content", File.ReadAllText(targetAttFile));
    }

    [Fact]
    public void LegacyMigration_CorruptLegacyDb_CleansUpTempArtifactsLeavesNoTargetDbAndReturnsArabicError()
    {
        var (appBase, localAppData) = CreateIsolatedRoots("corrupt_legacy");
        var legacyDbPath = Path.Combine(appBase, DatabasePathResolver.DefaultDatabaseFileName);

        // Write invalid/corrupt content that cannot pass SQLite Backup / PRAGMA integrity_check
        var corruptPayload = Encoding.ASCII.GetBytes("NOT A VALID SQLITE DATABASE" + new string('X', 512));
        File.WriteAllBytes(legacyDbPath, corruptPayload);

        var result = LegacyDataMigrationService.MigrateIfNeeded(appBase, localAppData);

        Assert.False(result.Succeeded);
        Assert.False(result.DidMigrate);
        Assert.Equal(LegacyDataMigrationStatus.Failed, result.Status);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        Assert.Contains("تعذر نقل قاعدة البيانات القديمة", result.ErrorMessage);

        var targetDataRoot = DatabasePathResolver.GetDataRootPath(appBase, localAppData);
        var targetDbPath = DatabasePathResolver.GetDefaultDatabasePath(targetDataRoot);

        // Must NOT leave a partial/corrupt target DB, .tmp file, or staging folder behind
        Assert.False(File.Exists(targetDbPath));
        if (Directory.Exists(targetDataRoot))
        {
            Assert.Empty(Directory.GetFiles(targetDataRoot, "*.tmp"));
            Assert.Empty(Directory.GetDirectories(targetDataRoot, ".legacy_migration_stage_*"));
        }

        // Original legacy file must remain untouched
        Assert.True(File.Exists(legacyDbPath));
        Assert.Equal(corruptPayload, File.ReadAllBytes(legacyDbPath));
    }

    [Fact]
    public void LegacyMigration_PortableModeWithLegacyDb_StaysStrictlyInAppBaseAndNeverTouchesLocalAppData()
    {
        var (appBase, localAppData) = CreateIsolatedRoots("portable_skip");
        File.WriteAllText(Path.Combine(appBase, DatabasePathResolver.PortableModeMarkerFileName), string.Empty);

        var legacyDbPath = Path.Combine(appBase, DatabasePathResolver.DefaultDatabaseFileName);
        CreateTestSqliteDatabase(legacyDbPath, "portable_row");

        var result = LegacyDataMigrationService.MigrateIfNeeded(appBase, localAppData);

        Assert.True(result.Succeeded);
        Assert.False(result.DidMigrate);
        Assert.Equal(LegacyDataMigrationStatus.SkippedPortableMode, result.Status);
        Assert.Equal(Path.GetFullPath(appBase), result.TargetDataRoot, StringComparer.OrdinalIgnoreCase);

        // %LocalAppData%\CustomerIssuesManager MUST NOT even be created in Portable Mode
        var wouldBeStandardRoot = Path.Combine(localAppData, DatabasePathResolver.AppDataFolderName);
        Assert.False(Directory.Exists(wouldBeStandardRoot));
    }

    [Fact]
    public void LegacyMigration_ExternalCustomDatabasePathInSettingsOnly_MigratesSettingsPreservingExternalPath()
    {
        var (appBase, localAppData) = CreateIsolatedRoots("external_db_settings_only");
        var externalDbPath = Path.Combine(_tempRoot, "ExternalSharedDrive", "CompanyCases.db");
        Directory.CreateDirectory(Path.GetDirectoryName(externalDbPath)!);
        CreateTestSqliteDatabase(externalDbPath, "external_row");

        // No CustomerIssues.db in appBase, ONLY legacy settings.json pointing to external DB
        var legacySettingsPath = Path.Combine(appBase, DatabasePathResolver.DefaultSettingsFileName);
        var json = $$"""
        {
          "AttachmentManagementMode": "CopyToFolder",
          "CustomAttachmentsFolder": "",
          "BackupCount": 20,
          "SecondaryBackupFolder": "Z:\\NetworkBackups",
          "DatabasePath": "{{externalDbPath.Replace("\\", "\\\\")}}"
        }
        """;
        File.WriteAllText(legacySettingsPath, json, Encoding.UTF8);

        var result = LegacyDataMigrationService.MigrateIfNeeded(appBase, localAppData);

        Assert.True(result.Succeeded, result.ErrorMessage ?? result.TechnicalError);
        Assert.True(result.DidMigrate);
        Assert.Equal(LegacyDataMigrationStatus.MigratedSettingsOnly, result.Status);
        Assert.False(result.DatabaseCopied);
        Assert.True(result.SettingsCopied);

        var targetDataRoot = DatabasePathResolver.GetDataRootPath(appBase, localAppData);
        var targetSettingsPath = DatabasePathResolver.GetSettingsFilePath(targetDataRoot);
        Assert.True(File.Exists(targetSettingsPath));

        var migratedSettings = new SettingsService(targetSettingsPath);
        Assert.Equal(Path.GetFullPath(externalDbPath), migratedSettings.GetDatabasePath(), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(@"Z:\NetworkBackups", migratedSettings.GetSecondaryBackupFolder());
        Assert.Equal(20, migratedSettings.GetBackupCount());

        // Original legacy settings.json untouched
        Assert.True(File.Exists(legacySettingsPath));
    }

    [Fact]
    public void LegacyMigration_LockedSupportingFileAfterDbMove_SucceedsAndSurfacesArabicWarning()
    {
        var (appBase, localAppData) = CreateIsolatedRoots("locked_supporting_file");
        var legacyDbPath = Path.Combine(appBase, DatabasePathResolver.DefaultDatabaseFileName);
        CreateTestSqliteDatabase(legacyDbPath, "valid_row");

        var legacyAttDir = Path.Combine(appBase, "Attachments", "Case_7");
        Directory.CreateDirectory(legacyAttDir);
        var lockedFile = Path.Combine(legacyAttDir, "locked.bin");
        File.WriteAllText(lockedFile, "locked-content");

        LegacyDataMigrationResult result;
        using (new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            result = LegacyDataMigrationService.MigrateIfNeeded(appBase, localAppData);
        }

        Assert.True(result.Succeeded);
        Assert.True(result.DidMigrate);
        Assert.True(result.DatabaseCopied);
        Assert.NotEmpty(result.Warnings);
        Assert.NotNull(result.UserSummaryMessage);
        Assert.Contains("تنبيه", result.UserSummaryMessage);
        Assert.Contains("locked.bin", result.UserSummaryMessage);

        var targetDbPath = DatabasePathResolver.GetDefaultDatabasePath(
            DatabasePathResolver.GetDataRootPath(appBase, localAppData));
        Assert.Equal(new[] { "valid_row" }, ReadSampleItems(targetDbPath));
    }

    #endregion

    #region 3. End-to-End Services Against Resolved Data Root (FileManager, Backup, Logging, Settings, Validator)

    [Fact]
    public async Task CoreServices_OperateCleanlyAgainstResolvedStandardDataRoot_IncludingMigratedAttachments()
    {
        var (appBase, localAppData) = CreateIsolatedRoots("services_end_to_end");

        // Seed legacy DB & attachment in AppBase, then migrate to Standard Mode DataRoot
        var legacyDbPath = Path.Combine(appBase, DatabasePathResolver.DefaultDatabaseFileName);
        CreateTestSqliteDatabase(legacyDbPath, "migrated_case_data");

        var legacyCaseDir = Path.Combine(appBase, "Attachments", "Case_42");
        Directory.CreateDirectory(legacyCaseDir);
        var legacyAbsoluteAttachment = Path.Combine(legacyCaseDir, "scan.pdf");
        File.WriteAllText(legacyAbsoluteAttachment, "legacy-scan-content");
        File.SetAttributes(legacyAbsoluteAttachment, FileAttributes.ReadOnly);

        var migrationResult = LegacyDataMigrationService.MigrateIfNeeded(appBase, localAppData);
        Assert.True(migrationResult.Succeeded);
        Assert.True(migrationResult.DidMigrate);

        using var pathScope = DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);

        var dataRoot = DatabasePathResolver.DataRootPath;
        DatabasePathResolver.EnsureDataDirectoriesExist(dataRoot);

        // 1. StartupEnvironmentValidator validates DataRoot cleanly without requiring write access to AppBase
        var envCheck = StartupEnvironmentValidator.Validate(
            baseDirectory: dataRoot,
            configuredDatabasePath: DatabasePathResolver.DefaultDatabaseFileName,
            configuredAttachmentsFolder: string.Empty,
            configuredBackupsDirectory: DatabasePathResolver.DefaultBackupsFolderName);
        Assert.True(envCheck.IsSuccess, envCheck.FormattedArabicMessage);

        // 2. LoggingService & SettingsService default cleanly to DataRoot
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var logger = new LoggingService();
        Assert.Equal(DatabasePathResolver.LogsPath, logger.LogDirectory, StringComparer.OrdinalIgnoreCase);
        logger.LogInformation("Sprint 27B test entry");
        Assert.True(File.Exists(logger.GetCurrentLogFilePath()));

        var settings = new SettingsService(session, logger);
        Assert.Equal(DatabasePathResolver.SettingsFilePath, settings.SettingsFilePath, StringComparer.OrdinalIgnoreCase);
        settings.SetBackupCount(12);
        Assert.True(File.Exists(DatabasePathResolver.SettingsFilePath));
        Assert.False(File.Exists(Path.Combine(appBase, DatabasePathResolver.DefaultSettingsFileName)));

        // 3. FileManagerService resolves both relative and legacy-absolute paths to the migrated copy in DataRoot\Attachments
        var fileManager = new FileManagerService(settings, session);
        Assert.Equal(DatabasePathResolver.AttachmentsPath, fileManager.GetManagedAttachmentsBasePath(), StringComparer.OrdinalIgnoreCase);

        var expectedMigratedAttachment = Path.Combine(DatabasePathResolver.AttachmentsPath, "Case_42", "scan.pdf");
        Assert.Equal(expectedMigratedAttachment, fileManager.ResolveAttachmentPath("Case_42/scan.pdf"), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(expectedMigratedAttachment, fileManager.ResolveAttachmentPath(legacyAbsoluteAttachment), StringComparer.OrdinalIgnoreCase);
        Assert.True(fileManager.IsManagedAttachmentPath("Case_42/scan.pdf"));
        Assert.True(fileManager.IsManagedAttachmentPath(legacyAbsoluteAttachment));

        // Copy a brand new attachment and confirm it lands under DataRoot\Attachments (NOT appBase)
        var externalUpload = Path.Combine(_tempRoot, "upload_new.txt");
        File.WriteAllText(externalUpload, "new-upload-data");
        var copiedNewPath = fileManager.CopyFileToCaseFolder(externalUpload, caseId: 42);
        Assert.StartsWith(DatabasePathResolver.AttachmentsPath + Path.DirectorySeparatorChar, copiedNewPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Case_42/upload_new.txt", fileManager.ToStoredManagedPath(copiedNewPath));

        // 4. BackupService operates strictly against DataRoot\Backups and DataRoot\CustomerIssues.db
        var backupService = new BackupService(session, settings, logger, contextFactory: null, fileManagerService: fileManager);
        Assert.Equal(DatabasePathResolver.BackupsPath, backupService.GetBackupDirectory(), StringComparer.OrdinalIgnoreCase);

        await backupService.CreateBackupAsync();
        var backups = backupService.GetAvailableBackups();
        Assert.Single(backups);
        Assert.StartsWith(DatabasePathResolver.BackupsPath + Path.DirectorySeparatorChar, backups[0].FullPath, StringComparison.OrdinalIgnoreCase);

        // Zero backup files created in AppBase
        Assert.False(Directory.Exists(Path.Combine(appBase, DatabasePathResolver.DefaultBackupsFolderName)));
        Assert.False(Directory.Exists(Path.Combine(appBase, DatabasePathResolver.DefaultLogsFolderName)));
    }

    #endregion
}
