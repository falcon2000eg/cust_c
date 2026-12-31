using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class AttachmentActionsTests : IDisposable
{
    private readonly string _tempRoot;

    public AttachmentActionsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"AttachmentActionsTests_{Guid.NewGuid():N}");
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

    private sealed class TestAppDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public TestAppDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
                .Options;
        }

        public AppDbContext CreateDbContext() => new AppDbContext(_options);
    }

    private sealed class TestSettingsStub : ISettingsService
    {
        public string DatabasePath { get; set; } = string.Empty;
        public string CustomAttachmentsFolder { get; set; } = string.Empty;

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged { add { } remove { } }
        public string GetAttachmentManagementMode() => "MoveToFolder";
        public void SetAttachmentManagementMode(string mode) { }
        public string GetCustomAttachmentsFolder() => CustomAttachmentsFolder;
        public void SetCustomAttachmentsFolder(string folderPath) => CustomAttachmentsFolder = folderPath;
        public bool GetOrganizeByDate() => true;
        public void SetOrganizeByDate(bool organizeByDate) { }
        public bool GetShowNotifications() => true;
        public void SetShowNotifications(bool showNotifications) { }
        public string GetLanguage() => "ar";
        public void SetLanguage(string language) { }
        public bool GetAutoBackup() => true;
        public void SetAutoBackup(bool autoBackup) { }
        public int GetBackupCount() => 10;
        public void SetBackupCount(int count) { }
        public int GetBackupRetention() => 30;
        public void SetBackupRetention(int days) { }
        public string GetDatabasePath() => DatabasePath;
        public void SetDatabasePath(string path) => DatabasePath = path;
        public Task<bool> ExportSettingsAsync(string filePath) => Task.FromResult(true);
        public Task<bool> ImportSettingsAsync(string filePath) => Task.FromResult(true);
        public Task<string> GetSettingsAsJsonAsync() => Task.FromResult("{}");
        public Task<bool> LoadSettingsFromJsonAsync(string json) => Task.FromResult(true);
        public bool ValidateSettings() => true;
        public List<string> GetValidationErrors() => new();
        public void ResetToDefaults() { }
    }

    private async Task<(TestAppDbContextFactory Factory, CaseService CaseService, FileManagerService FileManager, string DbPath, string AttachmentsDir, Case SourceCase, Case TargetCase)>
        CreateTestEnvironmentAsync(string scenarioName)
    {
        var scenarioDir = Path.Combine(_tempRoot, scenarioName);
        Directory.CreateDirectory(scenarioDir);

        var dbPath = Path.Combine(scenarioDir, "test.db");
        var backupDir = Path.Combine(scenarioDir, "backups");
        var attachmentsDir = Path.Combine(scenarioDir, "Attachments");

        var factory = new TestAppDbContextFactory(dbPath);
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir), factory);
        await migrationService.InitializeDatabaseAsync(backupDir);

        var fileManager = new FileManagerService(attachmentsDir);
        var caseService = new CaseService(factory, fileManager);

        var sourceCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "أحمد منصور",
            SubscriberNumber = "01/02/03/04/05/06/01",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ProblemDescription = "مشكلة القضية المصدر",
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        var targetCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "منى عبد الرحمن",
            SubscriberNumber = "01/02/03/04/05/06/02",
            CategoryId = 2,
            Category = null!,
            Status = CaseStatuses.InProgress,
            ProblemDescription = "مشكلة القضية المستهدفة",
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        return (factory, caseService, fileManager, dbPath, attachmentsDir, sourceCase, targetCase);
    }

    private static void AssertFlatAuditJson(string? json)
    {
        Assert.False(string.IsNullOrWhiteSpace(json));
        Assert.True(json!.Length < 2048, $"Audit JSON should stay compact (<2048 chars), actual: {json.Length}");

        string[] forbiddenKeys =
        {
            "$id", "$ref", "$values",
            "Case", "PerformedBy", "UploadedBy", "Attachments", "AuditLogs", "Correspondences"
        };

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
        foreach (var forbidden in forbiddenKeys)
        {
            Assert.False(doc.RootElement.TryGetProperty(forbidden, out _),
                $"Audit JSON must not contain navigation/reference property '{forbidden}'.");
        }
    }

    [Fact]
    public async Task MoveAttachmentToCaseAsync_ManagedFile_MovesPhysicallyUpdatesDbAndWritesDualFlatAuditLogs()
    {
        var (_, caseService, fileManager, _, attachmentsDir, sourceCase, targetCase) =
            await CreateTestEnvironmentAsync("managed_move");

        var externalSeed = Path.Combine(_tempRoot, "managed_move_seed.pdf");
        byte[] content = Encoding.UTF8.GetBytes("بيانات فاتورة مرفق مدار");
        await File.WriteAllBytesAsync(externalSeed, content);

        string managedSourcePath = fileManager.CopyFileToCaseFolder(externalSeed, sourceCase.Id);
        Assert.True(fileManager.IsManagedAttachmentPath(managedSourcePath));

        var added = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = sourceCase.Id,
            FileName = Path.GetFileName(managedSourcePath),
            FilePath = managedSourcePath,
            FileType = ".pdf",
            FileSize = content.Length,
            Description = "فاتورة مارس",
            UploadedById = 1
        });

        var moved = await caseService.MoveAttachmentToCaseAsync(added.Id, targetCase.Id, modifierId: 1);

        Assert.Equal(targetCase.Id, moved.CaseId);
        Assert.False(File.Exists(managedSourcePath));
        Assert.StartsWith($"Case_{targetCase.Id}/", moved.FilePath, StringComparison.Ordinal);

        string resolvedMovedPath = fileManager.ResolveAttachmentPath(moved.FilePath);
        Assert.True(File.Exists(resolvedMovedPath));
        Assert.Equal(
            Path.GetFullPath(Path.Combine(attachmentsDir, $"Case_{targetCase.Id}")),
            Path.GetDirectoryName(resolvedMovedPath),
            StringComparer.OrdinalIgnoreCase);
        Assert.Equal(content, await File.ReadAllBytesAsync(resolvedMovedPath));

        var reloadedSource = await caseService.GetCaseByIdAsync(sourceCase.Id);
        var reloadedTarget = await caseService.GetCaseByIdAsync(targetCase.Id);

        Assert.Empty(reloadedSource.Attachments);
        var targetAttachment = Assert.Single(reloadedTarget.Attachments);
        Assert.Equal(added.Id, targetAttachment.Id);
        Assert.Equal(moved.FilePath, targetAttachment.FilePath);

        var sourceMoveLog = Assert.Single(reloadedSource.AuditLogs, l => l.ActionType == "نقل مرفق");
        var targetMoveLog = Assert.Single(reloadedTarget.AuditLogs, l => l.ActionType == "نقل مرفق");

        Assert.Contains(targetCase.Id.ToString(), sourceMoveLog.ActionDescription);
        Assert.Contains(sourceCase.Id.ToString(), targetMoveLog.ActionDescription);
        AssertFlatAuditJson(sourceMoveLog.OldValues);
        AssertFlatAuditJson(sourceMoveLog.NewValues);
        AssertFlatAuditJson(targetMoveLog.OldValues);
        AssertFlatAuditJson(targetMoveLog.NewValues);
    }

    [Fact]
    public async Task MoveAttachmentToCaseAsync_ManagedFileCollision_RenamesSafelyWithoutOverwritingTargetFile()
    {
        var (_, caseService, fileManager, _, _, sourceCase, targetCase) =
            await CreateTestEnvironmentAsync("managed_collision");

        var tempSrcDir = Path.Combine(_tempRoot, "collision_src");
        var tempTgtDir = Path.Combine(_tempRoot, "collision_tgt");
        Directory.CreateDirectory(tempSrcDir);
        Directory.CreateDirectory(tempTgtDir);

        string srcSeed = Path.Combine(tempSrcDir, "invoice.pdf");
        string tgtSeed = Path.Combine(tempTgtDir, "invoice.pdf");
        await File.WriteAllTextAsync(srcSeed, "SOURCE-INVOICE-CONTENT");
        await File.WriteAllTextAsync(tgtSeed, "EXISTING-TARGET-INVOICE-CONTENT");

        string sourceManagedPath = fileManager.CopyFileToCaseFolder(srcSeed, sourceCase.Id);
        string existingTargetManagedPath = fileManager.CopyFileToCaseFolder(tgtSeed, targetCase.Id);

        var sourceAttachment = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = sourceCase.Id,
            FileName = "invoice.pdf",
            FilePath = sourceManagedPath,
            FileType = ".pdf",
            UploadedById = 1
        });

        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = targetCase.Id,
            FileName = "invoice.pdf",
            FilePath = existingTargetManagedPath,
            FileType = ".pdf",
            UploadedById = 1
        });

        var moved = await caseService.MoveAttachmentToCaseAsync(sourceAttachment.Id, targetCase.Id, modifierId: 1);

        Assert.False(File.Exists(sourceManagedPath));
        Assert.True(File.Exists(existingTargetManagedPath));
        Assert.StartsWith($"Case_{targetCase.Id}/", moved.FilePath, StringComparison.Ordinal);

        string resolvedMovedPath = fileManager.ResolveAttachmentPath(moved.FilePath);
        Assert.True(File.Exists(resolvedMovedPath));
        Assert.NotEqual(
            Path.GetFullPath(existingTargetManagedPath),
            Path.GetFullPath(resolvedMovedPath),
            StringComparer.OrdinalIgnoreCase);

        Assert.Equal("EXISTING-TARGET-INVOICE-CONTENT", await File.ReadAllTextAsync(existingTargetManagedPath));
        Assert.Equal("SOURCE-INVOICE-CONTENT", await File.ReadAllTextAsync(resolvedMovedPath));
        Assert.Equal(Path.GetFileName(resolvedMovedPath), moved.FileName);
    }

    [Fact]
    public async Task MoveAttachmentToCaseAsync_WhenDbSaveFailsAfterFileMove_RollsBackPhysicalFileAndDatabase()
    {
        var (_, caseService, fileManager, dbPath, _, sourceCase, targetCase) =
            await CreateTestEnvironmentAsync("db_rollback");

        string seedFile = Path.Combine(_tempRoot, "rollback_doc.txt");
        await File.WriteAllTextAsync(seedFile, "must-survive-db-rollback");
        string managedSourcePath = fileManager.CopyFileToCaseFolder(seedFile, sourceCase.Id);

        var added = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = sourceCase.Id,
            FileName = "rollback_doc.txt",
            FilePath = managedSourcePath,
            FileType = ".txt",
            UploadedById = 1
        });

        // Inject a SQLite trigger that forces SaveChangesAsync to fail AFTER MoveFileToCaseFolder has moved the file
        await ExecuteNonQueryAsync(
            dbPath,
            "CREATE TRIGGER fail_attachment_move BEFORE UPDATE ON Attachments BEGIN SELECT RAISE(ABORT, 'simulated_db_failure'); END;");

        try
        {
            await Assert.ThrowsAsync<DbUpdateException>(() =>
                caseService.MoveAttachmentToCaseAsync(added.Id, targetCase.Id, modifierId: 1));
        }
        finally
        {
            await ExecuteNonQueryAsync(dbPath, "DROP TRIGGER IF EXISTS fail_attachment_move;");
        }

        // Physical file must be rolled back to its exact original location
        Assert.True(File.Exists(managedSourcePath));
        Assert.Equal("must-survive-db-rollback", await File.ReadAllTextAsync(managedSourcePath));

        string targetFolder = fileManager.GetCaseFolderPath(targetCase.Id);
        if (Directory.Exists(targetFolder))
        {
            Assert.Empty(Directory.GetFiles(targetFolder));
        }

        // DB state must remain completely unchanged
        var reloadedSource = await caseService.GetCaseByIdAsync(sourceCase.Id);
        var reloadedTarget = await caseService.GetCaseByIdAsync(targetCase.Id);

        var persisted = Assert.Single(reloadedSource.Attachments);
        Assert.Equal(sourceCase.Id, persisted.CaseId);
        Assert.Equal(fileManager.ToStoredManagedPath(managedSourcePath), persisted.FilePath);
        Assert.Empty(reloadedTarget.Attachments);
        Assert.DoesNotContain(reloadedSource.AuditLogs, l => l.ActionType == "نقل مرفق");
        Assert.DoesNotContain(reloadedTarget.AuditLogs, l => l.ActionType == "نقل مرفق");
    }

    [Fact]
    public async Task MoveAttachmentToCaseAsync_LockedManagedFile_FailsCleanlyWithArabicErrorWithoutMutatingDbOrDisk()
    {
        var (_, caseService, fileManager, _, _, sourceCase, targetCase) =
            await CreateTestEnvironmentAsync("locked_file");

        string seedFile = Path.Combine(_tempRoot, "open_in_reader.pdf");
        await File.WriteAllTextAsync(seedFile, "locked-pdf-content");
        string managedSourcePath = fileManager.CopyFileToCaseFolder(seedFile, sourceCase.Id);

        var added = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = sourceCase.Id,
            FileName = "open_in_reader.pdf",
            FilePath = managedSourcePath,
            FileType = ".pdf",
            UploadedById = 1
        });

        using (new FileStream(managedSourcePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var ioEx = await Assert.ThrowsAsync<IOException>(() =>
                caseService.MoveAttachmentToCaseAsync(added.Id, targetCase.Id, modifierId: 1));

            Assert.Contains("مستخدم حالياً", ioEx.Message);
        }

        Assert.True(File.Exists(managedSourcePath));
        Assert.Equal("locked-pdf-content", await File.ReadAllTextAsync(managedSourcePath));

        var reloadedSource = await caseService.GetCaseByIdAsync(sourceCase.Id);
        var reloadedTarget = await caseService.GetCaseByIdAsync(targetCase.Id);

        Assert.Single(reloadedSource.Attachments);
        Assert.Empty(reloadedTarget.Attachments);
        Assert.DoesNotContain(reloadedSource.AuditLogs, l => l.ActionType == "نقل مرفق");
        Assert.DoesNotContain(reloadedTarget.AuditLogs, l => l.ActionType == "نقل مرفق");
    }

    [Fact]
    public async Task MoveAttachmentToCaseAsync_MissingManagedFile_ThrowsFileNotFoundWithoutMutatingDb()
    {
        var (_, caseService, fileManager, _, _, sourceCase, targetCase) =
            await CreateTestEnvironmentAsync("missing_managed");

        string seedFile = Path.Combine(_tempRoot, "gone_managed.pdf");
        await File.WriteAllTextAsync(seedFile, "temporary");
        string managedSourcePath = fileManager.CopyFileToCaseFolder(seedFile, sourceCase.Id);

        var added = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = sourceCase.Id,
            FileName = "gone_managed.pdf",
            FilePath = managedSourcePath,
            FileType = ".pdf",
            UploadedById = 1
        });

        File.Delete(managedSourcePath);

        var ex = await Assert.ThrowsAsync<FileNotFoundException>(() =>
            caseService.MoveAttachmentToCaseAsync(added.Id, targetCase.Id, modifierId: 1));
        Assert.Contains("غير موجود", ex.Message);

        var reloadedSource = await caseService.GetCaseByIdAsync(sourceCase.Id);
        var reloadedTarget = await caseService.GetCaseByIdAsync(targetCase.Id);
        Assert.Single(reloadedSource.Attachments);
        Assert.Empty(reloadedTarget.Attachments);
    }

    [Fact]
    public async Task MoveAttachmentToCaseAsync_ExternalLinkedFile_UpdatesCaseIdWithoutMovingOrModifyingExternalFile()
    {
        var (_, caseService, fileManager, _, _, sourceCase, targetCase) =
            await CreateTestEnvironmentAsync("external_link");

        string externalDir = Path.Combine(_tempRoot, "ExternalDrive");
        Directory.CreateDirectory(externalDir);
        string externalFilePath = Path.Combine(externalDir, "original_contract.pdf");
        await File.WriteAllTextAsync(externalFilePath, "external-linked-content");

        Assert.False(fileManager.IsManagedAttachmentPath(externalFilePath));

        var added = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = sourceCase.Id,
            FileName = "original_contract.pdf",
            FilePath = externalFilePath,
            FileType = ".pdf",
            UploadedById = 1
        });

        var moved = await caseService.MoveAttachmentToCaseAsync(added.Id, targetCase.Id, modifierId: 1);

        Assert.Equal(targetCase.Id, moved.CaseId);
        Assert.Equal(externalFilePath, moved.FilePath);
        Assert.True(File.Exists(externalFilePath));
        Assert.Equal("external-linked-content", await File.ReadAllTextAsync(externalFilePath));
        Assert.False(fileManager.CaseFolderExists(targetCase.Id));

        var reloadedSource = await caseService.GetCaseByIdAsync(sourceCase.Id);
        var reloadedTarget = await caseService.GetCaseByIdAsync(targetCase.Id);

        Assert.Empty(reloadedSource.Attachments);
        var persisted = Assert.Single(reloadedTarget.Attachments);
        Assert.Equal(externalFilePath, persisted.FilePath);
        Assert.Single(reloadedSource.AuditLogs, l => l.ActionType == "نقل مرفق");
        Assert.Single(reloadedTarget.AuditLogs, l => l.ActionType == "نقل مرفق");
    }

    [Fact]
    public async Task MoveAttachmentToCaseAsync_SameCaseOrNonExistentTargets_FailCleanlyWithoutMutatingDbOrDisk()
    {
        var (_, caseService, fileManager, _, _, sourceCase, _) =
            await CreateTestEnvironmentAsync("invalid_moves");

        string seedFile = Path.Combine(_tempRoot, "stay_put.txt");
        await File.WriteAllTextAsync(seedFile, "stay-put");
        string managedPath = fileManager.CopyFileToCaseFolder(seedFile, sourceCase.Id);

        var added = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = sourceCase.Id,
            FileName = "stay_put.txt",
            FilePath = managedPath,
            FileType = ".txt",
            UploadedById = 1
        });

        // Same case
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caseService.MoveAttachmentToCaseAsync(added.Id, sourceCase.Id, modifierId: 1));

        // Non-existent target case
        await Assert.ThrowsAsync<ArgumentException>(() =>
            caseService.MoveAttachmentToCaseAsync(added.Id, targetCaseId: 999999, modifierId: 1));

        // Non-existent attachment
        await Assert.ThrowsAsync<ArgumentException>(() =>
            caseService.MoveAttachmentToCaseAsync(attachmentId: 999999, targetCaseId: sourceCase.Id, modifierId: 1));

        Assert.True(File.Exists(managedPath));
        var reloaded = await caseService.GetCaseByIdAsync(sourceCase.Id);
        var persisted = Assert.Single(reloaded.Attachments);
        Assert.Equal(sourceCase.Id, persisted.CaseId);
        Assert.Equal(fileManager.ToStoredManagedPath(managedPath), persisted.FilePath);
        Assert.DoesNotContain(reloaded.AuditLogs, l => l.ActionType == "نقل مرفق");
    }

    [Fact]
    public async Task CreateCaseAttachmentsZipAsync_ArchivesDuplicateNamesAndOpenReadableFileWithoutTempLeftovers()
    {
        string managedBase = Path.Combine(_tempRoot, "zip_managed");
        string externalDir = Path.Combine(_tempRoot, "zip_external");
        string outputDir = Path.Combine(_tempRoot, "zip_output");
        Directory.CreateDirectory(externalDir);
        Directory.CreateDirectory(outputDir);

        var fileManager = new FileManagerService(managedBase);

        string seedManaged = Path.Combine(_tempRoot, "report.pdf");
        await File.WriteAllTextAsync(seedManaged, "MANAGED-REPORT-1");
        string managedCopy = fileManager.CopyFileToCaseFolder(seedManaged, caseId: 15);

        string externalDuplicate = Path.Combine(externalDir, "report.pdf");
        await File.WriteAllTextAsync(externalDuplicate, "EXTERNAL-REPORT-2");

        string openReadableFile = Path.Combine(externalDir, "viewer_open.txt");
        await File.WriteAllTextAsync(openReadableFile, "CURRENTLY-OPEN-IN-VIEWER");

        var attachments = new List<Attachment>
        {
            new() { Id = 1, CaseId = 15, FileName = "report.pdf", FilePath = managedCopy },
            new() { Id = 2, CaseId = 15, FileName = "report.pdf", FilePath = externalDuplicate },
            new() { Id = 3, CaseId = 15, FileName = "viewer_open.txt", FilePath = openReadableFile }
        };

        string destZip = Path.Combine(outputDir, "Case_15_Attachments.zip");
        CaseAttachmentsZipResult result;

        // Keep openReadableFile open with FileShare.ReadWrite to simulate another app reading/viewing it
        using (new FileStream(openReadableFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            result = await fileManager.CreateCaseAttachmentsZipAsync(15, attachments, destZip);
        }

        Assert.True(result.Success);
        Assert.Equal(15, result.CaseId);
        Assert.Equal(3, result.TotalAttachments);
        Assert.Equal(3, result.ArchivedCount);
        Assert.Empty(result.MissingFiles);
        Assert.Equal(Path.GetFullPath(destZip), result.ZipPath, StringComparer.OrdinalIgnoreCase);
        Assert.True(result.ZipSizeBytes > 0);
        Assert.True(File.Exists(destZip));

        // Verify zero leftover .tmp files
        Assert.Single(Directory.GetFiles(outputDir));

        using var archive = ZipFile.OpenRead(destZip);
        Assert.Equal(3, archive.Entries.Count);

        var entriesByName = archive.Entries.ToDictionary(e => e.FullName, StringComparer.OrdinalIgnoreCase);
        Assert.True(entriesByName.ContainsKey("report.pdf"));
        Assert.True(entriesByName.ContainsKey("report_2.pdf"));
        Assert.True(entriesByName.ContainsKey("viewer_open.txt"));

        Assert.Equal("MANAGED-REPORT-1", ReadEntryText(entriesByName["report.pdf"]));
        Assert.Equal("EXTERNAL-REPORT-2", ReadEntryText(entriesByName["report_2.pdf"]));
        Assert.Equal("CURRENTLY-OPEN-IN-VIEWER", ReadEntryText(entriesByName["viewer_open.txt"]));
    }

    [Fact]
    public async Task CreateCaseAttachmentsZipAsync_SkipsMissingFilesAndSelfDestinationPathGracefully()
    {
        string managedBase = Path.Combine(_tempRoot, "zip_partial_managed");
        string outputDir = Path.Combine(_tempRoot, "zip_partial_output");
        Directory.CreateDirectory(outputDir);

        var fileManager = new FileManagerService(managedBase);

        string existingFile = Path.Combine(_tempRoot, "valid_note.txt");
        await File.WriteAllTextAsync(existingFile, "VALID-CONTENT");

        string destZip = Path.Combine(outputDir, "Case_22_Attachments.zip");
        // Pre-create destination file to confirm overwrite works and self-path attachment is skipped
        await File.WriteAllTextAsync(destZip, "OLD-PREEXISTING-CONTENT");

        var attachments = new List<Attachment>
        {
            new() { Id = 1, CaseId = 22, FileName = "valid_note.txt", FilePath = existingFile },
            new() { Id = 2, CaseId = 22, FileName = "deleted_photo.jpg", FilePath = Path.Combine(_tempRoot, "missing.jpg") },
            new() { Id = 3, CaseId = 22, FileName = "Case_22_Attachments.zip", FilePath = destZip }
        };

        var result = await fileManager.CreateCaseAttachmentsZipAsync(22, attachments, destZip);

        Assert.True(result.Success);
        Assert.Equal(3, result.TotalAttachments);
        Assert.Equal(1, result.ArchivedCount);
        Assert.Equal(2, result.MissingFiles.Count);
        Assert.Contains(result.MissingFiles, f => f.Contains("deleted_photo.jpg", StringComparison.Ordinal));
        Assert.Contains(result.MissingFiles, f => f.Contains("Case_22_Attachments.zip", StringComparison.Ordinal));
        Assert.True(File.Exists(destZip));
        Assert.Single(Directory.GetFiles(outputDir));

        using var archive = ZipFile.OpenRead(destZip);
        var onlyEntry = Assert.Single(archive.Entries);
        Assert.Equal("valid_note.txt", onlyEntry.FullName);
        Assert.Equal("VALID-CONTENT", ReadEntryText(onlyEntry));
    }

    [Fact]
    public async Task CreateCaseAttachmentsZipAsync_EmptyListOrAllMissingFiles_RejectsWithoutCreatingZip()
    {
        string managedBase = Path.Combine(_tempRoot, "zip_empty_managed");
        string outputDir = Path.Combine(_tempRoot, "zip_empty_output");
        Directory.CreateDirectory(outputDir);

        var fileManager = new FileManagerService(managedBase);

        string emptyListZip = Path.Combine(outputDir, "empty_list.zip");
        var emptyResult = await fileManager.CreateCaseAttachmentsZipAsync(30, Array.Empty<Attachment>(), emptyListZip);

        Assert.False(emptyResult.Success);
        Assert.Equal(0, emptyResult.TotalAttachments);
        Assert.Equal(0, emptyResult.ArchivedCount);
        Assert.False(string.IsNullOrWhiteSpace(emptyResult.ErrorMessage));
        Assert.False(File.Exists(emptyListZip));

        string allMissingZip = Path.Combine(outputDir, "all_missing.zip");
        var missingAttachments = new List<Attachment>
        {
            new() { Id = 1, CaseId = 30, FileName = "missing_1.pdf", FilePath = Path.Combine(_tempRoot, "nope_1.pdf") },
            new() { Id = 2, CaseId = 30, FileName = "missing_2.png", FilePath = Path.Combine(_tempRoot, "nope_2.png") }
        };

        var missingResult = await fileManager.CreateCaseAttachmentsZipAsync(30, missingAttachments, allMissingZip);

        Assert.False(missingResult.Success);
        Assert.Equal(2, missingResult.TotalAttachments);
        Assert.Equal(0, missingResult.ArchivedCount);
        Assert.Equal(2, missingResult.MissingFiles.Count);
        Assert.False(string.IsNullOrWhiteSpace(missingResult.ErrorMessage));
        Assert.False(File.Exists(allMissingZip));
        Assert.Empty(Directory.GetFiles(outputDir));
    }

    [Fact]
    public async Task DependencyInjection_WithFileManagerWiredIntoCaseService_ValidatesScopesAndMovesManagedAttachment()
    {
        var scenarioDir = Path.Combine(_tempRoot, "di_move");
        Directory.CreateDirectory(scenarioDir);

        var dbPath = Path.Combine(scenarioDir, "di_move.db");
        var attachmentsDir = Path.Combine(scenarioDir, "Attachments");
        var settings = new TestSettingsStub
        {
            DatabasePath = dbPath,
            CustomAttachmentsFolder = attachmentsDir
        };

        using var pathScope = DatabasePathResolver.UseTestPathOverrides(
            Path.Combine(scenarioDir, "app"),
            Path.Combine(scenarioDir, "localappdata"));

        var services = new ServiceCollection();
        services.AddSingleton<ICurrentUserSession, CurrentUserSession>();
        services.AddSingleton<ISettingsService>(settings);
        services.AddSingleton<ILoggingService, LoggingService>();
        services.AddDbContextFactory<AppDbContext>((sp, options) =>
        {
            var resolved = DatabasePathResolver.ResolveDatabasePath(sp.GetRequiredService<ISettingsService>().GetDatabasePath());
            DatabasePathResolver.EnsureDatabaseDirectoryExists(resolved);
            options.UseSqlite(DatabasePathResolver.BuildConnectionString(resolved));
        });
        services.AddSingleton<IFileManagerService>(sp =>
            new FileManagerService(sp.GetRequiredService<ISettingsService>()));
        services.AddSingleton<ICaseService>(sp =>
            new CaseService(
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                sp.GetRequiredService<IFileManagerService>()));
        services.AddSingleton<IBackupService, BackupService>();
        services.AddSingleton<IDatabaseMigrationService>(sp =>
            new DatabaseMigrationService(
                sp.GetRequiredService<IBackupService>(),
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                sp.GetService<ILoggingService>()));

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        await provider.GetRequiredService<IDatabaseMigrationService>()
            .InitializeDatabaseAsync(Path.Combine(scenarioDir, "backups"));

        var caseService = provider.GetRequiredService<ICaseService>();
        var fileManager = provider.GetRequiredService<IFileManagerService>();

        var case1 = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل 1",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        var case2 = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل 2",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        var seed = Path.Combine(scenarioDir, "di_doc.txt");
        await File.WriteAllTextAsync(seed, "di-managed-attachment");
        var copiedPath = fileManager.CopyFileToCaseFolder(seed, case1.Id);

        var attachment = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = case1.Id,
            FileName = Path.GetFileName(copiedPath),
            FilePath = copiedPath,
            FileType = ".txt",
            UploadedById = 1
        });

        var moved = await caseService.MoveAttachmentToCaseAsync(attachment.Id, case2.Id, modifierId: 1);

        Assert.Equal(case2.Id, moved.CaseId);
        Assert.False(File.Exists(copiedPath));
        Assert.StartsWith($"Case_{case2.Id}/", moved.FilePath, StringComparison.Ordinal);

        var resolvedMovedPath = fileManager.ResolveAttachmentPath(moved.FilePath);
        Assert.True(File.Exists(resolvedMovedPath));
        Assert.StartsWith(Path.GetFullPath(attachmentsDir), resolvedMovedPath, StringComparison.OrdinalIgnoreCase);
    }

    private static string ReadEntryText(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static async Task ExecuteNonQueryAsync(string dbPath, string sql)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
        SqliteConnection.ClearAllPools();
    }
}
