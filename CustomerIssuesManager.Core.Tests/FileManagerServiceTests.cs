using System.Text;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

[Collection(RealAppDiValidationCollection.Name)]
public class FileManagerServiceTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly IDisposable _pathOverrideScope;

    public FileManagerServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"FileManagerServiceTests_{Guid.NewGuid():N}");
        var isolatedAppBase = Path.Combine(_tempRoot, "DefaultIsolatedAppBase");
        var isolatedLocalAppData = Path.Combine(_tempRoot, "DefaultIsolatedLocalAppData");
        Directory.CreateDirectory(isolatedAppBase);
        Directory.CreateDirectory(isolatedLocalAppData);
        _pathOverrideScope = DatabasePathResolver.UseTestPathOverrides(isolatedAppBase, isolatedLocalAppData);
    }

    public void Dispose()
    {
        _pathOverrideScope.Dispose();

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
    public void CopyFileToCaseFolder_CopiesFileIntoPerCaseFolderAndPreservesOriginal()
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        string sourceDir = Path.Combine(_tempRoot, "Source");
        Directory.CreateDirectory(sourceDir);

        string sourceFile = Path.Combine(sourceDir, "bill_statement.txt");
        byte[] content = Encoding.UTF8.GetBytes("فاتورة مشترك - اختبار نسخ المرفق 12345");
        File.WriteAllBytes(sourceFile, content);

        var service = new FileManagerService(managedBase);

        string copiedPath = service.CopyFileToCaseFolder(sourceFile, caseId: 42);

        Assert.False(string.IsNullOrWhiteSpace(copiedPath));
        Assert.True(File.Exists(copiedPath));
        Assert.True(File.Exists(sourceFile));
        Assert.NotEqual(Path.GetFullPath(sourceFile), Path.GetFullPath(copiedPath), StringComparer.OrdinalIgnoreCase);

        string expectedCaseFolder = Path.Combine(managedBase, "Case_42");
        Assert.Equal(Path.GetFullPath(expectedCaseFolder), Path.GetDirectoryName(copiedPath), StringComparer.OrdinalIgnoreCase);
        Assert.Equal("bill_statement.txt", Path.GetFileName(copiedPath));
        Assert.Equal(content, File.ReadAllBytes(copiedPath));

        var fileInfo = service.GetFileInfo(copiedPath);
        Assert.NotNull(fileInfo);
        Assert.Equal(content.Length, fileInfo!.Length);
    }

    [Fact]
    public void CopyFileToCaseFolder_HandlesEmptyZeroByteFile()
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        string sourceFile = Path.Combine(_tempRoot, "empty.dat");
        File.WriteAllBytes(sourceFile, Array.Empty<byte>());

        var service = new FileManagerService(managedBase);

        string copiedPath = service.CopyFileToCaseFolder(sourceFile, caseId: 5);

        Assert.True(File.Exists(copiedPath));
        var fileInfo = service.GetFileInfo(copiedPath);
        Assert.NotNull(fileInfo);
        Assert.Equal(0L, fileInfo!.Length);
    }

    [Fact]
    public void CopyFileToCaseFolder_SameFileNameRapidCopies_DoNotOverwritePreviousCopies()
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        string sourceDir = Path.Combine(_tempRoot, "Sources");
        Directory.CreateDirectory(sourceDir);

        var service = new FileManagerService(managedBase);

        string sourceFile = Path.Combine(sourceDir, "meter_photo.txt");

        File.WriteAllText(sourceFile, "first-version");
        string copy1 = service.CopyFileToCaseFolder(sourceFile, caseId: 12);

        File.WriteAllText(sourceFile, "second-version-longer");
        string copy2 = service.CopyFileToCaseFolder(sourceFile, caseId: 12);

        File.WriteAllText(sourceFile, "third-version-even-longer");
        string copy3 = service.CopyFileToCaseFolder(sourceFile, caseId: 12);

        Assert.Equal(3, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { copy1, copy2, copy3 }.Count);
        Assert.Equal("first-version", File.ReadAllText(copy1));
        Assert.Equal("second-version-longer", File.ReadAllText(copy2));
        Assert.Equal("third-version-even-longer", File.ReadAllText(copy3));
    }

    [Fact]
    public void CopyFileToCaseFolder_IsolatesDifferentCasesIntoSeparateFolders()
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        string sourceFile = Path.Combine(_tempRoot, "shared.pdf");
        File.WriteAllText(sourceFile, "pdf-bytes");

        var service = new FileManagerService(managedBase);

        string copyCase1 = service.CopyFileToCaseFolder(sourceFile, caseId: 101);
        string copyCase2 = service.CopyFileToCaseFolder(sourceFile, caseId: 202);

        Assert.NotEqual(copyCase1, copyCase2, StringComparer.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine("Case_101", "shared.pdf"), copyCase1, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(Path.Combine("Case_202", "shared.pdf"), copyCase2, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(copyCase1));
        Assert.True(File.Exists(copyCase2));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void CopyFileToCaseFolder_ReturnsEmptyForMissingOrBlankSourcePath(string sourcePath)
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        var service = new FileManagerService(managedBase);

        Assert.Equal(string.Empty, service.CopyFileToCaseFolder(sourcePath, caseId: 1));
        Assert.Equal(string.Empty, service.CopyFileToCaseFolder(Path.Combine(_tempRoot, "does_not_exist.pdf"), caseId: 1));
    }

    [Fact]
    public void ResolveBasePath_ResolvesRelativePathsAgainstAppContextBaseDirectoryNotCurrentDirectory()
    {
        string alternateCwd = Path.Combine(_tempRoot, "AlternateWorkingDir");
        string isolatedAppBase = Path.Combine(_tempRoot, "IsolatedApp");
        string isolatedLocalAppData = Path.Combine(_tempRoot, "IsolatedLocalAppData");
        Directory.CreateDirectory(alternateCwd);
        Directory.CreateDirectory(isolatedAppBase);
        Directory.CreateDirectory(isolatedLocalAppData);

        string originalCwd = Environment.CurrentDirectory;
        using var pathScope = CustomerIssuesManager.Core.Data.DatabasePathResolver.UseTestPathOverrides(isolatedAppBase, isolatedLocalAppData);
        try
        {
            Environment.CurrentDirectory = alternateCwd;

            string resolvedDefault = FileManagerService.ResolveBasePath("Attachments");
            string resolvedBlank = FileManagerService.ResolveBasePath("   ");
            string resolvedNull = FileManagerService.ResolveBasePath(null);
            string expected = CustomerIssuesManager.Core.Data.DatabasePathResolver.AttachmentsPath;

            Assert.Equal(expected, resolvedDefault, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(expected, resolvedBlank, StringComparer.OrdinalIgnoreCase);
            Assert.Equal(expected, resolvedNull, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(alternateCwd, resolvedDefault, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.CurrentDirectory = originalCwd;
        }
    }

    [Fact]
    public void ConstructorWithSettingsService_RespectsConfiguredFolderAndFallsBackWhenBlank()
    {
        string configuredFolder = Path.Combine(_tempRoot, "ConfiguredAttachments");
        string fallbackFolder = Path.Combine(_tempRoot, "FallbackAttachments");
        string sourceFile = Path.Combine(_tempRoot, "doc.txt");
        File.WriteAllText(sourceFile, "settings-test");

        var settingsStub = new StubSettingsService
        {
            CustomAttachmentsFolder = configuredFolder
        };

        var service = new FileManagerService(settingsStub, fallbackFolder);

        Assert.Equal(Path.GetFullPath(configuredFolder), service.GetManagedAttachmentsBasePath(), StringComparer.OrdinalIgnoreCase);

        string copiedToConfigured = service.CopyFileToCaseFolder(sourceFile, caseId: 9);
        Assert.StartsWith(Path.GetFullPath(configuredFolder) + Path.DirectorySeparatorChar, copiedToConfigured, StringComparison.OrdinalIgnoreCase);
        Assert.True(service.IsManagedAttachmentPath(copiedToConfigured));

        // When setting becomes empty/whitespace, falls back cleanly to default base path
        settingsStub.CustomAttachmentsFolder = "   ";
        Assert.Equal(Path.GetFullPath(fallbackFolder), service.GetManagedAttachmentsBasePath(), StringComparer.OrdinalIgnoreCase);

        string copiedToFallback = service.CopyFileToCaseFolder(sourceFile, caseId: 9);
        Assert.StartsWith(Path.GetFullPath(fallbackFolder) + Path.DirectorySeparatorChar, copiedToFallback, StringComparison.OrdinalIgnoreCase);
        Assert.True(service.IsManagedAttachmentPath(copiedToFallback));
    }

    [Fact]
    public void IsManagedAttachmentPath_And_DeleteManagedFile_NeverDeleteLinkedOrExternalFiles()
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        string externalDir = Path.Combine(_tempRoot, "External");
        string siblingPrefixDir = Path.Combine(_tempRoot, "Attachments_External");
        Directory.CreateDirectory(externalDir);
        Directory.CreateDirectory(siblingPrefixDir);

        string linkedFile = Path.Combine(externalDir, "linked_original.txt");
        string siblingPrefixFile = Path.Combine(siblingPrefixDir, "sibling_prefix.txt");
        File.WriteAllText(linkedFile, "do-not-delete-linked");
        File.WriteAllText(siblingPrefixFile, "do-not-delete-sibling");

        var service = new FileManagerService(managedBase);
        string managedCopy = service.CopyFileToCaseFolder(linkedFile, caseId: 7);
        string traversalPath = Path.Combine(managedBase, "Case_7", "..", "..", "External", "linked_original.txt");

        // Containment checks
        Assert.True(service.IsManagedAttachmentPath(managedCopy));
        Assert.False(service.IsManagedAttachmentPath(linkedFile));
        Assert.False(service.IsManagedAttachmentPath(siblingPrefixFile));
        Assert.False(service.IsManagedAttachmentPath(traversalPath));
        Assert.False(service.IsManagedAttachmentPath(managedBase));
        Assert.False(service.IsManagedAttachmentPath("relative.txt"));
        Assert.False(service.IsManagedAttachmentPath(null));
        Assert.False(service.IsManagedAttachmentPath("   "));

        // Linked / external / traversal files MUST NOT be deleted
        Assert.False(service.DeleteManagedFile(linkedFile));
        Assert.False(service.DeleteManagedFile(siblingPrefixFile));
        Assert.False(service.DeleteManagedFile(traversalPath));
        Assert.True(File.Exists(linkedFile));
        Assert.True(File.Exists(siblingPrefixFile));

        // Managed copy IS deleted while original linked file remains intact
        Assert.True(service.DeleteManagedFile(managedCopy));
        Assert.False(File.Exists(managedCopy));
        Assert.True(File.Exists(linkedFile));

        // Deleting already-missing managed file returns false cleanly without throwing
        Assert.False(service.DeleteManagedFile(managedCopy));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("MoveToFolder", true)]
    [InlineData("CopyToFolder", true)]
    [InlineData("Copy", true)]
    [InlineData("KeepOriginal", false)]
    [InlineData("keeporiginal", false)]
    [InlineData(" KeepOriginal ", false)]
    [InlineData("Link", false)]
    [InlineData("link", false)]
    public void IsCopyMode_ResolvesSettingWithCopyDefault(string? modeSetting, bool expectedCopy)
    {
        var service = new FileManagerService(Path.Combine(_tempRoot, "Attachments"));

        Assert.Equal(expectedCopy, FileManagerService.IsCopyModeDefault(modeSetting));
        Assert.Equal(expectedCopy, service.IsCopyMode(modeSetting));
    }

    [Fact]
    public void Attachment_FormattedFileSize_FormatsBytesAndNull()
    {
        var legacyAttachment = new Attachment { FileSize = null };
        var smallAttachment = new Attachment { FileSize = 512 };
        var kbAttachment = new Attachment { FileSize = 2048 };

        Assert.Equal("—", legacyAttachment.FormattedFileSize);
        Assert.Equal("512 بايت", smallAttachment.FormattedFileSize);
        Assert.Equal("2.0 كيلوبايت", kbAttachment.FormattedFileSize);
    }

    [Fact]
    public void GetAttachmentInfo_ExistingFile_ReturnsPopulatedMetadata()
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        string filePath = Path.Combine(_tempRoot, "invoice_march.pdf");
        byte[] bytes = new byte[2048];
        File.WriteAllBytes(filePath, bytes);

        var service = new FileManagerService(managedBase);

        var info = service.GetAttachmentInfo(filePath, "فاتورة شهر مارس");

        Assert.NotNull(info);
        Assert.Equal("invoice_march.pdf", info!.FileName);
        Assert.Equal(Path.GetFullPath(filePath), info.FilePath, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("PDF", info.FileType);
        Assert.Equal("فاتورة شهر مارس", info.Description);
        Assert.Equal(2048L, info.SizeBytes);
        Assert.Equal("2.0 كيلوبايت", info.Size);
        Assert.NotEqual(DateTime.MinValue, info.ModifiedDate);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void GetAttachmentInfo_MissingOrBlankPath_ReturnsNullWithoutThrowing(string blankPath)
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        var service = new FileManagerService(managedBase);

        Assert.Null(service.GetAttachmentInfo(blankPath, "وصف"));
        Assert.Null(service.GetAttachmentInfo(Path.Combine(_tempRoot, "nonexistent_file.png"), "وصف"));
    }

    [Fact]
    public void OpenCaseFolder_MissingFolder_DoesNotLaunchExplorerAndReportsClearArabicMessage()
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        string? launchedPath = null;

        var service = new FileManagerService(
            managedBase,
            openPathAction: path => launchedPath = path);

        // Unsaved case ID (0) and non-existent case folder (999)
        Assert.False(service.CaseFolderExists(0));
        Assert.False(service.CaseFolderExists(999));

        Assert.False(service.TryOpenCaseFolder(0, out var unsavedError));
        Assert.False(string.IsNullOrWhiteSpace(unsavedError));
        Assert.Null(launchedPath);

        Assert.False(service.TryOpenCaseFolder(999, out var missingError));
        Assert.False(string.IsNullOrWhiteSpace(missingError));
        Assert.Contains("999", missingError);
        Assert.Null(launchedPath);

        // OpenCaseFolder must also NOT launch Explorer or open the parent Attachments folder
        var openResult = service.OpenCaseFolder(999);
        Assert.False(openResult.Succeeded);
        Assert.Equal(OperationSeverity.Warning, openResult.Severity);
        Assert.Null(launchedPath);
        Assert.False(string.IsNullOrWhiteSpace(openResult.ErrorMessage));
        Assert.False(string.IsNullOrWhiteSpace(openResult.ErrorTitle));
        Assert.False(Directory.Exists(service.GetCaseFolderPath(999)));
    }

    [Fact]
    public void OpenCaseFolder_ExistingFolder_InvokesOpenActionWithExactCaseFolder()
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments");
        string? launchedPath = null;

        var service = new FileManagerService(
            managedBase,
            openPathAction: path => launchedPath = path);

        string createdFolder = service.CreateCaseFolder(caseId: 55);
        Assert.True(service.CaseFolderExists(55));

        bool opened = service.TryOpenCaseFolder(55, out var errorMessage);

        Assert.True(opened);
        Assert.Null(errorMessage);
        Assert.Equal(Path.GetFullPath(createdFolder), launchedPath, StringComparer.OrdinalIgnoreCase);

        launchedPath = null;
        var openResult = service.OpenCaseFolder(55);
        Assert.True(openResult.Succeeded);
        Assert.Equal(Path.GetFullPath(createdFolder), launchedPath, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public void CleanupOldBackups_EnforcesAdminRbac_BlocksNonAdminAndAllowsAdmin()
    {
        string managedBase = Path.Combine(_tempRoot, "Attachments_RbacCleanup");
        string backupsDir = Path.Combine(managedBase, "Backups");
        string oldBackupDir = Path.Combine(backupsDir, "Case_1_Backup_20200101_000000");
        Directory.CreateDirectory(oldBackupDir);
        File.WriteAllText(Path.Combine(oldBackupDir, "old.txt"), "old-backup");
        Directory.SetCreationTime(oldBackupDir, DateTime.Now.AddDays(-60));

        var settingsStub = new StubSettingsService { CustomAttachmentsFolder = managedBase };
        var session = new CurrentUserSession();

        // Production constructor must reject null session
        Assert.Throws<ArgumentNullException>(() => new FileManagerService(settingsStub, (ICurrentUserSession)null!));

        var service = new FileManagerService(settingsStub, session);

        // Unauthenticated session is blocked
        Assert.Throws<UnauthorizedAccessException>(() => service.CleanupOldBackups(daysToKeep: 30));
        Assert.True(Directory.Exists(oldBackupDir));

        // Regular Employee session is blocked
        session.SetCurrentUser(new Employee
        {
            Id = 2,
            Name = "موظف عادي",
            PerformanceNumber = "EMP-2",
            IsActive = true,
            Role = EmployeeRoles.Employee
        });
        Assert.Throws<UnauthorizedAccessException>(() => service.CleanupOldBackups(daysToKeep: 30));
        Assert.True(Directory.Exists(oldBackupDir));

        // Admin session is allowed and removes old backup folder
        session.SetCurrentUser(new Employee
        {
            Id = 1,
            Name = "مدير النظام",
            PerformanceNumber = "ADMIN-1",
            IsActive = true,
            Role = EmployeeRoles.Admin
        });
        service.CleanupOldBackups(daysToKeep: 30);
        Assert.False(Directory.Exists(oldBackupDir));
    }

    private sealed class StubSettingsService : ISettingsService
    {
        public string AttachmentManagementMode { get; set; } = "MoveToFolder";
        public string CustomAttachmentsFolder { get; set; } = string.Empty;
        public bool OrganizeByDate { get; set; } = true;

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged { add { } remove { } }

        public string GetAttachmentManagementMode() => AttachmentManagementMode;
        public void SetAttachmentManagementMode(string mode) => AttachmentManagementMode = mode;
        public string GetCustomAttachmentsFolder() => CustomAttachmentsFolder;
        public void SetCustomAttachmentsFolder(string folderPath) => CustomAttachmentsFolder = folderPath;
        public bool GetOrganizeByDate() => OrganizeByDate;
        public void SetOrganizeByDate(bool organizeByDate) => OrganizeByDate = organizeByDate;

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
        public string GetDatabasePath() => string.Empty;
        public void SetDatabasePath(string path) { }
        public Task<bool> ExportSettingsAsync(string filePath) => Task.FromResult(false);
        public Task<bool> ImportSettingsAsync(string filePath) => Task.FromResult(false);
        public Task<string> GetSettingsAsJsonAsync() => Task.FromResult("{}");
        public Task<bool> LoadSettingsFromJsonAsync(string json) => Task.FromResult(false);
        public bool ValidateSettings() => true;
        public List<string> GetValidationErrors() => new();
        public void ResetToDefaults() { }
    }
}
