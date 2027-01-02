using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.ViewModels;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

/// <summary>
/// Sprint 30C fast automated regression, migration upgrade (T19), query/export parity (T22/T25),
/// OpenXML streaming schema validation, and Core isolation test suite.
/// </summary>
public sealed class Sprint30CPerformanceOptimizationTests : IDisposable
{
    private const string Migration17Id = "20261231095806_AddPersistentLoginLockout";
    private readonly string _tempRoot;

    public Sprint30CPerformanceOptimizationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_30c_{Guid.NewGuid():N}");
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
        private readonly DateTimeOffset _utcNow;
        public FixedTimeProvider(DateTime utcNow)
            => _utcNow = new DateTimeOffset(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc), TimeSpan.Zero);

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
            if (File.Exists(Path.Combine(dir.FullName, "CustomerIssuesManager.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;
        return new AppDbContext(options);
    }

    // =========================================================================
    // T19 — Real Upgrade from Migration #17 to Migration #18 + Batched Backfill
    // =========================================================================

    [Fact]
    public async Task T19_UpgradeFromMigration17To18_PreservesAllRowsBackfillsNormalizedSearchAndPassesIntegrityCheck()
    {
        var dbPath = Path.Combine(_tempRoot, "upgrade_17_to_18.db");
        var backupDir = Path.Combine(_tempRoot, "backups_17_18");
        Directory.CreateDirectory(backupDir);

        // Step 1: Migrate isolated DB ONLY up to Migration #17
        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration17Id);
            var appliedBefore = (await setupCtx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(17, appliedBefore.Count);
            Assert.Equal(Migration17Id, appliedBefore[^1]);
        }

        // Step 2: Seed realistic Arabic complaints, correspondences, attachments, sequences, and audit logs on schema #17
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();

        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                UPDATE "Employees" SET "Role" = 'Admin', "IsActive" = 1 WHERE "Id" = 1;

                INSERT INTO "Cases"
                    ("Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber", "Phone", "Address",
                     "CategoryId", "Status", "Priority", "ProblemDescription", "ActionsTaken",
                     "ReceivedDate", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted")
                VALUES
                    (1, '2026-06-0001', 'إبراهيم أحمد مصطفى', 'مراجعة فاتورة الشركة', '01/09/15/15/01/01/00', '0100-123-4567', 'شارع الجمهورية', 1, 'جديدة', 'عاجلة', 'وصف به همزة أ وتاء مربوطة ة وألف مقصورة ى', 'إجراء متابعة أولي', '2026-06-10 00:00:00', '2026-06-10 09:00:00', 1, 1, 0),
                    (2, '2026-05-0002', 'آمنة يحيى الشافعي', 'كسر عداد قديم', 'LEGACY-7788', '٠١٢٢٩٩٩٨٨٨٨', 'حي الزهراء', 2, 'قيد التنفيذ', 'متوسطة', 'مشكلة بالعداد المنزلي', 'تم الإحالة للصيانة', '2026-05-12 00:00:00', '2026-05-12 11:00:00', 1, 1, 0),
                    (3, '2026-04-0003', 'شكوى محذوفة بسلة المحذوفات', 'موضوع محذوف', '01/09/15/15/01/01/00', NULL, NULL, 1, 'مغلقة', 'عادية', 'تفاصيل محذوفة', NULL, NULL, '2026-04-01 08:00:00', 1, 1, 1);

                INSERT INTO "Correspondences"
                    ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "ManualReferenceNumber",
                     "Sender", "Receiver", "Subject", "MessageContent", "SentDate", "RequiresReply",
                     "CreatedById", "CreatedDate", "IsDeleted")
                VALUES
                    (10, 1, 1, '2026-0001', 'REF-2026-10', 'خدمة العملاء', 'إدارة الفواتير', 'مذكرة فحص المحطة الرئيسية', 'يرجى فحص تسريب المحطة الرئيسية وإفادة الشركة', '2026-06-11 10:00:00', 1, 1, '2026-06-11 10:00:00', 0),
                    (11, 2, 1, '2026-0002', NULL, 'خدمة العملاء', 'الصيانة', 'مراسلة محذوفة', 'محتوى محذوف لا يظهر بالبحث', '2026-05-13 10:00:00', 0, 1, '2026-05-13 10:00:00', 1);

                INSERT INTO "Attachments"
                    ("Id", "CaseId", "FileName", "FilePath", "Description", "UploadDate", "UploadedById")
                VALUES
                    (20, 1, 'إيصال_الشركة.pdf', 'Attachments/Case_1/receipt.pdf', 'صورة إيصال السداد', '2026-06-10 10:00:00', 1);

                INSERT INTO "SequenceCounters" ("SequenceKey", "Year", "LastValue", "UpdatedAt")
                VALUES ('CASE:2026-06', 2026, 1, '2026-06-10 09:00:00'),
                       ('CORR:2026', 2026, 2, '2026-06-11 10:00:00');

                INSERT INTO "AuditLogs" ("Id", "CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp")
                VALUES (30, 1, 'إنشاء شكوى', 'شكوى قبل الترقية', 1, 'مدير النظام', '2026-06-10 09:00:00'),
                       (31, NULL, 'نظام', 'تدقيق عام', 1, 'مدير النظام', '2026-06-10 09:05:00');
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        // Step 3: Upgrade cleanly via DatabaseMigrationService (mandatory pre-migration backup + Migration #18 + batched backfill)
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        await using (var migrateCtx = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateCtx, backupDir);
            Assert.False(result.WasLegacyBootstrapped);
            Assert.True(result.BackupCreated);
            Assert.True(File.Exists(result.BackupFilePath));
            Assert.Equal(6, result.AppliedMigrations.Count);
            Assert.EndsWith("_AddNormalizedSearchColumnsAndIndexes", result.AppliedMigrations[0], StringComparison.Ordinal);
            Assert.EndsWith("_AddCaseActionsAndCategorySla", result.AppliedMigrations[1], StringComparison.Ordinal);
            Assert.EndsWith("_AddV2LookupsAndCaseSubscriberMeterFields", result.AppliedMigrations[2], StringComparison.Ordinal);
            Assert.EndsWith("_AddCaseMeterFaultsAndReadingErrors", result.AppliedMigrations[3], StringComparison.Ordinal);
            Assert.EndsWith("_AddCaseTamperingAndSubscriberTransfers", result.AppliedMigrations[4], StringComparison.Ordinal);
            Assert.EndsWith("_AddCorrespondenceAttachmentLink", result.AppliedMigrations[5], StringComparison.Ordinal);
            Assert.False(migrateCtx.Database.HasPendingModelChanges());
        }

        // Step 4: Verify exact pre/post row counts, 100% backfill, PRAGMA integrity_check, zero FK violations, intact sequences & audit logs
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();

            Assert.Equal("ok", (string)(await ExecuteScalarAsync(conn, "PRAGMA integrity_check;"))!);
            Assert.Equal(0L, (long)(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM pragma_foreign_key_check;"))!);

            // Exact row counts preserved across all tables
            Assert.Equal(3L, (long)(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Cases\";"))!);
            Assert.Equal(2L, (long)(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Correspondences\";"))!);
            Assert.Equal(1L, (long)(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Attachments\";"))!);
            Assert.Equal(2L, (long)(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"SequenceCounters\";"))!);
            Assert.Equal(2L, (long)(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"AuditLogs\";"))!);

            // 100% backfill completed (including soft-deleted rows!)
            Assert.Equal(0L, (long)(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Cases\" WHERE \"NormalizedSearchText\" IS NULL OR \"NormalizedSubscriberDigits\" IS NULL;"))!);
            Assert.Equal(0L, (long)(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Correspondences\" WHERE \"NormalizedSearchText\" IS NULL;"))!);
            Assert.Equal(0L, (long)(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Attachments\" WHERE \"NormalizedSearchText\" IS NULL;"))!);

            // Verify EF Core 10 ProductVersion on Migration #18
            var m18Version = (string)(await ExecuteScalarAsync(
                conn,
                "SELECT \"ProductVersion\" FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%_AddNormalizedSearchColumnsAndIndexes';"))!;
            Assert.Equal(DatabaseMigrationService.EfCoreProductVersion, m18Version);
        }

        // Step 5: Verify upgraded DB search works immediately on backfilled Arabic text + second InitializeDatabaseAsync is an idempotent no-op
        var factory = new TestDbContextFactory(dbPath);
        var caseService = new CaseService(factory);
        var byHamza = (await caseService.SearchCasesAsync("ابراهيم")).ToList();
        Assert.Single(byHamza);
        Assert.Equal(1, byHamza[0].Id);

        var byCorr = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            CorrespondenceText = "فحص تسريب المحطه الرئيسيه"
        })).ToList();
        Assert.Single(byCorr);
        Assert.Equal(1, byCorr[0].Id);

        await using (var secondCtx = CreateContext(dbPath))
        {
            var secondResult = await migrationService.InitializeDatabaseAsync(secondCtx, backupDir);
            Assert.Empty(secondResult.AppliedMigrations);
            Assert.False(secondResult.BackupCreated);
        }
    }

    [Fact]
    public async Task T19_AppDbContextSaveChanges_AutoSynchronizesNormalizedSearchColumnsOnDirectWrites()
    {
        var dbPath = Path.Combine(_tempRoot, "autosync_savechanges.db");
        await using var ctx = CreateContext(dbPath);
        await ctx.Database.MigrateAsync();

        var c = new Case
        {
            CaseNumber = "2026-06-0099",
            CustomerName = "أحمد مصطفى",
            Title = "شكوى الشركة",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Urgent,
            CreatedById = 1,
            CreatedBy = null!
        };
        ctx.Cases.Add(c);
        await ctx.SaveChangesAsync();

        Assert.Contains("احمد مصطفي", c.NormalizedSearchText);
        Assert.Contains("الشركه", c.NormalizedSearchText);
        Assert.Equal("01091515010100", c.NormalizedSubscriberDigits);

        // Update directly and verify sync refreshes
        c.CustomerName = "إبراهيم الجديدة";
        await ctx.SaveChangesAsync();
        Assert.Contains("ابراهيم الجديده", c.NormalizedSearchText);
    }

    // =========================================================================
    // T22 — Query, Projection, Chip Counts & Arabic Search Exact Parity
    // =========================================================================

    [Fact]
    public async Task T22_ProjectionSqlChipsAndArabicSearch_Have100PercentLogicalParityWithReferenceBehavior()
    {
        var dbPath = Path.Combine(_tempRoot, "parity_suite.db");
        var referenceNow = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Utc);
        var timeProvider = new FixedTimeProvider(referenceNow);

        // Seed deterministic small multi-case dataset with all Arabic normalization & edge cases
        await Performance.TestBaseline20kGenerator.GenerateAsync(
            dbPath,
            activeCaseCount: 250,
            correspondencesPerCase: 2,
            softDeletedCaseCount: 10,
            softDeletedCorrespondenceCount: 15,
            referenceNow: referenceNow);

        // Intentionally null out NormalizedSearchText on 1 active case + 1 correspondence to verify NULL-fallback parity too!
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                UPDATE "Cases" SET "NormalizedSearchText" = NULL, "NormalizedSubscriberDigits" = NULL WHERE "Id" = 17;
                UPDATE "Correspondences" SET "NormalizedSearchText" = NULL WHERE "CaseId" = 17;
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var factory = new TestDbContextFactory(dbPath);
        var session = new CurrentUserSession();
        var corrService = new CorrespondenceService(factory, session, timeProvider: timeProvider);
        var exportService = new CaseExportService(factory, session, timeProvider: timeProvider);
        var statsService = new CaseStatisticsService(factory, timeProvider: timeProvider);
        var fileManager = new FileManagerService(Path.Combine(_tempRoot, "att"), session, timeProvider: timeProvider);
        var recycleBin = new RecycleBinService(factory, fileManager, session, timeProvider: timeProvider);
        var caseService = new CaseService(factory, fileManager, session, corrService, exportService, statsService, recycleBin, timeProvider: timeProvider);
        var employeeService = new EmployeeService(factory, session, new Pbkdf2PasswordHasher(), timeProvider: timeProvider);

        // 1. Projection DTO vs Full Case parity
        var fullCases = (await caseService.GetAllCasesAsync()).ToList();
        var listItems = await caseService.GetCaseListItemsAsync(includeSummaryDetails: false);
        Assert.Equal(fullCases.Select(c => c.Id), listItems.Select(i => i.Id));
        for (int i = 0; i < fullCases.Count; i++)
        {
            Assert.Equal(fullCases[i].CaseNumber, listItems[i].CaseNumber);
            Assert.Equal(fullCases[i].CustomerName, listItems[i].CustomerName);
            Assert.Equal(fullCases[i].Status, listItems[i].Status);
            Assert.Equal(CasePriorities.Normalize(fullCases[i].Priority), listItems[i].Priority);
            Assert.Equal(fullCases[i].Category?.CategoryName ?? string.Empty, listItems[i].CategoryName);
            Assert.Equal(fullCases[i].Category?.ColorCode, listItems[i].CategoryColorCode);
            Assert.Equal(fullCases[i].ResponsibleEmployee?.Name, listItems[i].ResponsibleEmployeeName);
        }

        // Active projection vs GetActiveCasesAsync parity
        var activeFull = (await caseService.GetActiveCasesAsync()).ToList();
        var activeItems = await caseService.GetActiveCaseListItemsAsync(includeSummaryDetails: true);
        Assert.Equal(activeFull.Select(c => c.Id), activeItems.Select(i => i.Id));

        // 2. SQL Quick Filter Chip Counts vs In-Memory ComputeQuickFilterChipCounts parity
        var vm = new CaseListFilterViewModel(caseService, corrService, employeeService, timeProvider)
        {
            AllCases = fullCases,
            AllCaseItems = listItems
        };
        var memCounts = vm.ComputeQuickFilterChipCounts();
        var sqlCounts = await statsService.GetQuickFilterChipCountsAsync();
        Assert.Equal(memCounts.TotalCount, sqlCounts.TotalCount);
        Assert.Equal(memCounts.ActiveCount, sqlCounts.ActiveCount);
        Assert.Equal(memCounts.UrgentCount, sqlCounts.UrgentCount);
        Assert.Equal(memCounts.CurrentMonthCount, sqlCounts.CurrentMonthCount);

        // 3. Arabic SearchCasesAsync exact ID-for-ID parity against pure reference C# ArabicTextNormalizer scan
        var probes = new[]
        {
            "ابراهيم",    // hamza
            "الشركه",     // ta-marbuta
            "مصطفي",      // alif maqsura / yaa
            "حمد",        // mid-word substring
            "اب",         // 2-char substring
            "٠١٠٩١٥",     // Arabic-Indic digits
            "2026-6-1",   // unpadded case number shorthand
            "OLD-00020",  // legacy subscriber
            "عاجلة"       // Arabic term
        };

        foreach (var probe in probes)
        {
            var normProbe = ArabicTextNormalizer.Normalize(probe);
            var expectedIds = fullCases
                .Where(c =>
                    CaseNumberHelper.MatchesSearch(c.CaseNumber, probe) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normProbe) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Title, normProbe) ||
                    SubscriberNumberFormatter.MatchesSearch(c.SubscriberNumber, probe) ||
                    CaseFilterHelper.MatchesPhone(c.Phone, probe) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Address, normProbe) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ProblemDescription, normProbe) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ActionsTaken, normProbe) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Category?.CategoryName, normProbe) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Status, normProbe) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ResponsibleEmployee?.Name, normProbe))
                .OrderByDescending(c => c.CreatedDate)
                .Select(c => c.Id)
                .ToList();

            var actualIds = (await caseService.SearchCasesAsync(probe)).Select(c => c.Id).ToList();
            Assert.Equal(expectedIds.OrderBy(x => x), actualIds.OrderBy(x => x));
        }

        // 4. Correspondence SQL JOIN search parity (including the intentionally NULL-normalized case #17 and excluding soft-deleted correspondences)
        var corrQuery = Performance.TestBaseline20kGenerator.ProbeCorrespondenceNormalizedQuery;
        var corrMatches = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            CorrespondenceText = corrQuery
        })).Select(c => c.Id).OrderBy(id => id).ToList();

        Assert.Contains(17, corrMatches); // Case 17 had NULL NormalizedSearchText -> proves NULL fallback parity!

        await using (var verifyCtx = factory.CreateDbContext())
        {
            var allActiveCorrs = await verifyCtx.Correspondences.AsNoTracking().ToListAsync();
            var normCorr = ArabicTextNormalizer.Normalize(corrQuery);
            var expectedCorrCaseIds = allActiveCorrs
                .Where(co =>
                    ArabicTextNormalizer.ContainsPreNormalized(co.MessageContent, normCorr) ||
                    ArabicTextNormalizer.ContainsPreNormalized(co.ManualReferenceNumber, normCorr) ||
                    ArabicTextNormalizer.ContainsPreNormalized(co.Subject, normCorr) ||
                    ArabicTextNormalizer.ContainsPreNormalized(co.Receiver, normCorr) ||
                    ArabicTextNormalizer.ContainsPreNormalized(co.ResponseContent, normCorr))
                .Select(co => co.CaseId)
                .Distinct()
                .OrderBy(id => id)
                .ToList();

            Assert.Equal(expectedCorrCaseIds, corrMatches);
        }

        // 5. Sidebar ViewModel parity: CaseListItem vs Case across FullText=false and FullText=true + sorting + monthly grouping
        foreach (bool fullText in new[] { false, true })
        {
            vm.ClearAllFilters();
            vm.SearchText = "الشركه";
            vm.IncludeFullText = fullText;
            vm.IsMonthlyGroupingEnabled = true;
            vm.SortBy = "الأولوية";

            var fromCases = vm.GetFilteredAndOrderedCases().Select(c => c.Id).ToList();
            var fromItems = vm.GetFilteredAndOrderedCaseItems().Select(i => i.Id).ToList();
            Assert.Equal(fromCases, fromItems);
        }
    }

    // =========================================================================
    // T22 / T25 / T28 — Streamed OpenXML (>10,000 rows) Validation & Parity
    // =========================================================================

    [Fact]
    public async Task T25_T28_StreamingExportAbove10000Rows_PassesOpenXmlValidatorClosedXmlReloadAndFormulaInjectionParity()
    {
        Assert.Equal(10_000, CaseExportService.StreamingExportThresholdRows);

        const int rowCount = 10_001; // Strictly exceeds StreamingExportThresholdRows (10,000)
        var fixedNow = new DateTime(2026, 6, 15, 14, 30, 0, DateTimeKind.Utc);
        var timeProvider = new FixedTimeProvider(fixedNow);

        var dbPath = Path.Combine(_tempRoot, "stream_export.db");
        var factory = new TestDbContextFactory(dbPath);
        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
        }

        var exportService = new CaseExportService(factory, timeProvider: timeProvider);

        var normalCat = new IssueCategory { Id = 1, CategoryName = "خطأ قراءة", ColorCode = "#f39c12" };
        var formulaCat = new IssueCategory { Id = 2, CategoryName = "=تصنيف_محقون", ColorCode = "#e74c3c" };
        var normalEmp = new Employee { Id = 1, Name = "أحمد إبراهيم", PerformanceNumber = "1" };
        var formulaEmp = new Employee { Id = 2, Name = "+موظف_محقون", PerformanceNumber = "2" };

        var cases = new List<Case>(rowCount);
        for (int i = 0; i < rowCount; i++)
        {
            string customerName = i switch
            {
                0 => "=CMD|' /C calc'!A0",
                1 => "+SUM(A1:A10)",
                2 => "-1+1",
                3 => "@SUM(1,2)",
                4 => "\tleading_tab",
                5 => "\rleading_cr",
                _ => $"عميل اختبار {i + 1}"
            };

            cases.Add(new Case
            {
                Id = i + 1,
                CaseNumber = $"2026-06-{(i + 1):D4}",
                CustomerName = customerName,
                Title = i == 0 ? "موضوع\x01مع\x0Bتحكم" : $"موضوع الشكوى {i + 1}",
                SubscriberNumber = "01/09/15/15/01/01/00",
                Phone = "01001234567",
                Address = "شارع النيل",
                CategoryId = i == 0 ? 2 : 1,
                Category = i == 0 ? formulaCat : normalCat,
                Status = (i % 4) switch
                {
                    0 => CaseStatuses.New,
                    1 => CaseStatuses.InProgress,
                    2 => CaseStatuses.Solved,
                    _ => CaseStatuses.Closed
                },
                Priority = (i % 3) == 0 ? CasePriorities.Urgent : CasePriorities.Medium,
                CreatedDate = new DateTime(2026, 6, 10),
                ReceivedDate = new DateTime(2026, 6, 9),
                CreatedById = 1,
                CreatedBy = normalEmp,
                ResponsibleEmployeeId = i == 1 ? 2 : 1,
                ResponsibleEmployee = i == 1 ? formulaEmp : normalEmp,
                ProblemDescription = "وصف الشكوى للاختبار المتدفق",
                ActionsTaken = "إجراء متخذ",
                LastMeterReading = 1234.5m,
                DebtAmount = 250.75m
            });
        }

        // 1. Streamed KPI Excel Workbook (> 10,000 rows) — validated by BOTH OpenXmlValidator AND ClosedXML reload
        var kpiPath = Path.Combine(_tempRoot, "streamed_kpi_10001.xlsx");
        var progressEvents = new System.Collections.Concurrent.ConcurrentQueue<ExportProgressInfo>();
        await exportService.ExportCasesWorkbookWithKpiAsync(
            cases,
            kpiPath,
            reportTitle: "=عنوان تقرير اختباري",
            filterSummary: "+نطاق اختباري",
            progress: new InlineProgress<ExportProgressInfo>(p => progressEvents.Enqueue(p)));

        Assert.True(File.Exists(kpiPath));

        // 1a. OpenXmlValidator MUST report 0 schema errors
        using (var doc = SpreadsheetDocument.Open(kpiPath, isEditable: false))
        {
            var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
            var errors = validator.Validate(doc).ToList();
            Assert.Empty(errors);
        }

        // 1b. ClosedXML reload validation on the >10,000-row streamed KPI workbook
        using (var wb = new XLWorkbook(kpiPath))
        {
            Assert.Equal(2, wb.Worksheets.Count);
            var kpiSheet = wb.Worksheet(CaseExportService.KpiSummarySheetName);
            var detailsSheet = wb.Worksheet(CaseExportService.KpiDetailsSheetName);

            Assert.True(kpiSheet.RightToLeft);
            Assert.True(detailsSheet.RightToLeft);
            Assert.Equal(1, detailsSheet.SheetView.SplitRow);
            Assert.True(detailsSheet.AutoFilter.IsEnabled);
            Assert.Equal(rowCount + 1, detailsSheet.LastRowUsed()!.RowNumber());

            // Verify Sheet 1 Banner & Filter Scope Formula-Injection protection
            Assert.True(kpiSheet.Cell(1, 1).Style.IncludeQuotePrefix);
            Assert.Equal("@", kpiSheet.Cell(1, 1).Style.NumberFormat.Format);
            Assert.True(kpiSheet.Cell(3, 2).Style.IncludeQuotePrefix);
            Assert.Equal("@", kpiSheet.Cell(3, 2).Style.NumberFormat.Format);

            // Verify Sheet 1 Live Excel Formulas (COUNTIF, SUM, IF, SUMPRODUCT for formula-trigger category/employee)
            var allKpiFormulas = kpiSheet.CellsUsed(c => c.HasFormula).Select(c => c.FormulaA1).ToList();
            Assert.Contains(allKpiFormulas, f => f.StartsWith("COUNTIF('تفاصيل الشكاوى'!$E$2:$E$10002", StringComparison.Ordinal));
            Assert.Contains(allKpiFormulas, f => f.StartsWith("SUMPRODUCT(--('تفاصيل الشكاوى'!$D$2:$D$10002=", StringComparison.Ordinal));
            Assert.Contains(allKpiFormulas, f => f.StartsWith("SUMPRODUCT(--('تفاصيل الشكاوى'!$K$2:$K$10002=", StringComparison.Ordinal));

            // Verify Sheet 2 yyyy/MM/dd date formatting, XML control char sanitization, and ALL 6 formula-trigger rows protected
            Assert.Equal("2026/06/10", detailsSheet.Cell(2, 7).GetString());
            Assert.Equal("موضوعمعتحكم", detailsSheet.Cell(2, 15).GetString());
            for (int r = 2; r <= 7; r++)
            {
                var cell = detailsSheet.Cell(r, 2);
                Assert.True(cell.Style.IncludeQuotePrefix, $"Expected IncludeQuotePrefix=true on row {r} ('{cell.GetString()}').");
                Assert.Equal("@", cell.Style.NumberFormat.Format);
            }
        }

        // 2. Streamed Standard Excel (> 10,000 rows) — OpenXmlValidator + streaming XML sheet check, plus ClosedXML check on compact sample
        var stdPath = Path.Combine(_tempRoot, "streamed_std_10001.xlsx");
        await exportService.ExportCasesToExcelAsync(cases, stdPath);

        using (var doc = SpreadsheetDocument.Open(stdPath, isEditable: false))
        {
            var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
            Assert.Empty(validator.Validate(doc));
            var sheet = Assert.Single(doc.WorkbookPart!.Workbook.Sheets!.Elements<DocumentFormat.OpenXml.Spreadsheet.Sheet>());
            Assert.Equal("الشكاوى", sheet.Name!.Value);
        }

        var stdCompactPath = Path.Combine(_tempRoot, "streamed_std_compact.xlsx");
        using (var fs = new FileStream(stdCompactPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            StreamingExcelExporter.WriteStandardCasesWorkbook(
                fs,
                cases.Take(20).ToList(),
                new[]
                {
                    "رقم الشكوى", "اسم العميل", "رقم المشترك", "تصنيف الشكوى", "حالة الشكوى", "الأولوية",
                    "تاريخ الإضافة", "آخر تعديل", "أنشئ بواسطة", "عدل بواسطة", "الموظف المسؤول", "رقم الهاتف",
                    "تاريخ الاستلام", "تاريخ الحل", "موضوع الشكوى", "عنوان السكن", "وصف الشكوى", "الإجراءات المتخذة",
                    "آخر قراءة عداد", "تاريخ آخر قراءة", "مبلغ المديونية"
                },
                progress: null,
                cancellationToken: default);
        }

        using (var wb = new XLWorkbook(stdCompactPath))
        {
            var sheet = wb.Worksheet("الشكاوى");
            Assert.True(sheet.RightToLeft);
            Assert.Equal(21, sheet.LastRowUsed()!.RowNumber());
            Assert.Equal("2026/06/10", sheet.Cell(2, 7).GetString());
            for (int r = 2; r <= 7; r++)
            {
                Assert.True(sheet.Cell(r, 2).Style.IncludeQuotePrefix);
                Assert.Equal("@", sheet.Cell(r, 2).Style.NumberFormat.Format);
            }
        }

        // 3. Low-Alloc Streaming CSV (>10k rows) RFC-4180 + Formula-Injection Parity (including \t and \r triggers)
        var csvPath = Path.Combine(_tempRoot, "streamed_10001.csv");
        await exportService.ExportCasesToCsvAsync(cases, csvPath);
        using (var reader = new StreamReader(csvPath, Encoding.UTF8))
        using (var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture) { HasHeaderRecord = true }))
        {
            Assert.True(await csv.ReadAsync());
            csv.ReadHeader();
            int parsedDataRows = 0;
            var firstSixCustomers = new List<string>(6);
            while (await csv.ReadAsync())
            {
                parsedDataRows++;
                if (firstSixCustomers.Count < 6)
                {
                    firstSixCustomers.Add(csv.GetField(1) ?? string.Empty);
                }
            }

            Assert.Equal(rowCount, parsedDataRows);
            Assert.Equal("'=CMD|' /C calc'!A0", firstSixCustomers[0]);
            Assert.Equal("'+SUM(A1:A10)", firstSixCustomers[1]);
            Assert.Equal("'-1+1", firstSixCustomers[2]);
            Assert.Equal("'@SUM(1,2)", firstSixCustomers[3]);
            Assert.Equal("'\tleading_tab", firstSixCustomers[4]);
            Assert.Equal("'\rleading_cr", firstSixCustomers[5]);
        }

        // 4. Cancellation mid-stream MUST clean up atomic .tmp file cleanly
        var cancelDir = Path.Combine(_tempRoot, "cancel_test");
        Directory.CreateDirectory(cancelDir);
        var cancelTarget = Path.Combine(cancelDir, "cancelled.xlsx");
        using var cts = new CancellationTokenSource();
        int cancelRequested = 0;
        var cancelProgress = new InlineProgress<ExportProgressInfo>(p =>
        {
            if (p.ProcessedRows >= 250 && Interlocked.Exchange(ref cancelRequested, 1) == 0)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            exportService.ExportCasesWorkbookWithKpiAsync(cases, cancelTarget, progress: cancelProgress, cancellationToken: cts.Token));
        Assert.False(File.Exists(cancelTarget));
        Assert.Empty(Directory.GetFiles(cancelDir, "*.tmp"));
    }

    private sealed class InlineProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    // =========================================================================
    // Startup Delay Removal & Core WPF-Free Isolation Guard
    // =========================================================================

    [Fact]
    public void T20_StartupHasNoArtificial1200MsDelay_AndCoreRemainsWpfFree()
    {
        var repoRoot = ResolveRepoRoot();
        var appCs = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "App.xaml.cs"));
        Assert.DoesNotContain("Task.Delay(1200)", appCs, StringComparison.Ordinal);

        var coreCsproj = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager.Core", "CustomerIssuesManager.Core.csproj"));
        Assert.DoesNotContain("<UseWPF>", coreCsproj, StringComparison.OrdinalIgnoreCase);

        var referencedAssemblies = typeof(StreamingExcelExporter).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();
        Assert.DoesNotContain(referencedAssemblies, n => n.Equals("PresentationFramework", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, n => n.Equals("PresentationCore", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedAssemblies, n => n.Equals("WindowsBase", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<object?> ExecuteScalarAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }
}

/// <summary>
/// Shares the EXISTING RealAppDiValidation non-parallel collection so DatabasePathResolver.UseTestPathOverrides
/// never races across test classes.
/// </summary>
[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint30CRealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint30CRealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_30c_di_{Guid.NewGuid():N}");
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

    [Fact]
    public void T20_RealAppConfigureServices_PassesStrictValidationAndSinglePublicConstructorGate()
    {
        var appBase = Path.Combine(_tempRoot, "app");
        var localAppData = Path.Combine(_tempRoot, "local");
        Directory.CreateDirectory(appBase);
        Directory.CreateDirectory(localAppData);

        using var _ = DatabasePathResolver.UseTestPathOverrides(appBase, localAppData);

        var services = new ServiceCollection();
        App.ConfigureServices(services);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        Assert.NotNull(provider.GetRequiredService<ICaseService>());
        Assert.NotNull(provider.GetRequiredService<ICaseStatisticsService>());
        Assert.NotNull(provider.GetRequiredService<ICaseExportService>());
        Assert.NotNull(provider.GetRequiredService<CaseListFilterViewModel>());

        // Enforce single unambiguous public constructor on all DI-registered ViewModels/Coordinators/Windows
        foreach (var type in new[]
        {
            typeof(CaseListFilterViewModel),
            typeof(CaseEditorViewModel),
            typeof(CaseAttachmentsViewModel),
            typeof(CaseCorrespondencesViewModel),
            typeof(CaseExportPrintCoordinator),
            typeof(MainWindow),
            typeof(AllCasesWindow),
            typeof(DashboardWindow)
        })
        {
            var publicCtors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            Assert.Single(publicCtors);
        }
    }
}
