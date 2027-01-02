using CustomerIssuesManager.Controls;
using CustomerIssuesManager.Converters;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Infrastructure;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint29BMainWindowRefactorTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint29BMainWindowRefactorTests()
    {
        QuestPDF.Settings.License = LicenseType.Community;
        _tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cust_c_29b_{Guid.NewGuid():N}");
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

        public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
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

    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(System.IO.Path.Combine(dir.FullName, "CustomerIssuesManager.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing CustomerIssuesManager.sln.");
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (caught != null)
        {
            throw new Xunit.Sdk.XunitException($"STA WPF test failed: {caught}");
        }
    }

    private static ResourceDictionary LoadAppThemeResourceDictionary()
    {
        // Ensure WPF pack URI scheme is initialized in headless test hosts
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;

        var appThemePath = System.IO.Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager", "Styles", "AppTheme.xaml");
        var xaml = File.ReadAllText(appThemePath);

        // Provide assembly resolution for clr-namespace:CustomerIssuesManager when parsing raw XAML from the test assembly
        var qualifiedXaml = xaml.Replace(
            "xmlns:local=\"clr-namespace:CustomerIssuesManager\"",
            "xmlns:local=\"clr-namespace:CustomerIssuesManager;assembly=CustomerIssuesManager\"",
            StringComparison.Ordinal);

        var parsed = XamlReader.Parse(qualifiedXaml);
        return Assert.IsType<ResourceDictionary>(parsed);
    }

    private static ResourceDictionary BuildPanelTestResources()
    {
        var dict = LoadAppThemeResourceDictionary();
        dict["SafeDateDisplayConverter"] = new SafeDateDisplayConverter();
        dict["StatusToColorConverter"] = new StatusToColorConverter();
        dict["PriorityToColorConverter"] = new PriorityToColorConverter();
        dict["ColorCodeToBrushConverter"] = new ColorCodeToBrushConverter();
        dict["SubscriberNumberDisplayConverter"] = new SubscriberNumberDisplayConverter();
        return dict;
    }

    private async Task<(
        TestDbContextFactory Factory,
        CurrentUserSession Session,
        CaseService CaseService,
        CorrespondenceService CorrespondenceService,
        CaseExportService ExportService,
        EmployeeService EmployeeService,
        FileManagerService FileManager,
        SettingsService SettingsService,
        Employee Admin,
        IssueCategory Category)> CreateIsolatedServicesAsync(FakeTimeProvider timeProvider)
    {
        var dbPath = System.IO.Path.Combine(_tempRoot, $"s29b_{Guid.NewGuid():N}.db");
        var attachmentsDir = System.IO.Path.Combine(_tempRoot, $"att_{Guid.NewGuid():N}");
        var settingsPath = System.IO.Path.Combine(_tempRoot, $"settings_{Guid.NewGuid():N}.json");
        Directory.CreateDirectory(attachmentsDir);

        var factory = new TestDbContextFactory(dbPath);
        Employee admin;
        IssueCategory category;

        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
            admin = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
            admin.Role = EmployeeRoles.Admin;
            admin.IsActive = true;
            await ctx.SaveChangesAsync();
            category = await ctx.IssueCategories.OrderBy(c => c.Id).FirstAsync();
        }

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var hasher = new Pbkdf2PasswordHasher();
        var settingsService = new SettingsService(settingsPath, session, loggingService: null, timeProvider: timeProvider);
        var fileManager = new FileManagerService(attachmentsDir, session, timeProvider: timeProvider);
        var correspondenceService = new CorrespondenceService(factory, session, loggingService: null, timeProvider: timeProvider);
        var exportService = new CaseExportService(factory, session, timeProvider: timeProvider);
        var statsService = new CaseStatisticsService(factory, timeProvider: timeProvider);
        var recycleBinService = new RecycleBinService(factory, fileManager, session, loggingService: null, timeProvider: timeProvider);
        var caseService = new CaseService(
            factory,
            fileManager,
            session,
            correspondenceService,
            exportService,
            statsService,
            recycleBinService,
            loggingService: null,
            timeProvider: timeProvider);
        var employeeService = new EmployeeService(factory, session, hasher, loggingService: null, timeProvider: timeProvider);

        return (factory, session, caseService, correspondenceService, exportService, employeeService, fileManager, settingsService, admin, category);
    }

    // =========================================================================
    // 1. Runtime STA WPF Load Test for AppTheme.xaml (Typography & StreamGeometry)
    // =========================================================================

    [Fact]
    public void T22_AppThemeXaml_LoadsAtRuntimeOnStaThread_WithValidTypographyScaleAndAllVectorGeometries()
    {
        RunOnStaThread(() =>
        {
            var theme = LoadAppThemeResourceDictionary();

            // Verify exact v1.0.1 typography scale tokens
            var expectedFontSizes = new Dictionary<string, double>
            {
                ["FontSizeDisplayKpi"] = 24d,
                ["FontSizePageTitle"] = 19d,
                ["FontSizeSectionHeader"] = 15.5d,
                ["FontSizeCardTitle"] = 13.5d,
                ["FontSizeBody"] = 13d,
                ["FontSizeBodyCompact"] = 12.5d,
                ["FontSizeCaption"] = 12d,
                ["FontSizeMicro"] = 11.5d,
                ["FontSizeBadge"] = 10.5d
            };

            foreach (var (key, expectedSize) in expectedFontSizes)
            {
                Assert.True(theme.Contains(key), $"AppTheme.xaml is missing font-size token '{key}'.");
                var actual = Assert.IsType<double>(theme[key]);
                Assert.Equal(expectedSize, actual);
            }

            // Verify all semantic typography styles resolve cleanly
            var expectedTypographyStyles = new[]
            {
                "PageHeaderTextStyle",
                "PageHeaderDarkTextStyle",
                "HeaderSubtitleTextStyle",
                "SectionHeaderTextStyle",
                "CardTitleTextStyle",
                "CardSubtitleTextStyle",
                "KpiNumberTextStyle",
                "BodyTextStyle",
                "CompactBodyTextStyle",
                "StatusBarTextStyle",
                "StatusBarEmphasisTextStyle",
                "MutedTextStyle",
                "CaptionTextStyle",
                "MonospaceCodeTextStyle",
                "FieldLabelStyle",
                "MutedFieldLabelStyle",
                "CompactFieldLabelStyle",
                "BadgeTextStyle",
                "CompactBadgeTextStyle",
                "EmptyStateTitleStyle",
                "EmptyStateHintStyle"
            };

            foreach (var styleKey in expectedTypographyStyles)
            {
                Assert.True(theme.Contains(styleKey), $"AppTheme.xaml is missing typography style '{styleKey}'.");
                Assert.IsType<Style>(theme[styleKey]);
            }

            // Verify EVERY Icon*Geometry resource parses as a valid non-empty Geometry with positive finite bounds
            var iconKeys = theme.Keys
                .OfType<string>()
                .Where(k => k.StartsWith("Icon", StringComparison.Ordinal) && k.EndsWith("Geometry", StringComparison.Ordinal))
                .OrderBy(k => k, StringComparer.Ordinal)
                .ToList();

            Assert.True(iconKeys.Count >= 30, $"Expected at least 30 vector icon geometries in AppTheme.xaml, found {iconKeys.Count}.");

            foreach (var iconKey in iconKeys)
            {
                var geometry = Assert.IsAssignableFrom<Geometry>(theme[iconKey]);
                Assert.False(geometry.IsEmpty(), $"Vector icon '{iconKey}' parsed as an empty Geometry.");
                var bounds = geometry.Bounds;
                Assert.False(bounds.IsEmpty, $"Vector icon '{iconKey}' has empty bounds.");
                Assert.True(bounds.Width > 0 && !double.IsInfinity(bounds.Width) && !double.IsNaN(bounds.Width),
                    $"Vector icon '{iconKey}' has invalid width {bounds.Width}.");
                Assert.True(bounds.Height > 0 && !double.IsInfinity(bounds.Height) && !double.IsNaN(bounds.Height),
                    $"Vector icon '{iconKey}' has invalid height {bounds.Height}.");
            }

            // Verify vector icon Path styles resolve cleanly
            foreach (var pathStyleKey in new[]
            {
                "AppIconPathStyle",
                "AppCompactIconPathStyle",
                "AppMenuIconPathStyle",
                "AppDangerMenuIconPathStyle",
                "AppEmptyStateIconPathStyle"
            })
            {
                Assert.True(theme.Contains(pathStyleKey), $"Missing path style '{pathStyleKey}'.");
                var style = Assert.IsType<Style>(theme[pathStyleKey]);
                Assert.Equal(typeof(System.Windows.Shapes.Path), style.TargetType);
            }

            // ADR-03: Zero Dark Mode resource keys
            foreach (var key in theme.Keys.OfType<string>())
            {
                Assert.DoesNotContain("DarkMode", key, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("DarkTheme", key, StringComparison.OrdinalIgnoreCase);
            }
        });
    }

    // =========================================================================
    // 2. Runtime STA Visual-Tree Safety Tests for Extracted Tab UserControls
    // =========================================================================

    [Fact]
    public void T22_ExtractedTabUserControls_InstantiateCleanlyOnStaThread_WithRtlDragDropContextMenuAndRowDetails()
    {
        RunOnStaThread(() =>
        {
            // Merge real AppTheme.xaml + converters directly into each UserControl without creating a process-wide Application instance
            var resources = BuildPanelTestResources();

            // 1) CaseAttachmentsPanel
            var attachmentsPanel = new CaseAttachmentsPanel(resources);
            Assert.Equal(FlowDirection.RightToLeft, attachmentsPanel.FlowDirection);

            var attGrid = Assert.IsType<DataGrid>(attachmentsPanel.FindName("AttachmentsDataGrid"));
            var attEmpty = Assert.IsType<Border>(attachmentsPanel.FindName("AttachmentsEmptyStatePanel"));
            Assert.True(attGrid.AllowDrop);
            Assert.True(attEmpty.AllowDrop);
            Assert.NotNull(attGrid.ContextMenu);
            Assert.Equal(FlowDirection.RightToLeft, attGrid.ContextMenu!.FlowDirection);
            Assert.Equal(8, attGrid.ContextMenu.Items.OfType<MenuItem>().Count()); // +2 in Wave G2 (ربط/فك ارتباط), +1 in Wave G3 (تعديل الوصف)

            attachmentsPanel.ClearItems("اختر شكوى من القائمة لعرض مرفقاتها", string.Empty);
            Assert.Equal(Visibility.Visible, attEmpty.Visibility);

            attachmentsPanel.BindAttachments(
                new[] { new Attachment { Id = 1, FileName = "meter.pdf", FileType = ".pdf", FileSize = 1024 } },
                "empty",
                "hint");
            Assert.Equal(Visibility.Collapsed, attEmpty.Visibility);

            // 2) CaseCorrespondencesPanel
            var corrPanel = new CaseCorrespondencesPanel(resources);
            Assert.Equal(FlowDirection.RightToLeft, corrPanel.FlowDirection);

            var corrGrid = Assert.IsType<DataGrid>(corrPanel.FindName("CorrespondencesDataGrid"));
            Assert.NotNull(corrGrid.RowDetailsTemplate);
            Assert.Equal(ScrollBarVisibility.Auto, corrGrid.HorizontalScrollBarVisibility);

            var sampleCorr = new Correspondence { Id = 77, YearlySequenceNumber = "2026-0001", MessageContent = "مراسلة تجريبية" };
            corrPanel.BindCorrespondences(new[] { sampleCorr }, "empty", "hint");
            Assert.True(corrPanel.SelectAndScrollTo(77));
            Assert.Same(sampleCorr, corrPanel.SelectedCorrespondence);

            // 3) CaseAuditLogPanel
            var auditPanel = new CaseAuditLogPanel(resources);
            Assert.Equal(FlowDirection.RightToLeft, auditPanel.FlowDirection);

            var auditGrid = Assert.IsType<DataGrid>(auditPanel.FindName("AuditLogDataGrid"));
            Assert.NotNull(auditGrid.RowDetailsTemplate);
            Assert.Equal(ScrollBarVisibility.Auto, auditGrid.HorizontalScrollBarVisibility);

            auditPanel.BindAuditLogs(
                new[] { new AuditLog { Id = 5, ActionType = "تعديل", ActionDescription = "تم تحديث الشكوى", PerformedBy = new Employee { Name = "موظف", PerformanceNumber = "EMP-29B" } } },
                "empty",
                string.Empty);
            var auditEmpty = Assert.IsType<Border>(auditPanel.FindName("AuditLogEmptyStatePanel"));
            Assert.Equal(Visibility.Collapsed, auditEmpty.Visibility);
        });
    }

    // =========================================================================
    // 3. Unit Tests for Extracted MainWindow ViewModels & Coordinators
    // =========================================================================

    [Fact]
    public async Task T22_CaseListFilterViewModel_HandlesChipsDropdownSyncMonthlyGroupingPlaceholdersAndPdfSummary()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var env = await CreateIsolatedServicesAsync(fakeTime);

        var vm = new CaseListFilterViewModel(env.CaseService, env.CorrespondenceService, env.EmployeeService, fakeTime);

        var c1 = new Case
        {
            Id = 1,
            CaseNumber = "2026-06-0001",
            CustomerName = "أحمد علي",
            Status = CaseStatuses.New,
            Priority = CasePriorities.Urgent,
            CreatedDate = new DateTime(2026, 6, 10),
            ReceivedDate = new DateTime(2026, 6, 10),
            Category = env.Category,
            CategoryId = env.Category.Id,
            CreatedBy = env.Admin,
            CreatedById = env.Admin.Id
        };
        var c2 = new Case
        {
            Id = 2,
            CaseNumber = "2026-05-0002",
            CustomerName = "سارة حسن",
            Status = CaseStatuses.Closed,
            Priority = CasePriorities.Normal,
            CreatedDate = new DateTime(2026, 5, 20),
            ReceivedDate = new DateTime(2026, 5, 20),
            Category = env.Category,
            CategoryId = env.Category.Id,
            CreatedBy = env.Admin,
            CreatedById = env.Admin.Id
        };
        vm.AllCases = new List<Case> { c2, c1 };

        // Quick filter chip counts
        var counts = vm.ComputeQuickFilterChipCounts();
        Assert.Equal(2, counts.TotalCount);
        Assert.Equal(1, counts.ActiveCount);
        Assert.Equal(1, counts.UrgentCount);
        Assert.Equal(1, counts.CurrentMonthCount);

        // Toggle Urgent chip -> syncs PriorityFilter
        Assert.Equal(QuickFilterChipMode.Urgent, vm.ApplyQuickFilterChip(QuickFilterChipMode.Urgent));
        Assert.Equal(CasePriorities.Urgent, vm.PriorityFilter);
        Assert.Single(vm.GetFilteredAndOrderedCases());
        Assert.Equal(1, vm.GetFilteredAndOrderedCases()[0].Id);
        Assert.Equal(1, vm.GetActiveAdvancedFilterCount());
        Assert.Equal("فلاتر متقدمة (نشط: 1)", vm.GetAdvancedFiltersHeader());
        Assert.True(vm.HasAnyActiveFilter());

        // Toggle CurrentMonth chip -> clears PriorityFilter and sets Year=2026, Month=06
        Assert.Equal(QuickFilterChipMode.CurrentMonth, vm.ApplyQuickFilterChip(QuickFilterChipMode.CurrentMonth));
        Assert.Equal(CaseFilterHelper.AllSentinel, vm.PriorityFilter);
        Assert.Equal("2026", vm.YearFilter);
        Assert.Equal(CaseNumberHelper.FormatMonthFilterOption(6), vm.MonthFilter);
        Assert.Single(vm.GetFilteredAndOrderedCases());

        // ApplyInitialFilter + PDF summary
        vm.ClearAllFilters();
        Assert.False(vm.HasAnyActiveFilter());
        Assert.Equal("جميع الشكاوى", vm.BuildActiveFilterSummaryForPdf());

        vm.ApplyInitialFilter(new MainWindowInitialFilter { ActiveOnly = true, SearchText = "أحمد" });
        Assert.Equal(QuickFilterChipMode.Active, vm.ActiveQuickFilterChip);
        Assert.Contains("النطاق السريع: الشكاوى النشطة", vm.BuildActiveFilterSummaryForPdf());
        Assert.Contains("أحمد", vm.BuildActiveFilterSummaryForPdf());

        // Dynamic placeholder
        vm.SearchType = "رقم المشترك";
        Assert.Contains("رقم المشترك", vm.GetQuickSearchPlaceholder());
        vm.SearchType = CaseFilterHelper.AllSentinel;
        vm.IncludeFullText = true;
        Assert.Contains("وصف الشكوى", vm.GetQuickSearchPlaceholder());

        // Monthly grouping ordering keeps newest month group first
        vm.ClearAllFilters();
        vm.IsMonthlyGroupingEnabled = true;
        vm.SortBy = "اسم العميل";
        var ordered = vm.GetOrderedSourceCases();
        Assert.Equal(1, ordered[0].Id); // June 2026 before May 2026
        Assert.Equal(2, ordered[1].Id);
    }

    [Fact]
    public async Task T22_CaseEditorViewModel_ValidatesPreservesLegacyFieldsBuildsDetachedPayloadAndSaves()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var env = await CreateIsolatedServicesAsync(fakeTime);

        var created = await env.CaseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل اختبار",
            SubscriberNumber = "LEGACY-99",
            Phone = "EXT-12",
            ProblemDescription = "وصف أولي",
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            CategoryId = env.Category.Id,
            Category = null!,
            CreatedById = env.Admin.Id,
            CreatedBy = null!,
            ReceivedDate = null
        }, env.Admin.Id);

        var editor = new CaseEditorViewModel(env.CaseService, env.Session, fakeTime);
        editor.SetSelectedCase(created, 0);

        // Dirty flag ignored while loading, set when editing
        editor.IsLoadingCase = true;
        editor.MarkUnsavedChanges();
        Assert.False(editor.HasUnsavedChanges);
        editor.IsLoadingCase = false;
        editor.MarkUnsavedChanges();
        Assert.True(editor.HasUnsavedChanges);

        // Validation catches missing required fields & future dates
        var invalidResult = editor.ValidateForm(new CaseFormInput(
            CustomerName: "",
            Title: new string('أ', CaseService.MaxCaseTitleLength + 5),
            SubscriberNumber: "123",
            AllowUnchangedLegacySubscriberNumber: false,
            Phone: "abc",
            Address: null,
            ProblemDescription: "",
            ActionsTaken: null,
            SelectedCategoryId: null,
            SelectedStatus: null,
            SelectedPriority: null,
            SelectedResponsibleEmployeeId: null,
            LastMeterReadingText: "-5",
            LastReadingDate: new DateTime(2026, 6, 20),
            DebtAmountText: "not-a-number",
            ReceivedDate: new DateTime(2026, 6, 25)));

        Assert.False(invalidResult.IsValid);
        Assert.Equal(CaseFormFieldKeys.CustomerName, invalidResult.FirstInvalidFieldKey);
        Assert.True(invalidResult.FieldErrors.ContainsKey(CaseFormFieldKeys.Title));
        Assert.True(invalidResult.FieldErrors.ContainsKey(CaseFormFieldKeys.SubscriberNumber));
        Assert.True(invalidResult.FieldErrors.ContainsKey(CaseFormFieldKeys.Phone));
        Assert.True(invalidResult.FieldErrors.ContainsKey(CaseFormFieldKeys.LastMeterReading));
        Assert.True(invalidResult.FieldErrors.ContainsKey(CaseFormFieldKeys.DebtAmount));
        Assert.True(invalidResult.FieldErrors.ContainsKey(CaseFormFieldKeys.ReceivedDate));
        Assert.True(invalidResult.FieldErrors.ContainsKey(CaseFormFieldKeys.LastReadingDate));

        // Legacy untouched SubscriberNumber, Phone, and null ReceivedDate validate cleanly
        var validLegacyInput = new CaseFormInput(
            CustomerName: "عميل محدّث",
            Title: "موضوع شكوى محدث",
            SubscriberNumber: "LEGACY-99",
            AllowUnchangedLegacySubscriberNumber: true,
            Phone: "EXT-12",
            Address: "شارع النيل",
            ProblemDescription: "وصف محدث",
            ActionsTaken: "تمت المتابعة",
            SelectedCategoryId: env.Category.Id,
            SelectedStatus: CaseStatuses.InProgress,
            SelectedPriority: CasePriorities.Urgent,
            SelectedResponsibleEmployeeId: env.Admin.Id,
            LastMeterReadingText: "١٢٣٫٥",
            LastReadingDate: new DateTime(2026, 6, 10),
            DebtAmountText: "250.75",
            ReceivedDate: null);

        var validResult = editor.ValidateForm(validLegacyInput);
        Assert.True(validResult.IsValid);
        Assert.Equal("LEGACY-99", validResult.ResolvedSubscriberNumber);
        Assert.Equal("EXT-12", validResult.ResolvedPhone);
        Assert.Equal(123.5m, validResult.ParsedLastMeterReading);
        Assert.Equal(250.75m, validResult.ParsedDebtAmount);

        // Detached payload carries RowVersion without mutating SelectedCase before commit
        var payload = editor.BuildDetachedUpdatePayload(created, validLegacyInput, validResult);
        Assert.Equal(created.RowVersion, payload.RowVersion);
        Assert.Equal("عميل اختبار", created.CustomerName);

        await editor.SaveCaseAsync(payload, env.Admin.Id);
        var saved = await editor.GetFreshCaseByIdAsync(created.Id);
        Assert.NotNull(saved);
        Assert.Equal("عميل محدّث", saved!.CustomerName);
        Assert.Equal("LEGACY-99", saved.SubscriberNumber);

        // Action control states
        var actionState = editor.ComputeActionControlState("LEGACY-99", hasAttachmentSelection: false, hasCorrespondenceSelection: true, hasAuditSelection: false);
        Assert.True(actionState.HasSavedCase);
        Assert.True(actionState.HasSubscriberNumber);
        Assert.False(actionState.HasAttachmentSelection);
        Assert.True(actionState.HasCorrespondenceSelection);
        Assert.False(actionState.HasAuditSelection);
    }

    [Fact]
    public async Task T22_CorrespondencesAttachmentsAndExportCoordinator_UseExtracted29AServicesCleanly()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 7, 1, 9, 30, 45, TimeSpan.Zero));
        var env = await CreateIsolatedServicesAsync(fakeTime);

        var createdCase = await env.CaseService.CreateCaseAsync(new Case
        {
            CustomerName = "مشترك مراسلات وتصدير",
            SubscriberNumber = "01/09/15/15/01/01/00",
            ProblemDescription = "وصف شكوى",
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            CategoryId = env.Category.Id,
            Category = null!,
            CreatedById = env.Admin.Id,
            CreatedBy = null!,
            ReceivedDate = new DateTime(2026, 7, 1)
        }, env.Admin.Id);

        // 1) CaseCorrespondencesViewModel (directly backed by ICorrespondenceService)
        var corrVm = new CaseCorrespondencesViewModel(env.CorrespondenceService, env.Session, fakeTime);
        Assert.Equal("مراسلات بانتظار الرد", corrVm.PendingButtonLabel);

        var addedCorr = await corrVm.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Subject = "استفسار رسمي",
            MessageContent = "يرجى الإفادة",
            SentDate = new DateTime(2026, 7, 1),
            RequiresReply = true,
            ExpectedReplyDate = new DateTime(2026, 7, 5)
        }, env.Admin.Id, env.Admin.Id);

        Assert.False(string.IsNullOrWhiteSpace(addedCorr.YearlySequenceNumber));
        Assert.Equal(1, await corrVm.RefreshPendingCountAsync());
        Assert.Equal("مراسلات بانتظار الرد (1)", corrVm.PendingButtonLabel);

        var freshCase = await env.CaseService.GetCaseByIdAsync(createdCase.Id);
        Assert.NotNull(freshCase);
        corrVm.LoadFromCase(freshCase);
        Assert.Single(corrVm.Correspondences);
        Assert.False(corrVm.IsCorrespondencesEmptyStateVisible);

        // 2) CaseAttachmentsViewModel
        var attVm = new CaseAttachmentsViewModel(env.CaseService, env.FileManager, env.SettingsService, env.Session);
        attVm.LoadFromCase(freshCase);
        Assert.True(attVm.IsEmptyStateVisible);
        Assert.Equal("لا توجد مرفقات لهذه الشكوى حالياً", attVm.EmptyStateTitle);

        var linkedAtt = new Attachment { Id = 1, FileName = "ext.pdf", FilePath = @"C:\External\ext.pdf" };
        Assert.Contains("سيبقى الملف الأصلي في مكانه", attVm.BuildDeleteConfirmationMessage(linkedAtt));

        // 3) CaseExportPrintCoordinator (directly backed by ICaseExportService & ICorrespondenceService)
        var pdfService = new PdfReportService(fakeTime);
        var printService = new PrintService(env.CaseService, fakeTime);
        var coordinator = new CaseExportPrintCoordinator(
            env.CaseService,
            env.ExportService,
            env.CorrespondenceService,
            pdfService,
            printService,
            env.Session,
            fakeTime);

        Assert.Equal("customer_issues_export_20260701_093045", coordinator.GetDefaultTabularExportFileName());
        Assert.Equal("report.pdf", CaseExportPrintCoordinator.EnsurePdfExtension("report"));
        Assert.Equal(new TabularExportTarget("out.csv", true), CaseExportPrintCoordinator.ResolveTabularExportTarget("out", 2));
        Assert.Equal(new TabularExportTarget("out.xlsx", false), CaseExportPrintCoordinator.ResolveTabularExportTarget("out", 1));

        var csvPath = System.IO.Path.Combine(_tempRoot, "export.csv");
        await coordinator.ExportCasesTabularAsync(new[] { freshCase! }, csvPath, exportAsCsv: true);
        Assert.True(File.Exists(csvPath));

        var pdfPath = System.IO.Path.Combine(_tempRoot, "single_case.pdf");
        await coordinator.ExportSingleCasePdfAsync(freshCase!, pdfPath, env.Admin.Id);
        Assert.True(File.Exists(pdfPath));
        Assert.True(new FileInfo(pdfPath).Length > 0);

        var allCorrs = await coordinator.GetAllCorrespondencesAsync();
        Assert.Single(allCorrs);
    }

    // =========================================================================
    // 4. Architecture & Core Isolation Guardrails (T19 / WPF-Free Core)
    // =========================================================================

    [Fact]
    public void T19_CoreRemainsWpfFree_AndAll17MigrationsRemainIntact()
    {
        var repoRoot = ResolveRepoRoot();
        var coreCsproj = File.ReadAllText(System.IO.Path.Combine(repoRoot, "CustomerIssuesManager.Core", "CustomerIssuesManager.Core.csproj"));
        Assert.DoesNotContain("<UseWPF>", coreCsproj, StringComparison.OrdinalIgnoreCase);

        var migrationsDir = System.IO.Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Migrations");
        var migrationFiles = Directory.GetFiles(migrationsDir, "*.cs")
            .Where(f => !f.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)
                     && !f.EndsWith("ModelSnapshot.cs", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(23, migrationFiles.Count);

        var archDocPath = System.IO.Path.Combine(repoRoot, "docs", "architecture.md");
        Assert.True(File.Exists(archDocPath), "docs/architecture.md must exist.");
        var archDoc = File.ReadAllText(archDocPath);
        Assert.Contains("CaseListFilterViewModel", archDoc);
        Assert.Contains("CaseEditorViewModel", archDoc);
        Assert.Contains("CaseExportPrintCoordinator", archDoc);
        Assert.Contains("App.ConfigureServices", archDoc);
        Assert.Contains("ADR-02", archDoc);
        Assert.Contains("ADR-03", archDoc);
    }
}

