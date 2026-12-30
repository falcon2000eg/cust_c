using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint23DataProtectionTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint23DataProtectionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"Sprint23Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                // Clear ReadOnly attributes on any files created by permission tests before cleanup
                foreach (var file in Directory.EnumerateFiles(_tempRoot, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var attrs = File.GetAttributes(file);
                        if ((attrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly)
                        {
                            File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                        }
                    }
                    catch
                    {
                        // Ignore cleanup issues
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

    private static Employee CreateAdminUser() => new()
    {
        Id = 1,
        Name = "مدير النظام",
        PerformanceNumber = "1",
        IsActive = true,
        Role = EmployeeRoles.Admin
    };

    private static Employee CreateRegularEmployee() => new()
    {
        Id = 2,
        Name = "موظف عادي",
        PerformanceNumber = "EMP-2",
        IsActive = true,
        Role = EmployeeRoles.Employee
    };

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;
        return new AppDbContext(options);
    }

    private sealed class SimpleDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly string _dbPath;
        public SimpleDbContextFactory(string dbPath) => _dbPath = dbPath;
        public AppDbContext CreateDbContext() => CreateContext(_dbPath);
    }

    private sealed class CapturingLoggingService : ILoggingService
    {
        public List<string> Errors { get; } = new();
        public List<string> Warnings { get; } = new();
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
            if (level is LogLevel.Error or LogLevel.Critical)
                Errors.Add($"{message} | {exception}");
            else if (level == LogLevel.Warning)
                Warnings.Add(message);
            else
                Infos.Add(message);
        }
    }

    private async Task<(string DbPath, string BackupDir, string AttachmentsDir, CurrentUserSession Session, IFileManagerService FileManager, ICaseService CaseService, BackupService BackupService)>
        CreateFullEnvironmentAsync(string folderName, SettingsService? settingsService = null)
    {
        var root = Path.Combine(_tempRoot, folderName);
        var dbPath = Path.Combine(root, "CustomerIssues.db");
        var backupDir = Path.Combine(root, "Backups");
        var attachmentsDir = Path.Combine(root, "Attachments");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(attachmentsDir);

        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var fileManager = new FileManagerService(attachmentsDir, session);
        var factory = new SimpleDbContextFactory(dbPath);
        var backupService = new BackupService(
            dbPath,
            backupDir,
            loggingService: null,
            currentUserSession: session,
            settingsService: settingsService,
            contextFactory: factory,
            fileManagerService: fileManager,
            attachmentsDirectory: attachmentsDir);

        var migrationService = new DatabaseMigrationService(backupService);
        await using (var ctx = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(ctx, backupDir);
            await ctx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        var caseService = new CaseService(factory, fileManager, session);
        return (dbPath, backupDir, attachmentsDir, session, fileManager, caseService, backupService);
    }

    #region 1. Full ZIP Backup & Restore, Zip Slip, Checksums & Rollback

    [Fact]
    public async Task FullZipBackupAndRestore_EndToEnd_PackagesDbAttachmentsManifestAndRestoresCleanly()
    {
        var (dbPath, backupDir, attachmentsDir, _, fileManager, caseService, backupService) =
            await CreateFullEnvironmentAsync("full_zip_e2e");

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل النسخة الكاملة",
            SubscriberNumber = "01/02/03/04/05/06/07",
            CategoryId = 1,
            Category = null!,
            Status = "جديدة",
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        var seedFile = Path.Combine(_tempRoot, "meter_scan.pdf");
        await File.WriteAllTextAsync(seedFile, "PDF-CONTENT-ORIGINAL-V1", Encoding.UTF8);
        var copiedPhysical = fileManager.CopyFileToCaseFolder(seedFile, createdCase.Id);
        var addedAttachment = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = Path.GetFileName(copiedPhysical),
            FilePath = copiedPhysical,
            FileType = ".pdf",
            FileSize = new FileInfo(copiedPhysical).Length,
            UploadedById = 1
        }, actorId: 1, isCopiedToCaseFolder: true);

        // Stored path MUST be portable relative Case_{id}/...
        Assert.Equal($"Case_{createdCase.Id}/meter_scan.pdf", addedAttachment.FilePath);

        // Add one missing-file record to verify missing-attachment reporting
        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = "ghost_file.pdf",
            FilePath = $"Case_{createdCase.Id}/ghost_file.pdf",
            FileType = ".pdf",
            UploadedById = 1
        }, actorId: 1, isCopiedToCaseFolder: true);

        // Create full ZIP backup
        var fullResult = await backupService.CreateFullBackupAsync();
        Assert.True(File.Exists(fullResult.ZipFilePath));
        Assert.EndsWith(".zip", fullResult.ZipFilePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, fullResult.AttachmentCount);
        Assert.Single(fullResult.MissingAttachmentFiles);
        Assert.Contains("ghost_file.pdf", fullResult.MissingAttachmentFiles[0]);

        // Verify ZIP contains manifest.json, DB entry, and attachment entry
        var validation = await backupService.ValidateBackupFileAsync(fullResult.ZipFilePath);
        Assert.True(validation.IsValid, validation.ErrorMessage);
        Assert.True(validation.IsFullZipBackup);
        Assert.Equal(1, validation.AttachmentCount);

        // Mutate live DB AND live Attachments after the backup
        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل جديد بعد النسخة",
            SubscriberNumber = "09/09/09/09/09/09/09",
            CategoryId = 1,
            Category = null!,
            Status = "قيد التنفيذ",
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        File.Delete(copiedPhysical);
        var extraLiveAttachment = Path.Combine(attachmentsDir, "Case_999", "after_backup.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(extraLiveAttachment)!);
        await File.WriteAllTextAsync(extraLiveAttachment, "should-be-replaced");

        // Restore the full ZIP backup
        var restoreResult = await backupService.RestoreBackupAsync(fullResult.ZipFilePath);
        Assert.True(restoreResult.IsFullZipRestore);
        Assert.Equal(1, restoreResult.RestoredAttachmentsCount);
        Assert.NotNull(restoreResult.SafetyBackupPath);
        Assert.True(File.Exists(restoreResult.SafetyBackupPath));
        Assert.EndsWith(".zip", restoreResult.SafetyBackupPath!, StringComparison.OrdinalIgnoreCase);

        // Live DB should contain ONLY the backed-up case + post-restore audit entry
        var casesAfter = (await caseService.GetAllCasesAsync()).ToList();
        Assert.Single(casesAfter);
        Assert.Equal("عميل النسخة الكاملة", casesAfter[0].CustomerName);

        // Live Attachments should have restored meter_scan.pdf and removed post-backup extra file
        var resolvedRestored = fileManager.ResolveAttachmentPath(addedAttachment.FilePath);
        Assert.True(File.Exists(resolvedRestored));
        Assert.Equal("PDF-CONTENT-ORIGINAL-V1", await File.ReadAllTextAsync(resolvedRestored, Encoding.UTF8));
        Assert.False(File.Exists(extraLiveAttachment));

        // Verify post-restore audit log entry was written safely inside restored DB
        await using var auditCtx = CreateContext(dbPath);
        var restoreAudit = await auditCtx.AuditLogs
            .AsNoTracking()
            .FirstOrDefaultAsync(l => l.ActionType == "استعادة نسخة احتياطية");
        Assert.NotNull(restoreAudit);
        Assert.Contains("ZIP", restoreAudit!.ActionDescription);
    }

    [Fact]
    public async Task ValidateAndRestoreFullZip_RejectsZipSlipPathTraversalEntries()
    {
        var (_, _, _, _, _, _, backupService) = await CreateFullEnvironmentAsync("zip_slip");

        var maliciousZip = Path.Combine(_tempRoot, "malicious_zipslip.zip");
        using (var fs = new FileStream(maliciousZip, FileMode.Create, FileAccess.ReadWrite))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var evilEntry = archive.CreateEntry("../escaped_evil.txt");
            using var writer = new StreamWriter(evilEntry.Open());
            writer.Write("evil payload");
        }

        var validation = await backupService.ValidateBackupFileAsync(maliciousZip);
        Assert.False(validation.IsValid);
        Assert.Contains("Zip Slip", validation.ErrorMessage);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => backupService.RestoreBackupAsync(maliciousZip));

        // Also test absolute path entry rejection
        var absoluteEntryZip = Path.Combine(_tempRoot, "absolute_entry.zip");
        using (var fs = new FileStream(absoluteEntryZip, FileMode.Create, FileAccess.ReadWrite))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            var entry = archive.CreateEntry("C:/Windows/evil.txt");
            using var writer = new StreamWriter(entry.Open());
            writer.Write("evil");
        }

        var absValidation = await backupService.ValidateBackupFileAsync(absoluteEntryZip);
        Assert.False(absValidation.IsValid);
    }

    [Fact]
    public async Task ValidateFullZip_RejectsCorruptZipAndTamperedChecksum()
    {
        var (_, _, _, _, fileManager, caseService, backupService) =
            await CreateFullEnvironmentAsync("zip_tamper");

        var c = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل فحص البصمة",
            CategoryId = 1,
            Category = null!,
            Status = "جديدة",
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        var seed = Path.Combine(_tempRoot, "tamper_seed.txt");
        await File.WriteAllTextAsync(seed, "AUTHENTIC-DATA");
        var copied = fileManager.CopyFileToCaseFolder(seed, c.Id);
        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = c.Id,
            FileName = "tamper_seed.txt",
            FilePath = copied,
            UploadedById = 1
        }, 1, true);

        var fullResult = await backupService.CreateFullBackupAsync();

        // 1. Corrupt non-ZIP bytes with .zip extension
        var corruptZip = Path.Combine(_tempRoot, "not_a_zip.zip");
        await File.WriteAllTextAsync(corruptZip, "this is definitely not a valid zip archive at all");
        var corruptValidation = await backupService.ValidateBackupFileAsync(corruptZip);
        Assert.False(corruptValidation.IsValid);

        // 2. Tamper with an attachment inside a valid ZIP without updating manifest.json SHA-256
        var tamperedZip = Path.Combine(_tempRoot, "tampered_checksum.zip");
        File.Copy(fullResult.ZipFilePath, tamperedZip, overwrite: true);
        using (var fs = new FileStream(tamperedZip, FileMode.Open, FileAccess.ReadWrite))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Update))
        {
            var attEntry = archive.Entries.First(e => e.FullName.StartsWith("attachments/", StringComparison.OrdinalIgnoreCase));
            var entryName = attEntry.FullName;
            attEntry.Delete();
            var replacement = archive.CreateEntry(entryName);
            using var writer = new StreamWriter(replacement.Open());
            writer.Write("TAMPERED-MALICIOUS-DATA");
        }

        var tamperValidation = await backupService.ValidateBackupFileAsync(tamperedZip);
        Assert.False(tamperValidation.IsValid);
        Assert.Contains("SHA-256", tamperValidation.ErrorMessage);
    }

    [Fact]
    public async Task RestoreFullZip_RollsBackBothDatabaseAndAttachments_WhenPostRestoreMigrationFails()
    {
        var (_, _, attachmentsDir, _, fileManager, caseService, backupService) =
            await CreateFullEnvironmentAsync("zip_rollback");

        var originalCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل النسخة القديمة",
            CategoryId = 1,
            Category = null!,
            Status = "جديدة",
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        var seedOld = Path.Combine(_tempRoot, "old_doc.txt");
        await File.WriteAllTextAsync(seedOld, "OLD-ATTACHMENT");
        var oldCopy = fileManager.CopyFileToCaseFolder(seedOld, originalCase.Id);
        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = originalCase.Id,
            FileName = "old_doc.txt",
            FilePath = oldCopy,
            UploadedById = 1
        }, 1, true);

        var fullZip = await backupService.CreateFullBackupAsync();

        // Now add new live data & live attachment that MUST survive rollback
        var liveCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل حالي لازم يرجع بعد Rollback",
            CategoryId = 1,
            Category = null!,
            Status = "قيد التنفيذ",
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        var seedLive = Path.Combine(_tempRoot, "live_doc.txt");
        await File.WriteAllTextAsync(seedLive, "LIVE-ATTACHMENT-MUST-SURVIVE");
        var liveCopy = fileManager.CopyFileToCaseFolder(seedLive, liveCase.Id);
        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = liveCase.Id,
            FileName = "live_doc.txt",
            FilePath = liveCopy,
            UploadedById = 1
        }, 1, true);

        // Simulate failure during post-restore migration AFTER DB and Attachments were swapped
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            backupService.RestoreBackupAsync(
                fullZip.ZipFilePath,
                runPostRestoreMigrationsAsync: () => throw new InvalidOperationException("محاكاة فشل الترحيل بعد الاستبدال")));

        // Verify BOTH live DB and live Attachments were rolled back intact
        var liveCasesAfterRollback = (await caseService.GetAllCasesAsync()).ToList();
        Assert.Equal(2, liveCasesAfterRollback.Count);
        Assert.Contains(liveCasesAfterRollback, c => c.CustomerName == "عميل حالي لازم يرجع بعد Rollback");

        var expectedLiveAttPath = Path.Combine(attachmentsDir, $"Case_{liveCase.Id}", "live_doc.txt");
        Assert.True(File.Exists(expectedLiveAttPath));
        Assert.Equal("LIVE-ATTACHMENT-MUST-SURVIVE", await File.ReadAllTextAsync(expectedLiveAttPath));
    }

    #endregion

    #region 2. GFS Rotation, Secondary Backup Replication & Health Status

    [Fact]
    public void GfsRotation_KeepsDaily30DaysAndWeekly12Weeks_ProtectsNewestSafetyAndArbitraryUserFiles()
    {
        var root = Path.Combine(_tempRoot, "gfs_rotation");
        var dbPath = Path.Combine(root, "CustomerIssues.db");
        var backupDir = Path.Combine(root, "Backups");
        var settingsPath = Path.Combine(root, "settings.json");
        Directory.CreateDirectory(backupDir);

        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var settings = new SettingsService(settingsPath, session);
        settings.SetBackupCount(5);
        settings.SetBackupRetention(30);
        settings.SetWeeklyBackupRetentionWeeks(12);

        var nowUtc = DateTime.UtcNow;

        // 1. Daily tier (< 30 days): 2 backups on same day (5 days ago) + 1 backup 15 days ago
        var day5Newer = Path.Combine(backupDir, "backup_day5_newer.db");
        var day5Older = Path.Combine(backupDir, "backup_day5_older.db");
        var day15 = Path.Combine(backupDir, "backup_day15.db");
        File.WriteAllText(day5Newer, "d5n");
        File.WriteAllText(day5Older, "d5o");
        File.WriteAllText(day15, "d15");
        File.SetCreationTimeUtc(day5Newer, nowUtc.AddDays(-5));
        File.SetCreationTimeUtc(day5Older, nowUtc.AddDays(-5).AddHours(-3));
        File.SetCreationTimeUtc(day15, nowUtc.AddDays(-15));

        // 2. Weekly tier (31..84 days): 2 backups in the same older week (~45 days ago) -> keep newer, delete older
        var weekAnchor = nowUtc.Date.AddDays(-45);
        // Move anchor to Wednesday of that week so +1h stays in same ISO week
        while (weekAnchor.DayOfWeek != DayOfWeek.Wednesday)
        {
            weekAnchor = weekAnchor.AddDays(-1);
        }
        var weekKeep = Path.Combine(backupDir, "backup_week_keep.db");
        var weekDrop = Path.Combine(backupDir, "backup_week_drop.db");
        File.WriteAllText(weekKeep, "wk");
        File.WriteAllText(weekDrop, "wd");
        File.SetCreationTimeUtc(weekKeep, weekAnchor.AddHours(12));
        File.SetCreationTimeUtc(weekDrop, weekAnchor.AddHours(2));

        // 3. Expired beyond 12 weeks (120 days ago) -> deleted
        var ancient = Path.Combine(backupDir, "backup_ancient.db");
        File.WriteAllText(ancient, "old");
        File.SetCreationTimeUtc(ancient, nowUtc.AddDays(-120));

        // 4. Safety backup (200 days ago) & arbitrary user file -> MUST NEVER BE DELETED
        var safetyBackup = Path.Combine(backupDir, "pre_restore_2024-01-01_00-00-00_abc.db");
        var userCustomFile = Path.Combine(backupDir, "important_manual_notes.db");
        File.WriteAllText(safetyBackup, "safety");
        File.WriteAllText(userCustomFile, "user-file");
        File.SetCreationTimeUtc(safetyBackup, nowUtc.AddDays(-200));
        File.SetCreationTimeUtc(userCustomFile, nowUtc.AddDays(-200));

        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, settingsService: settings);
        backupService.CleanupOldBackups();

        Assert.True(File.Exists(day5Newer));
        Assert.True(File.Exists(day15));
        Assert.True(File.Exists(weekKeep));
        Assert.False(File.Exists(weekDrop));
        Assert.False(File.Exists(ancient));
        Assert.True(File.Exists(safetyBackup));
        Assert.True(File.Exists(userCustomFile));
    }

    [Fact]
    public async Task SecondaryBackupFolder_ReplicatesWhenAvailable_AndFlagsWarningWhenUnreachable()
    {
        var root = Path.Combine(_tempRoot, "secondary_backup");
        var settingsPath = Path.Combine(root, "settings.json");
        var secondaryDir = Path.Combine(root, "ExternalDriveBackups");
        Directory.CreateDirectory(root);

        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());
        var settings = new SettingsService(settingsPath, session);
        settings.SetSecondaryBackupFolder(secondaryDir);

        var (_, _, _, _, _, _, backupService) = await CreateFullEnvironmentAsync("secondary_backup", settings);

        var fullResult = await backupService.CreateFullBackupAsync();
        Assert.True(fullResult.SecondaryCopyAttempted);
        Assert.True(fullResult.SecondaryCopySucceeded);
        Assert.NotNull(fullResult.SecondaryCopyPath);
        Assert.True(File.Exists(fullResult.SecondaryCopyPath));

        var healthyStatus = backupService.GetBackupHealthStatus();
        Assert.False(healthyStatus.HasWarning);
        Assert.False(healthyStatus.IsStale);

        // Now point secondary folder to an invalid/blocked path (a regular file blocking directory creation)
        var blockedPath = Path.Combine(root, "blocked_file");
        await File.WriteAllTextAsync(blockedPath, "not-a-folder");
        settings.SetSecondaryBackupFolder(blockedPath);

        // Primary backup MUST still succeed while reporting secondary failure cleanly
        var secondResult = await backupService.CreateFullBackupAsync();
        Assert.True(File.Exists(secondResult.ZipFilePath));
        Assert.True(secondResult.SecondaryCopyAttempted);
        Assert.False(secondResult.SecondaryCopySucceeded);
        Assert.False(string.IsNullOrWhiteSpace(secondResult.SecondaryCopyError));

        var warningStatus = backupService.GetBackupHealthStatus();
        Assert.True(warningStatus.HasWarning);
        Assert.True(warningStatus.HasSecondaryFailure);
        Assert.False(string.IsNullOrWhiteSpace(warningStatus.WarningMessage));
    }

    #endregion

    #region 3. Relative Attachment Paths, Portability, Migration SQL & Linked Migration Tool

    [Fact]
    public async Task RelativeAttachmentPaths_SurviveSimulatedAppFolderRelocation_AndPreserveExternalLinks()
    {
        var originalAppRoot = Path.Combine(_tempRoot, "OriginalPC");
        var originalDb = Path.Combine(originalAppRoot, "CustomerIssues.db");
        var originalAttachments = Path.Combine(originalAppRoot, "Attachments");
        var originalBackups = Path.Combine(originalAppRoot, "Backups");
        var externalDir = Path.Combine(_tempRoot, "SharedExternalDocs");
        Directory.CreateDirectory(originalAttachments);
        Directory.CreateDirectory(externalDir);

        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var originalFileManager = new FileManagerService(originalAttachments, session);
        var originalFactory = new SimpleDbContextFactory(originalDb);
        var originalBackup = new BackupService(originalDb, originalBackups, currentUserSession: session, fileManagerService: originalFileManager, attachmentsDirectory: originalAttachments);
        await using (var ctx = CreateContext(originalDb))
        {
            await new DatabaseMigrationService(originalBackup).InitializeDatabaseAsync(ctx, originalBackups);
            await ctx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        var originalCaseService = new CaseService(originalFactory, originalFileManager, session);
        var c = await originalCaseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل قابلية النقل",
            CategoryId = 1,
            Category = null!,
            Status = "جديدة",
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        var managedSeed = Path.Combine(_tempRoot, "portable_photo.jpg");
        await File.WriteAllTextAsync(managedSeed, "IMAGE-BYTES");
        var copiedPhysical = originalFileManager.CopyFileToCaseFolder(managedSeed, c.Id);

        var managedAtt = await originalCaseService.AddAttachmentAsync(new Attachment
        {
            CaseId = c.Id,
            FileName = "portable_photo.jpg",
            FilePath = copiedPhysical,
            UploadedById = 1
        }, 1, isCopiedToCaseFolder: true);

        var externalFile = Path.Combine(externalDir, "external_contract.pdf");
        await File.WriteAllTextAsync(externalFile, "EXTERNAL-CONTRACT");
        var externalAtt = await originalCaseService.AddAttachmentAsync(new Attachment
        {
            CaseId = c.Id,
            FileName = "external_contract.pdf",
            FilePath = externalFile,
            UploadedById = 1
        }, 1, isCopiedToCaseFolder: false);

        // Managed stored as relative; external stored untouched as absolute
        Assert.Equal($"Case_{c.Id}/portable_photo.jpg", managedAtt.FilePath);
        Assert.Equal(externalFile, externalAtt.FilePath);

        // Simulate moving the ENTIRE app folder to a brand-new location/drive
        var relocatedAppRoot = Path.Combine(_tempRoot, "RelocatedPC_DriveD");
        SqliteConnection.ClearAllPools();
        Directory.Move(originalAppRoot, relocatedAppRoot);

        var relocatedAttachments = Path.Combine(relocatedAppRoot, "Attachments");
        var relocatedFileManager = new FileManagerService(relocatedAttachments, session);

        // Relative managed path resolves directly inside the relocated folder
        var resolvedRelocated = relocatedFileManager.ResolveAttachmentPath(managedAtt.FilePath);
        Assert.True(File.Exists(resolvedRelocated));
        Assert.StartsWith(Path.GetFullPath(relocatedAttachments), resolvedRelocated, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("IMAGE-BYTES", await File.ReadAllTextAsync(resolvedRelocated));
        Assert.True(relocatedFileManager.IsManagedAttachmentPath(managedAtt.FilePath));

        // Legacy unmigrated absolute path pointing to old .../Attachments/Case_{id}/... ALSO resolves gracefully after relocation!
        var legacyOldAbsPath = Path.Combine(originalAttachments, $"Case_{c.Id}", "portable_photo.jpg");
        var resolvedFromLegacyAbs = relocatedFileManager.ResolveAttachmentPath(legacyOldAbsPath);
        Assert.True(File.Exists(resolvedFromLegacyAbs));
        Assert.Equal("IMAGE-BYTES", await File.ReadAllTextAsync(resolvedFromLegacyAbs));

        // External linked file stays untouched and readable
        Assert.False(relocatedFileManager.IsManagedAttachmentPath(externalAtt.FilePath));
        Assert.Equal(externalFile, relocatedFileManager.ResolveAttachmentPath(externalAtt.FilePath));
        Assert.True(File.Exists(relocatedFileManager.ResolveAttachmentPath(externalAtt.FilePath)));
    }

    [Fact]
    public async Task MigrateAttachmentPathsToRelative_SqlMigration_NormalizesManagedOnlyAndPreservesExternalAndTraversal()
    {
        var dbPath = Path.Combine(_tempRoot, "migration13_sql.db");
        var backupDir = Path.Combine(_tempRoot, "migration13_backups");
        var backupService = new BackupService(dbPath, backupDir);

        await using (var ctx = CreateContext(dbPath))
        {
            // Migrate up to migration #12 (AddCategoryIsActive), then seed rows, then apply migration #13!
            var migrator = ctx.Database.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
            await migrator.MigrateAsync("20261230165117_AddCategoryIsActive");

            ctx.Cases.Add(new Case
            {
                Id = 15,
                CustomerName = "عميل اختبار الترحيل",
                CategoryId = 1,
                Category = null!,
                Status = "جديدة",
                CreatedDate = DateTime.Now,
                CreatedById = 1,
                CreatedBy = null!
            });
            await ctx.SaveChangesAsync();

            ctx.Attachments.AddRange(
                new Attachment { CaseId = 15, FileName = "a.jpg", FilePath = @"C:\OldApp\Attachments\Case_15\a.jpg", UploadedById = 1 },
                new Attachment { CaseId = 15, FileName = "b.pdf", FilePath = "Attachments/Case_15/sub/b.pdf", UploadedById = 1 },
                new Attachment { CaseId = 15, FileName = "c.png", FilePath = @"Case_15\c.png", UploadedById = 1 },
                new Attachment { CaseId = 15, FileName = "ext.docx", FilePath = @"D:\MyDocs\Contracts\ext.docx", UploadedById = 1 },
                new Attachment { CaseId = 15, FileName = "bad.txt", FilePath = @"C:\OldApp\Attachments\Case_15\..\secret.txt", UploadedById = 1 }
            );
            await ctx.SaveChangesAsync();
            await ctx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        // Now run full migration (applies #13 MigrateAttachmentPathsToRelative)
        await using (var ctx2 = CreateContext(dbPath))
        {
            var migrationResult = await new DatabaseMigrationService(backupService).InitializeDatabaseAsync(ctx2, backupDir);
            Assert.Contains(migrationResult.AppliedMigrations, m => m.EndsWith("_MigrateAttachmentPathsToRelative", StringComparison.Ordinal));

            var rows = await ctx2.Attachments.AsNoTracking().OrderBy(a => a.FileName).ToListAsync();
            Assert.Equal("Case_15/a.jpg", rows.Single(r => r.FileName == "a.jpg").FilePath);
            Assert.Equal("Case_15/sub/b.pdf", rows.Single(r => r.FileName == "b.pdf").FilePath);
            Assert.Equal("Case_15/c.png", rows.Single(r => r.FileName == "c.png").FilePath);
            Assert.Equal(@"D:\MyDocs\Contracts\ext.docx", rows.Single(r => r.FileName == "ext.docx").FilePath);
            Assert.Equal(@"C:\OldApp\Attachments\Case_15\..\secret.txt", rows.Single(r => r.FileName == "bad.txt").FilePath);
        }
    }

    [Fact]
    public async Task MigrateLinkedAttachmentsAsync_CopiesExistingLinksReportsMissingAndEnforcesAdminRbac()
    {
        var (_, _, _, session, fileManager, caseService, _) =
            await CreateFullEnvironmentAsync("migrate_linked");

        var c = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل المرفقات المربوطة",
            CategoryId = 1,
            Category = null!,
            Status = "جديدة",
            CreatedById = 1,
            CreatedBy = null!
        }, 1);

        var externalGood = Path.Combine(_tempRoot, "linked_good.txt");
        await File.WriteAllTextAsync(externalGood, "MIGRATE-ME");
        var missingExternal = Path.Combine(_tempRoot, "does_not_exist_linked.pdf");

        var goodAtt = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = c.Id,
            FileName = "linked_good.txt",
            FilePath = externalGood,
            UploadedById = 1
        }, 1, isCopiedToCaseFolder: false);

        var missingAtt = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = c.Id,
            FileName = "does_not_exist_linked.pdf",
            FilePath = missingExternal,
            UploadedById = 1
        }, 1, isCopiedToCaseFolder: false);

        // Non-admin must be rejected
        session.SetCurrentUser(CreateRegularEmployee());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => caseService.MigrateLinkedAttachmentsAsync());

        // Admin executes migration
        session.SetCurrentUser(CreateAdminUser());
        var result = await caseService.MigrateLinkedAttachmentsAsync(actorId: 1);

        Assert.Equal(2, result.TotalScanned);
        Assert.Equal(1, result.MigratedCount);
        Assert.Equal(0, result.AlreadyManagedCount);
        Assert.Single(result.MissingOrFailedFiles);
        Assert.Contains("does_not_exist_linked.pdf", result.MissingOrFailedFiles[0]);

        var reloaded = await caseService.GetCaseByIdAsync(c.Id);
        var migratedRow = reloaded.Attachments.Single(a => a.Id == goodAtt.Id);
        Assert.Equal($"Case_{c.Id}/linked_good.txt", migratedRow.FilePath);
        Assert.True(File.Exists(fileManager.ResolveAttachmentPath(migratedRow.FilePath)));
        Assert.True(File.Exists(externalGood)); // Original preserved

        var missingRow = reloaded.Attachments.Single(a => a.Id == missingAtt.Id);
        Assert.Equal(missingExternal, missingRow.FilePath);
    }

    [Fact]
    public async Task MigrateManagedAttachmentsDirectoryAsync_MovesCaseFoldersSafely()
    {
        var oldDir = Path.Combine(_tempRoot, "OldManagedAtt");
        var newDir = Path.Combine(_tempRoot, "NewManagedAtt");
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());
        var fm = new FileManagerService(oldDir, session);

        var seed = Path.Combine(_tempRoot, "relocate_me.txt");
        await File.WriteAllTextAsync(seed, "MOVE-FOLDER-CONTENT");
        var oldCopy = fm.CopyFileToCaseFolder(seed, caseId: 77);
        Assert.True(File.Exists(oldCopy));

        var moveResult = await fm.MigrateManagedAttachmentsDirectoryAsync(oldDir, newDir);
        Assert.Equal(1, moveResult.MovedFilesCount);
        Assert.Empty(moveResult.FailedFiles);
        Assert.False(File.Exists(oldCopy));

        var movedPath = Path.Combine(newDir, "Case_77", "relocate_me.txt");
        Assert.True(File.Exists(movedPath));
        Assert.Equal("MOVE-FOLDER-CONTENT", await File.ReadAllTextAsync(movedPath));
    }

    #endregion

    #region 4. Startup Write-Permission Validator

    [Fact]
    public void StartupEnvironmentValidator_SucceedsOnWritableWorkspace_AndDetectsReadOnlyOrMissingExplicitDb()
    {
        var writableRoot = Path.Combine(_tempRoot, "WritableApp");
        Directory.CreateDirectory(writableRoot);

        var okResult = StartupEnvironmentValidator.Validate(
            baseDirectory: writableRoot,
            configuredDatabasePath: "CustomerIssues.db",
            configuredAttachmentsFolder: string.Empty,
            configuredBackupsDirectory: "Backups");
        Assert.True(okResult.IsSuccess, okResult.FormattedArabicMessage);

        // 1. Read-only existing DB file must be flagged with actionable Arabic guidance
        var dbFile = Path.Combine(writableRoot, "CustomerIssues.db");
        File.WriteAllText(dbFile, "dummy");
        File.SetAttributes(dbFile, FileAttributes.ReadOnly);
        try
        {
            var roResult = StartupEnvironmentValidator.Validate(
                baseDirectory: writableRoot,
                configuredDatabasePath: "CustomerIssues.db",
                configuredAttachmentsFolder: string.Empty,
                configuredBackupsDirectory: "Backups");

            Assert.False(roResult.IsSuccess);
            Assert.True(roResult.HasReadOnlyOrPermissionError);
            Assert.Contains("للقراءة فقط", roResult.FormattedArabicMessage);
        }
        finally
        {
            File.SetAttributes(dbFile, FileAttributes.Normal);
        }

        // 2. Missing explicit custom database path must be flagged
        var missingCustomDb = Path.Combine(_tempRoot, "DisconnectedDrive", "Custom.db");
        var missingResult = StartupEnvironmentValidator.Validate(
            baseDirectory: writableRoot,
            configuredDatabasePath: missingCustomDb,
            configuredAttachmentsFolder: string.Empty,
            configuredBackupsDirectory: "Backups");

        Assert.False(missingResult.IsSuccess);
        Assert.True(missingResult.HasMissingExplicitDatabasePath);
        Assert.Contains("غير موجود", missingResult.FormattedArabicMessage);

        // 3. Non-existent base directory fails write probe cleanly
        var nonexistentBase = Path.Combine(_tempRoot, "DoesNotExistAtAll");
        var badBaseResult = StartupEnvironmentValidator.Validate(nonexistentBase);
        Assert.False(badBaseResult.IsSuccess);
        Assert.True(badBaseResult.HasReadOnlyOrPermissionError);
    }

    #endregion

    #region 5. Atomic settings.json Persistence & Corrupt-File Recovery

    [Fact]
    public void SettingsService_AtomicWritesLeaveNoTempFiles_AndSequentialUpdatesPersistReliably()
    {
        var dir = Path.Combine(_tempRoot, "atomic_settings");
        Directory.CreateDirectory(dir);
        var settingsPath = Path.Combine(dir, "settings.json");

        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var service = new SettingsService(settingsPath, session);

        // Constructor does not write before first explicit save
        Assert.False(File.Exists(settingsPath));

        for (int i = 1; i <= 15; i++)
        {
            service.SetBackupCount(i);
            service.SetBackupRetention(20 + i);
            service.SetWeeklyBackupRetentionWeeks(i);
        }

        Assert.True(File.Exists(settingsPath));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));

        // Reload in fresh instance and verify integrity
        var reloaded = new SettingsService(settingsPath, session);
        Assert.Equal(15, reloaded.GetBackupCount());
        Assert.Equal(35, reloaded.GetBackupRetention());
        Assert.Equal(15, reloaded.GetWeeklyBackupRetentionWeeks());
    }

    [Fact]
    public void SettingsService_CorruptOrZeroByteSettings_BacksUpCorruptFileLogsErrorAndFallsBackToDefaults()
    {
        var dir = Path.Combine(_tempRoot, "corrupt_settings");
        Directory.CreateDirectory(dir);
        var settingsPath = Path.Combine(dir, "settings.json");
        var logger = new CapturingLoggingService();

        File.WriteAllText(settingsPath, "{ invalid json ::: truncated");

        var service = new SettingsService(settingsPath, currentUserSession: null, loggingService: logger);

        // Safe defaults restored without crashing
        Assert.Equal(SettingsService.DefaultAttachmentMode, service.GetAttachmentManagementMode());
        Assert.Equal(30, service.GetBackupRetention());
        Assert.Equal(SettingsService.DefaultWeeklyBackupRetentionWeeks, service.GetWeeklyBackupRetentionWeeks());
        Assert.False(string.IsNullOrWhiteSpace(service.GetLastLoadWarning()));

        // Corrupt copy preserved on disk and full error logged
        var corruptBackups = Directory.GetFiles(dir, "settings.json.corrupt-*");
        Assert.Single(corruptBackups);
        Assert.Equal("{ invalid json ::: truncated", File.ReadAllText(corruptBackups[0]));
        Assert.NotEmpty(logger.Errors);
    }

    [Fact]
    public void SettingsService_SaveFailureOnReadOnlyFile_ThrowsAndRollsBackInMemoryState()
    {
        var dir = Path.Combine(_tempRoot, "ro_settings");
        Directory.CreateDirectory(dir);
        var settingsPath = Path.Combine(dir, "settings.json");
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var service = new SettingsService(settingsPath, session);
        service.SetBackupCount(12);

        // Lock the target file exclusively so atomic replace fails
        using (new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Throws<IOException>(() => service.SetBackupCount(50));
        }

        // In-memory state must remain rolled back to 12
        Assert.Equal(12, service.GetBackupCount());
    }

    #endregion

    #region 6. Single-Instance Mutex Guard

    [Fact]
    public async Task SingleInstanceGuard_BlocksSecondAcquisitionForSameScope_AllowsDifferentScopeAndReacquireAfterDispose()
    {
        var scopeA = Path.Combine(_tempRoot, "InstanceScopeA");
        var scopeB = Path.Combine(_tempRoot, "InstanceScopeB");

        Assert.True(SingleInstanceGuard.TryAcquire(scopeA, out var guardA1, out _));
        Assert.NotNull(guardA1);

        try
        {
            // Second acquisition from another thread for the SAME scope must be blocked
            // (Mutex is re-entrant on the same thread in .NET, so test concurrent acquisition on a background thread!)
            bool secondThreadAcquired = await Task.Run(() =>
            {
                bool acquired = SingleInstanceGuard.TryAcquire(scopeA, out var guardA2, out _);
                guardA2?.Dispose();
                return acquired;
            });

            Assert.False(secondThreadAcquired);

            // Different scope succeeds concurrently
            Assert.True(SingleInstanceGuard.TryAcquire(scopeB, out var guardB, out _));
            Assert.NotNull(guardB);
            guardB!.Dispose();
        }
        finally
        {
            guardA1!.Dispose();
        }

        // After disposal, re-acquisition from another thread succeeds cleanly
        bool reacquired = await Task.Run(() =>
        {
            bool acquired = SingleInstanceGuard.TryAcquire(scopeA, out var guardAfterDispose, out _);
            guardAfterDispose?.Dispose();
            return acquired;
        });

        Assert.True(reacquired);
    }

    #endregion
}
