using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

[Collection(RealAppDiValidationCollection.Name)]
public sealed class Phase5BatchDUiTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _dbPath;

    public Phase5BatchDUiTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CIM_Phase5BatchD_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
        _dbPath = Path.Combine(_tempRoot, "phase5_d.db");
    }

    public void Dispose()
    {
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

    [Fact]
    public void AllWpfXamlFiles_HaveZeroHardcodedNumericFontSize_IncludingStyleSetters()
    {
        var uiDir = Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager");
        var xamlFiles = Directory.GetFiles(uiDir, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(xamlFiles);

        var attrRegex = new Regex(@"FontSize\s*=\s*""[0-9.]+""", RegexOptions.CultureInvariant);
        var setterRegex = new Regex(@"Property\s*=\s*""FontSize""\s+Value\s*=\s*""[0-9.]+""", RegexOptions.CultureInvariant);
        var violations = new List<string>();

        foreach (var file in xamlFiles)
        {
            var rel = Path.GetRelativePath(uiDir, file);
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                if (attrRegex.IsMatch(line) || setterRegex.IsMatch(line))
                {
                    violations.Add($"{rel}:L{i + 1}: {line.Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Found hardcoded numeric FontSize in XAML:\n" + string.Join("\n", violations));
    }

    [Fact]
    public void AllWpfXamlAndCsFiles_HaveZeroRawEmojis()
    {
        var uiDir = Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager");
        var sourceFiles = Directory.GetFiles(uiDir, "*.*", SearchOption.AllDirectories)
            .Where(p => (p.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase)
                      || p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(sourceFiles);

        // Excludes standard typographic arrows/close marks (e.g. ◂ U+25C2, ▾ U+25BE, × U+00D7).
        var emojiRegex = new Regex(
            @"[\u2139\u21A9\u21AA\u231A-\u2328\u23E9-\u23F3\u23F8-\u23FA\u25AA-\u25BD\u25BF-\u25C1\u25C3-\u25FE\u2600-\u27BF\u2934-\u2935\u2B05-\u2B55\u3030\u303D\u3297\u3299]|[\uD83C-\uD83E][\uDC00-\uDFFF]",
            RegexOptions.CultureInvariant);

        var violations = new List<string>();
        foreach (var file in sourceFiles)
        {
            var rel = Path.GetRelativePath(uiDir, file);
            var lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                if (emojiRegex.IsMatch(lines[i]))
                {
                    violations.Add($"{rel}:L{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Found raw emojis/symbols in WPF source:\n" + string.Join("\n", violations));
    }

    [Fact]
    public void BatchD_VisualConsistencyAndSemanticColors_HoldAcrossTargetWindows()
    {
        var uiDir = Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager");

        // 1. LoginWindow HeaderCloseButtonStyle must never turn red on hover/pressed
        var loginXaml = File.ReadAllText(Path.Combine(uiDir, "LoginWindow.xaml"));
        Assert.DoesNotContain("TargetName=\"CloseBorder\" Property=\"Background\" Value=\"{StaticResource Danger", loginXaml, StringComparison.Ordinal);

        // 2. RecycleBinWindow EmptyRecycleBinButton is destructive and uses DangerButtonStyle
        var recycleDoc = XDocument.Load(Path.Combine(uiDir, "RecycleBinWindow.xaml"));
        var emptyBtn = recycleDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Button" && (string?)e.Attribute(XName.Get("Name", "http://schemas.microsoft.com/winfx/2006/xaml")) == "EmptyRecycleBinButton");
        Assert.NotNull(emptyBtn);
        Assert.Contains("DangerButtonStyle", emptyBtn!.Attribute("Style")?.Value ?? string.Empty, StringComparison.Ordinal);

        // 3. ManageCategoriesWindow uses ColorCodeToBrushConverter instead of raw SolidColorBrush binding
        var catsXaml = File.ReadAllText(Path.Combine(uiDir, "ManageCategoriesWindow.xaml"));
        Assert.Contains("ColorCodeToBrushConverter", catsXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("<SolidColorBrush Color=\"{Binding ColorCode", catsXaml, StringComparison.Ordinal);

        // 4. SplashScreen VersionTextBlock has no hardcoded "1.0.1"
        var splashXaml = File.ReadAllText(Path.Combine(uiDir, "SplashScreen.xaml"));
        Assert.DoesNotContain("1.0.1", splashXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"VersionTextBlock\"", splashXaml, StringComparison.Ordinal);

        // 5. SettingsWindow collapses the 3 manual SQLite commands inside AdvancedSqliteCommandsExpander
        var settingsDoc = XDocument.Load(Path.Combine(uiDir, "SettingsWindow.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var expander = settingsDoc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Expander" && (string?)e.Attribute(x + "Name") == "AdvancedSqliteCommandsExpander");
        Assert.NotNull(expander);
        Assert.Equal("False", expander!.Attribute("IsExpanded")?.Value);
        var insideNames = expander.Descendants()
            .Select(e => (string?)e.Attribute(x + "Name"))
            .Where(n => n != null)
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains("RunWalCheckpointButton", insideNames);
        Assert.Contains("RunVacuumOnlyButton", insideNames);
        Assert.Contains("RunOptimizeButton", insideNames);

        // 6. All 8 target windows keep strictly ONE public constructor (for DI)
        var targetWindowTypes = new[]
        {
            typeof(MainWindow),
            typeof(DashboardWindow),
            typeof(AllCasesWindow),
            typeof(CaseDetailWindow),
            typeof(SettingsWindow),
            typeof(RecycleBinWindow),
            typeof(ManageCategoriesWindow),
            typeof(LoginWindow)
        };
        foreach (var wt in targetWindowTypes)
        {
            var publicCtors = wt.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            Assert.Single(publicCtors);
        }

        // 7. New AppTheme resources exist
        RunOnStaThread(() =>
        {
            var theme = Sprint32BulkActionsAndExcelImportTests.LoadAppThemeResourceDictionary();
            Assert.Equal(21d, Assert.IsType<double>(theme["FontSizeKpiCompact"]));
            Assert.IsType<Style>(theme["HeaderDropdownMenuItemStyle"]);
            Assert.IsType<Style>(theme["ToolbarDropdownMenuItemStyle"]);

            foreach (var iconKey in new[]
            {
                "IconChevronDownGeometry",
                "IconLockGeometry",
                "IconUnlockGeometry",
                "IconShieldGeometry",
                "IconRestoreGeometry",
                "IconChartGeometry",
                "IconCleanGeometry",
                "IconErrorCircleGeometry"
            })
            {
                var geom = Assert.IsType<StreamGeometry>(theme[iconKey]);
                Assert.False(geom.Bounds.IsEmpty, $"Icon '{iconKey}' has empty bounds.");
            }
        });
    }

    [Fact]
    public void EightTargetWindows_InstantiateCleanlyOnStaThread_WithNewMenusAndDisabledTooltips()
    {
        File.WriteAllText(Path.Combine(_tempRoot, "portable.mode"), string.Empty);
        using var _pathOverride = DatabasePathResolver.UseTestPathOverrides(_tempRoot, _tempRoot);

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
            ctx.Database.Migrate();
        }

        var session = provider.GetRequiredService<ICurrentUserSession>();
        session.SetCurrentUser(new Employee
        {
            Id = 1,
            Name = "مدير اختبار",
            PerformanceNumber = "P-1",
            Role = EmployeeRoles.Admin,
            IsActive = true
        });

        RunOnStaThread(() =>
        {
            Assert.Null(System.Windows.Application.Current);
            var mergedResources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

            // 1. MainWindow
            var mainWindow = new MainWindow(
                provider.GetRequiredService<ICaseService>(),
                provider,
                provider.GetRequiredService<CaseListFilterViewModel>(),
                provider.GetRequiredService<CaseEditorViewModel>(),
                provider.GetRequiredService<CaseAttachmentsViewModel>(),
                provider.GetRequiredService<CaseCorrespondencesViewModel>(),
                provider.GetRequiredService<CaseExportPrintCoordinator>(),
                mergedResources);
            var mainMenu = Assert.IsType<MenuItem>(mainWindow.FindName("MainReportsPrintMenuItem"));
            Assert.Equal(12, mainMenu.Items.OfType<MenuItem>().Count());
            Assert.True(ToolTipService.GetShowOnDisabled(Assert.IsType<MenuItem>(mainWindow.FindName("PrintCaseMenuItem"))));
            Assert.Null(mainWindow.FindName("PrintButton"));
            Assert.Null(mainWindow.FindName("ExportSingleCaseWordButton"));
            Assert.Null(mainWindow.FindName("GenerateWordLetterButton"));
            Assert.Null(mainWindow.FindName("ExportCaseDossierButton"));
            Assert.Null(mainWindow.FindName("ExportSingleCasePdfButton"));
            Assert.NotNull(mainWindow.FindName("SaveButton"));
            Assert.NotNull(mainWindow.FindName("CopySummaryButton"));
            Assert.NotNull(mainWindow.FindName("RefreshButton"));
            mainWindow.PrepareForForceCloseWithoutShutdown();
            mainWindow.Close();

            // 2. DashboardWindow
            var dashboardWindow = new DashboardWindow(
                provider.GetRequiredService<ICaseService>(),
                provider.GetRequiredService<ICaseStatisticsService>(),
                provider.GetRequiredService<ICaseExportService>(),
                provider.GetRequiredService<ICorrespondenceService>(),
                provider.GetRequiredService<IPdfReportService>(),
                provider.GetRequiredService<IWordExportService>(),
                provider.GetRequiredService<IPrintService>(),
                provider,
                mergedResources);
            var dashMenu = Assert.IsType<MenuItem>(dashboardWindow.FindName("DashboardReportsPrintMenuItem"));
            Assert.Equal(10, dashMenu.Items.OfType<MenuItem>().Count());
            var dashSelectedPdf = Assert.IsType<MenuItem>(dashboardWindow.FindName("ExportSelectedCasePdfMenuItem"));
            Assert.False(dashSelectedPdf.IsEnabled);
            Assert.True(ToolTipService.GetShowOnDisabled(dashSelectedPdf));
            Assert.NotNull(dashboardWindow.FindName("DashboardMoreMenuItem"));
            dashboardWindow.PrepareForForceCloseWithoutShutdown();
            dashboardWindow.Close();

            // 3. AllCasesWindow
            var allCasesWindow = new AllCasesWindow(
                provider.GetRequiredService<ICaseService>(),
                provider.GetRequiredService<ICaseExportService>(),
                provider.GetRequiredService<IEmployeeService>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<IPrintService>(),
                session,
                provider.GetRequiredService<IBulkCaseOperationsService>(),
                provider,
                mergedResources,
                provider.GetService<IWordExportService>());
            var allMenu = Assert.IsType<MenuItem>(allCasesWindow.FindName("AllCasesReportsPrintMenuItem"));
            Assert.Equal(4, allMenu.Items.OfType<MenuItem>().Count());
            Assert.NotNull(allCasesWindow.FindName("ImportExcelButton"));
            allCasesWindow.Close();

            // 4. CaseDetailWindow
            var detailWindow = new CaseDetailWindow(
                provider.GetRequiredService<ICaseService>(),
                provider.GetRequiredService<IEmployeeService>(),
                provider.GetRequiredService<IFileManagerService>(),
                mergedResources,
                caseToEdit: null,
                currentUserSession: session,
                caseActionService: provider.GetService<ICaseActionService>(),
                lookupManagementService: provider.GetService<ILookupManagementService>());
            var detailMenu = Assert.IsType<MenuItem>(detailWindow.FindName("CaseDetailExportMenuItem"));
            Assert.False(detailMenu.IsEnabled);
            Assert.True(ToolTipService.GetShowOnDisabled(detailMenu));
            Assert.Equal(4, detailMenu.Items.OfType<MenuItem>().Count());
            detailWindow.Close();

            // 5. SettingsWindow
            var settingsWindow = new SettingsWindow(
                provider.GetRequiredService<IBackupService>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetRequiredService<IDatabaseMaintenanceService>(),
                provider,
                provider.GetService<IAttachmentsHealthService>(),
                provider.GetService<ISupportBundleService>(),
                mergedResources);
            var sqliteExpander = Assert.IsType<Expander>(settingsWindow.FindName("AdvancedSqliteCommandsExpander"));
            Assert.False(sqliteExpander.IsExpanded);
            settingsWindow.PrepareForForceCloseWithoutShutdown();
            settingsWindow.Close();

            // 6. RecycleBinWindow
            var recycleWindow = new RecycleBinWindow(
                provider.GetRequiredService<IRecycleBinService>(),
                session,
                mergedResources);
            Assert.NotNull(recycleWindow.FindName("EmptyRecycleBinButton"));
            recycleWindow.Close();

            // 7. ManageCategoriesWindow
            var categoriesWindow = new ManageCategoriesWindow(
                provider.GetRequiredService<ICaseService>(),
                session,
                mergedResources);
            Assert.NotNull(categoriesWindow.FindName("CategoriesDataGrid"));
            categoriesWindow.Close();

            // 8. LoginWindow
            var loginWindow = new LoginWindow(
                provider,
                provider.GetRequiredService<IAuthService>(),
                provider.GetRequiredService<IPasswordHasher>(),
                mergedResources);
            Assert.NotNull(loginWindow.FindName("CloseHeaderButton"));
            loginWindow.Close();
        });
    }
}