/// <summary>
/// Shares the EXISTING RealAppDiValidation non-parallel collection with Sprint 29A
/// so DatabasePathResolver.UseTestPathOverrides never races across test classes.
/// </summary>
[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint29BRealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint29BRealAppDiValidationTests()
    {
        _tempRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cust_c_29b_di_{Guid.NewGuid():N}");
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

    private static Dictionary<string, DateTime> SnapshotDirectory(string directoryPath)
    {
        var snapshot = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directoryPath))
        {
            return snapshot;
        }

        foreach (var file in Directory.GetFiles(directoryPath, "*", SearchOption.AllDirectories))
        {
            snapshot[file] = File.GetLastWriteTimeUtc(file);
        }

        return snapshot;
    }

    [Fact]
    public void T22_AppConfigureServices_RegistersAndResolvesAllSprint29BViewModelsAndMainWindow_WithSinglePublicConstructors()
    {
        var realLocalAppDataRoot = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DatabasePathResolver.AppDataFolderName);
        var existedBefore = Directory.Exists(realLocalAppDataRoot);
        var snapshotBefore = SnapshotDirectory(realLocalAppDataRoot);

        var isolatedAppBase = System.IO.Path.Combine(_tempRoot, "app_base");
        var isolatedLocalAppData = System.IO.Path.Combine(_tempRoot, "local_appdata");
        Directory.CreateDirectory(isolatedAppBase);
        Directory.CreateDirectory(isolatedLocalAppData);

        var sprint29BTypes = new[]
        {
            typeof(CaseListFilterViewModel),
            typeof(CaseEditorViewModel),
            typeof(CaseAttachmentsViewModel),
            typeof(CaseCorrespondencesViewModel),
            typeof(CaseExportPrintCoordinator),
            typeof(MainWindow)
        };

        try
        {
            using var pathScope = DatabasePathResolver.UseTestPathOverrides(isolatedAppBase, isolatedLocalAppData);

            var services = new ServiceCollection();
            App.ConfigureServices(services);

            foreach (var type in sprint29BTypes)
            {
                var descriptor = Assert.Single(services, sd => sd.ServiceType == type);
                Assert.Equal(ServiceLifetime.Transient, descriptor.Lifetime);
                Assert.Single(type.GetConstructors());
            }

            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            // Resolve every extracted ViewModel & Coordinator from the real App DI container
            Assert.NotNull(provider.GetRequiredService<CaseListFilterViewModel>());
            Assert.NotNull(provider.GetRequiredService<CaseEditorViewModel>());
            Assert.NotNull(provider.GetRequiredService<CaseAttachmentsViewModel>());
            Assert.NotNull(provider.GetRequiredService<CaseCorrespondencesViewModel>());
            Assert.NotNull(provider.GetRequiredService<CaseExportPrintCoordinator>());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }

        // Verify real %LocalAppData%\CustomerIssuesManager was completely untouched
        Assert.Equal(existedBefore, Directory.Exists(realLocalAppDataRoot));
        var snapshotAfter = SnapshotDirectory(realLocalAppDataRoot);
        Assert.Equal(snapshotBefore.Count, snapshotAfter.Count);
        foreach (var (filePath, writeTimeBefore) in snapshotBefore)
        {
            Assert.True(snapshotAfter.TryGetValue(filePath, out var writeTimeAfter));
            Assert.Equal(writeTimeBefore, writeTimeAfter);
        }
    }
}
