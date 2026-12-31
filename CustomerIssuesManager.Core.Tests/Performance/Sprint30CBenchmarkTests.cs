using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Xunit;
using Xunit.Abstractions;

namespace CustomerIssuesManager.Core.Tests.Performance;

/// <summary>
/// Sprint 30C opt-in Cold &amp; Warm performance benchmark harness on the deterministic
/// <c>test-baseline-20k</c> dataset (20,000 complaints / 40,000 correspondences).
/// Gated by <c>CUST_C_RUN_BENCHMARKS=1</c> so routine <c>dotnet test</c> remains fast.
/// </summary>
[Trait("Category", "Benchmark")]
public sealed class Sprint30CBenchmarkTests : IDisposable
{
    public const string EnableBenchmarkEnvVar = "CUST_C_RUN_BENCHMARKS";
    public const string BenchmarkPhaseEnvVar = "CUST_C_BENCHMARK_PHASE";

    private readonly ITestOutputHelper _output;
    private readonly string _tempRoot;

    public Sprint30CBenchmarkTests(ITestOutputHelper output)
    {
        _output = output;
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_30c_bench_{Guid.NewGuid():N}");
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

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedTimeProvider(DateTime localNow)
            => _now = new DateTimeOffset(DateTime.SpecifyKind(localNow, DateTimeKind.Utc), TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class BenchmarkDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public BenchmarkDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
                .Options;
        }

        public AppDbContext CreateDbContext() => new AppDbContext(_options);
    }

    private sealed record BenchmarkRow(
        string Scenario,
        double ColdMs,
        double WarmMedianMs,
        double ColdAllocMb,
        double WarmAllocMb,
        string ResultSummary);

    [Fact]
    public async Task T28_Benchmark_TestBaseline20k_ColdAndWarm()
    {
        if (!string.Equals(Environment.GetEnvironmentVariable(EnableBenchmarkEnvVar), "1", StringComparison.Ordinal))
        {
            _output.WriteLine($"Skipped heavy 20k benchmark (set {EnableBenchmarkEnvVar}=1 to run T28).");
            return;
        }

        var phaseLabel = Environment.GetEnvironmentVariable(BenchmarkPhaseEnvVar) ?? "BASELINE";
        var dbPath = Path.Combine(_tempRoot, "test-baseline-20k.db");
        var backupDir = Path.Combine(_tempRoot, "backups");
        var exportDir = Path.Combine(_tempRoot, "exports");
        var attachmentsDir = Path.Combine(_tempRoot, "attachments");
        Directory.CreateDirectory(backupDir);
        Directory.CreateDirectory(exportDir);
        Directory.CreateDirectory(attachmentsDir);

        var baselineInfo = await TestBaseline20kGenerator.GenerateAsync(dbPath);
        Assert.Equal(20_000, baselineInfo.ActiveCasesCount);
        Assert.Equal(40_000, baselineInfo.ActiveCorrespondencesCount);

        var timeProvider = new FixedTimeProvider(baselineInfo.ReferenceNow);
        var factory = new BenchmarkDbContextFactory(dbPath);
        var session = new CurrentUserSession();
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
        var employeeService = new EmployeeService(factory, session, new Pbkdf2PasswordHasher(), loggingService: null, timeProvider: timeProvider);
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(), session, timeProvider);
        var backupService = new BackupService(dbPath, backupDir, timeProvider: timeProvider);
        var migrationService = new DatabaseMigrationService(backupService, factory);

        var results = new List<BenchmarkRow>();

        // 1a. Initial complaint list load (20,000 rows) + filter chip counts (legacy full Case API)
        List<Case> cachedAllCases = new();
        results.Add(await MeasureAsync(
            "1a. List Load (20k GetAllCasesAsync + Chip Counts)",
            warmIterations: 3,
            action: async () =>
            {
                var vm = new CaseListFilterViewModel(caseService, correspondenceService, employeeService, timeProvider);
                var loaded = await vm.LoadAllCasesAsync();
                var counts = vm.ComputeQuickFilterChipCounts();
                cachedAllCases = loaded;
                return $"rows={loaded.Count}, active={counts.ActiveCount}, urgent={counts.UrgentCount}, month={counts.CurrentMonthCount}";
            }));

