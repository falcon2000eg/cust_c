using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class StabilizationWaveB1Tests : IDisposable
{
    private readonly string _tempRoot;

    public StabilizationWaveB1Tests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), "CIM_WaveB1_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup
        }
    }

    private sealed class SimpleDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public SimpleDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
                .Options;
        }

        public AppDbContext CreateDbContext() => new AppDbContext(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AppDbContext(_options));
    }

    private static CurrentUserSession CreateAdminSession()
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee
        {
            Id = 1,
            Name = "مدير النظام",
            PerformanceNumber = "1",
            Role = EmployeeRoles.Admin,
            IsActive = true
        });
        return session;
    }

    private static CurrentUserSession CreateEmployeeSession()
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee
        {
            Id = 2,
            Name = "موظف تجريبي",
            PerformanceNumber = "2",
            Role = EmployeeRoles.Employee,
            IsActive = true
        });
        return session;
    }

    #region AUD-009 — CustomAttachmentsFolder Overlap & Cross-Volume Restore Data-Loss Guard

    [Fact]
    public void Aud009_SettingsService_RejectsOverlappingAndDriveRootCustomAttachmentsFolder_AllowsDedicatedSubfolder()
    {
        var root = Path.Combine(_tempRoot, "aud009_settings");
        var appBase = Path.Combine(root, "App");
        var localAppData = Path.Combine(root, "LocalAppData");
        Directory.CreateDirectory(appBase);
        Directory.CreateDirectory(localAppData);

        using var pathScope = DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);
        var dataRoot = DatabasePathResolver.DataRootPath;
        var backupsDir = DatabasePathResolver.BackupsPath;
        var dbDir = Path.Combine(root, "CustomDbDir");
        var customDbPath = Path.Combine(dbDir, "CustomerIssues.db");
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(backupsDir);
        Directory.CreateDirectory(dbDir);

        var session = CreateAdminSession();
        var settings = new SettingsService(DatabasePathResolver.SettingsFilePath, session);
        settings.SetDatabasePath(customDbPath);

        // Unsafe overlapping & drive-root paths MUST be rejected
        var unsafePaths = new[]
        {
            Path.GetPathRoot(dataRoot)!,                  // Drive root (e.g. C:\)
            dataRoot,                                     // Equals DataRootPath
            localAppData,                                 // Ancestor of DataRootPath
            root,                                         // Ancestor of DataRootPath & AppBase & DB dir
            dbDir,                                        // Active DB directory
            backupsDir,                                   // Equals Backups/
            Path.Combine(backupsDir, "SubAttachments"),   // Descendant of Backups/
            appBase                                       // Equals AppBaseDirectory
        };

        foreach (var unsafePath in unsafePaths)
        {
            Assert.Throws<ArgumentException>(() => settings.SetCustomAttachmentsFolder(unsafePath));
        }

        // Legitimate dedicated subdirectory inside DataRootPath MUST be allowed
        var dedicatedInsideDataRoot = Path.Combine(dataRoot, "CustomAttachments");
        settings.SetCustomAttachmentsFolder(dedicatedInsideDataRoot);
        Assert.True(settings.ValidateSettings(), string.Join(" | ", settings.GetValidationErrors()));

        // Legitimate dedicated external directory MUST be allowed
        var dedicatedExternal = Path.Combine(_tempRoot, "ExternalDedicatedAttachments");
        settings.SetCustomAttachmentsFolder(dedicatedExternal);
        Assert.True(settings.ValidateSettings(), string.Join(" | ", settings.GetValidationErrors()));

        // Portable mode dedicated subfolder MUST also be allowed while portable root itself is rejected
        var portableRoot = Path.Combine(_tempRoot, "aud009_portable");
        Directory.CreateDirectory(portableRoot);
        File.WriteAllText(Path.Combine(portableRoot, DatabasePathResolver.PortableModeMarkerFileName), string.Empty);
        using var portableScope = DatabasePathResolver.UseTestPathOverrides(portableRoot, localAppData);
        var portableSettings = new SettingsService(DatabasePathResolver.SettingsFilePath, session);
        Assert.Throws<ArgumentException>(() => portableSettings.SetCustomAttachmentsFolder(portableRoot));
        portableSettings.SetCustomAttachmentsFolder(Path.Combine(portableRoot, "MyCustomAttachments"));
        Assert.True(portableSettings.ValidateSettings(), string.Join(" | ", portableSettings.GetValidationErrors()));
    }

    [Fact]
    public async Task Aud009_FullZipRestore_RejectsOverlappingAttachmentsFolder_AndPreservesDataRootIntact()
    {
        var root = Path.Combine(_tempRoot, "aud009_restore_guard");
        var appBase = Path.Combine(root, "App");
        var localAppData = Path.Combine(root, "LocalAppData");
        Directory.CreateDirectory(appBase);
        Directory.CreateDirectory(localAppData);

        using var pathScope = DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);
        var dataRoot = DatabasePathResolver.DataRootPath;
        var dbPath = DatabasePathResolver.DatabasePath;
        var backupsDir = DatabasePathResolver.BackupsPath;
        var safeAttachmentsDir = DatabasePathResolver.AttachmentsPath;
        Directory.CreateDirectory(dataRoot);
        Directory.CreateDirectory(backupsDir);
        Directory.CreateDirectory(safeAttachmentsDir);

        var session = CreateAdminSession();
        var factory = new SimpleDbContextFactory(dbPath);
        var fileManager = new FileManagerService(safeAttachmentsDir, session);
        var safeBackupService = new BackupService(
            dbPath,
            backupsDir,
            currentUserSession: session,
            contextFactory: factory,
            fileManagerService: fileManager,
            attachmentsDirectory: safeAttachmentsDir);

        var migrationService = new DatabaseMigrationService(safeBackupService, factory);
        await migrationService.InitializeDatabaseAsync(backupsDir);
        SqliteConnection.ClearAllPools();

        var caseService = new CaseService(factory, fileManager, session);
        var created = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل حماية استعادة النسخة",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        // Seed an attachment and settings.json inside DataRootPath
        var seedFile = Path.Combine(root, "doc.txt");
        await File.WriteAllTextAsync(seedFile, "attachment-content");
        fileManager.CopyFileToCaseFolder(seedFile, created.Id);

        var settingsMarkerPath = DatabasePathResolver.SettingsFilePath;
        await File.WriteAllTextAsync(settingsMarkerPath, "{\"Marker\":\"KeepMeIntact\"}");

        // Create a legitimate full ZIP backup first
        var fullZip = await safeBackupService.CreateFullBackupAsync();
        Assert.True(File.Exists(fullZip.ZipFilePath));

        // Now instantiate BackupService misconfigured with attachmentsDirectory == DataRootPath (overlap!)
        var hazardousBackupService = new BackupService(
            dbPath,
            backupsDir,
            currentUserSession: session,
            contextFactory: factory,
            attachmentsDirectory: dataRoot);

        // Restore MUST refuse before touching or deleting DataRootPath, DB, settings.json, or Backups/
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            hazardousBackupService.RestoreBackupAsync(fullZip.ZipFilePath));

        Assert.True(Directory.Exists(dataRoot));
        Assert.True(File.Exists(dbPath));
        Assert.True(File.Exists(settingsMarkerPath));
        Assert.Contains("KeepMeIntact", await File.ReadAllTextAsync(settingsMarkerPath));
        Assert.True(Directory.Exists(backupsDir));
        Assert.True(File.Exists(fullZip.ZipFilePath));

        var remainingCases = await caseService.GetAllCasesAsync();
        Assert.Contains(remainingCases, c => c.Id == created.Id);
    }

    [Fact]
    public async Task Aud009_CrossVolumeDirectoryMoveFallback_CopiesVerifiesDeletesSource_AndCleansUpOnFailure()
    {
        var root = Path.Combine(_tempRoot, "aud009_cross_volume");
        var sourceDir = Path.Combine(root, "src");
        var nestedDir = Path.Combine(sourceDir, "Case_101");
        Directory.CreateDirectory(nestedDir);
        await File.WriteAllTextAsync(Path.Combine(nestedDir, "file1.txt"), "hello-world-1");
        await File.WriteAllTextAsync(Path.Combine(nestedDir, "file2.txt"), "hello-world-2222");

        // 1. Failure mid-copy MUST preserve source intact and clean up partial destination
        var failedDestDir = Path.Combine(root, "dest_failed");
        await Assert.ThrowsAsync<IOException>(() =>
            BackupService.MoveDirectoryAcrossVolumesSafeAsync(
                sourceDir,
                failedDestDir,
                CancellationToken.None,
                beforeFileCopyHook: rel =>
                {
                    if (rel.EndsWith("file2.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        throw new IOException("Simulated disk error mid-copy");
                    }
                }));

        Assert.True(Directory.Exists(sourceDir));
        Assert.True(File.Exists(Path.Combine(nestedDir, "file1.txt")));
        Assert.True(File.Exists(Path.Combine(nestedDir, "file2.txt")));
        Assert.False(Directory.Exists(failedDestDir));

        // 2. Successful copy + verify MUST transfer all files and remove source directory
        var okDestDir = Path.Combine(root, "dest_ok");
        await BackupService.MoveDirectoryAcrossVolumesSafeAsync(sourceDir, okDestDir, CancellationToken.None);

        Assert.False(Directory.Exists(sourceDir));
        Assert.True(Directory.Exists(okDestDir));
        Assert.Equal("hello-world-1", await File.ReadAllTextAsync(Path.Combine(okDestDir, "Case_101", "file1.txt")));
        Assert.Equal("hello-world-2222", await File.ReadAllTextAsync(Path.Combine(okDestDir, "Case_101", "file2.txt")));
    }

    #endregion

    #region AUD-001 — SQLite BackupDatabase Lock Contention (busy_timeout + retry + cancellation)

    [Fact]
    public async Task Aud001_BackupDatabase_SucceedsUnderTransientExclusiveLock_AndHonorsCancellation()
    {
        var root = Path.Combine(_tempRoot, "aud001_lock_contention");
        var dbPath = Path.Combine(root, "CustomerIssues.db");
        var backupDir = Path.Combine(root, "Backups");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(backupDir);

        var session = CreateAdminSession();
        var factory = new SimpleDbContextFactory(dbPath);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, contextFactory: factory);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        SqliteConnection.ClearAllPools();

        // Force rollback journal mode (DELETE) so BEGIN EXCLUSIVE reliably triggers SQLite Error 5 (SQLITE_BUSY)
        // during sqlite3_backup_step on the unpatched BackupDatabase call.
        var lockCs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();

        using (var setupConn = new SqliteConnection(lockCs))
        {
            setupConn.Open();
            using var modeCmd = setupConn.CreateCommand();
            modeCmd.CommandText = "PRAGMA journal_mode=DELETE;";
            modeCmd.ExecuteNonQuery();
        }

        // 1. Hold a transient SQLite EXCLUSIVE lock (~350 ms) while backup starts;
        //    with busy_timeout + bounded exponential backoff retry, backup MUST succeed cleanly.
        using (var lockConn = new SqliteConnection(lockCs))
        {
            lockConn.Open();
            using (var beginCmd = lockConn.CreateCommand())
            {
                beginCmd.CommandText = "BEGIN EXCLUSIVE;";
                beginCmd.ExecuteNonQuery();
            }

            var releaseTask = Task.Run(async () =>
            {
                await Task.Delay(350);
                using var commitCmd = lockConn.CreateCommand();
                commitCmd.CommandText = "COMMIT;";
                commitCmd.ExecuteNonQuery();
            });

            await backupService.CreateBackupAsync();
            await releaseTask;

            var createdBackupPath = Directory.GetFiles(backupDir, "backup_*.db").Single();
            Assert.True(File.Exists(createdBackupPath));
            var validation = await backupService.ValidateBackupFileAsync(createdBackupPath);
            Assert.True(validation.IsValid, validation.ErrorMessage);
        }

        // 2. While an EXCLUSIVE lock is held indefinitely, CancellationToken MUST abort retry backoff promptly.
        using (var heldLockConn = new SqliteConnection(lockCs))
        {
            heldLockConn.Open();
            using (var beginCmd = heldLockConn.CreateCommand())
            {
                beginCmd.CommandText = "BEGIN EXCLUSIVE;";
                beginCmd.ExecuteNonQuery();
            }

            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                    backupService.CreateFullBackupAsync(destinationZipPath: null, progress: null, cancellationToken: cts.Token));
                sw.Stop();
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"Cancellation took too long: {sw.Elapsed}");
            }
            finally
            {
                using var rollbackCmd = heldLockConn.CreateCommand();
                rollbackCmd.CommandText = "ROLLBACK;";
                rollbackCmd.ExecuteNonQuery();
            }
        }
    }

    #endregion

    #region AUD-010 — Atomic CaseService.UpdateCaseAsync Transaction

    [Fact]
    public async Task Aud010_UpdateCaseAsync_RollsBackPartialEditsAndOrphanCustomer_OnFailureAndConcurrencyConflict()
    {
        var root = Path.Combine(_tempRoot, "aud010_atomic_update");
        var dbPath = Path.Combine(root, "CustomerIssues.db");
        var backupDir = Path.Combine(root, "Backups");
        var attachmentsDir = Path.Combine(root, "Attachments");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(attachmentsDir);

        var session = CreateAdminSession();
        var factory = new SimpleDbContextFactory(dbPath);
        var fileManager = new FileManagerService(attachmentsDir, session);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, contextFactory: factory);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        SqliteConnection.ClearAllPools();

        var caseService = new CaseService(factory, fileManager, session);
        var original = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "العميل الأصلي",
            Title = "الموضوع الأصلي",
            SubscriberNumber = "01/01/01/01/01/01/01",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ProblemDescription = "الوصف الأصلي",
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        // Scenario 1: Failure during final SaveChanges (AuditLog insert fails via SQLite trigger).
        // Without a transaction, ResolveOrCreateCustomerForCaseAsync commits both the new Customer
        // AND partial Case edits (CustomerName/Title/SubscriberNumber) before the trigger fires!
        await using (var triggerCtx = factory.CreateDbContext())
        {
            await triggerCtx.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER trg_aud010_fail_audit_insert
                BEFORE INSERT ON AuditLogs
                WHEN NEW.ActionType = 'تعديل'
                BEGIN
                    SELECT RAISE(ABORT, 'simulated-audit-failure');
                END;
                """);
        }

        var attempt1 = await caseService.GetCaseByIdAsync(original.Id);
        Assert.NotNull(attempt1);
        attempt1!.CustomerName = "العميل المعدل جزئياً";
        attempt1.Title = "موضوع معدل جزئياً";
        attempt1.SubscriberNumber = "02/02/02/02/02/02/02";
        attempt1.ProblemDescription = "وصف معدل";

        await Assert.ThrowsAsync<DbUpdateException>(() => caseService.UpdateCaseAsync(attempt1, 1));

        // Verify ZERO partial Case edits and ZERO orphaned Customer rows
        await using (var verifyCtx = factory.CreateDbContext())
        {
            var reloaded = await verifyCtx.Cases.AsNoTracking().FirstAsync(c => c.Id == original.Id);
            Assert.Equal("العميل الأصلي", reloaded.CustomerName);
            Assert.Equal("الموضوع الأصلي", reloaded.Title);
            Assert.Equal("01/01/01/01/01/01/01", reloaded.SubscriberNumber);
            Assert.Equal("الوصف الأصلي", reloaded.ProblemDescription);
            Assert.Equal(original.RowVersion, reloaded.RowVersion);

            var orphanExists = await verifyCtx.Customers.AsNoTracking()
                .AnyAsync(cu => cu.NormalizedSubscriberNumber == "02/02/02/02/02/02/02");
            Assert.False(orphanExists, "Orphaned Customer row was committed despite UpdateCaseAsync failure.");

            await verifyCtx.Database.ExecuteSqlRawAsync("DROP TRIGGER trg_aud010_fail_audit_insert;");
        }

        // Scenario 2: Concurrency conflict simulated mid-update (RowVersion bumped when Customer inserts)
        await using (var conflictCtx = factory.CreateDbContext())
        {
            await conflictCtx.Database.ExecuteSqlRawAsync("""
                CREATE TRIGGER trg_aud010_bump_rowversion
                AFTER INSERT ON Customers
                BEGIN
                    UPDATE Cases SET RowVersion = RowVersion + 10;
                END;
                """);
        }

        var attempt2 = await caseService.GetCaseByIdAsync(original.Id);
        Assert.NotNull(attempt2);
        attempt2!.CustomerName = "عميل تعارض تزامن";
        attempt2.SubscriberNumber = "03/03/03/03/03/03/03";
        attempt2.ProblemDescription = "وصف تعارض تزامن";

        await Assert.ThrowsAsync<CaseConcurrencyConflictException>(() => caseService.UpdateCaseAsync(attempt2, 1));

        await using (var verifyCtx2 = factory.CreateDbContext())
        {
            var reloaded = await verifyCtx2.Cases.AsNoTracking().FirstAsync(c => c.Id == original.Id);
            Assert.Equal("العميل الأصلي", reloaded.CustomerName);
            Assert.Equal("01/01/01/01/01/01/01", reloaded.SubscriberNumber);
            Assert.Equal(original.RowVersion, reloaded.RowVersion);

            var orphanExists = await verifyCtx2.Customers.AsNoTracking()
                .AnyAsync(cu => cu.NormalizedSubscriberNumber == "03/03/03/03/03/03/03");
            Assert.False(orphanExists, "Orphaned Customer row was committed despite concurrency conflict.");

            await verifyCtx2.Database.ExecuteSqlRawAsync("DROP TRIGGER trg_aud010_bump_rowversion;");
        }
    }

    #endregion

    #region AUD-011 — Clock-Skew Guard in CaseMeterFaultService.MapToDto

    private sealed class FixedTimeProvider(DateTimeOffset fixedUtcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => fixedUtcNow;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    [Fact]
    public async Task Aud011_GetFaultsForCaseAsync_ClampsOngoingFaultDaysToZeroUnderClockSkew_PreservesWriteValidation()
    {
        var root = Path.Combine(_tempRoot, "aud011_clock_skew");
        var dbPath = Path.Combine(root, "CustomerIssues.db");
        var backupDir = Path.Combine(root, "Backups");
        var attachmentsDir = Path.Combine(root, "Attachments");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(attachmentsDir);

        var session = CreateAdminSession();
        var factory = new SimpleDbContextFactory(dbPath);
        var fileManager = new FileManagerService(attachmentsDir, session);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, contextFactory: factory);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        SqliteConnection.ClearAllPools();

        var caseService = new CaseService(factory, fileManager, session);
        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل اختبار انحراف الساعة",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        int faultTypeId;
        await using (var ctx = factory.CreateDbContext())
        {
            var faultType = new MeterFaultType { Name = "توقف العداد", IsActive = true };
            ctx.MeterFaultTypes.Add(faultType);
            await ctx.SaveChangesAsync();
            faultTypeId = faultType.Id;
        }

        // Create an ongoing fault when workstation clock is 2027-05-10
        var creationClock = new FixedTimeProvider(new DateTimeOffset(2027, 5, 10, 10, 0, 0, TimeSpan.Zero));
        var faultServiceOnCreation = new CaseMeterFaultService(factory, session, creationClock);
        await faultServiceOnCreation.AddFaultAsync(createdCase.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = faultTypeId,
            FaultStartDate = new DateTime(2027, 5, 10),
            MeterReturnDate = null
        }, actorId: 1);

        // Now simulate workstation clock skewed backward to 2027-05-08 (before FaultStartDate)
        var skewedClock = new FixedTimeProvider(new DateTimeOffset(2027, 5, 8, 10, 0, 0, TimeSpan.Zero));
        var faultServiceUnderSkew = new CaseMeterFaultService(factory, session, skewedClock);

        // Read path MUST NOT crash with ArgumentException; FaultDays clamps safely to 0
        var overview = await faultServiceUnderSkew.GetFaultsForCaseAsync(createdCase.Id);
        Assert.Single(overview.Faults);
        Assert.True(overview.HasOngoingFault);
        Assert.Equal(0, overview.Faults[0].FaultDays);
        Assert.Equal(0, overview.TotalFaultDays);

        // Write path validation MUST remain strict (rejecting MeterReturnDate < FaultStartDate)
        await Assert.ThrowsAsync<ArgumentException>(() =>
            faultServiceUnderSkew.AddFaultAsync(createdCase.Id, new SaveCaseMeterFaultRequest
            {
                FaultTypeId = faultTypeId,
                FaultStartDate = new DateTime(2027, 5, 5),
                MeterReturnDate = new DateTime(2027, 5, 1)
            }, actorId: 1));
    }

    #endregion

    #region AUD-012 — WAL-Flagged .db Backup Checkpointing & Read-Only Validation Safety

    [Fact]
    public async Task Aud012_NewBackupFromWalDatabase_FinalizesAsNonWal_AndSpawnsZeroSidecarsOnValidation()
    {
        var root = Path.Combine(_tempRoot, "aud012_wal_backup");
        var dbPath = Path.Combine(root, "CustomerIssues.db");
        var backupDir = Path.Combine(root, "Backups");
        var attachmentsDir = Path.Combine(root, "Attachments");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(attachmentsDir);

        var session = CreateAdminSession();
        var factory = new SimpleDbContextFactory(dbPath);
        var fileManager = new FileManagerService(attachmentsDir, session);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, contextFactory: factory);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        SqliteConnection.ClearAllPools();

        // Put live DB into WAL mode and write a complaint so active WAL frames exist
        await using (var walCtx = factory.CreateDbContext())
        {
            await walCtx.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
            await walCtx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        var caseService = new CaseService(factory, fileManager, session);
        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل اختبار WAL",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        await backupService.CreateBackupAsync();
        var backupPath = Directory.GetFiles(backupDir, "backup_*.db").Single();

        // SQLite header bytes 18 & 19 MUST be 1 (rollback/DELETE journal mode), NOT 2 (WAL)
        var header = new byte[20];
        using (var fs = new FileStream(backupPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var read = fs.Read(header, 0, header.Length);
            Assert.Equal(20, read);
        }

        Assert.Equal((byte)1, header[18]);
        Assert.Equal((byte)1, header[19]);

        // Validating and inspecting the backup MUST NOT spawn stray -wal / -shm sidecars in Backups/
        var validation = await backupService.ValidateBackupFileAsync(backupPath);
        Assert.True(validation.IsValid, validation.ErrorMessage);

        var impact = await backupService.InspectRestoreImpactAsync(backupPath);
        Assert.True(impact.BackupCasesCount >= 1);

        Assert.Empty(Directory.GetFiles(backupDir, "*-wal"));
        Assert.Empty(Directory.GetFiles(backupDir, "*-shm"));
    }

    [Fact]
    public async Task Aud012_LegacyWalFlaggedBackup_InReadOnlyDirectory_ValidatesInspectsAndLeavesZeroTempOrSidecarFiles()
    {
        var root = Path.Combine(_tempRoot, "aud012_readonly_wal");
        var dbPath = Path.Combine(root, "CustomerIssues.db");
        var backupDir = Path.Combine(root, "Backups");
        var attachmentsDir = Path.Combine(root, "Attachments");
        var readOnlyShareDir = Path.Combine(root, "ReadOnlyShare");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(attachmentsDir);
        Directory.CreateDirectory(readOnlyShareDir);

        var session = CreateAdminSession();
        var factory = new SimpleDbContextFactory(dbPath);
        var fileManager = new FileManagerService(attachmentsDir, session);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, contextFactory: factory);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        SqliteConnection.ClearAllPools();

        var caseService = new CaseService(factory, fileManager, session);
        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل نسخة قديمة WAL",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        // Build a legacy WAL-flagged standalone .db copy (header bytes 18=2, 19=2) inside ReadOnlyShare
        var legacyWalDbPath = Path.Combine(readOnlyShareDir, "legacy_wal_backup.db");
        var srcCs = new SqliteConnectionStringBuilder { DataSource = dbPath, Mode = SqliteOpenMode.ReadWrite, Pooling = false }.ToString();
        var dstCs = new SqliteConnectionStringBuilder { DataSource = legacyWalDbPath, Mode = SqliteOpenMode.ReadWriteCreate, Pooling = false }.ToString();
        using (var srcConn = new SqliteConnection(srcCs))
        using (var dstConn = new SqliteConnection(dstCs))
        {
            srcConn.Open();
            using (var walCmd = srcConn.CreateCommand())
            {
                walCmd.CommandText = "PRAGMA journal_mode=WAL; PRAGMA wal_checkpoint(TRUNCATE);";
                walCmd.ExecuteNonQuery();
            }
            dstConn.Open();
            srcConn.BackupDatabase(dstConn);
        }

        // Confirm the legacy artifact genuinely has WAL header flags (2, 2)
        var legacyHeader = new byte[20];
        using (var fs = new FileStream(legacyWalDbPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            _ = fs.Read(legacyHeader, 0, legacyHeader.Length);
        }
        Assert.Equal((byte)2, legacyHeader[18]);
        Assert.Equal((byte)2, legacyHeader[19]);

        // Mark file read-only AND deny write/create permissions on the directory to simulate a read-only share/USB
        File.SetAttributes(legacyWalDbPath, FileAttributes.ReadOnly);
        var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var denyWriteRule = new System.Security.AccessControl.FileSystemAccessRule(
            currentUser,
            System.Security.AccessControl.FileSystemRights.CreateFiles |
            System.Security.AccessControl.FileSystemRights.WriteData |
            System.Security.AccessControl.FileSystemRights.AppendData,
            System.Security.AccessControl.AccessControlType.Deny);

        var dirInfo = new DirectoryInfo(readOnlyShareDir);
        var acl = dirInfo.GetAccessControl();
        acl.AddAccessRule(denyWriteRule);
        dirInfo.SetAccessControl(acl);

        var tempInspectDirsBefore = Directory.GetDirectories(Path.GetTempPath(), "cim_ro_inspect_*");

        try
        {
            var validation = await backupService.ValidateBackupFileAsync(legacyWalDbPath);
            Assert.True(validation.IsValid, validation.ErrorMessage);

            var impact = await backupService.InspectRestoreImpactAsync(legacyWalDbPath);
            Assert.True(impact.BackupCasesCount >= 1);

            // Zero sidecars in the read-only folder and zero leftover temp inspection directories in %TEMP%
            Assert.Empty(Directory.GetFiles(readOnlyShareDir, "*-wal"));
            Assert.Empty(Directory.GetFiles(readOnlyShareDir, "*-shm"));

            var tempInspectDirsAfter = Directory.GetDirectories(Path.GetTempPath(), "cim_ro_inspect_*");
            Assert.Equal(tempInspectDirsBefore.Length, tempInspectDirsAfter.Length);
        }
        finally
        {
            var restoreAcl = dirInfo.GetAccessControl();
            restoreAcl.RemoveAccessRule(denyWriteRule);
            dirInfo.SetAccessControl(restoreAcl);
            File.SetAttributes(legacyWalDbPath, FileAttributes.Normal);
        }
    }

    #endregion

    #region AUD-013 — SettingsService Admin RBAC, Import Validation/Clamping & Thread Safety

    [Fact]
    public async Task Aud013_SettingsService_EnforcesAdminRbac_OnExportAndImport()
    {
        var root = Path.Combine(_tempRoot, "aud013_rbac");
        var appBase = Path.Combine(root, "App");
        var localAppData = Path.Combine(root, "LocalAppData");
        Directory.CreateDirectory(appBase);
        Directory.CreateDirectory(localAppData);

        using var pathScope = DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);
        var employeeSession = CreateEmployeeSession();
        var settings = new SettingsService(DatabasePathResolver.SettingsFilePath, employeeSession);

        var exportPath = Path.Combine(root, "exported_settings.json");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => settings.GetSettingsAsJsonAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => settings.ExportSettingsAsync(exportPath));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => settings.LoadSettingsFromJsonAsync("{}"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => settings.ImportSettingsAsync(exportPath));
        Assert.False(File.Exists(exportPath));
    }

    [Fact]
    public async Task Aud013_LoadSettingsFromJsonAsync_ClampsNumericValues_RejectsUnsafePaths_AndRaisesSettingsChanged()
    {
        var root = Path.Combine(_tempRoot, "aud013_import_validation");
        var appBase = Path.Combine(root, "App");
        var localAppData = Path.Combine(root, "LocalAppData");
        Directory.CreateDirectory(appBase);
        Directory.CreateDirectory(localAppData);

        using var pathScope = DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);
        var dataRoot = DatabasePathResolver.DataRootPath;
        Directory.CreateDirectory(dataRoot);

        var adminSession = CreateAdminSession();
        var settings = new SettingsService(DatabasePathResolver.SettingsFilePath, adminSession);

        int changedCount = 0;
        settings.SettingsChanged += (_, _) => Interlocked.Increment(ref changedCount);

        // 1. Overlapping CustomAttachmentsFolder in imported JSON MUST be rejected without mutating live _settings
        var unsafeImportJson = $$"""
        {
          "AttachmentManagementMode": "CopyToFolder",
          "CustomAttachmentsFolder": "{{dataRoot.Replace("\\", "\\\\")}}",
          "BackupCount": 25,
          "BackupRetention": 60,
          "WeeklyBackupRetentionWeeks": 12
        }
        """;

        bool unsafeResult = await settings.LoadSettingsFromJsonAsync(unsafeImportJson);
        Assert.False(unsafeResult);
        Assert.Equal(SettingsService.DefaultBackupCount, settings.GetBackupCount());
        Assert.Equal(string.Empty, settings.GetCustomAttachmentsFolder());
        Assert.Equal(0, changedCount);
        Assert.NotEmpty(settings.GetValidationErrors());

        // 2. Malformed JSON MUST be rejected cleanly without mutating live state
        bool malformedResult = await settings.LoadSettingsFromJsonAsync("{not-valid-json");
        Assert.False(malformedResult);
        Assert.Equal(0, changedCount);

        // 3. Out-of-range numeric settings MUST be clamped, persisted, and fire SettingsChanged
        const string outOfRangeJson = """
        {
          "AttachmentManagementMode": "",
          "CustomAttachmentsFolder": "",
          "Language": "",
          "BackupCount": -99,
          "BackupRetention": 9999,
          "WeeklyBackupRetentionWeeks": -5,
          "AutoBackup": false
        }
        """;

        bool clampedResult = await settings.LoadSettingsFromJsonAsync(outOfRangeJson);
        Assert.True(clampedResult);
        Assert.Equal(SettingsService.DefaultAttachmentMode, settings.GetAttachmentManagementMode());
        Assert.Equal("ar", settings.GetLanguage());
        Assert.Equal(SettingsService.MinBackupCount, settings.GetBackupCount());
        Assert.Equal(SettingsService.MaxBackupRetentionDays, settings.GetBackupRetention());
        Assert.Equal(SettingsService.MinWeeklyBackupRetentionWeeks, settings.GetWeeklyBackupRetentionWeeks());
        Assert.False(settings.GetAutoBackup());
        Assert.True(settings.ValidateSettings());
        Assert.Equal(1, changedCount);
    }

    [Fact]
    public async Task Aud013_SettingsService_ConcurrentReadsWritesValidationAndTelemetry_AreThreadSafe()
    {
        var root = Path.Combine(_tempRoot, "aud013_thread_safety");
        var appBase = Path.Combine(root, "App");
        var localAppData = Path.Combine(root, "LocalAppData");
        Directory.CreateDirectory(appBase);
        Directory.CreateDirectory(localAppData);

        using var pathScope = DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);
        var adminSession = CreateAdminSession();
        var settings = new SettingsService(DatabasePathResolver.SettingsFilePath, adminSession);

        // Subscribe a handler that calls back into getters (proves SettingsChanged fires outside lock without deadlocking)
        settings.SettingsChanged += (_, _) =>
        {
            _ = settings.GetBackupCount();
            _ = settings.ValidateSettings();
        };

        var tasks = new Task[8];
        for (int i = 0; i < 4; i++)
        {
            int workerIndex = i;
            tasks[i] = Task.Run(() =>
            {
                for (int iter = 0; iter < 25; iter++)
                {
                    settings.RecordBackupOutcome(
                        primarySucceeded: iter % 2 == 0,
                        primaryError: iter % 2 == 0 ? null : $"err-{workerIndex}-{iter}",
                        verifiedDatabaseFingerprint: $"fp-{workerIndex}-{iter}");
                    _ = settings.ValidateSettings();
                    _ = settings.GetValidationErrors();
                }
            });
        }

        for (int i = 4; i < 8; i++)
        {
            int workerIndex = i;
            tasks[i] = Task.Run(async () =>
            {
                for (int iter = 0; iter < 25; iter++)
                {
                    settings.SetBackupCount((iter % 10) + 1);
                    _ = settings.GetBackupCount();
                    _ = await settings.GetSettingsAsJsonAsync();
                    _ = settings.GetLastBackupFailureMessage();
                }
            });
        }

        await Task.WhenAll(tasks);
        Assert.True(settings.ValidateSettings(), string.Join(" | ", settings.GetValidationErrors()));
    }

    #endregion
}
