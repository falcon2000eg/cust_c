using CustomerIssuesManager.Controls;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

[Collection(RealAppDiValidationCollection.Name)]
public sealed class Phase7FinalStabilizationTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dbPath;

    public Phase7FinalStabilizationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CIM_Phase7F1_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _dbPath = Path.Combine(_tempRoot, "phase7_f1.db");
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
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

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CustomerIssuesManager.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate CustomerIssuesManager.sln");
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured != null)
        {
            throw new Xunit.Sdk.XunitException($"STA test failed: {captured}");
        }
    }

    private ServiceProvider BuildIsolatedServiceProvider()
    {
        File.WriteAllText(Path.Combine(_tempRoot, "portable.mode"), string.Empty);

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(options =>
            options.UseSqlite(DatabasePathResolver.BuildConnectionString(_dbPath)));
        App.ConfigureServices(services);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }

    [Fact]
    public void AllTwentyFiveUncoveredWindowsAndThreeControls_InstantiateAndCloseCleanlyOnStaThread()
    {
        using var _pathOverride = DatabasePathResolver.UseTestPathOverrides(_tempRoot, _tempRoot);
        using var provider = BuildIsolatedServiceProvider();

        using (var ctx = provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext())
        {
            ctx.Database.Migrate();
        }

        var adminUser = new Employee
        {
            Id = 1,
            Name = "مدير اختبار",
            PerformanceNumber = "1",
            Role = EmployeeRoles.Admin,
            IsActive = true
        };
        var session = provider.GetRequiredService<ICurrentUserSession>();
        session.SetCurrentUser(adminUser);

        var sampleCase = new Case
        {
            Id = 101,
            CaseNumber = "2027-01-0001",
            CustomerName = "مشترك اختبار",
            SubscriberNumber = "01/09/15/15/01/01/00",
            Title = "موضوع شكوى اختبارية",
            ProblemDescription = "وصف تفصيلي لاختبار معاينة الطباعة بدون استدعاء الطابعة.",
            Status = CaseStatuses.New,
            Priority = CasePriorities.Medium,
            CreatedDate = new DateTime(2027, 1, 2, 10, 0, 0),
            Category = new IssueCategory { Id = 1, CategoryName = "عام" },
            CreatedBy = adminUser
        };

        var sampleAttachment = new Attachment
        {
            Id = 201,
            CaseId = sampleCase.Id,
            FileName = "sample.pdf",
            FilePath = Path.Combine(_tempRoot, "sample.pdf"),
            FileType = ".pdf",
            FileSize = 2048,
            UploadDate = new DateTime(2027, 1, 2, 10, 0, 0),
            UploadedBy = adminUser
        };

        var sampleAudit = new AuditLog
        {
            Id = 301,
            CaseId = sampleCase.Id,
            ActionType = "Update",
            ActionDescription = "اختبار عرض تفاصيل سجل التدقيق",
            PerformedById = adminUser.Id,
            PerformedBy = adminUser,
            PerformedByName = adminUser.Name,
            Timestamp = new DateTime(2027, 1, 2, 10, 0, 0),
            OldValues = "{\"Status\":\"جديدة\"}",
            NewValues = "{\"Status\":\"قيد المعالجة\"}"
        };

        var caseService = provider.GetRequiredService<ICaseService>();
        var employeeService = provider.GetRequiredService<IEmployeeService>();
        var fileManagerService = provider.GetRequiredService<IFileManagerService>();
        var correspondenceService = provider.GetRequiredService<ICorrespondenceService>();
        var authService = provider.GetRequiredService<IAuthService>();
        var passwordHasher = provider.GetRequiredService<IPasswordHasher>();
        var settingsService = provider.GetRequiredService<ISettingsService>();
        var technicalDetailsService = provider.GetRequiredService<ICaseTechnicalDetailsService>();
        var wordTemplateService = provider.GetRequiredService<IWordTemplateService>();
        var myWorkQueueService = provider.GetRequiredService<IMyWorkQueueService>();
        var printService = provider.GetRequiredService<IPrintService>();
        var timeProvider = provider.GetRequiredService<TimeProvider>();

        RunOnStaThread(() =>
        {
            Assert.Null(System.Windows.Application.Current);
            var mergedResources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

            // --- 13 Operational & Admin Windows/Dialogs (F1.1) ---
            var advancedSearch = new AdvancedSearchWindow(caseService, mergedResources);
            advancedSearch.Close();

            var attachmentDetails = new AttachmentDetailsWindow(sampleAttachment, fileManagerService, caseService, sampleCase.CustomerName, mergedResources);
            attachmentDetails.Close();

            var auditDetails = new AuditLogDetailsDialog(sampleAudit, "شكوى #101", mergedResources);
            auditDetails.Close();

            var auditLogWindow = new AuditLogWindow(caseService, employeeService, session, mergedResources);
            auditLogWindow.Close();

            var correspondenceDialog = new CorrespondenceDialog(correspondenceService, employeeService, mergedResources);
            correspondenceDialog.Close();

            var customersWindow = new CustomersWindow(caseService, employeeService, fileManagerService, session, settingsService, technicalDetailsService, mergedResources);
            customersWindow.Close();

            var diagnosticWindow = new DiagnosticWindow(provider, mergedResources);
            diagnosticWindow.Close();

            var wordLetterDialog = new GenerateWordLetterDialog(wordTemplateService, employeeService, session, timeProvider, mergedResources);
            wordLetterDialog.Close();

            var manageEmployeesWindow = new ManageEmployeesWindow(employeeService, authService, passwordHasher, session, provider, mergedResources);
            manageEmployeesWindow.Close();

            var moveAttachmentDialog = new MoveAttachmentDialog(sampleAttachment, sampleCase.Id, sampleCase.CustomerName, caseService, fileManagerService, adminUser.Id, mergedResources);
            moveAttachmentDialog.Close();

            var myWorkWindow = new MyWorkWindow(myWorkQueueService, session, mergedResources);
            myWorkWindow.Close();

            var pendingCorrWindow = new PendingCorrespondencesWindow(caseService, correspondenceService, employeeService, provider, mergedResources);
            pendingCorrWindow.Close();

            var printPreviewWindow = new PrintPreviewWindow(printService, sampleCase, mergedResources);
            var previewViewer = Assert.IsType<FlowDocumentScrollViewer>(printPreviewWindow.FindName("PrintPreviewViewer"));
            Assert.IsType<FlowDocument>(previewViewer.Document);
            printPreviewWindow.Close();

            // --- 12 Auth, Confirmation, Progress & Utility Dialogs (F1.2) ---
            var adminResetDialog = new AdminResetPasswordDialog(authService, passwordHasher, adminUser, mergedResources);
            adminResetDialog.Close();

            var arabicConfirm = new ArabicConfirmDialog(
                "تأكيد اختبار",
                "هل تريد المتابعة؟",
                ArabicConfirmTone.Question,
                "نعم",
                secondaryButtonText: null,
                cancelButtonText: "إلغاء",
                isPrimaryDestructive: false,
                isSecondaryDestructive: false,
                mergedResources);
            arabicConfirm.Close();

            var attachCopyProgress = new AttachmentCopyProgressDialog(
                "اختبار نسخ المرفقات",
                (_, _) => Task.FromResult(new AttachmentBatchResult(0, new List<(string FileName, string Reason)>(), false)),
                mergedResources);
            attachCopyProgress.PrepareForTestClose();
            attachCopyProgress.Close();

            var attachmentMode = new AttachmentModeDialog("sample.pdf", "2 KB", defaultIsCopy: true, mergedResources);
            attachmentMode.Close();

            var backupProgress = new BackupProgressDialog(
                "اختبار النسخ الاحتياطي",
                (_, _) => Task.FromResult(new FullBackupResult()),
                mergedResources);
            backupProgress.PrepareForTestClose();
            backupProgress.Close();

            var changePassword = new ChangePasswordDialog(authService, passwordHasher, adminUser.Id, adminUser.Name, ChangePasswordMode.FirstTimeSetup, mergedResources);
            changePassword.Close();

            var exitBackupStatus = new ExitBackupStatusWindow(
                _ => Task.FromResult(new AutomaticBackupResult()),
                mergedResources);
            exitBackupStatus.PrepareForTestClose();
            exitBackupStatus.Close();

            var exportProgress = new ExportProgressDialog(
                "اختبار التصدير",
                (_, _) => Task.FromResult(Path.Combine(_tempRoot, "out.xlsx")),
                mergedResources);
            exportProgress.PrepareForTestClose();
            exportProgress.Close();

            var initialAdminSetup = new InitialAdminSetupDialog(authService, passwordHasher, mergedResources);
            initialAdminSetup.Close();

            var largeAttachmentWarning = new LargeAttachmentWarningDialog("big.jpg", 30L * 1024 * 1024, isCompressibleImage: true, mergedResources);
            largeAttachmentWarning.Close();

            var shortcutsWindow = new ShortcutsWindow(mergedResources);
            shortcutsWindow.Close();

            var splashScreen = new SplashScreen(mergedResources);
            var versionText = Assert.IsType<TextBlock>(splashScreen.FindName("VersionTextBlock"));
            Assert.StartsWith("الإصدار ", versionText.Text, StringComparison.Ordinal);
            splashScreen.Close();

            // --- 3 Standalone UserControls (no production changes needed) ---
            var meterFaultsPanel = new CaseMeterFaultsPanel(mergedResources);
            Assert.NotNull(meterFaultsPanel);

            var readingErrorPanel = new CaseReadingErrorPanel(mergedResources);
            Assert.NotNull(readingErrorPanel);

            using (StaTestResourceContext.Push(mergedResources))
            {
                var lookupEditor = new LookupListEditorControl();
                Assert.NotNull(lookupEditor);
            }
        });
    }

    [Fact]
    public void RealAppDiValidation_All24RegisteredWindows_HaveSinglePublicCtor_AndZeroPendingModelChanges()
    {
        using var _pathOverride = DatabasePathResolver.UseTestPathOverrides(_tempRoot, _tempRoot);
        File.WriteAllText(Path.Combine(_tempRoot, "portable.mode"), string.Empty);

        var services = new ServiceCollection();
        services.AddDbContextFactory<AppDbContext>(options =>
            options.UseSqlite(DatabasePathResolver.BuildConnectionString(_dbPath)));
        App.ConfigureServices(services);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using (var ctx = provider.GetRequiredService<IDbContextFactory<AppDbContext>>().CreateDbContext())
        {
            var migrations = ctx.Database.GetMigrations().ToList();
            Assert.Equal(23, migrations.Count);
            Assert.Equal("20270101120342_AddCaseTamperingAndSubscriberTransfers", migrations[21]);
            Assert.Equal("20270102153347_AddCorrespondenceAttachmentLink", migrations[22]);
            Assert.False(ctx.Database.HasPendingModelChanges());
        }

        var diRegisteredWindowTypes = new[]
        {
            typeof(MainWindow),
            typeof(LoginWindow),
            typeof(InitialAdminSetupDialog),
            typeof(CaseDetailWindow),
            typeof(DashboardWindow),
            typeof(AllCasesWindow),
            typeof(ManageEmployeesWindow),
            typeof(ManageCategoriesWindow),
            typeof(ManageLookupsWindow),
            typeof(AuditLogWindow),
            typeof(RecycleBinWindow),
            typeof(CustomersWindow),
            typeof(SubscriberProfileWindow),
            typeof(SettingsWindow),
            typeof(AdvancedSearchWindow),
            typeof(PendingCorrespondencesWindow),
            typeof(MyWorkWindow),
            typeof(ExcelImportWindow),
            typeof(MonthlyReportDialog),
            typeof(FlexibleReportBuilderWindow),
            typeof(CorrespondenceDialog),
            typeof(GenerateWordLetterDialog),
            typeof(SplashScreen),
            typeof(DiagnosticWindow)
        };

        Assert.Equal(24, diRegisteredWindowTypes.Length);
        foreach (var windowType in diRegisteredWindowTypes)
        {
            Assert.Contains(services, sd => sd.ServiceType == windowType);
            var publicCtors = windowType.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            Assert.True(
                publicCtors.Length == 1,
                $"{windowType.Name} must have strictly 1 public constructor for DI, found {publicCtors.Length}.");
        }
    }

    [Fact]
    public void ReleaseReadinessGates_CoreIsolation_InstallerEncoding_Migrations_AndCleanWorkspace()
    {
        var repoRoot = ResolveRepoRoot();

        // 1. Core 100% WPF-free & zero Thread.Sleep outside documented SettingsService.WriteFileAtomically
        var coreDir = Path.Combine(repoRoot, "CustomerIssuesManager.Core");
        var coreCsFiles = Directory.GetFiles(coreDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .ToList();
        Assert.NotEmpty(coreCsFiles);

        foreach (var file in coreCsFiles)
        {
            var text = File.ReadAllText(file);
            var fileName = Path.GetFileName(file);
            Assert.DoesNotContain("System.Windows", text, StringComparison.Ordinal);
            if (text.Contains("Thread.Sleep", StringComparison.Ordinal))
            {
                Assert.Equal("SettingsService.cs", fileName);
            }
        }

        // 2. Exactly 23 migration files (22 prior immutable migrations intact + Migration #23)
        var migrationsDir = Path.Combine(coreDir, "Migrations");
        var migrationFiles = Directory.GetFiles(migrationsDir, "*_*.cs")
            .Where(p => !p.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFileNameWithoutExtension)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        Assert.Equal(23, migrationFiles.Count);
        var expectedPrior22 = new[]
        {
            "20250720151844_InitialCreate",
            "20250720162632_AddEnhancedCategories",
            "20261225094941_SyncExistingSchema",
            "20261225095138_PreserveAuditLogsOnCaseDelete",
            "20261225135033_AddCorrespondenceReplyFields",
            "20261225140815_AddCasePriority",
            "20261225142236_AddResponsibleEmployee",
            "20261225163747_AddPerformanceIndexes",
            "20261225173653_AddCaseTitleAndCorrespondenceRef",
            "20261225202932_AddEmployeeAuthAndRoles",
            "20261226113200_AddCaseNumber",
            "20261230165117_AddCategoryIsActive",
            "20261230172355_MigrateAttachmentPathsToRelative",
            "20261230174936_AddCaseConcurrencyVersion",
            "20261230181712_AddSoftDeleteAndSequenceCounters",
            "20261230183955_AddCustomersRegistryAndReplyTracking",
            "20261231095806_AddPersistentLoginLockout",
            "20261231194832_AddNormalizedSearchColumnsAndIndexes",
            "20261231203156_AddCaseActionsAndCategorySla",
            "20270101105304_AddV2LookupsAndCaseSubscriberMeterFields",
            "20270101113930_AddCaseMeterFaultsAndReadingErrors",
            "20270101120342_AddCaseTamperingAndSubscriberTransfers"
        };
        Assert.Equal(expectedPrior22, migrationFiles.Take(22).ToArray());
        Assert.Equal("20270102153347_AddCorrespondenceAttachmentLink", migrationFiles[22]);

        // 3. Read-only byte check on packaging/installer.iss
        var issPath = Path.Combine(repoRoot, "packaging", "installer.iss");
        var issBytes = File.ReadAllBytes(issPath);
        Assert.True(
            issBytes.Length >= 3 && issBytes[0] == 0xEF && issBytes[1] == 0xBB && issBytes[2] == 0xBF,
            "packaging/installer.iss must retain UTF-8 BOM (EF BB BF).");

        var issText = Encoding.UTF8.GetString(issBytes, 3, issBytes.Length - 3);
        Assert.Empty(Regex.Matches(issText, @"(?<!\r)\n"));

        var activeLines = issText
            .Split(new[] { "\r\n" }, StringSplitOptions.None)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith(';'))
            .ToList();
        Assert.Contains(activeLines, l => l == "AppId={{A7F3C91E-4B28-4D6A-9E12-8C5F1B3D7A04}");
        Assert.DoesNotContain(activeLines, l => l.Equals("[UninstallDelete]", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(activeLines, l => l.Contains("{localappdata}", StringComparison.OrdinalIgnoreCase));

        // 4. Zero stray forbidden/temporary files in workspace (excluding bin/obj/.git)
        var forbiddenPatterns = new[] { "*.db", "*.db-wal", "*.db-shm", "settings.json", "task-*.log", "output.txt", "portable.mode" };
        var strayFiles = new List<string>();
        foreach (var pattern in forbiddenPatterns)
        {
            foreach (var match in Directory.EnumerateFiles(repoRoot, pattern, SearchOption.AllDirectories))
            {
                if (match.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                    || match.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    || match.Contains($"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}"))
                {
                    continue;
                }
                strayFiles.Add(Path.GetRelativePath(repoRoot, match));
            }
        }
        Assert.True(strayFiles.Count == 0, "Forbidden/stray workspace files found: " + string.Join(", ", strayFiles));
    }
}