        // 1a-proj. Initial complaint list load (20k lightweight CaseListItem DTO + SQL Chip Counts — MainWindow path)
        List<CaseListItem> cachedAllCaseItems = new();
        results.Add(await MeasureAsync(
            "1a-opt. List Load (20k CaseListItem Projection + SQL Chip Counts)",
            warmIterations: 3,
            action: async () =>
            {
                var vm = new CaseListFilterViewModel(caseService, correspondenceService, employeeService, timeProvider);
                var loaded = await vm.LoadCaseListItemsAsync();
                var counts = await vm.LoadQuickFilterChipCountsAsync();
                cachedAllCaseItems = loaded;
                return $"rows={loaded.Count}, active={counts.ActiveCount}, urgent={counts.UrgentCount}, month={counts.CurrentMonthCount}";
            }));

        // 1a-sql. Standalone SQL Quick Filter Chip Counts
        results.Add(await MeasureAsync(
            "1a-sql. SQL Quick Filter Chip Counts Only (20k rows)",
            warmIterations: 5,
            action: async () =>
            {
                var counts = await statsService.GetQuickFilterChipCountsAsync();
                return $"total={counts.TotalCount}, active={counts.ActiveCount}, urgent={counts.UrgentCount}, month={counts.CurrentMonthCount}";
            }));

        // 1b. Active cases load
        results.Add(await MeasureAsync(
            "1b. Active Cases Load (GetActiveCasesAsync)",
            warmIterations: 3,
            action: async () =>
            {
                var active = (await caseService.GetActiveCasesAsync()).ToList();
                return $"activeRows={active.Count}";
            }));

        // 1b-proj. Active cases lightweight projection
        results.Add(await MeasureAsync(
            "1b-opt. Active Cases Load (GetActiveCaseListItemsAsync)",
            warmIterations: 3,
            action: async () =>
            {
                var active = await caseService.GetActiveCaseListItemsAsync(includeSummaryDetails: true);
                return $"activeRows={active.Count}";
            }));

        // 2a. Arabic quick search via CaseService.SearchCasesAsync (hamza + ta-marbuta + yaa)
        results.Add(await MeasureAsync(
            "2a. DB Arabic Search (SearchCasesAsync: 'ابراهيم')",
            warmIterations: 3,
            action: async () =>
            {
                var matched = (await caseService.SearchCasesAsync(TestBaseline20kGenerator.ProbeHamzaQuery)).ToList();
                return $"matches={matched.Count}";
            }));

