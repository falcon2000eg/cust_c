using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint28ABackupSafetyAndLockoutTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint28ABackupSafetyAndLockoutTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"Sprint28ATests_{Guid.NewGuid():N}");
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

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset startUtc) => _utcNow = startUtc;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public TestDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
                .Options;
        }

        public AppDbContext CreateDbContext() => new AppDbContext(_options);
        public Task<AppDbContext> CreateDbContextAsync() => Task.FromResult(CreateDbContext());
    }

    private sealed class CapturingLogger : ILoggingService
    {
        public List<string> Warnings { get; } = new();
        public List<string> Errors { get; } = new();
        public List<string> Infos { get; } = new();

        public string LogDirectory => string.Empty;
        public string GetCurrentLogFilePath() => string.Empty;
        public int CleanupOldLogs(int retentionDays = LoggingService.DefaultRetentionDays) => 0;
        public void LogDebug(string message) => Infos.Add(message);
        public void LogInformation(string message) => Infos.Add(message);
        public void LogWarning(string message) => Warnings.Add(message);
        public void LogError(string message, Exception? exception = null) => Errors.Add($"{message} | {exception}");
        public void LogCritical(string message, Exception? exception = null) => Errors.Add($"CRITICAL: {message} | {exception}");
        public void Log(LogLevel level, string message, Exception? exception = null)
        {
            if (level is LogLevel.Error or LogLevel.Critical) Errors.Add($"{message} | {exception}");
            else if (level == LogLevel.Warning) Warnings.Add(message);
            else Infos.Add(message);
        }
    }

    private static Employee CreateAdminUser() => new()
    {
        Id = 1,
        Name = "مدير النظام",
        PerformanceNumber = "1",
        IsActive = true,
        Role = EmployeeRoles.Admin
    };

    private static Employee CreateEmployeeUser(int id = 2) => new()
    {
        Id = id,
        Name = "موظف تجريبي",
        PerformanceNumber = $"EMP-{id}",
        IsActive = true,
        Role = EmployeeRoles.Employee
    };

    private async Task<(string Root, string DbPath, string BackupDir, string AttachmentsDir, TestDbContextFactory Factory, CurrentUserSession Session, SettingsService Settings, BackupService BackupService, CaseService CaseService, FileManagerService FileManager, CapturingLogger Logger)>
        CreateEnvironmentAsync(string name, TimeProvider? timeProvider = null)
    {
        var root = Path.Combine(_tempRoot, name);
        var dbPath = Path.Combine(root, "CustomerIssues.db");
        var backupDir = Path.Combine(root, "Backups");
        var attachmentsDir = Path.Combine(root, "Attachments");
        var settingsPath = Path.Combine(root, "settings.json");

        Directory.CreateDirectory(root);
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(attachmentsDir);

        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var logger = new CapturingLogger();
        var settings = new SettingsService(settingsPath, session, logger, timeProvider);
        var factory = new TestDbContextFactory(dbPath);
        var fileManager = new FileManagerService(attachmentsDir, session);
        var backupService = new BackupService(
            dbPath,
            backupDir,
            loggingService: logger,
            currentUserSession: session,
            settingsService: settings,
            contextFactory: factory,
            fileManagerService: fileManager,
            attachmentsDirectory: attachmentsDir,
            timeProvider: timeProvider);

        var migrationService = new DatabaseMigrationService(backupService, factory, logger);
        await migrationService.InitializeDatabaseAsync(backupDir);
        SqliteConnection.ClearAllPools();

        var caseService = new CaseService(factory, fileManager, session);
        return (root, dbPath, backupDir, attachmentsDir, factory, session, settings, backupService, caseService, fileManager, logger);
    }

    #region 1. Atomic Backup Writes, Failure & Cancellation Safety

    [Fact]
    public async Task AtomicDbBackup_FailureCleansUpTmpAndPreservesLastValidBackupIntact()
    {
        var (_, dbPath, backupDir, _, _, _, _, backupService, caseService, _, _) =
            await CreateEnvironmentAsync("atomic_db_failure");

        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل النسخة السليمة الأولى",
            SubscriberNumber = "01/02/03/04/05/06/07",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        // Create a valid baseline backup
        await backupService.CreateBackupAsync();
        var validBackupPath = Directory.GetFiles(backupDir, "backup_*.db").Single();
        var validBackupShaBefore = BackupService.ComputeFileSha256(validBackupPath);

        // Corrupt a copy of DB as source and attempt atomic backup into the SAME backupDir
        var brokenSourceDb = Path.Combine(_tempRoot, "broken_source.db");
        await File.WriteAllTextAsync(brokenSourceDb, "NOT-A-VALID-SQLITE-DATABASE");
        var failingBackupService = new BackupService(brokenSourceDb, backupDir);

        await Assert.ThrowsAsync<SqliteException>(() => failingBackupService.CreateAutomaticBackupAsync());

        // Zero .tmp or sidecar artifacts left behind, and prior valid backup is bit-for-bit untouched
        Assert.Empty(Directory.GetFiles(backupDir, "*.tmp*"));
        var remainingBackups = Directory.GetFiles(backupDir, "backup_*.db");
        Assert.Single(remainingBackups);
        Assert.Equal(validBackupPath, remainingBackups[0]);
        Assert.Equal(validBackupShaBefore, BackupService.ComputeFileSha256(validBackupPath));
    }

    [Fact]
    public async Task FullZipBackup_EstimateProgressCancellationAndSecretExclusion_WorkSafely()
    {
        var (root, _, backupDir, attachmentsDir, _, _, _, backupService, caseService, fileManager, _) =
            await CreateEnvironmentAsync("full_zip_ux_and_secrets");

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل فحص النسخة الكاملة",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        // Add legitimate attachment
        var docSeed = Path.Combine(root, "invoice.pdf");
        await File.WriteAllBytesAsync(docSeed, new byte[64 * 1024]);
        var copiedDoc = fileManager.CopyFileToCaseFolder(docSeed, createdCase.Id);
        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = "invoice.pdf",
            FilePath = copiedDoc,
            FileSize = new FileInfo(copiedDoc).Length,
            UploadedById = 1
        }, 1, isCopiedToCaseFolder: true);

        // Plant sensitive / unintended files inside Attachments/ to verify secret exclusion
        await File.WriteAllTextAsync(Path.Combine(attachmentsDir, "settings.json"), "{\"secret\":true}");
        await File.WriteAllTextAsync(Path.Combine(attachmentsDir, ".env"), "API_KEY=SUPER_SECRET");
        await File.WriteAllTextAsync(Path.Combine(attachmentsDir, "private.key"), "PRIVATE-KEY-DATA");
        await File.WriteAllTextAsync(Path.Combine(attachmentsDir, "portable.mode"), "");

        // 1. Pre-flight estimate counts ONLY eligible attachment and excludes sensitive files
        var estimate = await backupService.EstimateFullBackupAsync();
        Assert.True(estimate.DatabaseSizeBytes > 0);
        Assert.Equal(1, estimate.AttachmentFileCount);
        Assert.Equal(64 * 1024, estimate.AttachmentsTotalSizeBytes);
        Assert.Equal(estimate.DatabaseSizeBytes + estimate.AttachmentsTotalSizeBytes, estimate.TotalEstimatedSizeBytes);
        Assert.Equal(4, estimate.ExcludedFilesCount);

        // 2. Run Full ZIP backup with progress reporting
        var reportedStages = new List<FullBackupProgressInfo>();
        var progress = new Progress<FullBackupProgressInfo>(info =>
        {
            lock (reportedStages)
            {
                reportedStages.Add(info);
            }
        });

        var fullResult = await backupService.CreateFullBackupAsync(destinationZipPath: null, progress, CancellationToken.None);
        Assert.True(File.Exists(fullResult.ZipFilePath));
        Assert.Equal(1, fullResult.AttachmentCount);
        Assert.Empty(Directory.GetFiles(backupDir, "*.tmp*"));

        // Verify ZIP contains ONLY manifest.json, database/*.db, and legitimate attachment (ZERO secrets/settings/logs)
        using (var archive = ZipFile.OpenRead(fullResult.ZipFilePath))
        {
            var entryNames = archive.Entries.Select(e => e.FullName).ToList();
            Assert.Contains("manifest.json", entryNames);
            Assert.Contains(entryNames, n => n.StartsWith("database/", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(entryNames, n => n.EndsWith("invoice.pdf", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(entryNames, n => n.Contains("settings.json", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(entryNames, n => n.Contains(".env", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(entryNames, n => n.EndsWith(".key", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(entryNames, n => n.Contains("portable.mode", StringComparison.OrdinalIgnoreCase));
        }

        var existingZipSha = BackupService.ComputeFileSha256(fullResult.ZipFilePath);

        // 3. Cancelled full backup deletes .tmp and staging directory and leaves prior valid ZIP untouched
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            backupService.CreateFullBackupAsync(destinationZipPath: null, progress: null, cts.Token));

        Assert.Empty(Directory.GetFiles(backupDir, "*.tmp*"));
        Assert.Empty(Directory.GetDirectories(backupDir, ".full_backup_stage_*"));
        Assert.Single(Directory.GetFiles(backupDir, "full_backup_*.zip"));
        Assert.Equal(existingZipSha, BackupService.ComputeFileSha256(fullResult.ZipFilePath));
    }

    #endregion

    #region 2. Exit Change Detection

    [Fact]
    public async Task ExitBackup_SkipsWhenNoDatabaseChanges_AndCreatesVerifiedBackupAfterWalOrRollbackWrites()
    {
        var (_, dbPath, backupDir, _, factory, _, _, backupService, caseService, _, _) =
            await CreateEnvironmentAsync("exit_change_detection");

        // Switch DB to WAL mode to test WAL-safe change detection
        await using (var walCtx = factory.CreateDbContext())
        {
            await walCtx.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
            await walCtx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        // Initially no backup exists -> changed = true
        Assert.True(backupService.HasDatabaseChangedSinceLastBackup());

        // Take verified startup backup -> records fingerprint
        var startupRes = await backupService.CreateStartupBackupIfNeededAsync();
        Assert.True(startupRes.Created);
        Assert.False(backupService.HasDatabaseChangedSinceLastBackup());

        // Read-only queries (cases + statistics) MUST NOT dirty the database
        _ = await caseService.GetAllCasesAsync();
        _ = await caseService.GetCaseStatisticsAsync();
        Assert.False(backupService.HasDatabaseChangedSinceLastBackup());

        // Exit backup on clean session MUST skip
        var skippedExit = await backupService.CreateExitBackupIfChangedAsync();
        Assert.True(skippedExit.Skipped);
        Assert.False(skippedExit.Created);
        Assert.Single(Directory.GetFiles(backupDir, "backup_*.db"));

        // Now write a new case (in WAL mode!) -> MUST detect change
        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل تعديل قبل الإغلاق",
            SubscriberNumber = "01/02/03/04/05/06/07",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        Assert.True(backupService.HasDatabaseChangedSinceLastBackup());

        // Exit backup MUST run, verify integrity, commit, and reset change state
        var progressMessages = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var createdExit = await backupService.CreateExitBackupIfChangedAsync(
            new SynchronousProgress<string>(msg => progressMessages.Enqueue(msg)));

        Assert.True(createdExit.Created);
        Assert.NotNull(createdExit.BackupFilePath);
        Assert.True(File.Exists(createdExit.BackupFilePath));
        Assert.Equal(2, Directory.GetFiles(backupDir, "backup_*.db").Length);

        var validation = await backupService.ValidateBackupFileAsync(createdExit.BackupFilePath!);
        Assert.True(validation.IsValid, validation.ErrorMessage);

        // Immediately after exit backup, no further changes -> next check skips
        Assert.False(backupService.HasDatabaseChangedSinceLastBackup());
    }

    #endregion

    #region 3. Age-Based Retention (30d Daily / 8w Weekly) & 6-Hour Validated Startup Skip

    [Fact]
    public async Task StartupBackup_SkipsWhenValidVerifiedBackupUnder6Hours_DoesNotTrustCorruptFile_AndPreservesFingerprint()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 31, 8, 0, 0, TimeSpan.Zero));
        var (_, _, backupDir, _, _, _, settings, backupService, caseService, _, _) =
            await CreateEnvironmentAsync("startup_6h_skip", fakeTime);

        // 1. First startup creates a verified backup at 08:00
        var first = await backupService.CreateStartupBackupIfNeededAsync();
        Assert.True(first.Created);
        var firstBackupPath = first.BackupFilePath!;
        File.SetCreationTimeUtc(firstBackupPath, fakeTime.GetUtcNow().UtcDateTime);
        File.SetLastWriteTimeUtc(firstBackupPath, fakeTime.GetUtcNow().UtcDateTime);
        var fingerprintAfterFirst = settings.GetLastVerifiedBackupDbFingerprint();
        Assert.False(string.IsNullOrWhiteSpace(fingerprintAfterFirst));

        // 2. Make a DB edit at 10:00, then simulate restart at 11:00 (3h < 6h):
        //    Startup backup MUST skip, AND MUST NOT overwrite LastVerifiedBackupDbFingerprint (Guardrail #2)
        fakeTime.Advance(TimeSpan.FromHours(2));
        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل بعد النسخة الصباحية",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        fakeTime.Advance(TimeSpan.FromHours(1));
        var second = await backupService.CreateStartupBackupIfNeededAsync();
        Assert.True(second.Skipped);
        Assert.False(second.Created);
        Assert.Equal(Path.GetFullPath(firstBackupPath), second.VerifiedExistingBackupPath);
        Assert.Equal(fingerprintAfterFirst, settings.GetLastVerifiedBackupDbFingerprint());
        Assert.True(backupService.HasDatabaseChangedSinceLastBackup()); // Exit WILL still capture the 10:00 edit!

        // 3. Advance past 6 hours (to 14:30 -> 6.5h > 6h):
        //    Place a CORRUPTED fake backup file stamped 14:00 (30m ago).
        //    Startup MUST NOT trust file existence — it must validate, reject the corrupt file, and create a fresh valid backup!
        fakeTime.Advance(TimeSpan.FromHours(3.5));
        var corruptRecentPath = Path.Combine(backupDir, "backup_2026-12-31_14-00-00.db");
        await File.WriteAllTextAsync(corruptRecentPath, "CORRUPTED-NOT-SQLITE-CONTENT-PADDING-PADDING-PADDING-PADDING-PADDING-PADDING-PADDING-PADDING");
        var corruptTime = fakeTime.GetUtcNow().UtcDateTime.AddMinutes(-30);
        File.SetCreationTimeUtc(corruptRecentPath, corruptTime);
        File.SetLastWriteTimeUtc(corruptRecentPath, corruptTime);

        var third = await backupService.CreateStartupBackupIfNeededAsync();
        Assert.True(third.Created);
        Assert.False(third.Skipped);
        Assert.NotNull(third.BackupFilePath);
        Assert.NotEqual(Path.GetFullPath(corruptRecentPath), Path.GetFullPath(third.BackupFilePath!));

        var thirdValidation = await backupService.ValidateBackupFileAsync(third.BackupFilePath!);
        Assert.True(thirdValidation.IsValid, thirdValidation.ErrorMessage);
    }

    [Fact]
    public void AgeBasedRetention_Default30DaysDailyAnd8WeeksWeekly_SeparatesDbAndZipPoolsAndNeverPrunesToZero()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero));
        var root = Path.Combine(_tempRoot, "retention_30d_8w");
        var dbPath = Path.Combine(root, "CustomerIssues.db");
        var backupDir = Path.Combine(root, "Backups");
        var settingsPath = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(backupDir);

        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());
        var settings = new SettingsService(settingsPath, session, timeProvider: fakeTime);

        // Verify new policy defaults: 30d daily + 8w weekly
        Assert.Equal(30, settings.GetBackupRetention());
        Assert.Equal(8, settings.GetWeeklyBackupRetentionWeeks());

        var nowUtc = fakeTime.GetUtcNow().UtcDateTime;

        // Daily tier (within 30 days)
        var day5 = Path.Combine(backupDir, "backup_day5.db");
        var day25 = Path.Combine(backupDir, "backup_day25.db");
        File.WriteAllText(day5, "d5");
        File.WriteAllText(day25, "d25");
        File.SetCreationTimeUtc(day5, nowUtc.AddDays(-5));
        File.SetCreationTimeUtc(day25, nowUtc.AddDays(-25));

        // Weekly tier (between 31 and 56 days = 8 weeks): 2 backups in same ISO week (~42 days ago) -> keep newer, drop older
        var weekAnchor = nowUtc.Date.AddDays(-42);
        while (weekAnchor.DayOfWeek != DayOfWeek.Wednesday)
        {
            weekAnchor = weekAnchor.AddDays(-1);
        }
        var week6Keep = Path.Combine(backupDir, "backup_week6_keep.db");
        var week6Drop = Path.Combine(backupDir, "backup_week6_drop.db");
        File.WriteAllText(week6Keep, "w6k");
        File.WriteAllText(week6Drop, "w6d");
        File.SetCreationTimeUtc(week6Keep, weekAnchor.AddHours(15));
        File.SetCreationTimeUtc(week6Drop, weekAnchor.AddHours(3));

        // Expired beyond 8 weeks (70 days ago) -> pruned
        var expiredBeyond8Weeks = Path.Combine(backupDir, "backup_day70.db");
        File.WriteAllText(expiredBeyond8Weeks, "d70");
        File.SetCreationTimeUtc(expiredBeyond8Weeks, nowUtc.AddDays(-70));

        // Separate Full ZIP pool: a single 90-day-old full backup MUST survive (never pruned to 0 and never wiped by DB-only pool)
        var soleFullZip = Path.Combine(backupDir, "full_backup_old_sole.zip");
        File.WriteAllText(soleFullZip, "zip-placeholder");
        File.SetCreationTimeUtc(soleFullZip, nowUtc.AddDays(-90));

        // Safety backup (180 days ago) -> MUST ALWAYS survive
        var safetyBackup = Path.Combine(backupDir, "pre_migration_old.db");
        File.WriteAllText(safetyBackup, "safety");
        File.SetCreationTimeUtc(safetyBackup, nowUtc.AddDays(-180));

        var backupService = new BackupService(
            dbPath,
            backupDir,
            currentUserSession: session,
            settingsService: settings,
            timeProvider: fakeTime);

        backupService.CleanupOldBackups();

        Assert.True(File.Exists(day5));
        Assert.True(File.Exists(day25));
        Assert.True(File.Exists(week6Keep));
        Assert.False(File.Exists(week6Drop));
        Assert.False(File.Exists(expiredBeyond8Weeks));
        Assert.True(File.Exists(soleFullZip));
        Assert.True(File.Exists(safetyBackup));
    }

    [Fact]
    public void SettingsService_PreservesExistingUserWeeklyRetentionOnUpgrade_AndAppliesDefault8OnFreshAndReset()
    {
        var dir = Path.Combine(_tempRoot, "settings_upgrade_compat");
        Directory.CreateDirectory(dir);
        var settingsPath = Path.Combine(dir, "settings.json");

        // Simulate existing v1.0.0 user settings.json with WeeklyBackupRetentionWeeks = 12
        File.WriteAllText(settingsPath, """
            {
              "AttachmentManagementMode": "CopyToFolder",
              "AutoBackup": true,
              "BackupCount": 10,
              "BackupRetention": 30,
              "WeeklyBackupRetentionWeeks": 12,
              "DatabasePath": "CustomerIssues.db"
            }
            """);

        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var upgraded = new SettingsService(settingsPath, session);
        Assert.Equal(12, upgraded.GetWeeklyBackupRetentionWeeks());
        Assert.True(upgraded.ValidateSettings());

        // Reset applies new default of 8 weeks
        upgraded.ResetToDefaults();
        Assert.Equal(8, upgraded.GetWeeklyBackupRetentionWeeks());

        // Brand-new settings file defaults to 8 weeks
        var fresh = new SettingsService(Path.Combine(dir, "fresh_settings.json"), session);
        Assert.Equal(8, fresh.GetWeeklyBackupRetentionWeeks());
    }

    #endregion

    #region 4. Secondary External Backup Path & 7-Day Reminder

    [Fact]
    public async Task SecondaryExternalBackup_VerifiesCopy_SurvivesDisconnectedPath_AndShows7DayReminder()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
        var (root, _, backupDir, _, _, _, settings, backupService, _, _, logger) =
            await CreateEnvironmentAsync("secondary_7day_reminder", fakeTime);

        // When no secondary path is configured -> reminder is NEVER active
        await backupService.CreateBackupAsync();
        var statusNoExternal = backupService.GetBackupHealthStatus();
        Assert.False(statusNoExternal.SecondaryFolderConfigured);
        Assert.False(statusNoExternal.IsSecondaryStale);
        Assert.Null(statusNoExternal.ExternalBackupReminderMessage);

        // Configure reachable external path and run backup -> verified copy lands cleanly, no reminder
        var externalDir = Path.Combine(root, "UsbDriveBackups");
        settings.SetSecondaryBackupFolder(externalDir);

        await backupService.CreateBackupAsync();
        var externalFiles = Directory.GetFiles(externalDir, "backup_*.db");
        Assert.Single(externalFiles);
        Assert.Empty(Directory.GetFiles(externalDir, "*.tmp*"));

        var healthyStatus = backupService.GetBackupHealthStatus();
        Assert.True(healthyStatus.SecondaryFolderConfigured);
        Assert.False(healthyStatus.IsSecondaryStale);
        Assert.Null(healthyStatus.ExternalBackupReminderMessage);

        // Advance 6 days (still <= 7 days) -> no external reminder yet
        fakeTime.Advance(TimeSpan.FromDays(6));
        var day6Status = backupService.GetBackupHealthStatus();
        Assert.False(day6Status.IsSecondaryStale);

        // Advance 2 more days (8 days > 7 days) -> gentle formal Arabic reminder activates!
        fakeTime.Advance(TimeSpan.FromDays(2));
        var day8Status = backupService.GetBackupHealthStatus();
        Assert.True(day8Status.IsSecondaryStale);
        Assert.Equal(8, day8Status.DaysSinceLastSecondaryBackup);
        Assert.False(string.IsNullOrWhiteSpace(day8Status.ExternalBackupReminderMessage));
        Assert.Contains("8", day8Status.ExternalBackupReminderMessage);

        // Simulate disconnected/blocked external drive: primary backup MUST STILL SUCCEED and warn non-fatally
        var blockedExternal = Path.Combine(root, "unplugged_marker_file");
        await File.WriteAllTextAsync(blockedExternal, "cannot-create-directory-here");
        settings.SetSecondaryBackupFolder(blockedExternal);

        var localCountBefore = Directory.GetFiles(backupDir, "backup_*.db").Length;
        await backupService.CreateBackupAsync(); // Must NOT throw!
        Assert.Equal(localCountBefore + 1, Directory.GetFiles(backupDir, "backup_*.db").Length);
        Assert.Contains(logger.Warnings, w => w.Contains("المسار الخارجي", StringComparison.Ordinal));

        var disconnectedStatus = backupService.GetBackupHealthStatus();
        Assert.True(disconnectedStatus.HasSecondaryFailure);
        Assert.False(disconnectedStatus.HasPrimaryFailure);

        // Reconnect valid external path & run backup -> reminder clears immediately
        settings.SetSecondaryBackupFolder(externalDir);
        await backupService.CreateBackupAsync();
        var recoveredStatus = backupService.GetBackupHealthStatus();
        Assert.False(recoveredStatus.IsSecondaryStale);
        Assert.False(recoveredStatus.HasSecondaryFailure);
        Assert.Null(recoveredStatus.ExternalBackupReminderMessage);
    }

    #endregion

    #region 5. Automatic Startup Log Rotation (30d / 60d & Locked File Safety)

    [Fact]
    public void LogRotation_Prunes30DayOperationalAnd60DayExtendedLogs_AndSkipsLockedFilesWithoutCrashing()
    {
        var logsDir = Path.Combine(_tempRoot, "Logs_Rotation");
        Directory.CreateDirectory(logsDir);

        var now = new DateTime(2026, 12, 31, 10, 0, 0);

        var expiredAppLog = Path.Combine(logsDir, "app-2026-11-15.log");       // 46 days old -> delete (>30d)
        var lockedExpiredAppLog = Path.Combine(logsDir, "app-2026-11-10.log"); // 51 days old, LOCKED -> skip safely
        var recentAppLog = Path.Combine(logsDir, "app-2026-12-20.log");        // 11 days old -> keep (<=30d)
        var keptCrashLog = Path.Combine(logsDir, "crash-2026-11-15.log");      // 46 days old -> keep (<=60d extended)
        var expiredCrashLog = Path.Combine(logsDir, "crash-2026-10-01.log");   // 91 days old -> delete (>60d extended)
        var nonLogFile = Path.Combine(logsDir, "readme.txt");                  // non-.log -> never touch

        File.WriteAllText(expiredAppLog, "expired app");
        File.WriteAllText(lockedExpiredAppLog, "locked expired app");
        File.WriteAllText(recentAppLog, "recent app");
        File.WriteAllText(keptCrashLog, "recent crash");
        File.WriteAllText(expiredCrashLog, "old crash");
        File.WriteAllText(nonLogFile, "keep me");

        File.SetLastWriteTimeUtc(keptCrashLog, now.ToUniversalTime().AddDays(-46));
        File.SetLastWriteTimeUtc(expiredCrashLog, now.ToUniversalTime().AddDays(-91));

        // Hold an exclusive lock on lockedExpiredAppLog while startup rotation runs
        using (new FileStream(lockedExpiredAppLog, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var logger = new LoggingService(logsDir, retentionDays: 30, nowProvider: () => now, extendedRetentionDays: 60);
            Assert.Equal(2, logger.StartupRotatedLogFilesCount);
        }

        Assert.False(File.Exists(expiredAppLog));
        Assert.False(File.Exists(expiredCrashLog));
        Assert.True(File.Exists(lockedExpiredAppLog)); // Skipped safely while locked
        Assert.True(File.Exists(recentAppLog));
        Assert.True(File.Exists(keptCrashLog));
        Assert.True(File.Exists(nonLogFile));
    }

    #endregion

    #region 6. Persistent Login Lockout in SQLite (Restart Survival, UTC, Concurrency, RBAC & Audit)

    [Fact]
    public async Task PersistentLoginLockout_SurvivesFreshDbContextRestart_NormalizesUtc_AndSerializesConcurrentAttempts()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 31, 9, 0, 0, TimeSpan.Zero));
        var (_, dbPath, _, _, factory, session, _, _, _, _, logger) =
            await CreateEnvironmentAsync("persistent_lockout_restart", fakeTime);

        var hasher = new Pbkdf2PasswordHasher(iterations: 10_000);
        var auth1 = new AuthService(factory, hasher, session, fakeTime, logger);
        var empService = new EmployeeService(factory, session, hasher, logger);

        const string adminPass = "AdminSec#28A1";
        const string empPass = "EmpPass#28A2";
        const string wrongPass = "WrongPass#999";

        var admin = await auth1.CompleteInitialAdminSetupAsync(1, null, null, null, adminPass);
        session.SetCurrentUser(admin);

        var emp = await empService.CreateEmployeeAsync(new Employee
        {
            Name = "سارة محمد",
            PerformanceNumber = "EMP-28A-1",
            IsActive = true,
            Role = EmployeeRoles.Employee
        }, empPass);

        session.Clear();
        await auth1.ChangeOwnPasswordAsync(emp.Id, empPass, empPass);

        // Concurrent wrong attempts (4 simultaneous failures) must serialize cleanly with zero lost increments
        var concurrentTasks = Enumerable.Range(0, 4)
            .Select(_ => Task.Run(() => auth1.AuthenticateAsync(emp.Id, wrongPass)))
            .ToArray();
        var concurrentResults = await Task.WhenAll(concurrentTasks);
        Assert.All(concurrentResults, r => Assert.Equal(AuthStatus.InvalidCredentials, r.Status));

        // 5th wrong attempt triggers 30-second lockout persisted in SQLite
        var lockoutRes = await auth1.AuthenticateAsync(emp.Id, wrongPass);
        Assert.Equal(AuthStatus.LockedOut, lockoutRes.Status);
        Assert.Equal(TimeSpan.FromSeconds(30), lockoutRes.LockoutRemaining);

        // Verify persisted SQLite columns + DateTimeKind.Utc normalization via brand-new DbContext
        await using (var verifyCtx = new TestDbContextFactory(dbPath).CreateDbContext())
        {
            var reloaded = await verifyCtx.Employees.AsNoTracking().SingleAsync(e => e.Id == emp.Id);
            Assert.Equal(5, reloaded.FailedLoginAttempts);
            Assert.NotNull(reloaded.LockoutEndUtc);
            Assert.Equal(DateTimeKind.Utc, reloaded.LockoutEndUtc!.Value.Kind);
            Assert.Equal(fakeTime.GetUtcNow().UtcDateTime.AddSeconds(30), reloaded.LockoutEndUtc.Value);
        }

        // SIMULATE FULL APP RESTART: brand-new DbContextFactory + brand-new AuthService instance!
        SqliteConnection.ClearAllPools();
        var restartedFactory = new TestDbContextFactory(dbPath);
        var restartedSession = new CurrentUserSession();
        var restartedAuth = new AuthService(restartedFactory, hasher, restartedSession, fakeTime, logger);

        // Advance 10 seconds (20 seconds remaining) -> even CORRECT password MUST stay locked out!
        fakeTime.Advance(TimeSpan.FromSeconds(10));
        var afterRestart = await restartedAuth.AuthenticateAsync(emp.Id, empPass);
        Assert.Equal(AuthStatus.LockedOut, afterRestart.Status);
        Assert.NotNull(afterRestart.LockoutRemaining);
        Assert.InRange(afterRestart.LockoutRemaining!.Value.TotalSeconds, 19.5, 20.5);

        // Advance past expiry (25 more seconds) -> correct password succeeds and resets persisted columns to 0 / null
        fakeTime.Advance(TimeSpan.FromSeconds(25));
        var afterExpiry = await restartedAuth.AuthenticateAsync(emp.Id, empPass);
        Assert.Equal(AuthStatus.Success, afterExpiry.Status);

        await using (var verifyAfterCtx = restartedFactory.CreateDbContext())
        {
            var resetRow = await verifyAfterCtx.Employees.AsNoTracking().SingleAsync(e => e.Id == emp.Id);
            Assert.Equal(0, resetRow.FailedLoginAttempts);
            Assert.Null(resetRow.LockoutEndUtc);
        }
    }

    [Fact]
    public async Task PersistentLoginLockout_AdminUnlockResetReactivationAndRbac_AuditLogsContainZeroSecrets()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 31, 10, 0, 0, TimeSpan.Zero));
        var (_, _, _, _, factory, session, _, _, _, _, logger) =
            await CreateEnvironmentAsync("persistent_lockout_rbac", fakeTime);

        var hasher = new Pbkdf2PasswordHasher(iterations: 10_000);
        var auth = new AuthService(factory, hasher, session, fakeTime, logger);
        var empService = new EmployeeService(factory, session, hasher, logger);

        const string adminPass = "AdminRbac#28A";
        const string emp1Pass = "EmpOne#28A";
        const string emp2Pass = "EmpTwo#28A";
        const string tempResetPass = "TempRst#28A";
        const string wrongPass = "BadAttempt#00";

        var admin = await auth.CompleteInitialAdminSetupAsync(1, null, null, null, adminPass);
        session.SetCurrentUser(admin);

        var emp1 = await empService.CreateEmployeeAsync(new Employee
        {
            Name = "موظف أول",
            PerformanceNumber = "EMP-RBAC-1",
            IsActive = true,
            Role = EmployeeRoles.Employee
        }, emp1Pass);

        var emp2 = await empService.CreateEmployeeAsync(new Employee
        {
            Name = "موظف ثاني",
            PerformanceNumber = "EMP-RBAC-2",
            IsActive = true,
            Role = EmployeeRoles.Employee
        }, emp2Pass);

        session.Clear();
        await auth.ChangeOwnPasswordAsync(emp1.Id, emp1Pass, emp1Pass);
        await auth.ChangeOwnPasswordAsync(emp2.Id, emp2Pass, emp2Pass);

        // Lock out BOTH emp1 and emp2 (and Admin too!)
        for (int i = 0; i < AuthService.MaxFailedAttemptsBeforeLockout; i++)
        {
            await auth.AuthenticateAsync(emp1.Id, wrongPass);
            await auth.AuthenticateAsync(emp2.Id, wrongPass);
            await auth.AuthenticateAsync(admin.Id, wrongPass);
        }

        Assert.Equal(AuthStatus.LockedOut, (await auth.AuthenticateAsync(admin.Id, adminPass)).Status);
        Assert.Equal(AuthStatus.LockedOut, (await auth.AuthenticateAsync(emp1.Id, emp1Pass)).Status);
        Assert.Equal(AuthStatus.LockedOut, (await auth.AuthenticateAsync(emp2.Id, emp2Pass)).Status);

        // Non-admin employee CANNOT call AdminUnlockEmployeeAsync
        session.SetCurrentUser(CreateEmployeeUser(emp1.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => auth.AdminUnlockEmployeeAsync(emp2.Id));

        // Admin explicit unlock clears persisted lockout for emp1 and logs AuditLog
        session.SetCurrentUser(admin);
        await auth.AdminUnlockEmployeeAsync(emp1.Id);
        Assert.Equal(AuthStatus.Success, (await auth.AuthenticateAsync(emp1.Id, emp1Pass)).Status);

        // Normal profile edit on locked emp2 MUST NOT accidentally wipe lockout state
        emp2.Position = "أخصائي خدمة عملاء";
        await empService.UpdateEmployeeAsync(emp2);
        Assert.Equal(AuthStatus.LockedOut, (await auth.AuthenticateAsync(emp2.Id, emp2Pass)).Status);

        // Deactivate emp2 -> login returns InactiveEmployee (never leaks lockout or allows login)
        emp2.IsActive = false;
        await empService.UpdateEmployeeAsync(emp2);
        Assert.Equal(AuthStatus.InactiveEmployee, (await auth.AuthenticateAsync(emp2.Id, emp2Pass)).Status);

        // Re-activate emp2 -> cleanly clears lockout state and allows login immediately!
        emp2.IsActive = true;
        await empService.UpdateEmployeeAsync(emp2);
        Assert.Equal(AuthStatus.Success, (await auth.AuthenticateAsync(emp2.Id, emp2Pass)).Status);

        // Admin password reset on locked admin clears lockout immediately
        await auth.AdminResetPasswordAsync(admin.Id, tempResetPass);
        Assert.Equal(AuthStatus.RequiresPasswordChange, (await auth.AuthenticateAsync(admin.Id, tempResetPass)).Status);

        // Verify AuditLogs recorded unlock + lockout + reactivation with ZERO secrets
        await using var auditCtx = factory.CreateDbContext();
        var logs = await auditCtx.AuditLogs.AsNoTracking().ToListAsync();
        Assert.Contains(logs, l => l.ActionType == "قفل مؤقت لتسجيل الدخول");
        Assert.Contains(logs, l => l.ActionType == "إلغاء قفل تسجيل الدخول");
        Assert.Contains(logs, l => l.ActionType == "تفعيل موظف" && (l.NewValues?.Contains("\"LockoutCleared\":true") ?? false));

        foreach (var log in logs)
        {
            var combined = $"{log.ActionType}\n{log.ActionDescription}\n{log.OldValues}\n{log.NewValues}";
            Assert.DoesNotContain("PBKDF2-SHA256", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PasswordHash", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(adminPass, combined, StringComparison.Ordinal);
            Assert.DoesNotContain(emp1Pass, combined, StringComparison.Ordinal);
            Assert.DoesNotContain(emp2Pass, combined, StringComparison.Ordinal);
            Assert.DoesNotContain(tempResetPass, combined, StringComparison.Ordinal);
            Assert.DoesNotContain(wrongPass, combined, StringComparison.Ordinal);
        }
    }

    #endregion

    #region 7. v1.0.0 Schema -> Migration #17 Upgrade Compatibility (T19)

    [Fact]
    public async Task Migration17_UpgradesV100DatabaseCleanly_PreservingAllTableRowCountsAndIntegrity()
    {
        var root = Path.Combine(_tempRoot, "v100_upgrade_compat");
        var dbPath = Path.Combine(root, "v100_copy.db");
        var backupDir = Path.Combine(root, "Backups");
        Directory.CreateDirectory(root);

        var factory = new TestDbContextFactory(dbPath);

        // 1. Build a genuine v1.0.0 database stopped strictly at Migration #16
        await using (var setupCtx = factory.CreateDbContext())
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync("20261230183955_AddCustomersRegistryAndReplyTracking");
            await setupCtx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        // 2. Seed realistic rows across ALL 8 tables using raw SQL matching exact v1.0.0 schema
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();

        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "Employees" ("Id", "Name", "Position", "PerformanceNumber", "CreatedDate", "IsActive", "Role", "MustChangePassword")
                VALUES (2, 'موظف قديم', 'فني', 'V1-EMP-2', '2026-01-01 09:00:00', 1, 'Employee', 0);

                INSERT INTO "Customers" ("Id", "CustomerName", "SubscriberNumber", "NormalizedSubscriberNumber", "Phone", "Address", "CreatedDate", "CreatedById")
                VALUES (1, 'مشترك الإصدار الأول', '01/09/15/15/01/01/00', '01/09/15/15/01/01/00', '01001234567', 'القاهرة', '2026-02-01 10:00:00', 1);

                INSERT INTO "Cases" ("Id", "CaseNumber", "Title", "CustomerName", "SubscriberNumber", "CustomerId", "Phone", "Address", "CategoryId", "Status", "Priority", "ProblemDescription", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted")
                VALUES
                    (10, '2026-02-0001', 'شكوى اختبار ترقية', 'مشترك الإصدار الأول', '01/09/15/15/01/01/00', 1, '01001234567', 'القاهرة', 1, 'جديدة', 'متوسطة', 'وصف الشكوى', '2026-02-01 10:05:00', 1, 1, 0),
                    (11, '2026-02-0002', 'شكوى محذوفة مؤقتاً', 'مشترك محذوف', '02/03/04/05/06/07/08', NULL, NULL, NULL, 2, 'مغلقة', 'منخفضة', 'وصف محذوف', '2026-02-02 11:00:00', 2, 1, 1);

                INSERT INTO "Correspondences" ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "Sender", "Receiver", "Subject", "MessageContent", "SentDate", "CreatedById", "CreatedDate", "IsDeleted", "RequiresReply")
                VALUES (20, 10, 1, '2026-0001', 'خدمة العملاء', 'الصيانة', 'متابعة', 'محتوى المراسلة', '2026-02-01 12:00:00', 1, '2026-02-01 12:00:00', 0, 1);

                INSERT INTO "Attachments" ("Id", "CaseId", "FileName", "FilePath", "FileType", "FileSize", "UploadDate", "UploadedById")
                VALUES (30, 10, 'meter.pdf', 'Case_10/meter.pdf', '.pdf', 2048, '2026-02-01 12:30:00', 1);

                INSERT INTO "AuditLogs" ("Id", "CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp")
                VALUES
                    (40, 10, 'إنشاء', 'إنشاء شكوى', 1, 'مدير النظام', '2026-02-01 10:05:00'),
                    (41, NULL, 'نظام', 'حدث عام بدون شكوى', 1, 'مدير النظام', '2026-02-01 10:06:00');

                INSERT INTO "SequenceCounters" ("SequenceKey", "Year", "LastValue", "UpdatedAt")
                VALUES
                    ('CASE:2026-02', 2026, 2, '2026-02-02 11:00:00'),
                    ('CORR:2026', 2026, 1, '2026-02-01 12:00:00');
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var tables = new[]
        {
            "Employees", "IssueCategories", "Customers", "Cases",
            "Correspondences", "Attachments", "AuditLogs", "SequenceCounters"
        };

        // 3. Snapshot exact pre-upgrade row counts
        var countsBefore = await ReadAllTableRowCountsAsync(dbPath, tables);

        // 4. Run DatabaseMigrationService (creates pre-migration backup + applies ONLY Migration #17)
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        var migrationResult = await migrationService.InitializeDatabaseAsync(backupDir);

        Assert.False(migrationResult.WasLegacyBootstrapped);
        Assert.True(migrationResult.BackupCreated);
        Assert.True(File.Exists(migrationResult.BackupFilePath));
        Assert.Equal(7, migrationResult.AppliedMigrations.Count);
        Assert.EndsWith("_AddPersistentLoginLockout", migrationResult.AppliedMigrations[0], StringComparison.Ordinal);
        Assert.EndsWith("_AddNormalizedSearchColumnsAndIndexes", migrationResult.AppliedMigrations[1], StringComparison.Ordinal);
        Assert.EndsWith("_AddCaseActionsAndCategorySla", migrationResult.AppliedMigrations[2], StringComparison.Ordinal);
        Assert.EndsWith("_AddV2LookupsAndCaseSubscriberMeterFields", migrationResult.AppliedMigrations[3], StringComparison.Ordinal);
        Assert.EndsWith("_AddCaseMeterFaultsAndReadingErrors", migrationResult.AppliedMigrations[4], StringComparison.Ordinal);
        Assert.EndsWith("_AddCaseTamperingAndSubscriberTransfers", migrationResult.AppliedMigrations[5], StringComparison.Ordinal);
        Assert.EndsWith("_AddCorrespondenceAttachmentLink", migrationResult.AppliedMigrations[6], StringComparison.Ordinal);

        // 5. Verify 1:1 pre/post row counts across all 8 tables, integrity_check == "ok", zero FK violations, zero pending migrations
        var countsAfter = await ReadAllTableRowCountsAsync(dbPath, tables);
        foreach (var table in tables)
        {
            Assert.Equal(countsBefore[table], countsAfter[table]);
        }

        await using (var checkConn = new SqliteConnection(cs))
        {
            await checkConn.OpenAsync();
            await using (var icCmd = checkConn.CreateCommand())
            {
                icCmd.CommandText = "PRAGMA integrity_check;";
                Assert.Equal("ok", Convert.ToString(await icCmd.ExecuteScalarAsync()));
            }
            await using (var fkCmd = checkConn.CreateCommand())
            {
                fkCmd.CommandText = "PRAGMA foreign_key_check;";
                await using var reader = await fkCmd.ExecuteReaderAsync();
                Assert.False(await reader.ReadAsync());
            }
        }

        await using (var verifyCtx = factory.CreateDbContext())
        {
            Assert.Empty(await verifyCtx.Database.GetPendingMigrationsAsync());
            var employees = await verifyCtx.Employees.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
            Assert.Equal(2, employees.Count);
            Assert.All(employees, e =>
            {
                Assert.Equal(0, e.FailedLoginAttempts);
                Assert.Null(e.LockoutEndUtc);
            });
        }
    }

    private static async Task<Dictionary<string, long>> ReadAllTableRowCountsAsync(string dbPath, IEnumerable<string> tables)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();

        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        foreach (var table in tables)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM \"{table}\";";
            counts[table] = Convert.ToInt64(await cmd.ExecuteScalarAsync());
        }

        SqliteConnection.ClearAllPools();
        return counts;
    }

    private sealed class SynchronousProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    #endregion
}
