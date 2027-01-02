using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint28BUiTerminologyAndFormattingTests
{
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

        throw new DirectoryNotFoundException("Could not locate repository root containing CustomerIssuesManager.sln.");
    }

    private static string UiProjectDir => Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager");
    private static string CoreProjectDir => Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager.Core");

    // =========================================================================
    // 1. Date Display Formatting & Invariant Parsing Across Month/Year Boundaries
    // =========================================================================

    [Theory]
    [InlineData(2025, 12, 31, "2025/12/31")]
    [InlineData(2026, 1, 1, "2026/01/01")]
    [InlineData(2024, 2, 29, "2024/02/29")]
    [InlineData(2026, 1, 9, "2026/01/09")]
    [InlineData(2026, 9, 1, "2026/09/01")]
    [InlineData(2026, 5, 3, "2026/05/03")]
    [InlineData(2026, 3, 5, "2026/03/05")]
    public void DateDisplayFormatter_MonthYearBoundariesAndAmbiguousDates_RoundTripWithoutDayMonthSwap(
        int year, int month, int day, string expected)
    {
        var originalCulture = Thread.CurrentThread.CurrentCulture;
        var originalUiCulture = Thread.CurrentThread.CurrentUICulture;

        try
        {
            foreach (var cultureName in new[] { "en-US", "ar-SA" })
            {
                var culture = new CultureInfo(cultureName);
                Thread.CurrentThread.CurrentCulture = culture;
                Thread.CurrentThread.CurrentUICulture = culture;

                var dt = new DateTime(year, month, day);
                var formatted = DateDisplayFormatter.FormatDate(dt);
                Assert.Equal(expected, formatted);

                Assert.True(DateDisplayFormatter.TryParseDisplayDate(formatted, out var parsed));
                Assert.Equal(year, parsed.Year);
                Assert.Equal(month, parsed.Month);
                Assert.Equal(day, parsed.Day);

                var dashVariant = expected.Replace('/', '-');
                Assert.True(DateDisplayFormatter.TryParseDisplayDate(dashVariant, out var parsedDash));
                Assert.Equal(dt, parsedDash);
            }
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = originalCulture;
            Thread.CurrentThread.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void DateDisplayFormatter_TryParseDisplayDate_SupportsArabicIndicDigitsAndRejectsInvalidDates()
    {
        var originalCulture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("en-US");

            // Arabic-Indic digits for 2026/05/03 -> May 3, 2026 (never March 5)
            Assert.True(DateDisplayFormatter.TryParseDisplayDate("٢٠٢٦/٠٥/٠٣", out var arabicParsed));
            Assert.Equal(new DateTime(2026, 5, 3), arabicParsed);

            // Reject invalid leap day & min/year-1/empty values
            Assert.False(DateDisplayFormatter.TryParseDisplayDate("2025/02/29", out _));
            Assert.False(DateDisplayFormatter.TryParseDisplayDate("0001/01/01", out _));
            Assert.False(DateDisplayFormatter.TryParseDisplayDate("", out _));
            Assert.False(DateDisplayFormatter.TryParseDisplayDate("not-a-date", out _));
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public async Task SqliteDateStorageAndChronologicalSorting_AcrossMonthYearBoundaries_RemainUnaltered()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "CIM_Sprint28B_Dates_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "dates_boundary.db");

        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite($"Data Source={dbPath}")
                .Options;

            await using (var ctx = new AppDbContext(options))
            {
                await ctx.Database.MigrateAsync();

                var emp = new Employee
                {
                    Name = "موظف اختبار",
                    Position = "فاحص",
                    PerformanceNumber = "T28B-1",
                    IsActive = true,
                    Role = EmployeeRoles.Admin
                };
                var cat = new IssueCategory
                {
                    CategoryName = "فواتير",
                    ColorCode = "#1D4ED8",
                    IsActive = true
                };
                ctx.Employees.Add(emp);
                ctx.IssueCategories.Add(cat);
                await ctx.SaveChangesAsync();

                var dates = new[]
                {
                    new DateTime(2026, 1, 1),
                    new DateTime(2025, 12, 31),
                    new DateTime(2026, 5, 3),
                    new DateTime(2026, 3, 5),
                    new DateTime(2024, 2, 29)
                };

                for (int i = 0; i < dates.Length; i++)
                {
                    ctx.Cases.Add(new Case
                    {
                        CustomerName = $"مشترك {i + 1}",
                        ProblemDescription = "وصف شكوى",
                        Status = CaseStatuses.New,
                        Priority = "عادية",
                        CategoryId = cat.Id,
                        Category = cat,
                        CreatedById = emp.Id,
                        CreatedBy = emp,
                        CreatedDate = dates[i],
                        ReceivedDate = dates[i]
                    });
                }

                await ctx.SaveChangesAsync();
            }

            await using (var verifyCtx = new AppDbContext(options))
            {
                var ordered = await verifyCtx.Cases
                    .OrderBy(c => c.ReceivedDate)
                    .Select(c => c.ReceivedDate)
                    .ToListAsync();

                var formattedOrdered = ordered.Select(d => DateDisplayFormatter.FormatDate(d)).ToList();
                Assert.Equal(
                    new[] { "2024/02/29", "2025/12/31", "2026/01/01", "2026/03/05", "2026/05/03" },
                    formattedOrdered);
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    // =========================================================================
    // 2. Quick Search Placeholder & Scope Alignment + AuditLogDiffHelper Labels
    // =========================================================================

    [Fact]
    public void CaseFilterHelper_MatchesAllDefaultPlaceholderFieldsAndFullTextOnlyWhenEnabled()
    {
        var creator = new Employee { Id = 1, Name = "منشئ الشكوى", PerformanceNumber = "EMP-01" };
        var sample = new Case
        {
            Id = 42,
            CaseNumber = "2026-05-0017",
            CustomerName = "أحمد محمود علي",
            Title = "تعديل قراءة العداد",
            SubscriberNumber = "01/09/15/15/01/01/00",
            Phone = "01012345678",
            Address = "شارع النيل عمارة 9",
            Status = CaseStatuses.InProgress,
            Priority = "عاجلة",
            ProblemDescription = "تراكم فروق استهلاك غير مبرر",
            ActionsTaken = "تم إرسال فني لإجراء المعاينة الميدانية",
            Category = new IssueCategory { Id = 1, CategoryName = "فواتير" },
            CreatedBy = creator,
            ResponsibleEmployee = new Employee { Id = 2, Name = "سارة حسن", PerformanceNumber = "EMP-02" }
        };

        // Default Quick Search scope (includeFullText: false) matches every promised basic field
        Assert.True(CaseFilterHelper.MatchesFilter(sample, "2026-05-0017", "الكل", "الكل", "الكل", "الكل", includeFullText: false));
        Assert.True(CaseFilterHelper.MatchesFilter(sample, "أحمد محمود", "الكل", "الكل", "الكل", "الكل", includeFullText: false));
        Assert.True(CaseFilterHelper.MatchesFilter(sample, "تعديل قراءة", "الكل", "الكل", "الكل", "الكل", includeFullText: false));
        Assert.True(CaseFilterHelper.MatchesFilter(sample, "01091515010100", "الكل", "الكل", "الكل", "الكل", includeFullText: false));
        Assert.True(CaseFilterHelper.MatchesFilter(sample, "01012345678", "الكل", "الكل", "الكل", "الكل", includeFullText: false));

        // Full-text fields (Description, ActionsTaken, Address) do NOT match unless FullText is checked
        Assert.False(CaseFilterHelper.MatchesFilter(sample, "فروق استهلاك", "الكل", "الكل", "الكل", "الكل", includeFullText: false));
        Assert.False(CaseFilterHelper.MatchesFilter(sample, "المعاينة الميدانية", "الكل", "الكل", "الكل", "الكل", includeFullText: false));
        Assert.False(CaseFilterHelper.MatchesFilter(sample, "شارع النيل", "الكل", "الكل", "الكل", "الكل", includeFullText: false));

        Assert.True(CaseFilterHelper.MatchesFilter(sample, "فروق استهلاك", "الكل", "الكل", "الكل", "الكل", includeFullText: true));
        Assert.True(CaseFilterHelper.MatchesFilter(sample, "المعاينة الميدانية", "الكل", "الكل", "الكل", "الكل", includeFullText: true));
        Assert.True(CaseFilterHelper.MatchesFilter(sample, "شارع النيل", "الكل", "الكل", "الكل", "الكل", includeFullText: true));

        // Both unified UI search types and backward-compatible legacy aliases work
        Assert.True(CaseFilterHelper.MatchesFilter(sample, "تعديل قراءة", "موضوع الشكوى", "الكل", "الكل", "الكل"));
        Assert.True(CaseFilterHelper.MatchesFilter(sample, "تعديل قراءة", "عنوان القضية", "الكل", "الكل", "الكل"));
        Assert.True(CaseFilterHelper.MatchesFilter(sample, CaseStatuses.InProgress, "حالة الشكوى", "الكل", "الكل", "الكل"));
        Assert.True(CaseFilterHelper.MatchesFilter(sample, CaseStatuses.InProgress, "حالة المشكلة", "الكل", "الكل", "الكل"));
    }

    [Fact]
    public void AuditLogDiffHelper_FieldLabels_UseLockedArabicComplaintTerminology()
    {
        Assert.Equal("موضوع الشكوى", AuditLogDiffHelper.GetArabicFieldLabel("Title"));
        Assert.Equal("عنوان السكن", AuditLogDiffHelper.GetArabicFieldLabel("Address"));
        Assert.Equal("حالة الشكوى", AuditLogDiffHelper.GetArabicFieldLabel("Status"));
        Assert.Equal("وصف الشكوى", AuditLogDiffHelper.GetArabicFieldLabel("ProblemDescription"));
        Assert.Equal("معرّف الشكوى", AuditLogDiffHelper.GetArabicFieldLabel("CaseId"));
        Assert.Equal("التسلسل داخل الشكوى", AuditLogDiffHelper.GetArabicFieldLabel("CaseSequenceNumber"));
    }

    // =========================================================================
    // 3. Static XAML, Resource, Accessibility & Modal Safety Audits
    // =========================================================================

    [Fact]
    public void XamlViews_ContainZeroUserFacingWcagDarkModeEnglishDateOrLegacyRecordTerms()
    {
        var xamlFiles = Directory.GetFiles(UiProjectDir, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();

        Assert.NotEmpty(xamlFiles);

        var userFacingAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Title", "Text", "Content", "Header", "ToolTip"
        };

        var forbiddenPatterns = new[]
        {
            "WCAG",
            "Select a date",
            "الوضع الداكن",
            "وضع داكن",
            "DarkMode",
            "قضية",
            "قضايا",
            "مشكلة",
            "مشاكل",
            "عنوان القضية"
        };

        var violations = new List<string>();

        foreach (var file in xamlFiles)
        {
            var doc = XDocument.Load(file);
            var fileName = Path.GetFileName(file);

            foreach (var elem in doc.Descendants())
            {
                foreach (var attr in elem.Attributes())
                {
                    if (!userFacingAttributes.Contains(attr.Name.LocalName))
                    {
                        continue;
                    }

                    foreach (var forbidden in forbiddenPatterns)
                    {
                        if (attr.Value.Contains(forbidden, StringComparison.OrdinalIgnoreCase))
                        {
                            violations.Add($"{fileName}: <{elem.Name.LocalName} {attr.Name.LocalName}=\"{attr.Value}\"> contains '{forbidden}'");
                        }
                    }
                }
            }
        }

        Assert.True(violations.Count == 0, "Found forbidden user-facing XAML strings:\n" + string.Join("\n", violations));
    }

    [Fact]
    public void AppTheme_LocalizesDatePickerWatermarkAndAttachesInvariantDateBehavior()
    {
        var appThemePath = Path.Combine(UiProjectDir, "Styles", "AppTheme.xaml");
        var xaml = File.ReadAllText(appThemePath);

        Assert.Contains("TargetType=\"DatePickerTextBox\"", xaml);
        Assert.Contains("PART_Watermark", xaml);
        Assert.Contains("اختر تاريخاً", xaml);
        Assert.Contains("TargetType=\"DatePicker\"", xaml);
        Assert.Contains("DatePickerArabicBehavior.IsEnabled", xaml);
        Assert.Contains("InlineValidationErrorTextStyle", xaml);
        Assert.Contains("ToolTipService.Placement", xaml);

        var behaviorPath = Path.Combine(UiProjectDir, "DatePickerArabicBehavior.cs");
        var behaviorCode = File.ReadAllText(behaviorPath);
        Assert.Contains("IsUpdatingText", behaviorCode);
        Assert.Contains("DateValidationError", behaviorCode);
        Assert.Contains("DateDisplayFormatter.TryParseDisplayDate", behaviorCode);
        Assert.Contains("DateDisplayFormatter.FormatDate", behaviorCode);
    }

    [Fact]
    public void SemanticButtonColors_NeverApplyRedToExitCloseOrCancelButtons()
    {
        var xamlFiles = Directory.GetFiles(UiProjectDir, "*.xaml", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();

        var violations = new List<string>();
        var nonDestructiveLabels = new[] { "خروج", "إغلاق", "إلغاء" };

        foreach (var file in xamlFiles)
        {
            var doc = XDocument.Load(file);
            var fileName = Path.GetFileName(file);

            foreach (var btn in doc.Descendants().Where(e => e.Name.LocalName == "Button"))
            {
                var style = btn.Attribute("Style")?.Value ?? string.Empty;
                if (!style.Contains("DangerButtonStyle", StringComparison.Ordinal) &&
                    !style.Contains("DeleteButton", StringComparison.Ordinal))
                {
                    continue;
                }

                var content = btn.Attribute("Content")?.Value ?? string.Empty;
                if (nonDestructiveLabels.Any(label => content.Contains(label, StringComparison.Ordinal)))
                {
                    violations.Add($"{fileName}: non-destructive Button '{content}' uses red style '{style}'");
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join("\n", violations));
    }

    [Fact]
    public void UiCodeBehind_UsesArabicConfirmDialogInsteadOfEnglishYesNoMessageBox()
    {
        var csFiles = Directory.GetFiles(UiProjectDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .ToList();

        var violations = new List<string>();
        foreach (var file in csFiles)
        {
            var content = File.ReadAllText(file);
            if (content.Contains("MessageBoxButton.YesNo", StringComparison.Ordinal))
            {
                violations.Add(Path.GetFileName(file));
            }
        }

        Assert.True(violations.Count == 0, "Files still using MessageBoxButton.YesNo: " + string.Join(", ", violations));
    }

    [Fact]
    public void KeyOperationalDataGrids_EnforceMinWidthHorizontalScrollAndRowDetails()
    {
        var gridWindows = new[]
        {
            "PendingCorrespondencesWindow.xaml",
            "AllCasesWindow.xaml",
            "AuditLogWindow.xaml",
            "CustomersWindow.xaml",
            "SubscriberProfileWindow.xaml",
            "DashboardWindow.xaml"
        };

        foreach (var fileName in gridWindows)
        {
            var path = Path.Combine(UiProjectDir, fileName);
            var doc = XDocument.Load(path);

            var dataGrids = doc.Descendants().Where(e => e.Name.LocalName == "DataGrid").ToList();
            Assert.NotEmpty(dataGrids);

            foreach (var grid in dataGrids)
            {
                Assert.Equal("Auto", grid.Attribute("HorizontalScrollBarVisibility")?.Value);
                Assert.NotNull(grid.Descendants().FirstOrDefault(e => e.Name.LocalName == "DataGrid.RowDetailsTemplate"));

                var columns = grid.Descendants()
                    .Where(e => e.Name.LocalName is "DataGridTextColumn" or "DataGridTemplateColumn")
                    .ToList();
                Assert.NotEmpty(columns);
                Assert.All(columns, col =>
                {
                    var minWidthAttr = col.Attribute("MinWidth")?.Value;
                    Assert.False(string.IsNullOrWhiteSpace(minWidthAttr), $"{fileName}: column '{col.Attribute("Header")?.Value}' is missing MinWidth");
                });
            }
        }
    }

    [Fact]
    public void SubscriberProfileWindow_StatCards_RenderNumberAboveWrappedLabel()
    {
        var path = Path.Combine(UiProjectDir, "SubscriberProfileWindow.xaml");
        var xaml = File.ReadAllText(path);

        // OpenCasesValueText must appear before the "مفتوحة / نشطة" label in the 2-line stat block
        int valueIndex = xaml.IndexOf("x:Name=\"OpenCasesValueText\"", StringComparison.Ordinal);
        int labelIndex = xaml.IndexOf("Text=\"مفتوحة / نشطة\"", StringComparison.Ordinal);
        Assert.True(valueIndex > 0 && labelIndex > valueIndex, "OpenCasesValueText should render above 'مفتوحة / نشطة' label.");
        Assert.Contains("TextWrapping=\"Wrap\"", xaml.Substring(labelIndex, Math.Min(300, xaml.Length - labelIndex)));
    }

    [Fact]
    public void LayoutNavigationAndModalGuards_MeetSprint28BContracts()
    {
        // DashboardWindow groups secondary actions into «المزيد» menu with vector icon (D2.3)
        var dashboardXaml = File.ReadAllText(Path.Combine(UiProjectDir, "DashboardWindow.xaml"));
        Assert.Contains("x:Name=\"DashboardMoreMenuItem\"", dashboardXaml);
        Assert.Contains("Data=\"{StaticResource IconMoreGeometry}\"", dashboardXaml);
        Assert.Contains("Text=\"المزيد\"", dashboardXaml);
        Assert.DoesNotContain("Header=\"⚙ المزيد\"", dashboardXaml);

        // MainWindow places QuickSearchBox at top (Grid.Row="0") and preserves VirtualizingPanel Recycling
        var mainXaml = File.ReadAllText(Path.Combine(UiProjectDir, "MainWindow.xaml"));
        int searchIndex = mainXaml.IndexOf("x:Name=\"QuickSearchBox\"", StringComparison.Ordinal);
        int listIndex = mainXaml.IndexOf("x:Name=\"CasesListBox\"", StringComparison.Ordinal);
        Assert.True(searchIndex > 0 && listIndex > searchIndex, "QuickSearchBox must appear above CasesListBox.");
        Assert.Contains("x:Name=\"QuickSearchPlaceholderTextBlock\"", mainXaml);
        Assert.Contains("VirtualizingPanel.VirtualizationMode=\"Recycling\"", mainXaml);

        // SettingsWindow organizes sections in TabControl and moves ResetSettingsButton away from sticky Save/Close footer
        var settingsXaml = File.ReadAllText(Path.Combine(UiProjectDir, "SettingsWindow.xaml"));
        Assert.Contains("x:Name=\"SettingsTabControl\"", settingsXaml);
        int tabEndIndex = settingsXaml.IndexOf("</TabControl>", StringComparison.Ordinal);
        int resetIndex = settingsXaml.IndexOf("x:Name=\"ResetSettingsButton\"", StringComparison.Ordinal);
        int saveIndex = settingsXaml.IndexOf("x:Name=\"SaveSettingsButton\"", StringComparison.Ordinal);
        Assert.True(resetIndex > 0 && resetIndex < tabEndIndex, "ResetSettingsButton must reside inside the Advanced tab, not the sticky footer.");
        Assert.True(saveIndex > tabEndIndex, "SaveSettingsButton must remain pinned in the sticky bottom footer.");

        // ArabicConfirmDialog enforces single-shot _decisionCommitted guard & Owner + ShowDialog
        var confirmCode = File.ReadAllText(Path.Combine(UiProjectDir, "ArabicConfirmDialog.xaml.cs"));
        Assert.Contains("_decisionCommitted", confirmCode);
        Assert.Contains("dialog.Owner = safeOwner;", confirmCode);
        Assert.Contains("dialog.ShowDialog();", confirmCode);

        // NotificationService never steals focus and exposes AutomationLiveSetting
        var notifCode = File.ReadAllText(Path.Combine(UiProjectDir, "Services", "NotificationService.cs"));
        Assert.Contains("Focusable = false", notifCode);
        Assert.Contains("AutomationLiveSetting", notifCode);
        Assert.Contains("LiveRegionChanged", notifCode);

        // Core services modified in Sprint 28B remain 100% free of WPF/MessageBox references
        foreach (var fileName in new[] { "DateDisplayFormatter.cs", "CaseFilterHelper.cs", "AuditLogDiffHelper.cs" })
        {
            var src = File.ReadAllText(Path.Combine(CoreProjectDir, "Services", fileName));
            Assert.DoesNotContain("MessageBox.Show", src);
            Assert.DoesNotContain("using System.Windows", src);
        }
    }
}