        // 2b. Full-text search across 40,000 correspondences via SearchCasesComprehensiveAsync
        results.Add(await MeasureAsync(
            "2b. 40k Correspondences Search (Comprehensive: normalized Arabic)",
            warmIterations: 3,
            action: async () =>
            {
                var matched = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
                {
                    CorrespondenceText = TestBaseline20kGenerator.ProbeCorrespondenceNormalizedQuery
                })).ToList();
                return $"matches={matched.Count}";
            }));

        // 2c. Comprehensive all-fields + 40k correspondences search
        results.Add(await MeasureAsync(
            "2c. Comprehensive All-Fields + 40k Correspondences Search",
            warmIterations: 3,
            action: async () =>
            {
                var matched = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
                {
                    SearchField = SearchFieldTypes.Comprehensive,
                    SearchValue = TestBaseline20kGenerator.ProbeCorrespondenceNormalizedQuery
                })).ToList();
                return $"matches={matched.Count}";
            }));

        // 2d. Sidebar in-memory quick search + full-text (MainWindow CaseListFilterViewModel on 20k rows)
        results.Add(await MeasureAsync(
            "2d. Sidebar Quick Search + Full-Text (20k rows, Arabic)",
            warmIterations: 5,
            action: () =>
            {
                var vm = new CaseListFilterViewModel(caseService, correspondenceService, employeeService, timeProvider)
                {
                    AllCases = cachedAllCases,
                    SearchText = TestBaseline20kGenerator.ProbeTaMarbutaQuery,
                    IncludeFullText = true,
                    IsMonthlyGroupingEnabled = true
                };
                var filtered = vm.GetFilteredAndOrderedCases();
                return Task.FromResult($"matches={filtered.Count}");
            }));

        // 2d-opt. Sidebar Quick Search + Full-Text on 20k CaseListItem Projection
        results.Add(await MeasureAsync(
            "2d-opt. Sidebar Quick Search + Full-Text (20k CaseListItem)",
            warmIterations: 5,
            action: () =>
            {
                var vm = new CaseListFilterViewModel(caseService, correspondenceService, employeeService, timeProvider)
                {
                    AllCaseItems = cachedAllCaseItems,
                    SearchText = TestBaseline20kGenerator.ProbeTaMarbutaQuery,
                    IncludeFullText = true,
                    IsMonthlyGroupingEnabled = true
                };
                var filtered = vm.GetFilteredAndOrderedCaseItems();
                return Task.FromResult($"matches={filtered.Count}");
            }));

        // 3. Multi-criteria filtering + sorting (including monthly grouping)
        results.Add(await MeasureAsync(
            "3. Multi-Criteria Filter + Monthly Grouping Sort (20k rows)",
            warmIterations: 5,
            action: () =>
            {
                var vm = new CaseListFilterViewModel(caseService, correspondenceService, employeeService, timeProvider)
                {
                    AllCases = cachedAllCases,
                    StatusFilter = CaseStatuses.InProgress,
                    PriorityFilter = CasePriorities.Urgent,
                    YearFilter = "2025",
                    SortBy = "الأولوية",
                    IsMonthlyGroupingEnabled = true
                };
                var filtered = vm.GetFilteredAndOrderedCases();
                return Task.FromResult($"matches={filtered.Count}");
            }));

        // 4a. Export 20,000 rows to CSV
        int csvRunIdx = 0;
        results.Add(await MeasureAsync(
            "4a. Export 20,000 Rows to CSV",
            warmIterations: 2,
            action: async () =>
            {
                var path = Path.Combine(exportDir, $"export_20k_{++csvRunIdx}.csv");
                await exportService.ExportCasesToCsvAsync(cachedAllCases, path);
                var lenKb = new FileInfo(path).Length / 1024.0;
                return $"size={lenKb:F0} KB";
            }));

        // 4b. Export 20,000 rows to Excel KPI Workbook
        int kpiRunIdx = 0;
        results.Add(await MeasureAsync(
            "4b. Export 20,000 Rows to Excel KPI Workbook (.xlsx)",
            warmIterations: 2,
            action: async () =>
            {
                var path = Path.Combine(exportDir, $"export_20k_kpi_{++kpiRunIdx}.xlsx");
                await exportService.ExportCasesWorkbookWithKpiAsync(
                    cachedAllCases,
                    path,
                    reportTitle: "ملخص مؤشرات الشكاوى (20,000)",
                    filterSummary: "جميع الشكاوى");
                var lenKb = new FileInfo(path).Length / 1024.0;
                return $"size={lenKb:F0} KB";
            }));

        // 4c. Export 20,000 rows to Standard Excel
        int xlsxRunIdx = 0;
        results.Add(await MeasureAsync(
            "4c. Export 20,000 Rows to Standard Excel (.xlsx)",
            warmIterations: 2,
            action: async () =>
            {
                var path = Path.Combine(exportDir, $"export_20k_std_{++xlsxRunIdx}.xlsx");
                await exportService.ExportCasesToExcelAsync(cachedAllCases, path);
                var lenKb = new FileInfo(path).Length / 1024.0;
                return $"size={lenKb:F0} KB";
            }));

        // 5. Startup path timing (real DB init + auth admin check vs artificial 1,200ms splash delay)
        results.Add(await MeasureAsync(
            "5. Startup Core Path (InitializeDatabase + HasActiveAdmin)",
            warmIterations: 3,
            action: async () =>
            {
                var initResult = await migrationService.InitializeDatabaseAsync();
                var hasAdmin = await authService.HasActiveAdminAsync();
                return $"appliedMigrations={initResult.AppliedMigrations.Count}, hasAdmin={hasAdmin}";
            }));

        var sb = new StringBuilder();
        sb.AppendLine($"=== SPRINT 30C BENCHMARK REPORT [{phaseLabel}] ===");
        sb.AppendLine($"DB: {baselineInfo.ActiveCasesCount:N0} active cases (+{baselineInfo.SoftDeletedCasesCount} deleted), {baselineInfo.ActiveCorrespondencesCount:N0} active correspondences (+{baselineInfo.SoftDeletedCorrespondencesCount} deleted), DB file={new FileInfo(dbPath).Length / (1024.0 * 1024.0):F2} MB, seed={baselineInfo.SeedDurationMs} ms");
        sb.AppendLine($"Runtime: .NET {Environment.Version}, OS: {Environment.OSVersion}, CPUs: {Environment.ProcessorCount}");
        sb.AppendLine();
        sb.AppendLine("| Scenario | Cold (ms) | Warm Median (ms) | Cold Alloc (MB) | Warm Alloc (MB) | Result |");
        sb.AppendLine("| :--- | ---: | ---: | ---: | ---: | :--- |");
        foreach (var row in results)
        {
            sb.AppendLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {row.Scenario} | {row.ColdMs:F1} | {row.WarmMedianMs:F1} | {row.ColdAllocMb:F2} | {row.WarmAllocMb:F2} | {row.ResultSummary} |"));
        }

        var reportText = sb.ToString();
        _output.WriteLine(reportText);
        Console.WriteLine(reportText);

        var outputFile = Environment.GetEnvironmentVariable("CUST_C_BENCHMARK_OUTPUT");
        if (!string.IsNullOrWhiteSpace(outputFile))
        {
            await File.WriteAllTextAsync(outputFile, reportText, Encoding.UTF8);
        }
    }

    private static async Task<BenchmarkRow> MeasureAsync(
        string scenario,
        int warmIterations,
        Func<Task<string>> action)
    {
        // Cold run: clear SQLite pools + clean GC baseline
        SqliteConnection.ClearAllPools();
        ForceGc();
        long coldAllocBefore = GC.GetTotalAllocatedBytes(precise: true);
        var sw = Stopwatch.StartNew();
        string summary = await action();
        sw.Stop();
        long coldAllocAfter = GC.GetTotalAllocatedBytes(precise: true);
        double coldMs = sw.Elapsed.TotalMilliseconds;
        double coldAllocMb = (coldAllocAfter - coldAllocBefore) / (1024.0 * 1024.0);

        // Warm runs: keep SQLite pool warm, compute median
        var warmTimes = new List<double>(warmIterations);
        var warmAllocs = new List<double>(warmIterations);
        for (int i = 0; i < warmIterations; i++)
        {
            long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
            sw.Restart();
            summary = await action();
            sw.Stop();
            long allocAfter = GC.GetTotalAllocatedBytes(precise: true);
            warmTimes.Add(sw.Elapsed.TotalMilliseconds);
            warmAllocs.Add((allocAfter - allocBefore) / (1024.0 * 1024.0));
        }

        warmTimes.Sort();
        warmAllocs.Sort();
        return new BenchmarkRow(
            scenario,
            coldMs,
            warmTimes[warmTimes.Count / 2],
            coldAllocMb,
            warmAllocs[warmAllocs.Count / 2],
            summary);
    }

    private static void ForceGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
