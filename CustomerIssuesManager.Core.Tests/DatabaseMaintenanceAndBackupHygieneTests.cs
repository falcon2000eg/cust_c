using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class DatabaseMaintenanceAndBackupHygieneTests : IDisposable
{
    private readonly string _tempRoot;

    public DatabaseMaintenanceAndBackupHygieneTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CustomerIssuesMaintTests_{Guid.NewGuid():N}");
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
    }

    private async Task<(TestDbContextFactory Factory, string DbPath, string BackupDir, BackupService BackupService)>
        CreateMigratedDatabaseAsync(string name, ICurrentUserSession? session = null)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var backupDir = Path.Combine(_tempRoot, $"Backups_{name}");
        var factory = new TestDbContextFactory(dbPath);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        return (factory, dbPath, backupDir, backupService);
    }

    private static Employee CreateEmployeeEntity(int id, string name, string role)
    {
        return new Employee
        {
            Id = id,
            Name = name,
            Position = role,
            PerformanceNumber = id.ToString(),
            CreatedDate = new DateTime(2025, 1, 1),
            IsActive = true,
            Role = role
        };
    }

    [Fact]
    public async Task AtomicBackups_CreateValidSqliteFiles_WithZeroTempOrCompanionLeftovers()
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateEmployeeEntity(1, "مدير النظام", EmployeeRoles.Admin));

        var (factory, dbPath, backupDir, backupService) = await CreateMigratedDatabaseAsync("atomic_valid", session);

        // Switch DB to WAL mode and write a case
        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
            ctx.Cases.Add(new Case
            {
                CustomerName = "عميل النسخ الذري",
                SubscriberNumber = "01/02/03/04/05/06/07",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedDate = new DateTime(2026, 7, 1),
                CreatedById = 1,
                CreatedBy = null!
            });
            await ctx.SaveChangesAsync();
            await ctx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        await backupService.CreateBackupAsync();
        await backupService.CreateAutomaticBackupAsync();
        var preMigrationPath = await backupService.CreatePreMigrationBackupAsync(dbPath, backupDir);
        var preMaintenancePath = await backupService.CreatePreMaintenanceBackupAsync(dbPath, backupDir);

        Assert.True(File.Exists(preMigrationPath));
        Assert.True(File.Exists(preMaintenancePath));
        Assert.StartsWith("pre_maintenance_", Path.GetFileName(preMaintenancePath));

        var allFiles = Directory.GetFiles(backupDir);
        Assert.Equal(4, allFiles.Length);
        Assert.All(allFiles, f =>
        {
            Assert.EndsWith(".db", f, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(".tmp", f, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("-journal", f, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("-wal", f, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("-shm", f, StringComparison.OrdinalIgnoreCase);
            Assert.True(new FileInfo(f).Length > 0);
        });

        foreach (var file in allFiles)
        {
            var validation = await backupService.ValidateBackupFileAsync(file);
            Assert.True(validation.IsValid, validation.ErrorMessage);
        }
    }

    [Fact]
    public async Task FailedBackup_CleansUpTempAndCompanionFiles_WithoutLeavingZeroByteDb()
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateEmployeeEntity(1, "مدير النظام", EmployeeRoles.Admin));

        var corruptedSourceDb = Path.Combine(_tempRoot, "not_a_sqlite_db.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_failed");
        await File.WriteAllTextAsync(corruptedSourceDb, "This is corrupted non-SQLite content that causes BackupDatabase to fail.");

        var backupService = new BackupService(corruptedSourceDb, backupDir, currentUserSession: session);

        await Assert.ThrowsAsync<SqliteException>(() => backupService.CreateBackupAsync());
        await Assert.ThrowsAsync<SqliteException>(() => backupService.CreatePreMigrationBackupAsync(corruptedSourceDb, backupDir));
        await Assert.ThrowsAsync<SqliteException>(() => backupService.CreatePreMaintenanceBackupAsync(corruptedSourceDb, backupDir));

        Assert.True(Directory.Exists(backupDir));
        Assert.Empty(Directory.GetFiles(backupDir));
    }

    [Fact]
    public async Task CleanupArtifactsAndOldBackups_RemovesCompanionsZeroByteOrphansAndTempFiles_AndListingFiltersInvalidFiles()
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateEmployeeEntity(1, "مدير النظام", EmployeeRoles.Admin));

        var dbPath = Path.Combine(_tempRoot, "cleanup_hygiene.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_hygiene");
        Directory.CreateDirectory(backupDir);

        // 12 valid regular backups, with companion journals attached to the oldest 2
        for (var i = 1; i <= 12; i++)
        {
            var path = Path.Combine(backupDir, $"backup_2026-02-{i:D2}_10-00-00.db");
            await File.WriteAllTextAsync(path, $"valid-placeholder-{i}");
            File.SetCreationTimeUtc(path, new DateTime(2026, 2, i, 10, 0, 0, DateTimeKind.Utc));
            if (i <= 2)
            {
                await File.WriteAllTextAsync(path + "-journal", "old-journal");
                await File.WriteAllTextAsync(path + "-wal", "old-wal");
                await File.WriteAllTextAsync(path + "-shm", "old-shm");
            }
        }

        // 3 safety backups that must ALWAYS be preserved
        var preMigration = Path.Combine(backupDir, "pre_migration_2025-01-01_00-00-00_aaa111.db");
        var preRestore = Path.Combine(backupDir, "pre_restore_2025-01-01_00-00-00_bbb222.db");
        var preMaintenance = Path.Combine(backupDir, "pre_maintenance_2025-01-01_00-00-00_ccc333.db");
        await File.WriteAllTextAsync(preMigration, "safety-mig");
        await File.WriteAllTextAsync(preRestore, "safety-restore");
        await File.WriteAllTextAsync(preMaintenance, "safety-maint");

        // Corrupted 0-byte .db + companion journal
        var zeroByteDb = Path.Combine(backupDir, "backup_2026-03-01_broken.db");
        await File.WriteAllBytesAsync(zeroByteDb, Array.Empty<byte>());
        var zeroByteJournal = zeroByteDb + "-journal";
        await File.WriteAllTextAsync(zeroByteJournal, "broken-journal-data");

        // Orphaned companions (parent .db does not exist)
        var orphanJournal = Path.Combine(backupDir, "ghost_backup.db-journal");
        var orphanWal = Path.Combine(backupDir, "ghost_backup.db-wal");
        var orphanShm = Path.Combine(backupDir, "ghost_backup.db-shm");
        await File.WriteAllTextAsync(orphanJournal, "orphan-journal");
        await File.WriteAllTextAsync(orphanWal, "orphan-wal");
        await File.WriteAllTextAsync(orphanShm, "orphan-shm");

        // Stale unlocked .tmp + companions
        var staleTmp = Path.Combine(backupDir, "backup_2026-03-02.db.abc123.tmp");
        var staleTmpJournal = staleTmp + "-journal";
        var staleTmpWal = staleTmp + "-wal";
        await File.WriteAllTextAsync(staleTmp, "partial-temp-data");
        await File.WriteAllTextAsync(staleTmpJournal, "temp-journal");
        await File.WriteAllTextAsync(staleTmpWal, "temp-wal");

        // Locked .tmp file held open by another process/stream
        var lockedTmp = Path.Combine(backupDir, "backup_2026-03-03.db.locked.tmp");
        await File.WriteAllTextAsync(lockedTmp, "currently-locked");

        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session);

        // 1. Listing MUST skip 0-byte .db, .tmp, and companion files
        var listedBefore = backupService.GetAvailableBackups();
        Assert.Equal(15, listedBefore.Count); // 12 regular + 3 safety
        Assert.DoesNotContain(listedBefore, b => b.FileName.Equals(Path.GetFileName(zeroByteDb), StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(listedBefore, b => b.FileName.Contains(".tmp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(listedBefore, b => b.FileName.Contains("-journal", StringComparison.OrdinalIgnoreCase));

        // 2. CleanupBackupArtifactsAsync removes zero-byte, orphans, unlocked .tmp + companions, and safely skips locked .tmp
        using (var lockStream = new FileStream(lockedTmp, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var artifactResult = await backupService.CleanupBackupArtifactsAsync();

            Assert.Equal(1, artifactResult.DeletedZeroByteBackupsCount);
            Assert.Equal(4, artifactResult.DeletedOrphanedCompanionsCount); // zeroByteJournal + 3 ghost companions
            Assert.Equal(3, artifactResult.DeletedTempFilesCount); // staleTmp + staleTmpJournal + staleTmpWal
            Assert.Equal(8, artifactResult.TotalDeletedFilesCount);
            Assert.Equal(1, artifactResult.SkippedLockedFilesCount);
            Assert.True(artifactResult.ReclaimedBytes > 0);
        }

        Assert.False(File.Exists(zeroByteDb));
        Assert.False(File.Exists(zeroByteJournal));
        Assert.False(File.Exists(orphanJournal));
        Assert.False(File.Exists(orphanWal));
        Assert.False(File.Exists(orphanShm));
        Assert.False(File.Exists(staleTmp));
        Assert.False(File.Exists(staleTmpJournal));
        Assert.False(File.Exists(staleTmpWal));
        Assert.True(File.Exists(lockedTmp)); // Was skipped safely while locked

        // 3. CleanupOldBackups deletes the 2 oldest regular backups AND their companions, plus now-unlocked lockedTmp, while preserving safety backups
        backupService.CleanupOldBackups();

        Assert.False(File.Exists(lockedTmp));
        Assert.False(File.Exists(Path.Combine(backupDir, "backup_2026-02-01_10-00-00.db")));
        Assert.False(File.Exists(Path.Combine(backupDir, "backup_2026-02-01_10-00-00.db-journal")));
        Assert.False(File.Exists(Path.Combine(backupDir, "backup_2026-02-01_10-00-00.db-wal")));
        Assert.False(File.Exists(Path.Combine(backupDir, "backup_2026-02-01_10-00-00.db-shm")));
        Assert.False(File.Exists(Path.Combine(backupDir, "backup_2026-02-02_10-00-00.db")));
        Assert.False(File.Exists(Path.Combine(backupDir, "backup_2026-02-02_10-00-00.db-journal")));

        Assert.Equal(10, Directory.GetFiles(backupDir, "backup_*.db").Length);
        Assert.True(File.Exists(preMigration));
        Assert.True(File.Exists(preRestore));
        Assert.True(File.Exists(preMaintenance));
    }

    [Fact]
    public async Task ArtifactCleanupAndListing_NeverTouchActiveDatabaseOrItsLiveCompanions_WhenDirectoriesOverlap()
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateEmployeeEntity(1, "مدير النظام", EmployeeRoles.Admin));

        var sharedDir = Path.Combine(_tempRoot, "OverlappingDir");
        Directory.CreateDirectory(sharedDir);
        var activeDbPath = Path.Combine(sharedDir, "CustomerIssues.db");

        var backupService = new BackupService(activeDbPath, sharedDir, currentUserSession: session);
        var factory = new TestDbContextFactory(activeDbPath);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(sharedDir);
        SqliteConnection.ClearAllPools();

        // Create active companion files + one genuine orphaned journal in the same folder
        await File.WriteAllTextAsync(activeDbPath + "-wal", "live-wal");
        await File.WriteAllTextAsync(activeDbPath + "-shm", "live-shm");
        await File.WriteAllTextAsync(activeDbPath + "-journal", "live-journal");
        var genuineOrphan = Path.Combine(sharedDir, "deleted_backup.db-journal");
        await File.WriteAllTextAsync(genuineOrphan, "orphan-journal");

        var listed = backupService.GetAvailableBackups();
        Assert.DoesNotContain(listed, b => string.Equals(b.FullPath, Path.GetFullPath(activeDbPath), StringComparison.OrdinalIgnoreCase));

        var cleanupResult = await backupService.CleanupBackupArtifactsAsync();
        Assert.Equal(1, cleanupResult.DeletedOrphanedCompanionsCount);

        backupService.CleanupOldBackups();

        Assert.True(File.Exists(activeDbPath));
        Assert.True(File.Exists(activeDbPath + "-wal"));
        Assert.True(File.Exists(activeDbPath + "-shm"));
        Assert.True(File.Exists(activeDbPath + "-journal"));
        Assert.False(File.Exists(genuineOrphan));
    }

    [Fact]
    public async Task DatabaseMaintenanceService_InspectsSanitizesBloatedAuditLogsVacuumsCompactsAndLogsAuditRecord()
    {
        var session = new CurrentUserSession();
        var (factory, dbPath, backupDir, backupService) = await CreateMigratedDatabaseAsync("maint_e2e", session);

        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(), session);
        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "AdminMaint#2026");
        session.SetCurrentUser(admin);

        int caseId;
        int normalLogId;
        int bloatedOldLogId;
        int bloatedNewLogId;
        var bloatedOldTimestamp = new DateTime(2025, 4, 10, 9, 15, 0);
        var bloatedNewTimestamp = new DateTime(2025, 4, 11, 14, 30, 0);

        var hugeOldPayload = new string('A', 2_000_000); // 2 MB
        var hugeNewPayload = new string('B', 2_100_000); // 2.1 MB

        await using (var ctx = factory.CreateDbContext())
        {
            var caseEntity = new Case
            {
                CustomerName = "عميل اختبار الصيانة",
                SubscriberNumber = "01/09/15/15/01/01/00",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedDate = new DateTime(2025, 4, 1),
                CreatedById = admin.Id,
                CreatedBy = null!
            };
            ctx.Cases.Add(caseEntity);
            await ctx.SaveChangesAsync();
            caseId = caseEntity.Id;

            var normalLog = new AuditLog
            {
                CaseId = caseId,
                ActionType = "تعديل",
                ActionDescription = "تعديل عادي صغير",
                PerformedById = admin.Id,
                PerformedBy = null!,
                PerformedByName = admin.Name,
                Timestamp = new DateTime(2025, 4, 9, 8, 0, 0),
                OldValues = "{\"CustomerName\":\"قديم\"}",
                NewValues = "{\"CustomerName\":\"جديد\"}"
            };

            var bloatedOldLog = new AuditLog
            {
                CaseId = caseId,
                ActionType = "تعديل",
                ActionDescription = "سجل متضخم قديم OldValues",
                PerformedById = admin.Id,
                PerformedBy = null!,
                PerformedByName = admin.Name,
                Timestamp = bloatedOldTimestamp,
                OldValues = hugeOldPayload,
                NewValues = "{\"Status\":\"قيد التنفيذ\"}"
            };

            var bloatedNewLog = new AuditLog
            {
                CaseId = caseId,
                ActionType = "إنشاء",
                ActionDescription = "سجل متضخم قديم NewValues",
                PerformedById = admin.Id,
                PerformedBy = null!,
                PerformedByName = admin.Name,
                Timestamp = bloatedNewTimestamp,
                OldValues = "{\"Before\":true}",
                NewValues = hugeNewPayload
            };

            ctx.AuditLogs.AddRange(normalLog, bloatedOldLog, bloatedNewLog);
            await ctx.SaveChangesAsync();

            normalLogId = normalLog.Id;
            bloatedOldLogId = bloatedOldLog.Id;
            bloatedNewLogId = bloatedNewLog.Id;
            await ctx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        // Seed 2 backup artifacts so stats also reflect them
        Directory.CreateDirectory(backupDir);
        await File.WriteAllBytesAsync(Path.Combine(backupDir, "broken_zero.db"), Array.Empty<byte>());
        await File.WriteAllTextAsync(Path.Combine(backupDir, "orphan.db-journal"), "orphan");

        var maintenanceService = new DatabaseMaintenanceService(dbPath, backupService, currentUserSession: session);

        // 1. Inspect stats before maintenance
        var statsBefore = await maintenanceService.GetMaintenanceStatsAsync();
        Assert.Equal(Path.GetFullPath(dbPath), statsBefore.DatabasePath);
        Assert.True(statsBefore.TotalDatabaseSizeBytes > 4_000_000, $"Expected > 4 MB DB size, got {statsBefore.TotalDatabaseSizeBytes}");
        Assert.Equal(2, statsBefore.BloatedAuditLogCount);
        Assert.Equal(4_100_000L, statsBefore.BloatedAuditPayloadBytes);
        Assert.Equal(2, statsBefore.CorruptedOrOrphanedBackupArtifactsCount);
        Assert.True(statsBefore.AvailableDiskSpaceBytes > 0);

        // 2. Execute full maintenance (pre-maintenance backup + SQL-only sanitize + VACUUM)
        var result = await maintenanceService.RunMaintenanceAsync(new DatabaseMaintenanceOptions
        {
            SanitizeBloatedAuditLogs = true,
            CompactDatabase = true,
            CreatePreMaintenanceBackup = true,
            BloatThresholdBytes = DatabaseMaintenanceOptions.DefaultBloatThresholdBytes
        });

        Assert.NotNull(result.PreMaintenanceBackupPath);
        Assert.True(File.Exists(result.PreMaintenanceBackupPath));
        Assert.StartsWith("pre_maintenance_", Path.GetFileName(result.PreMaintenanceBackupPath!));
        var backupValidation = await backupService.ValidateBackupFileAsync(result.PreMaintenanceBackupPath!);
        Assert.True(backupValidation.IsValid, backupValidation.ErrorMessage);

        Assert.Equal(2, result.SanitizedAuditRowsCount);
        Assert.True(result.VacuumExecuted);
        Assert.True(result.SizeBeforeBytes > 4_000_000);
        Assert.True(result.SizeAfterBytes < result.SizeBeforeBytes);
        Assert.True(result.ReclaimedBytes > 3_500_000, $"Expected > 3.5 MB reclaimed, got {result.ReclaimedBytes}");
        Assert.Equal(result.SizeBeforeBytes - result.SizeAfterBytes, result.ReclaimedBytes);

        // 3. Verify database contents via EF Core
        await using (var verifyCtx = factory.CreateDbContext())
        {
            var normalAfter = await verifyCtx.AuditLogs.AsNoTracking().SingleAsync(l => l.Id == normalLogId);
            Assert.Equal("{\"CustomerName\":\"قديم\"}", normalAfter.OldValues);
            Assert.Equal("{\"CustomerName\":\"جديد\"}", normalAfter.NewValues);

            var sanitizedOld = await verifyCtx.AuditLogs.AsNoTracking().SingleAsync(l => l.Id == bloatedOldLogId);
            Assert.Equal(caseId, sanitizedOld.CaseId);
            Assert.Equal("تعديل", sanitizedOld.ActionType);
            Assert.Equal("سجل متضخم قديم OldValues", sanitizedOld.ActionDescription);
            Assert.Equal(admin.Id, sanitizedOld.PerformedById);
            Assert.Equal(admin.Name, sanitizedOld.PerformedByName);
            Assert.Equal(bloatedOldTimestamp, sanitizedOld.Timestamp);
            Assert.Equal("{\"Status\":\"قيد التنفيذ\"}", sanitizedOld.NewValues); // Small column untouched!
            using (var doc = JsonDocument.Parse(sanitizedOld.OldValues!))
            {
                Assert.True(doc.RootElement.GetProperty("sanitized").GetBoolean());
                Assert.Equal("pre_sprint12_bloat_cleanup", doc.RootElement.GetProperty("reason").GetString());
                Assert.Equal(2_000_000, doc.RootElement.GetProperty("originalLength").GetInt32());
            }

            var sanitizedNew = await verifyCtx.AuditLogs.AsNoTracking().SingleAsync(l => l.Id == bloatedNewLogId);
            Assert.Equal(caseId, sanitizedNew.CaseId);
            Assert.Equal("إنشاء", sanitizedNew.ActionType);
            Assert.Equal(admin.Id, sanitizedNew.PerformedById);
            Assert.Equal(bloatedNewTimestamp, sanitizedNew.Timestamp);
            Assert.Equal("{\"Before\":true}", sanitizedNew.OldValues); // Small column untouched!
            using (var doc = JsonDocument.Parse(sanitizedNew.NewValues!))
            {
                Assert.True(doc.RootElement.GetProperty("sanitized").GetBoolean());
                Assert.Equal("pre_sprint12_bloat_cleanup", doc.RootElement.GetProperty("reason").GetString());
                Assert.Equal(2_100_000, doc.RootElement.GetProperty("originalLength").GetInt32());
            }

            // Verify compact flat JSON DatabaseMaintenance AuditLog entry
            var maintLog = await verifyCtx.AuditLogs.AsNoTracking().SingleAsync(l => l.ActionType == "DatabaseMaintenance");
            Assert.Null(maintLog.CaseId);
            Assert.Equal(admin.Id, maintLog.PerformedById);
            Assert.Null(maintLog.OldValues);
            Assert.False(string.IsNullOrWhiteSpace(maintLog.NewValues));

            using (var maintDoc = JsonDocument.Parse(maintLog.NewValues!))
            {
                Assert.Equal(JsonValueKind.Object, maintDoc.RootElement.ValueKind);
                foreach (var prop in maintDoc.RootElement.EnumerateObject())
                {
                    Assert.NotEqual(JsonValueKind.Object, prop.Value.ValueKind);
                    Assert.NotEqual(JsonValueKind.Array, prop.Value.ValueKind);
                }

                Assert.Equal(result.SizeBeforeBytes, maintDoc.RootElement.GetProperty("sizeBeforeBytes").GetInt64());
                Assert.Equal(result.SizeAfterBytes, maintDoc.RootElement.GetProperty("sizeAfterBytes").GetInt64());
                Assert.Equal(result.ReclaimedBytes, maintDoc.RootElement.GetProperty("reclaimedBytes").GetInt64());
                Assert.Equal(2, maintDoc.RootElement.GetProperty("sanitizedAuditRows").GetInt32());
                Assert.True(maintDoc.RootElement.GetProperty("vacuumExecuted").GetBoolean());
                Assert.Equal(
                    Path.GetFileName(result.PreMaintenanceBackupPath),
                    maintDoc.RootElement.GetProperty("backupFileName").GetString());
            }
        }

        // 4. Stats after maintenance report zero bloat
        var statsAfter = await maintenanceService.GetMaintenanceStatsAsync();
        Assert.Equal(0, statsAfter.BloatedAuditLogCount);
        Assert.Equal(0L, statsAfter.BloatedAuditPayloadBytes);
    }

    [Fact]
    public async Task DatabaseMaintenanceService_AbortsSafelyWithArabicError_WhenDiskSpaceIsInsufficient()
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateEmployeeEntity(1, "مدير النظام", EmployeeRoles.Admin));

        var (_, dbPath, backupDir, backupService) = await CreateMigratedDatabaseAsync("maint_low_disk", session);
        var lowDiskService = new DatabaseMaintenanceService(
            dbPath,
            backupService,
            currentUserSession: session,
            availableFreeSpaceProvider: _ => 1024); // Only 1 KB available

        var ex = await Assert.ThrowsAsync<IOException>(() => lowDiskService.RunMaintenanceAsync());
        Assert.Contains("المساحة الفارغة", ex.Message);

        // No pre-maintenance backup was created
        Assert.False(Directory.Exists(backupDir) && Directory.GetFiles(backupDir, "pre_maintenance_*.db").Length > 0);
    }

    [Fact]
    public async Task RbacEnforcement_BlocksEmployeeOnMaintenanceAndArtifactCleanup_AllowsAdminAndReadOnlyListing()
    {
        var session = new CurrentUserSession();
        var (factory, dbPath, backupDir, backupService) = await CreateMigratedDatabaseAsync("maint_rbac", session);
        var maintenanceService = new DatabaseMaintenanceService(dbPath, backupService, currentUserSession: session);

        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(), session);
        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "AdminRbac#99");
        session.SetCurrentUser(admin);

        var employeeService = new EmployeeService(factory, session);
        var regularEmployee = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "موظف عادي",
            Position = "خدمة عملاء",
            PerformanceNumber = "555",
            IsActive = true,
            Role = EmployeeRoles.Employee
        });

        // Create one backup as Admin
        await backupService.CreateBackupAsync();

        // Switch to Employee -> all maintenance & mutating backup operations throw exact Arabic UnauthorizedAccessException
        session.SetCurrentUser(regularEmployee);

        var statsEx = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            maintenanceService.GetMaintenanceStatsAsync());
        Assert.Equal(CurrentUserSession.AdminOnlyErrorMessage, statsEx.Message);

        var runEx = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            maintenanceService.RunMaintenanceAsync());
        Assert.Equal(CurrentUserSession.AdminOnlyErrorMessage, runEx.Message);

        var cleanupArtifactsEx = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            backupService.CleanupBackupArtifactsAsync());
        Assert.Equal(CurrentUserSession.AdminOnlyErrorMessage, cleanupArtifactsEx.Message);

        var preMaintEx = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            backupService.CreatePreMaintenanceBackupAsync(dbPath, backupDir));
        Assert.Equal(CurrentUserSession.AdminOnlyErrorMessage, preMaintEx.Message);

        // Read-only listing does NOT break Employee read paths
        var visibleBackups = backupService.GetAvailableBackups();
        Assert.Single(visibleBackups);

        // Startup/exit lifecycle paths remain unblocked even with unauthenticated session
        session.Clear();
        await backupService.CreateAutomaticBackupAsync();
        var preMig = await backupService.CreatePreMigrationBackupAsync(dbPath, backupDir);
        Assert.True(File.Exists(preMig));
        backupService.CleanupOldBackupsOnStartup();

        // Switch back to Admin -> all Admin operations succeed
        session.SetCurrentUser(admin);
        var stats = await maintenanceService.GetMaintenanceStatsAsync();
        Assert.True(stats.TotalDatabaseSizeBytes > 0);
        var cleanupResult = await backupService.CleanupBackupArtifactsAsync();
        Assert.Equal(0, cleanupResult.TotalDeletedFilesCount);
        var maintResult = await maintenanceService.RunMaintenanceAsync(new DatabaseMaintenanceOptions
        {
            CreatePreMaintenanceBackup = true,
            SanitizeBloatedAuditLogs = true,
            CompactDatabase = true
        });
        Assert.True(maintResult.VacuumExecuted);
    }
}
