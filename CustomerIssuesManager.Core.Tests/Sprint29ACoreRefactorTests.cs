using ClosedXML.Excel;
using CustomerIssuesManager;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

/// <summary>
/// Sprint 29A verification suite covering T19 (migrations/model integrity),
/// T21 (Core WPF isolation, CaseStatuses, Rollback logging, Thread.Sleep/GC.Collect audit, FakeTimeProvider),
/// and T22 (5-service split parity, DI wiring, shared SemaphoreSlim locks without deadlock).
/// </summary>
public sealed class Sprint29ACoreRefactorTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint29ACoreRefactorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_s29a_{Guid.NewGuid():N}");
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
        private readonly TimeZoneInfo _localTimeZone;

        public FakeTimeProvider(DateTimeOffset initialUtcNow, TimeZoneInfo? localTimeZone = null)
        {
            _utcNow = initialUtcNow.ToUniversalTime();
            _localTimeZone = localTimeZone ?? TimeZoneInfo.CreateCustomTimeZone(
                "FakeLocal+02",
                TimeSpan.FromHours(2),
                "FakeLocal+02",
                "FakeLocal+02");
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public override TimeZoneInfo LocalTimeZone => _localTimeZone;

        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class CapturingLoggingService : ILoggingService
    {
        public List<(string Level, string Message, Exception? Exception)> Entries { get; } = new();

        public string LogDirectory => string.Empty;
        public void LogInformation(string message) => Entries.Add(("INFO", message, null));
        public void LogWarning(string message) => Entries.Add(("WARN", message, null));
        public void LogError(string message, Exception? exception = null) => Entries.Add(("ERROR", message, exception));
        public void LogDebug(string message) => Entries.Add(("DEBUG", message, null));
        public void LogCritical(string message, Exception? exception = null) => Entries.Add(("CRITICAL", message, exception));
        public void Log(LogLevel level, string message, Exception? exception = null) => Entries.Add((level.ToString().ToUpperInvariant(), message, exception));
        public string GetCurrentLogFilePath() => string.Empty;
        public int StartupRotatedLogFilesCount => 0;
        public int CleanupOldLogs(int retentionDays = 30) => 0;
    }

    private sealed class ThrowingRollbackTransaction : IDbContextTransaction
    {
        public Guid TransactionId { get; } = Guid.NewGuid();
        public void Commit() { }
        public Task CommitAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        public void Rollback() => throw new InvalidOperationException("Simulated rollback failure.");
        public Task RollbackAsync(CancellationToken cancellationToken = default) =>
            Task.FromException(new InvalidOperationException("Simulated async rollback failure."));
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

        public AppDbContext CreateDbContext() => new(_options);
    }

    private static string FindRepoRoot()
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

        throw new DirectoryNotFoundException("Could not locate CustomerIssuesManager.sln from test execution directory.");
    }

    private async Task<(string DbPath, TestDbContextFactory Factory, CurrentUserSession AdminSession, Employee AdminUser)>
        CreateMigratedDatabaseAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var factory = new TestDbContextFactory(dbPath);

        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
            var admin = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
            admin.Role = EmployeeRoles.Admin;
            admin.IsActive = true;
            await ctx.SaveChangesAsync();

            var session = new CurrentUserSession();
            session.SetCurrentUser(admin);
            return (dbPath, factory, session, admin);
        }
    }

    #region T19 — Migrations & EF Core Model Parity

    [Fact]
    public async Task T19_MigrationsCountIs17_AndZeroPendingModelChanges()
    {
        var dbPath = Path.Combine(_tempRoot, "t19_migrations.db");
        var factory = new TestDbContextFactory(dbPath);

        await using var ctx = factory.CreateDbContext();
        var allMigrations = ctx.Database.GetMigrations().ToList();
        Assert.Equal(20, allMigrations.Count);
        Assert.Contains("20261231095806_AddPersistentLoginLockout", allMigrations);
        Assert.EndsWith("_AddV2LookupsAndCaseSubscriberMeterFields", allMigrations[^1], StringComparison.Ordinal);
        Assert.False(ctx.Database.HasPendingModelChanges());

        await ctx.Database.MigrateAsync();
        var applied = (await ctx.Database.GetAppliedMigrationsAsync()).ToList();
        Assert.Equal(20, applied.Count);
    }

    #endregion

    #region T21 — Core WPF Isolation, CaseStatuses, Rollback Logging, Retry/GC Audit

    [Fact]
    public void T21_CoreAssembly_HasZeroWpfReferences_AndCsprojHasNoUseWpf()
    {
        var coreAssembly = typeof(CaseService).Assembly;
        var referencedNames = coreAssembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        Assert.DoesNotContain(referencedNames, n => n.Equals("PresentationFramework", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Equals("PresentationCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Equals("WindowsBase", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Equals("System.Printing", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, n => n.Equals("ReachFramework", StringComparison.OrdinalIgnoreCase));

        var repoRoot = FindRepoRoot();
        var coreCsproj = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager.Core", "CustomerIssuesManager.Core.csproj"));
        Assert.DoesNotContain("<UseWPF>", coreCsproj, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void T21_CoreSourceAudit_ZeroMessageBox_ZeroWpf_ZeroSilentRollback_ZeroBackupThreadSleep_AuditedGcCollect()
    {
        var repoRoot = FindRepoRoot();
        var coreDir = Path.Combine(repoRoot, "CustomerIssuesManager.Core");
        var coreSourceFiles = Directory.GetFiles(coreDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.NotEmpty(coreSourceFiles);

        var statusLiteralPattern = new Regex(@"""(جديدة|قيد التنفيذ|تم حلها|مغلقة)""", RegexOptions.Compiled);
        var silentRollbackPattern = new Regex(@"RollbackAsync\s*\([^)]*\)\s*;\s*\}\s*catch\s*\{\s*(//[^\r\n]*)?\s*\}", RegexOptions.Compiled);

        foreach (var file in coreSourceFiles)
        {
            var fileName = Path.GetFileName(file);
            var text = File.ReadAllText(file);

            Assert.DoesNotContain("MessageBox.Show", text, StringComparison.Ordinal);
            Assert.DoesNotContain("System.Windows.", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Microsoft.Win32.OpenFileDialog", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Microsoft.Win32.SaveFileDialog", text, StringComparison.Ordinal);
            Assert.False(silentRollbackPattern.IsMatch(text), $"Silent RollbackAsync catch found in {fileName}.");

            // Check no scattered Arabic status literals in Core outside CaseStatuses.cs
            if (!fileName.Equals("CaseStatuses.cs", StringComparison.OrdinalIgnoreCase))
            {
                var nonCommentLines = text.Split('\n')
                    .Where(l => !l.TrimStart().StartsWith("//", StringComparison.Ordinal));
                var joinedNonComments = string.Join('\n', nonCommentLines);
                Assert.False(
                    statusLiteralPattern.IsMatch(joinedNonComments),
                    $"Scattered status literal found in Core file {fileName}. Use CaseStatuses.* instead.");
            }

            // Thread.Sleep must not appear in BackupService.cs (and only in documented synchronous SettingsService.WriteFileAtomically)
            if (text.Contains("Thread.Sleep", StringComparison.Ordinal))
            {
                Assert.Equal("SettingsService.cs", fileName);
                Assert.Contains("Documented synchronous constraint", text, StringComparison.Ordinal);
            }

            // GC.Collect / WaitForPendingFinalizers must appear ONLY in BackupService.cs with explicit inline justification
            if (text.Contains("GC.Collect", StringComparison.Ordinal) ||
                text.Contains("WaitForPendingFinalizers", StringComparison.Ordinal))
            {
                Assert.Equal("BackupService.cs", fileName);
                Assert.Contains("Audited GC.Collect justification", text, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void T21_CaseStatuses_PreservesExactPersistedArabicStringsAndHelpers()
    {
        Assert.Equal("جديدة", CaseStatuses.New);
        Assert.Equal("قيد التنفيذ", CaseStatuses.InProgress);
        Assert.Equal("تم حلها", CaseStatuses.Solved);
        Assert.Equal("مغلقة", CaseStatuses.Closed);
        Assert.Equal(CaseStatuses.New, CaseStatuses.Default);
        Assert.Equal(new[] { "جديدة", "قيد التنفيذ", "تم حلها", "مغلقة" }, CaseStatuses.All);

        Assert.True(CaseStatuses.IsActive(CaseStatuses.New));
        Assert.True(CaseStatuses.IsActive(CaseStatuses.InProgress));
        Assert.False(CaseStatuses.IsActive(CaseStatuses.Solved));
        Assert.False(CaseStatuses.IsActive(CaseStatuses.Closed));
        Assert.True(CaseStatuses.IsTerminal(CaseStatuses.Solved));
        Assert.True(CaseStatuses.IsTerminal(CaseStatuses.Closed));
        Assert.Equal(CaseStatuses.New, CaseStatuses.NormalizeOrDefault("   "));
        Assert.Equal(CaseStatuses.InProgress, CaseStatuses.NormalizeOrDefault($" {CaseStatuses.InProgress} "));
    }

    [Fact]
    public void T21_FileManagerService_OpenFileAndOpenCaseFolder_ReturnStructuredOperationResultWithoutMessageBox()
    {
        var managedRoot = Path.Combine(_tempRoot, "fm_op_result");
        string? launchedPath = null;

        var fileManager = new FileManagerService(
            managedRoot,
            openPathAction: p => launchedPath = p);

        // Missing file -> Warning OperationResult with exact Arabic title & message
        var missingFileResult = fileManager.OpenFile(Path.Combine(managedRoot, "does_not_exist.pdf"));
        Assert.False(missingFileResult.Succeeded);
        Assert.Equal(OperationSeverity.Warning, missingFileResult.Severity);
        Assert.Equal("الملف غير موجود", missingFileResult.ErrorTitle);
        Assert.False(string.IsNullOrWhiteSpace(missingFileResult.ErrorMessage));
        Assert.Null(launchedPath);

        // Existing file -> Success OperationResult
        var existingFile = Path.Combine(managedRoot, "sample.txt");
        File.WriteAllText(existingFile, "ok");
        var okFileResult = fileManager.OpenFile(existingFile);
        Assert.True(okFileResult.Succeeded);
        Assert.Equal(Path.GetFullPath(existingFile), launchedPath, StringComparer.OrdinalIgnoreCase);

        // Throwing opener -> Error OperationResult
        var throwingManager = new FileManagerService(
            managedRoot,
            openPathAction: _ => throw new InvalidOperationException("No associated app"));
        var failFileResult = throwingManager.OpenFile(existingFile);
        Assert.False(failFileResult.Succeeded);
        Assert.Equal(OperationSeverity.Error, failFileResult.Severity);
        Assert.Equal("خطأ في فتح الملف", failFileResult.ErrorTitle);
        Assert.Contains("No associated app", failFileResult.ErrorMessage);

        // Missing case folder -> Warning OperationResult
        var missingFolderResult = fileManager.OpenCaseFolder(404);
        Assert.False(missingFolderResult.Succeeded);
        Assert.Equal(OperationSeverity.Warning, missingFolderResult.Severity);
        Assert.Equal("مجلد القضية غير موجود", missingFolderResult.ErrorTitle);
        Assert.Contains("404", missingFolderResult.ErrorMessage);
    }

    [Fact]
    public async Task T21_TransactionRollbackHelper_LogsRollbackFailureWithoutMaskingOriginalException()
    {
        var logger = new CapturingLoggingService();
        var originalEx = new InvalidOperationException("Original database failure");
        await using var failingTx = new ThrowingRollbackTransaction();

        // Default mode: logs rollback failure, does NOT mask original exception
        await TransactionRollbackHelper.RollbackSafelyAsync(
            failingTx,
            originalEx,
            "TestOperation",
            logger,
            rethrowAsAggregateOnRollbackFailure: false);

        var errorEntry = Assert.Single(logger.Entries);
        Assert.Equal("ERROR", errorEntry.Level);
        Assert.Contains("TestOperation", errorEntry.Message);
        Assert.Contains("Original database failure", errorEntry.Message);
        Assert.NotNull(errorEntry.Exception);

        // Aggregate mode (used by AuthService / EmployeeService): logs and preserves BOTH exceptions
        var aggEx = await Assert.ThrowsAsync<AggregateException>(() =>
            TransactionRollbackHelper.RollbackSafelyAsync(
                failingTx,
                originalEx,
                "AuthOperation",
                logger,
                rethrowAsAggregateOnRollbackFailure: true));

        Assert.Equal(2, aggEx.InnerExceptions.Count);
        Assert.Same(originalEx, aggEx.InnerExceptions[0]);
        Assert.Equal(2, logger.Entries.Count);
    }

    #endregion

    #region T21 — Deterministic FakeTimeProvider (Exact Local vs UTC Parity)

    [Fact]
    public async Task T21_FakeTimeProvider_ControlsTimestampsAgingAndPendingRepliesDeterministically()
    {
        // Fixed UTC = 2028-06-15 10:00:00Z -> FakeLocal+02 = 2028-06-15 12:00:00
        var initialUtc = new DateTimeOffset(2028, 6, 15, 10, 0, 0, TimeSpan.Zero);
        var fakeTime = new FakeTimeProvider(initialUtc);
        var expectedLocal = fakeTime.GetLocalNow().DateTime;
        Assert.Equal(new DateTime(2028, 6, 15, 12, 0, 0), expectedLocal);

        var (_, factory, adminSession, adminUser) = await CreateMigratedDatabaseAsync("t21_fake_time");
        var logger = new CapturingLoggingService();

        var corrService = new CorrespondenceService(factory, adminSession, logger, fakeTime);
        var statsService = new CaseStatisticsService(factory, fakeTime);
        var exportService = new CaseExportService(factory, adminSession, fakeTime);
        var recycleBinService = new RecycleBinService(factory, new FileManagerService(Path.Combine(_tempRoot, "att_time"), adminSession, fakeTime), adminSession, logger, fakeTime);
        var caseService = new CaseService(factory, null, adminSession, corrService, exportService, statsService, recycleBinService, logger, fakeTime);

        var created = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل اختبار الوقت",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Medium,
            ReceivedDate = new DateTime(2026, 1, 10), // 2.4 years before 2028-06-15 -> 1–3 years bucket
            CreatedDate = null, // Let CreateCaseAsync stamp CreatedDate from injected TimeProvider
            CreatedById = adminUser.Id,
            CreatedBy = null!
        }, adminUser.Id);

        Assert.Equal(expectedLocal, created.CreatedDate);
        Assert.StartsWith("2028-06-", created.CaseNumber);
        await using (var checkCtx = factory.CreateDbContext())
        {
            var createAudit = await checkCtx.AuditLogs.OrderByDescending(a => a.Id).FirstAsync();
            Assert.Equal(expectedLocal, createAudit.Timestamp);
        }

        // Add correspondence requiring reply with ExpectedReplyDate = 2028-06-17
        var corr = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = created.Id,
            MessageContent = "مراسلة متابعة",
            SentDate = new DateTime(2028, 6, 15),
            RequiresReply = true,
            ExpectedReplyDate = new DateTime(2028, 6, 17),
            CreatedById = adminUser.Id
        }, adminUser.Id);

        Assert.StartsWith("2028-", corr.YearlySequenceNumber);

        // Before advancing clock: NOT overdue yet
        var pendingBefore = await corrService.GetPendingReplyCorrespondencesAsync();
        var itemBefore = Assert.Single(pendingBefore);
        Assert.False(itemBefore.IsOverdueExpectedReply);
        Assert.Equal(0, itemBefore.WaitingDays);

        // Advance FakeTimeProvider by 5 days -> 2028-06-20 (3 days past expected reply 2028-06-17)
        fakeTime.Advance(TimeSpan.FromDays(5));

        var pendingAfter = await corrService.GetPendingReplyCorrespondencesAsync();
        var itemAfter = Assert.Single(pendingAfter);
        Assert.True(itemAfter.IsOverdueExpectedReply);
        Assert.Equal(3, itemAfter.DaysPastExpectedReply);
        Assert.Equal(5, itemAfter.WaitingDays);

        // Statistics use FakeTimeProvider for aging bucket (2026-01-10 vs 2028-06-20 => 1–3 years) & recent 6 months ending 2028-06
        var stats = await statsService.GetCaseStatisticsAsync();
        Assert.Equal(1, stats.ActiveCasesOneToThreeYears);
        Assert.Equal(1, stats.OverdueExpectedReplyCorrespondencesCount);
        Assert.True(stats.CasesByRecentMonths.ContainsKey("2028-06"));
        Assert.True(stats.CasesByRecentMonths.ContainsKey("2028-01"));

        // LoggingService TimeProvider constructor uses FakeTimeProvider local date
        var logDir = Path.Combine(_tempRoot, "fake_time_logs");
        var logService = new LoggingService(logDir, fakeTime);
        Assert.EndsWith("app-2028-06-20.log", logService.GetCurrentLogFilePath(), StringComparison.OrdinalIgnoreCase);

        // FileManagerService backup uses FakeTimeProvider local timestamp
        var fmDir = Path.Combine(_tempRoot, "fake_time_fm");
        var fm = new FileManagerService(fmDir, adminSession, fakeTime);
        fm.CreateCaseFolder(created.Id);
        File.WriteAllText(Path.Combine(fm.GetCaseFolderPath(created.Id), "doc.txt"), "hello");
        var backupPath = fm.CreateBackup(created.Id);
        Assert.NotNull(backupPath);
        Assert.Contains("20280620_120000", backupPath);
    }

    #endregion

    #region T22 — 5-Service Split Parity, DI Registration & Lock Coordination

    [Fact]
    public async Task T22_AllFiveCohesiveServices_ResolveFromDi_AndMaintainFullBehavioralParity()
    {
        var dbPath = Path.Combine(_tempRoot, "t22_di_parity.db");
        var attDir = Path.Combine(_tempRoot, "t22_attachments");
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2027, 3, 20, 8, 30, 0, TimeSpan.Zero));

        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(fakeTime);
        services.AddSingleton<ICurrentUserSession, CurrentUserSession>();
        services.AddSingleton<ILoggingService, CapturingLoggingService>();
        services.AddDbContextFactory<AppDbContext>(opt =>
            opt.UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath)));
        services.AddSingleton<IFileManagerService>(p =>
            new FileManagerService(attDir, p.GetRequiredService<ICurrentUserSession>(), p.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICorrespondenceService>(p =>
            new CorrespondenceService(
                p.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                p.GetRequiredService<ICurrentUserSession>(),
                p.GetService<ILoggingService>(),
                p.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICaseExportService>(p =>
            new CaseExportService(
                p.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                p.GetRequiredService<ICurrentUserSession>(),
                p.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICaseStatisticsService>(p =>
            new CaseStatisticsService(
                p.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                p.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IRecycleBinService>(p =>
            new RecycleBinService(
                p.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                p.GetRequiredService<IFileManagerService>(),
                p.GetRequiredService<ICurrentUserSession>(),
                p.GetService<ILoggingService>(),
                p.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICaseService>(p =>
            new CaseService(
                p.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                p.GetRequiredService<IFileManagerService>(),
                p.GetRequiredService<ICurrentUserSession>(),
                p.GetRequiredService<ICorrespondenceService>(),
                p.GetRequiredService<ICaseExportService>(),
                p.GetRequiredService<ICaseStatisticsService>(),
                p.GetRequiredService<IRecycleBinService>(),
                p.GetService<ILoggingService>(),
                p.GetRequiredService<TimeProvider>()));

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var factory = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        Employee adminUser;
        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
            adminUser = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
            adminUser.Role = EmployeeRoles.Admin;
            adminUser.IsActive = true;
            await ctx.SaveChangesAsync();
        }

        var session = provider.GetRequiredService<ICurrentUserSession>();
        session.SetCurrentUser(adminUser);

        var caseService = provider.GetRequiredService<ICaseService>();
        var corrService = provider.GetRequiredService<ICorrespondenceService>();
        var exportService = provider.GetRequiredService<ICaseExportService>();
        var statsService = provider.GetRequiredService<ICaseStatisticsService>();
        var recycleBinService = provider.GetRequiredService<IRecycleBinService>();

        // 1. CRUD via CaseService
        var c1 = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "=SUM(A1:A2) عميل اختبار",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Urgent,
            ProblemDescription = "مشكلة عداد",
            CreatedById = adminUser.Id,
            CreatedBy = null!
        }, adminUser.Id);

        // 2. Concurrent Correspondences across BOTH CorrespondenceService directly AND CaseService delegation
        //    Proves shared CaseDatabaseLocks without SemaphoreSlim re-entrancy deadlock or duplicate numbers!
        var corrTasks = Enumerable.Range(1, 8).Select(i => Task.Run(async () =>
        {
            var corr = new Correspondence
            {
                CaseId = c1.Id,
                MessageContent = $"مراسلة متزامنة {i}",
                SentDate = new DateTime(2027, 3, 20),
                CreatedById = adminUser.Id
            };

            return i % 2 == 0
                ? await corrService.AddCorrespondenceAsync(corr, adminUser.Id)
                : await caseService.AddCorrespondenceAsync(corr, adminUser.Id);
        })).ToArray();

        var addedCorrs = await Task.WhenAll(corrTasks);
        var uniqueYearlyNumbers = addedCorrs.Select(c => c.YearlySequenceNumber).Distinct(StringComparer.Ordinal).ToList();
        Assert.Equal(8, uniqueYearlyNumbers.Count);

        // 3. Statistics parity between direct CaseStatisticsService and delegated CaseService
        var directStats = await statsService.GetCaseStatisticsAsync();
        var delegatedStats = await caseService.GetCaseStatisticsAsync();
        Assert.Equal(directStats.TotalCases, delegatedStats.TotalCases);
        Assert.Equal(directStats.NewCases, delegatedStats.NewCases);
        Assert.Equal(8, directStats.TotalCorrespondences);

        // 4. Export parity & formula-injection protection via CaseExportService
        var csvPath = Path.Combine(_tempRoot, "parity_export.csv");
        var xlsxPath = Path.Combine(_tempRoot, "parity_export.xlsx");
        var agingPath = Path.Combine(_tempRoot, "parity_aging.xlsx");
        var exportCases = (await exportService.GetCasesForExportAsync()).ToList();
        Assert.Single(exportCases);

        await exportService.ExportCasesToCsvAsync(exportCases, csvPath);
        await exportService.ExportCasesToExcelAsync(exportCases, xlsxPath);
        await exportService.ExportAgingReportToExcelAsync(directStats, exportCases, agingPath);

        var csvContent = await File.ReadAllTextAsync(csvPath);
        Assert.Contains("'=SUM(A1:A2) عميل اختبار", csvContent);

        using (var wb = new XLWorkbook(xlsxPath))
        {
            var cell = wb.Worksheet(1).Cell(2, 2);
            Assert.True(cell.Style.IncludeQuotePrefix);
            Assert.Equal("=SUM(A1:A2) عميل اختبار", cell.GetString());
        }

        Assert.True(File.Exists(agingPath));
        var reportText = await exportService.GenerateCaseReportAsync(c1.Id);
        Assert.Contains("01/09/15/15/01/01/00", reportText);

        // 5. Recycle Bin parity (Soft-delete -> List -> Restore -> Soft-delete -> Permanent delete preserving AuditLogs)
        await caseService.DeleteCaseAsync(c1.Id, adminUser.Id);
        var deletedCases = await recycleBinService.GetDeletedCasesAsync();
        Assert.Single(deletedCases);

        await recycleBinService.RestoreCaseAsync(c1.Id, adminUser.Id);
        Assert.Empty(await recycleBinService.GetDeletedCasesAsync());

        await caseService.DeleteCaseAsync(c1.Id, adminUser.Id);
        var permResult = await recycleBinService.PermanentDeleteCaseAsync(c1.Id, adminUser.Id);
        Assert.Equal(1, permResult.DeletedCasesCount);
        Assert.Equal(8, permResult.DeletedCorrespondencesCount);

        // AuditLogs preserved with CaseId = NULL and SequenceCounters preserved
        await using (var verifyCtx = factory.CreateDbContext())
        {
            var remainingLogs = await verifyCtx.AuditLogs.CountAsync();
            Assert.True(remainingLogs > 0);
            Assert.DoesNotContain(await verifyCtx.AuditLogs.ToListAsync(), l => l.CaseId == c1.Id);

            var seq = await verifyCtx.SequenceCounters.FirstOrDefaultAsync(s => s.SequenceKey == "CORR:2027");
            Assert.NotNull(seq);
            Assert.Equal(8, seq!.LastValue);
        }
    }

    [Fact]
    public async Task T22_CaseService_SharedContextConstructor_WiresAllSubServicesWithSameContextSessionAndTimeProvider()
    {
        var dbPath = Path.Combine(_tempRoot, "t22_shared_ctx.db");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;

        await using var sharedContext = new AppDbContext(options);
        await sharedContext.Database.MigrateAsync();
        var admin = await sharedContext.Employees.OrderBy(e => e.Id).FirstAsync();
        admin.Role = EmployeeRoles.Admin;
        admin.IsActive = true;
        await sharedContext.SaveChangesAsync();

        var employee = new Employee
        {
            Name = "موظف عادي",
            Position = "موظف",
            PerformanceNumber = "EMP-29A",
            Role = EmployeeRoles.Employee,
            IsActive = true
        };
        sharedContext.Employees.Add(employee);
        await sharedContext.SaveChangesAsync();

        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2029, 1, 5, 9, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(employee);

        var fileManager = new FileManagerService(Path.Combine(_tempRoot, "shared_att"), session, fakeTime);
        var caseService = new CaseService(sharedContext, fileManager, session, loggingService: null, timeProvider: fakeTime);

        // RecycleBin sub-service receives the exact same session -> blocks non-Admin employee
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => caseService.GetDeletedCasesAsync());

        // Switch session to Admin -> same shared session immediately authorizes RecycleBin sub-service
        session.SetCurrentUser(admin);
        var created = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "مشترك سياق مشترك",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = null,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        Assert.Equal(fakeTime.GetLocalNow().DateTime, created.CreatedDate);

        var stats = await caseService.GetCaseStatisticsAsync();
        Assert.Equal(1, stats.TotalCases);
        Assert.True(stats.CasesByRecentMonths.ContainsKey("2029-01"));

        await caseService.DeleteCaseAsync(created.Id, admin.Id);
        Assert.Single(await caseService.GetDeletedCasesAsync());
    }

    #endregion
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class RealAppDiValidationCollection
{
    public const string Name = "RealAppDiValidation";
}

/// <summary>
/// Non-parallelized real WPF App DI container validation suite.
/// Ensures App.ConfigureServices passes ValidateScopes + ValidateOnBuild with zero ambiguous constructors
/// while remaining strictly isolated from %LocalAppData%\CustomerIssuesManager.
/// </summary>
[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint29ARealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint29ARealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_app_di_{Guid.NewGuid():N}");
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
    public void T22_RealWpfAppConfigureServices_PassesValidateScopesAndValidateOnBuild_WithIsolatedTempPaths()
    {
        var realLocalAppDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DatabasePathResolver.AppDataFolderName);
        var realLocalAppDataExistedBefore = Directory.Exists(realLocalAppDataRoot);
        var realLocalAppDataSnapshotBefore = SnapshotDirectory(realLocalAppDataRoot);

        var isolatedAppBase = Path.Combine(_tempRoot, "app_base");
        var isolatedLocalAppData = Path.Combine(_tempRoot, "local_appdata");
        Directory.CreateDirectory(isolatedAppBase);
        Directory.CreateDirectory(isolatedLocalAppData);

        var expectedWindowTypes = new[]
        {
            typeof(MainWindow),
            typeof(LoginWindow),
            typeof(InitialAdminSetupDialog),
            typeof(CaseDetailWindow),
            typeof(DashboardWindow),
            typeof(AllCasesWindow),
            typeof(ManageEmployeesWindow),
            typeof(ManageCategoriesWindow),
            typeof(AuditLogWindow),
            typeof(RecycleBinWindow),
            typeof(CustomersWindow),
            typeof(SubscriberProfileWindow),
            typeof(SettingsWindow),
            typeof(AdvancedSearchWindow),
            typeof(PendingCorrespondencesWindow),
            typeof(CorrespondenceDialog),
            typeof(SplashScreen),
            typeof(DiagnosticWindow)
        };

        try
        {
            using var pathScope = DatabasePathResolver.UseTestPathOverrides(isolatedAppBase, isolatedLocalAppData);

            var services = new ServiceCollection();
            App.ConfigureServices(services);

            // Verify every expected WPF Window/Dialog is registered in App.ConfigureServices
            foreach (var windowType in expectedWindowTypes)
            {
                var descriptor = Assert.Single(services, sd => sd.ServiceType == windowType);
                Assert.Equal(ServiceLifetime.Transient, descriptor.Lifetime);

                // Every type-registered Window/Dialog (without factory lambda) must expose a single public constructor
                if (descriptor.ImplementationType != null)
                {
                    var publicCtors = descriptor.ImplementationType.GetConstructors();
                    Assert.Single(publicCtors);
                }
            }

            // Build the real WPF App ServiceProvider with strict validation (exact startup options)
            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            // Resolve every registered non-UI singleton service and confirm strict temp-root isolation
            Assert.NotNull(provider.GetRequiredService<TimeProvider>());
            Assert.NotNull(provider.GetRequiredService<IPasswordHasher>());
            Assert.NotNull(provider.GetRequiredService<ICurrentUserSession>());

            var loggingService = provider.GetRequiredService<ILoggingService>();
            var settingsService = provider.GetRequiredService<ISettingsService>();
            var dbContextFactory = provider.GetRequiredService<IDbContextFactory<AppDbContext>>();
            var fileManagerService = provider.GetRequiredService<IFileManagerService>();

            Assert.NotNull(provider.GetRequiredService<ICorrespondenceService>());
            Assert.NotNull(provider.GetRequiredService<ICaseExportService>());
            Assert.NotNull(provider.GetRequiredService<ICaseStatisticsService>());
            Assert.NotNull(provider.GetRequiredService<IRecycleBinService>());
            Assert.NotNull(provider.GetRequiredService<ICaseService>());
            Assert.NotNull(provider.GetRequiredService<IAuthService>());
            Assert.NotNull(provider.GetRequiredService<IEmployeeService>());
            Assert.NotNull(provider.GetRequiredService<IBackupService>());
            Assert.NotNull(provider.GetRequiredService<IDatabaseMigrationService>());
            Assert.NotNull(provider.GetRequiredService<IDatabaseMaintenanceService>());
            Assert.NotNull(provider.GetRequiredService<IPrintService>());
            Assert.NotNull(provider.GetRequiredService<IPdfReportService>());

            var expectedDataRoot = Path.GetFullPath(Path.Combine(isolatedLocalAppData, DatabasePathResolver.AppDataFolderName));
            var resolvedDataRoot = Path.GetFullPath(DatabasePathResolver.DataRootPath);
            var resolvedLogDir = Path.GetFullPath(loggingService.LogDirectory);
            var resolvedDbPath = Path.GetFullPath(DatabasePathResolver.ResolveDatabasePath(settingsService.GetDatabasePath()));
            var resolvedAttachmentsDir = Path.GetFullPath(fileManagerService.GetManagedAttachmentsBasePath());

            Assert.Equal(expectedDataRoot, resolvedDataRoot, StringComparer.OrdinalIgnoreCase);
            Assert.StartsWith(_tempRoot, resolvedLogDir, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(_tempRoot, resolvedDbPath, StringComparison.OrdinalIgnoreCase);
            Assert.StartsWith(_tempRoot, resolvedAttachmentsDir, StringComparison.OrdinalIgnoreCase);

            // Creating a DbContext through the real factory uses the isolated temp database path only
            using (var ctx = dbContextFactory.CreateDbContext())
            {
                var connString = ctx.Database.GetConnectionString();
                Assert.NotNull(connString);
                Assert.Contains(_tempRoot, connString, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(realLocalAppDataRoot, connString, StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }

        // Verify real %LocalAppData%\CustomerIssuesManager was completely untouched
        Assert.Equal(realLocalAppDataExistedBefore, Directory.Exists(realLocalAppDataRoot));
        var realLocalAppDataSnapshotAfter = SnapshotDirectory(realLocalAppDataRoot);
        Assert.Equal(realLocalAppDataSnapshotBefore.Count, realLocalAppDataSnapshotAfter.Count);
        foreach (var (filePath, writeTimeBefore) in realLocalAppDataSnapshotBefore)
        {
            Assert.True(realLocalAppDataSnapshotAfter.TryGetValue(filePath, out var writeTimeAfter));
            Assert.Equal(writeTimeBefore, writeTimeAfter);
        }
    }
}
