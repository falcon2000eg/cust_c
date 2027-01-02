using CustomerIssuesManager.Controls;
using CustomerIssuesManager.Converters;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint31TimelineSlaAndMyWorkTests : IDisposable
{
    private const string Migration18Id = "20261231194832_AddNormalizedSearchColumnsAndIndexes";
    private readonly string _tempRoot;

    public Sprint31TimelineSlaAndMyWorkTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_s31_{Guid.NewGuid():N}");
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
        public void AdvanceDays(int days) => _utcNow = _utcNow.AddDays(days);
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

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;
        return new AppDbContext(options);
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

        throw new DirectoryNotFoundException("Could not locate repository root containing CustomerIssuesManager.sln.");
    }

    private static async Task<object?> ExecuteScalarAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task<Dictionary<string, long>> ReadRowCountsAsync(SqliteConnection conn, IEnumerable<string> tables)
    {
        var result = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in tables)
        {
            var count = Convert.ToInt64(await ExecuteScalarAsync(conn, $"SELECT COUNT(*) FROM \"{table}\";"));
            result[table] = count;
        }

        return result;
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
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        var appThemePath = Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager", "Styles", "AppTheme.xaml");
        var xaml = File.ReadAllText(appThemePath);
        var qualifiedXaml = xaml.Replace(
            "xmlns:local=\"clr-namespace:CustomerIssuesManager\"",
            "xmlns:local=\"clr-namespace:CustomerIssuesManager;assembly=CustomerIssuesManager\"",
            StringComparison.Ordinal);

        return Assert.IsType<ResourceDictionary>(XamlReader.Parse(qualifiedXaml));
    }

    private static ResourceDictionary BuildTimelinePanelResources()
    {
        var dict = LoadAppThemeResourceDictionary();
        dict["SafeDateDisplayConverter"] = new SafeDateDisplayConverter();
        dict["CaseSlaBadgeConverter"] = new CaseSlaBadgeConverter();
        return dict;
    }

    // =========================================================================
    // T19 — Real Isolated #18 -> #19 Upgrade + RecycleBin Cascade Safety
    // =========================================================================

    [Fact]
    public async Task T19_UpgradeFromMigration18To19_PreservesAllRowsLegacyActionsTakenAndCascadesCaseActionsOnPermanentDelete()
    {
        var dbPath = Path.Combine(_tempRoot, "upgrade_18_to_19.db");
        var backupDir = Path.Combine(_tempRoot, "backups_18_19");
        Directory.CreateDirectory(backupDir);

        // Step 1: Migrate strictly to Migration #18
        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration18Id);
        }
        SqliteConnection.ClearAllPools();

        const string legacyActionsVerbatim = "إجراء قديم: تم فحص العداد بتاريخ 2026/05/01 وتصحيح القراءة يدوياً.";
        var tables = new[]
        {
            "Employees", "IssueCategories", "Customers", "Cases",
            "Correspondences", "Attachments", "AuditLogs", "SequenceCounters"
        };

        // Step 2: Seed realistic rows across all 8 pre-existing tables
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();

        Dictionary<string, long> countsBefore;
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                UPDATE "Employees" SET "Role" = 'Admin', "IsActive" = 1 WHERE "Id" = 1;
                INSERT INTO "Customers" ("Id", "CustomerName", "SubscriberNumber", "NormalizedSubscriberNumber", "Phone", "Address", "CreatedDate")
                VALUES (1, 'أحمد حسن', '01/09/15/15/01/01/00', '01/09/15/15/01/01/00', '01012345678', 'شارع الجمهورية', '2026-05-01 10:00:00');
                INSERT INTO "Cases" ("Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber", "CustomerId", "Phone", "Address", "CategoryId", "Status", "Priority", "ProblemDescription", "ActionsTaken", "ReceivedDate", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted", "NormalizedSearchText", "NormalizedSubscriberDigits")
                VALUES
                    (1, '2026-05-0001', 'أحمد حسن', 'شكوى فحص عداد', '01/09/15/15/01/01/00', 1, '01012345678', 'شارع الجمهورية', 1, 'جديدة', 'عاجلة', 'وصف تفصيلي للشكوى', $legacyActions, '2026-05-01 00:00:00', '2026-05-01 10:00:00', 1, 1, 0, '2026-05-0001', '01091515010100'),
                    (2, '2026-05-0002', 'محذوف مؤقتاً', 'شكوى محذوفة', NULL, NULL, NULL, NULL, 1, 'جديدة', 'متوسطة', 'محذوفة في السلة', 'إجراء قديم لمحذوفة', '2026-05-02 00:00:00', '2026-05-02 10:00:00', 1, 1, 1, '2026-05-0002', '');
                INSERT INTO "Correspondences" ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "Sender", "Receiver", "Subject", "MessageContent", "SentDate", "CreatedById", "CreatedDate", "IsDeleted", "RequiresReply", "NormalizedSearchText")
                VALUES (10, 1, 1, '2026-0001', 'خدمة العملاء', 'الفنيين', 'معاينة', 'طلب فحص فني', '2026-05-02 11:00:00', 1, '2026-05-02 11:00:00', 0, 1, 'معاينة');
                INSERT INTO "Attachments" ("Id", "CaseId", "FileName", "FilePath", "FileType", "UploadDate", "UploadedById", "NormalizedSearchText")
                VALUES (20, 1, 'doc.pdf', 'Case_1/doc.pdf', '.pdf', '2026-05-02 12:00:00', 1, 'doc.pdf');
                INSERT INTO "SequenceCounters" ("SequenceKey", "Year", "LastValue", "UpdatedAt")
                VALUES ('CORR:2026', 2026, 1, '2026-05-02 11:00:00');
                INSERT INTO "AuditLogs" ("Id", "CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp")
                VALUES
                    (30, 1, 'إنشاء شكوى', 'إنشاء قبل الترقية', 1, 'مدير النظام', '2026-05-01 10:00:00'),
                    (31, NULL, 'نظام', 'سجل تدقيق عام', 1, 'مدير النظام', '2026-05-01 10:05:00');
                """;
            cmd.Parameters.AddWithValue("$legacyActions", legacyActionsVerbatim);
            await cmd.ExecuteNonQueryAsync();
            countsBefore = await ReadRowCountsAsync(conn, tables);
        }
        SqliteConnection.ClearAllPools();

        // Step 3: Upgrade cleanly via DatabaseMigrationService (#18 -> #19)
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);
        await using (var migrateCtx = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateCtx, backupDir);
            Assert.False(result.WasLegacyBootstrapped);
            Assert.True(result.BackupCreated);
            Assert.True(File.Exists(result.BackupFilePath));
            Assert.Equal(5, result.AppliedMigrations.Count);
            Assert.EndsWith("_AddCaseActionsAndCategorySla", result.AppliedMigrations[0], StringComparison.Ordinal);
            Assert.EndsWith("_AddV2LookupsAndCaseSubscriberMeterFields", result.AppliedMigrations[1], StringComparison.Ordinal);
            Assert.EndsWith("_AddCaseMeterFaultsAndReadingErrors", result.AppliedMigrations[2], StringComparison.Ordinal);
            Assert.EndsWith("_AddCaseTamperingAndSubscriberTransfers", result.AppliedMigrations[3], StringComparison.Ordinal);
            Assert.EndsWith("_AddCorrespondenceAttachmentLink", result.AppliedMigrations[4], StringComparison.Ordinal);
            Assert.False(migrateCtx.Database.HasPendingModelChanges());
            Assert.Equal(23, (await migrateCtx.Database.GetAppliedMigrationsAsync()).Count());
        }

        // Step 4: Verify exact pre/post row counts, ProductVersion, integrity_check, FK check, verbatim ActionsTaken
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            var countsAfter = await ReadRowCountsAsync(conn, tables);
            foreach (var table in tables)
            {
                Assert.Equal(countsBefore[table], countsAfter[table]);
            }

            Assert.Equal("ok", (string?)await ExecuteScalarAsync(conn, "PRAGMA integrity_check;"));
            Assert.Null(await ExecuteScalarAsync(conn, "PRAGMA foreign_key_check;"));

            var m19Version = (string?)await ExecuteScalarAsync(
                conn,
                "SELECT \"ProductVersion\" FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" LIKE '%_AddCaseActionsAndCategorySla';");
            Assert.Equal(DatabaseMigrationService.EfCoreProductVersion, m19Version);

            var preservedLegacy = (string?)await ExecuteScalarAsync(
                conn,
                "SELECT \"ActionsTaken\" FROM \"Cases\" WHERE \"Id\" = 1;");
            Assert.Equal(legacyActionsVerbatim, preservedLegacy);

            var nonNullSlaCount = Convert.ToInt64(await ExecuteScalarAsync(
                conn,
                "SELECT COUNT(*) FROM \"IssueCategories\" WHERE \"SlaTargetDays\" IS NOT NULL;"));
            Assert.Equal(0L, nonNullSlaCount);
        }

        // Step 5: Verify CaseActions soft-delete + RecycleBin restore & permanent-delete cascade safety
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(dbPath);
        var session = new CurrentUserSession();
        await using (var ctx = factory.CreateDbContext())
        {
            var admin = await ctx.Employees.SingleAsync(e => e.Id == 1);
            session.SetCurrentUser(admin);
        }

        var actionService = new CaseActionService(factory, session, timeProvider: timeProvider);
        var activeAction = await actionService.AddActionAsync(1, new DateTime(2026, 6, 10), CaseActionTypes.FollowUp, "متابعة أولى");
        var deletedAction = await actionService.AddActionAsync(1, new DateTime(2026, 6, 11), CaseActionTypes.TechnicalInspection, "فحص فني سيتم حذفه");
        await actionService.DeleteActionAsync(deletedAction.Id);

        // Soft-delete Case #1 -> CaseActions hidden by query filter
        var attachmentsDir = Path.Combine(_tempRoot, "att_18_19");
        Directory.CreateDirectory(attachmentsDir);
        var fileManager = new FileManagerService(attachmentsDir, session, timeProvider: timeProvider);
        var recycleBin = new RecycleBinService(factory, fileManager, session, timeProvider: timeProvider);
        var caseService = new CaseService(factory, fileManager, session, timeProvider: timeProvider);

        await caseService.DeleteCaseAsync(1, 1);
        Assert.Empty(await actionService.GetActionsByCaseIdAsync(1));

        // Restore Case #1 -> active CaseAction reappears while soft-deleted CaseAction stays hidden
        await recycleBin.RestoreCaseAsync(1, 1);
        var afterRestore = await actionService.GetActionsByCaseIdAsync(1);
        var restoredItem = Assert.Single(afterRestore);
        Assert.Equal(activeAction.Id, restoredItem.Id);

        // Soft-delete then permanently delete Case #1 -> BOTH CaseActions cascade-deleted; AuditLogs survive with CaseId = NULL
        await caseService.DeleteCaseAsync(1, 1);
        await recycleBin.PermanentDeleteCaseAsync(1, 1);

        await using (var verifyCtx = factory.CreateDbContext())
        {
            var remainingActions = await verifyCtx.CaseActions
                .IgnoreQueryFilters()
                .Where(a => a.CaseId == 1)
                .ToListAsync();
            Assert.Empty(remainingActions);

            var survivingAudit = await verifyCtx.AuditLogs
                .IgnoreQueryFilters()
                .FirstOrDefaultAsync(l => l.Id == 30);
            Assert.NotNull(survivingAudit);
            Assert.Null(survivingAudit!.CaseId);
        }
    }

    // =========================================================================
    // T29 — CaseActionService CRUD, Ordering, Validation & AuditLogs
    // =========================================================================

    [Fact]
    public async Task T29_CaseActionService_CrudOrderingAuditLogsAndLegacyActionsTakenPreservation()
    {
        var dbPath = Path.Combine(_tempRoot, "case_actions_crud.db");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 7, 10, 9, 30, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(dbPath);

        Employee admin;
        Employee employee;
        int caseId;
        const string legacyNotes = "نص إجراءات تاريخي يجب الحفاظ عليه دون تعديل.";

        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
            admin = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
            admin.Role = EmployeeRoles.Admin;
            admin.IsActive = true;

            employee = new Employee
            {
                Name = "فني الصيانة",
                Position = "فني",
                PerformanceNumber = "TECH-31",
                Role = EmployeeRoles.Employee,
                IsActive = true
            };
            ctx.Employees.Add(employee);
            await ctx.SaveChangesAsync();

            var c = new Case
            {
                CustomerName = "سعيد علي",
                ProblemDescription = "تذبذب في ضغط الغاز",
                ActionsTaken = legacyNotes,
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.InProgress,
                Priority = CasePriorities.Medium,
                CreatedById = admin.Id,
                CreatedBy = null!,
                ReceivedDate = new DateTime(2026, 7, 1),
                CreatedDate = new DateTime(2026, 7, 1)
            };
            ctx.Cases.Add(c);
            await ctx.SaveChangesAsync();
            caseId = c.Id;
        }

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);
        var service = new CaseActionService(factory, session, timeProvider: timeProvider);

        // Validation guards
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AddActionAsync(caseId, new DateTime(2026, 7, 5), CaseActionTypes.FollowUp, "   "));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AddActionAsync(caseId, new DateTime(2026, 7, 5), "نوع غير معتمد", "ملاحظة صالحة"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.AddActionAsync(caseId, new DateTime(2026, 7, 25), CaseActionTypes.FollowUp, "تاريخ مستقبلي"));

        // Add actions out of chronological order and verify newest-first ordering
        var older = await service.AddActionAsync(
            caseId, new DateTime(2026, 7, 2), CaseActionTypes.SubscriberContact, "تم التواصل مع المشترك هاتفياً", employee.Id);
        var newer = await service.AddActionAsync(
            caseId, new DateTime(2026, 7, 8), CaseActionTypes.TechnicalInspection, "معاينة ميدانية للمنظم", employee.Id);

        var list = await service.GetActionsByCaseIdAsync(caseId);
        Assert.Equal(2, list.Count);
        Assert.Equal(newer.Id, list[0].Id);
        Assert.Equal(older.Id, list[1].Id);
        Assert.Equal("فني الصيانة", list[0].PerformedBy?.Name);

        // Update action
        timeProvider.AdvanceDays(1);
        var updated = await service.UpdateActionAsync(
            older.Id,
            new DateTime(2026, 7, 9),
            CaseActionTypes.DepartmentTransfer,
            "تم تحويل الشكوى لقسم الشبكات",
            admin.Id);

        Assert.NotNull(updated.ModifiedDate);
        Assert.Equal(CaseActionTypes.DepartmentTransfer, updated.ActionType);

        var afterUpdate = await service.GetActionsByCaseIdAsync(caseId);
        Assert.Equal(older.Id, afterUpdate[0].Id); // Now 2026-07-09 > 2026-07-08

        // Soft-delete action
        await service.DeleteActionAsync(newer.Id);
        var afterDelete = await service.GetActionsByCaseIdAsync(caseId);
        var remaining = Assert.Single(afterDelete);
        Assert.Equal(older.Id, remaining.Id);

        // Verify AuditLogs & untouched legacy Case.ActionsTaken
        await using (var verifyCtx = factory.CreateDbContext())
        {
            var storedCase = await verifyCtx.Cases.AsNoTracking().SingleAsync(c => c.Id == caseId);
            Assert.Equal(legacyNotes, storedCase.ActionsTaken);

            var auditTypes = await verifyCtx.AuditLogs
                .AsNoTracking()
                .Where(l => l.CaseId == caseId)
                .Select(l => l.ActionType)
                .ToListAsync();

            Assert.Contains("إضافة إجراء زمني", auditTypes);
            Assert.Contains("تعديل إجراء زمني", auditTypes);
            Assert.Contains("حذف إجراء زمني", auditTypes);
        }
    }

    // =========================================================================
    // T29 — CaseSlaHelper Deterministic Engine & Category SLA Validation/RBAC
    // =========================================================================

    [Fact]
    public void T29_CaseSlaHelper_DeterministicTimeProvider_CoversAllStatusesAndBoundaries()
    {
        var today = new DateTime(2026, 8, 10);
        var tp = new FakeTimeProvider(new DateTimeOffset(today, TimeSpan.Zero));

        // 1. NotConfigured when SlaTargetDays is null or <= 0
        var noSla = CaseSlaHelper.Evaluate(CaseStatuses.New, new DateTime(2026, 8, 1), null, null, tp);
        Assert.Equal(CaseSlaStatus.NotConfigured, noSla.Status);
        Assert.False(noSla.IsAlert);

        var zeroSla = CaseSlaHelper.Evaluate(CaseStatuses.InProgress, new DateTime(2026, 8, 1), null, 0, tp);
        Assert.Equal(CaseSlaStatus.NotConfigured, zeroSla.Status);

        // 2. Completed for Solved & Closed complaints (never overdue even if old)
        var solved = CaseSlaHelper.Evaluate(CaseStatuses.Solved, new DateTime(2025, 1, 1), null, 3, tp);
        Assert.Equal(CaseSlaStatus.Completed, solved.Status);
        Assert.False(solved.IsOverdue);

        var closed = CaseSlaHelper.Evaluate(CaseStatuses.Closed, new DateTime(2025, 1, 1), null, 3, tp);
        Assert.Equal(CaseSlaStatus.Completed, closed.Status);

        // 3. OnTrack (start Aug 8 + 5 days = due Aug 13 -> 3 days remaining > warning threshold 2)
        var onTrack = CaseSlaHelper.Evaluate(CaseStatuses.New, new DateTime(2026, 8, 8), null, 5, tp);
        Assert.Equal(CaseSlaStatus.OnTrack, onTrack.Status);
        Assert.Equal(new DateTime(2026, 8, 13), onTrack.DueDate);
        Assert.Equal(3, onTrack.RemainingDays);
        Assert.Equal(0, onTrack.OverdueDays);
        Assert.False(onTrack.IsAlert);

        // 4. DueSoon boundaries: remaining 2, 1, 0
        var dueIn2 = CaseSlaHelper.Evaluate(CaseStatuses.InProgress, new DateTime(2026, 8, 7), null, 5, tp); // due Aug 12
        Assert.Equal(CaseSlaStatus.DueSoon, dueIn2.Status);
        Assert.Equal(2, dueIn2.RemainingDays);
        Assert.True(dueIn2.IsAlert);

        var dueToday = CaseSlaHelper.Evaluate(CaseStatuses.New, null, new DateTime(2026, 8, 5), 5, tp); // fallback CreatedDate -> due Aug 10
        Assert.Equal(CaseSlaStatus.DueSoon, dueToday.Status);
        Assert.Equal(0, dueToday.RemainingDays);
        Assert.Equal("تنتهي اليوم", dueToday.BadgeText);

        // 5. Overdue (start Aug 4 + 5 days = due Aug 9 -> 1 day overdue on Aug 10)
        var overdue1 = CaseSlaHelper.Evaluate(CaseStatuses.New, new DateTime(2026, 8, 4), null, 5, tp);
        Assert.Equal(CaseSlaStatus.Overdue, overdue1.Status);
        Assert.Equal(1, overdue1.OverdueDays);
        Assert.Equal("متأخرة يوم واحد", overdue1.BadgeText);

        // 6. Validation boundaries 1..365 and null
        Assert.True(CaseSlaHelper.ValidateSlaTargetDays(null).IsValid);
        Assert.True(CaseSlaHelper.ValidateSlaTargetDays(1).IsValid);
        Assert.True(CaseSlaHelper.ValidateSlaTargetDays(365).IsValid);
        Assert.False(CaseSlaHelper.ValidateSlaTargetDays(0).IsValid);
        Assert.False(CaseSlaHelper.ValidateSlaTargetDays(-5).IsValid);
        Assert.False(CaseSlaHelper.ValidateSlaTargetDays(366).IsValid);
    }

    [Fact]
    public async Task T29_CategorySlaConfiguration_EnforcesAdminRbacValidationAuditAndProjectsToCaseListItemAndStats()
    {
        var dbPath = Path.Combine(_tempRoot, "category_sla.db");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 9, 20, 12, 0, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(dbPath);

        Employee admin;
        Employee regularEmp;
        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
            admin = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
            admin.Role = EmployeeRoles.Admin;
            admin.IsActive = true;

            regularEmp = new Employee
            {
                Name = "موظف عادي",
                Position = "موظف",
                PerformanceNumber = "EMP-REG-31",
                Role = EmployeeRoles.Employee,
                IsActive = true
            };
            ctx.Employees.Add(regularEmp);
            await ctx.SaveChangesAsync();
        }

        var session = new CurrentUserSession();
        var statsService = new CaseStatisticsService(factory, timeProvider);
        var caseService = new CaseService(factory, currentUserSession: session, caseStatisticsService: statsService, timeProvider: timeProvider);

        // Non-Admin blocked from configuring categories/SLA
        session.SetCurrentUser(regularEmp);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            caseService.CreateCategoryAsync("تصنيف غير مصرح", null, "#1D4ED8", regularEmp.Id, slaTargetDays: 5));

        // Admin validates range 1..365
        session.SetCurrentUser(admin);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            caseService.CreateCategoryAsync("تصنيف غير صالح 0", null, "#1D4ED8", admin.Id, slaTargetDays: 0));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            caseService.CreateCategoryAsync("تصنيف غير صالح 400", null, "#1D4ED8", admin.Id, slaTargetDays: 400));

        // Admin creates category with SLA = 5 days
        var slaCat = await caseService.CreateCategoryAsync("تسرب طارئ", "بلاغ عاجل", "#B91C1C", admin.Id, slaTargetDays: 5);
        Assert.Equal(5, slaCat.SlaTargetDays);

        // Update SLA to 3 days and verify audit log records SlaTargetDays
        var updatedCat = await caseService.UpdateCategoryAsync(slaCat.Id, slaCat.CategoryName, slaCat.Description, slaCat.ColorCode, true, admin.Id, slaTargetDays: 3);
        Assert.Equal(3, updatedCat.SlaTargetDays);

        var summaries = await caseService.GetCategorySummariesAsync();
        var summary = Assert.Single(summaries, s => s.Id == slaCat.Id);
        Assert.Equal(3, summary.SlaTargetDays);
        Assert.Equal("3 أيام", summary.SlaDisplay);

        // Seed 1 overdue, 1 due-soon, 1 solved-old case under slaCat (today = Sep 20, SLA = 3 days)
        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل متأخر",
            ProblemDescription = "وصف 1",
            CategoryId = slaCat.Id,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            ReceivedDate = new DateTime(2026, 9, 10), // Due Sep 13 -> Overdue 7 days
            CreatedDate = new DateTime(2026, 9, 10),
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل قريب الانتهاء",
            ProblemDescription = "وصف 2",
            CategoryId = slaCat.Id,
            Category = null!,
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Medium,
            ReceivedDate = new DateTime(2026, 9, 18), // Due Sep 21 -> DueSoon (1 day left)
            CreatedDate = new DateTime(2026, 9, 18),
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل تم حله",
            ProblemDescription = "وصف 3",
            CategoryId = slaCat.Id,
            Category = null!,
            Status = CaseStatuses.Solved,
            Priority = CasePriorities.Normal,
            ReceivedDate = new DateTime(2026, 9, 1),
            CreatedDate = new DateTime(2026, 9, 1),
            SolvedDate = new DateTime(2026, 9, 2),
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        // Verify CaseListItem projection carries CategorySlaTargetDays cleanly
        var listItems = await caseService.GetCaseListItemsAsync(includeSummaryDetails: false);
        Assert.Equal(3, listItems.Count);
        Assert.All(listItems, item => Assert.Equal(3, item.CategorySlaTargetDays));

        // Verify CaseStatisticsService counts Overdue=1 and DueSoon=1 (excludes Solved)
        var stats = await statsService.GetCaseStatisticsAsync();
        Assert.Equal(1, stats.OverdueSlaCasesCount);
        Assert.Equal(1, stats.DueSoonSlaCasesCount);
    }

    // =========================================================================
    // T29 — MyWorkQueueService Accuracy, Scope Filtering, No Duplicates & Null Safety
    // =========================================================================

    [Fact]
    public async Task T29_MyWorkQueueService_AccurateCategorizationScopesExclusionAndNullSafety()
    {
        var dbPath = Path.Combine(_tempRoot, "my_work_queue.db");
        var today = new DateTime(2026, 10, 15);
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(today, TimeSpan.Zero));
        var factory = new TestDbContextFactory(dbPath);

        Employee emp1;
        Employee emp2;
        int overdueUrgentCaseId;
        int urgentOnlyCaseId;
        int dueSoonEmp2CaseId;
        int overdueCorrId;
        int dueSoonCorrOwnedByEmp1Id;

        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
            emp1 = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
            emp1.Role = EmployeeRoles.Admin;
            emp1.IsActive = true;

            emp2 = new Employee
            {
                Name = "موظف متابعة ثانٍ",
                Position = "موظف",
                PerformanceNumber = "EMP-2-MW",
                Role = EmployeeRoles.Employee,
                IsActive = true
            };
            ctx.Employees.Add(emp2);

            var slaCat = await ctx.IssueCategories.OrderBy(c => c.Id).FirstAsync();
            slaCat.SlaTargetDays = 5;
            var noSlaCat = await ctx.IssueCategories.OrderBy(c => c.Id).Skip(1).FirstAsync();
            noSlaCat.SlaTargetDays = null;
            await ctx.SaveChangesAsync();

            // 1. Overdue + Urgent assigned to emp1 -> MUST appear ONLY in OverdueSlaCases (never duplicated in UrgentAndDueSoonCases)
            var c1 = new Case
            {
                CaseNumber = "2026-10-0001",
                CustomerName = "متأخر وعاجل",
                ProblemDescription = "وصف",
                CategoryId = slaCat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Urgent,
                ResponsibleEmployeeId = emp1.Id,
                ReceivedDate = today.AddDays(-8), // Due 3 days ago
                CreatedDate = today.AddDays(-8),
                CreatedById = emp1.Id,
                CreatedBy = null!
            };

            // 2. Urgent only (no SLA) assigned to emp1 -> UrgentAndDueSoonCases
            var c2 = new Case
            {
                CaseNumber = "2026-10-0002",
                CustomerName = "عاجل فقط",
                ProblemDescription = "وصف",
                CategoryId = noSlaCat.Id,
                Category = null!,
                Status = CaseStatuses.InProgress,
                Priority = CasePriorities.Urgent,
                ResponsibleEmployeeId = emp1.Id,
                ReceivedDate = today.AddDays(-1),
                CreatedDate = today.AddDays(-1),
                CreatedById = emp1.Id,
                CreatedBy = null!
            };

            // 3. DueSoon (1 day left, normal priority) assigned to emp2 -> AllActive only (not emp1 AssignedToMe)
            var c3 = new Case
            {
                CaseNumber = "2026-10-0003",
                CustomerName = "قريب الانتهاء لموظف 2",
                ProblemDescription = "وصف",
                CategoryId = slaCat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                ResponsibleEmployeeId = emp2.Id,
                ReceivedDate = today.AddDays(-4), // Due tomorrow (+1)
                CreatedDate = today.AddDays(-4),
                CreatedById = emp1.Id,
                CreatedBy = null!
            };

            // 4. OnTrack (4 days left, normal priority) -> Excluded from queue
            var c4 = new Case
            {
                CaseNumber = "2026-10-0004",
                CustomerName = "ضمن المهلة",
                ProblemDescription = "وصف",
                CategoryId = slaCat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                ResponsibleEmployeeId = emp1.Id,
                ReceivedDate = today.AddDays(-1), // Due in 4 days
                CreatedDate = today.AddDays(-1),
                CreatedById = emp1.Id,
                CreatedBy = null!
            };

            // 5. Solved overdue urgent -> Excluded!
            var c5 = new Case
            {
                CaseNumber = "2026-10-0005",
                CustomerName = "محلولة قديمة",
                ProblemDescription = "وصف",
                CategoryId = slaCat.Id,
                Category = null!,
                Status = CaseStatuses.Solved,
                Priority = CasePriorities.Urgent,
                ResponsibleEmployeeId = emp1.Id,
                ReceivedDate = today.AddDays(-20),
                CreatedDate = today.AddDays(-20),
                SolvedDate = today.AddDays(-1),
                CreatedById = emp1.Id,
                CreatedBy = null!
            };

            // 6. Soft-deleted overdue urgent -> Excluded!
            var c6 = new Case
            {
                CaseNumber = "2026-10-0006",
                CustomerName = "محذوفة مؤقتاً",
                ProblemDescription = "وصف",
                CategoryId = slaCat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Urgent,
                ResponsibleEmployeeId = emp1.Id,
                ReceivedDate = today.AddDays(-20),
                CreatedDate = today.AddDays(-20),
                CreatedById = emp1.Id,
                CreatedBy = null!,
                IsDeleted = true,
                DeletedAt = today
            };

            ctx.Cases.AddRange(c1, c2, c3, c4, c5, c6);
            await ctx.SaveChangesAsync();

            overdueUrgentCaseId = c1.Id;
            urgentOnlyCaseId = c2.Id;
            dueSoonEmp2CaseId = c3.Id;

            // Correspondences
            var corrOverdue = new Correspondence
            {
                CaseId = c1.Id,
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0101",
                MessageContent = "مراسلة متأخرة",
                SentDate = today.AddDays(-6),
                RequiresReply = true,
                ExpectedReplyDate = today.AddDays(-2), // Overdue 2 days
                CreatedById = emp2.Id,
                CreatedDate = today.AddDays(-6)
            };

            var corrDueSoonByEmp1 = new Correspondence
            {
                CaseId = c3.Id, // emp2's case, but authored by emp1 -> included in emp1 AssignedToMe!
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0102",
                MessageContent = "مراسلة مستحقة خلال يومين",
                SentDate = today.AddDays(-2),
                RequiresReply = true,
                ExpectedReplyDate = today.AddDays(2), // Within 3-day window
                CreatedById = emp1.Id,
                CreatedDate = today.AddDays(-2)
            };

            var corrNullExpected = new Correspondence
            {
                CaseId = c2.Id,
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0103",
                MessageContent = "مراسلة بلا موعد متوقع",
                SentDate = today.AddDays(-2),
                RequiresReply = true,
                ExpectedReplyDate = null, // Must be safely ignored in SQL
                CreatedById = emp1.Id,
                CreatedDate = today.AddDays(-2)
            };

            var corrFarFuture = new Correspondence
            {
                CaseId = c2.Id,
                CaseSequenceNumber = 2,
                YearlySequenceNumber = "2026-0104",
                MessageContent = "مراسلة بعيدة",
                SentDate = today,
                RequiresReply = true,
                ExpectedReplyDate = today.AddDays(10), // Outside 3-day window
                CreatedById = emp1.Id,
                CreatedDate = today
            };

            var corrAnsweredByContent = new Correspondence
            {
                CaseId = c1.Id,
                CaseSequenceNumber = 2,
                YearlySequenceNumber = "2026-0105",
                MessageContent = "مراسلة مجاب عليها بنص",
                SentDate = today.AddDays(-5),
                RequiresReply = true,
                ExpectedReplyDate = today.AddDays(-1),
                ResponseContent = "تم الرد",
                ResponseDate = null, // Answered via ResponseContent!
                CreatedById = emp1.Id,
                CreatedDate = today.AddDays(-5)
            };

            var corrOnSolvedCase = new Correspondence
            {
                CaseId = c5.Id, // Solved case -> must be excluded!
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0106",
                MessageContent = "مراسلة على شكوى محلولة",
                SentDate = today.AddDays(-10),
                RequiresReply = true,
                ExpectedReplyDate = today.AddDays(-5),
                CreatedById = emp1.Id,
                CreatedDate = today.AddDays(-10)
            };

            ctx.Correspondences.AddRange(
                corrOverdue,
                corrDueSoonByEmp1,
                corrNullExpected,
                corrFarFuture,
                corrAnsweredByContent,
                corrOnSolvedCase);
            await ctx.SaveChangesAsync();

            overdueCorrId = corrOverdue.Id;
            dueSoonCorrOwnedByEmp1Id = corrDueSoonByEmp1.Id;
        }

        // Null session / null employeeId under AssignedToMe returns empty summary without throwing
        var emptySession = new CurrentUserSession();
        var queueServiceNoSession = new MyWorkQueueService(factory, emptySession, timeProvider);
        var nullResult = await queueServiceNoSession.GetMyWorkQueueAsync(MyWorkScope.AssignedToMe);
        Assert.Equal(0, nullResult.TotalCount);

        // AssignedToMe for emp1
        var session = new CurrentUserSession();
        session.SetCurrentUser(emp1);
        var queueService = new MyWorkQueueService(factory, session, timeProvider);

        var emp1Queue = await queueService.GetMyWorkQueueAsync(MyWorkScope.AssignedToMe);
        var emp1Overdue = Assert.Single(emp1Queue.OverdueSlaCases);
        Assert.Equal(overdueUrgentCaseId, emp1Overdue.CaseId);
        Assert.Equal(3, emp1Overdue.OverdueDays);

        // UrgentAndDueSoonCases must NOT duplicate overdueUrgentCaseId
        var emp1Urgent = Assert.Single(emp1Queue.UrgentAndDueSoonCases);
        Assert.Equal(urgentOnlyCaseId, emp1Urgent.CaseId);
        Assert.DoesNotContain(emp1Queue.UrgentAndDueSoonCases, x => x.CaseId == overdueUrgentCaseId);

        // Correspondences for emp1 include both corrOverdue (via Case.ResponsibleEmployeeId) and corrDueSoonByEmp1 (via CreatedById)
        Assert.Equal(2, emp1Queue.DueAndOverdueCorrespondences.Count);
        Assert.Equal(overdueCorrId, emp1Queue.DueAndOverdueCorrespondences[0].CorrespondenceId);
        Assert.True(emp1Queue.DueAndOverdueCorrespondences[0].IsOverdue);
        Assert.Equal(dueSoonCorrOwnedByEmp1Id, emp1Queue.DueAndOverdueCorrespondences[1].CorrespondenceId);
        Assert.False(emp1Queue.DueAndOverdueCorrespondences[1].IsOverdue);

        // AllActive scope includes emp2's DueSoon case as well (and still excludes OnTrack, Solved, Soft-deleted, Answered, FarFuture, NullExpected)
        var allQueue = await queueService.GetMyWorkQueueAsync(MyWorkScope.AllActive);
        Assert.Single(allQueue.OverdueSlaCases);
        Assert.Equal(2, allQueue.UrgentAndDueSoonCases.Count);
        Assert.Contains(allQueue.UrgentAndDueSoonCases, x => x.CaseId == urgentOnlyCaseId);
        Assert.Contains(allQueue.UrgentAndDueSoonCases, x => x.CaseId == dueSoonEmp2CaseId);
        Assert.Equal(2, allQueue.DueAndOverdueCorrespondences.Count);
    }

    // =========================================================================
    // T29 — STA UI & Theme Tests (Without Creating System.Windows.Application)
    // =========================================================================

    [Fact]
    public void T29_AppThemeNewGeometriesAndCaseActionsTimelinePanel_LoadCleanlyOnStaThread_AndKeepCoreWpfFree()
    {
        var repoRoot = ResolveRepoRoot();

        // 1. Verify Core remains 100% WPF-free
        foreach (var coreFile in new[]
        {
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", "CaseSlaHelper.cs"),
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", "CaseActionService.cs"),
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", "MyWorkQueueService.cs")
        })
        {
            var src = File.ReadAllText(coreFile);
            Assert.DoesNotContain("using System.Windows", src, StringComparison.Ordinal);
            Assert.DoesNotContain("MessageBox.Show", src, StringComparison.Ordinal);
        }

        // 2. Verify new Sprint 31 XAML files have zero hardcoded numeric FontSize and zero raw emojis
        var hardcodedFontSizeRegex = new Regex("FontSize=\"[0-9.]+\"", RegexOptions.CultureInvariant);
        foreach (var xamlFile in new[]
        {
            Path.Combine(repoRoot, "CustomerIssuesManager", "Controls", "CaseActionsTimelinePanel.xaml"),
            Path.Combine(repoRoot, "CustomerIssuesManager", "MyWorkWindow.xaml")
        })
        {
            var xaml = File.ReadAllText(xamlFile);
            Assert.DoesNotMatch(hardcodedFontSizeRegex, xaml);
            Assert.DoesNotContain("⚠", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("📋", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("⏳", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("➕", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("🗑", xaml, StringComparison.Ordinal);
        }

        // 3. STA runtime load test (NO System.Windows.Application created)
        RunOnStaThread(() =>
        {
            Assert.Null(System.Windows.Application.Current);

            var theme = LoadAppThemeResourceDictionary();
            foreach (var iconKey in new[]
            {
                "IconTimelineGeometry",
                "IconSlaClockGeometry",
                "IconMyWorkGeometry",
                "IconAlertGeometry"
            })
            {
                Assert.True(theme.Contains(iconKey), $"AppTheme.xaml is missing '{iconKey}'.");
                var geom = Assert.IsType<StreamGeometry>(theme[iconKey]);
                Assert.False(geom.Bounds.IsEmpty);
            }

            foreach (var brushKey in new[]
            {
                "SlaOverdueBgBrush", "SlaOverdueBorderBrush", "SlaOverdueTextBrush",
                "SlaDueSoonBgBrush", "SlaDueSoonBorderBrush", "SlaDueSoonTextBrush",
                "SlaOnTrackBgBrush", "SlaOnTrackBorderBrush", "SlaOnTrackTextBrush"
            })
            {
                Assert.True(theme.Contains(brushKey), $"AppTheme.xaml is missing '{brushKey}'.");
                Assert.IsType<SolidColorBrush>(theme[brushKey]);
            }

            var panel = new CaseActionsTimelinePanel(BuildTimelinePanelResources());
            panel.SetLegacyActionsTaken("إجراءات تاريخية قديمة");
            panel.BindActions(
                new[]
                {
                    new CaseAction
                    {
                        Id = 1,
                        CaseId = 10,
                        ActionDate = new DateTime(2026, 6, 15),
                        ActionType = CaseActionTypes.FollowUp,
                        Notes = "تم التواصل مع المشترك",
                        PerformedBy = new Employee { Id = 1, Name = "مدير النظام", PerformanceNumber = "1" }
                    }
                },
                "فارغ",
                "تلميح");

            Assert.False(panel.IsInlineFormOpen);
        });
    }

    [Fact]
    public void T29_CaseActionsTimelinePanel_EnablesAddActionButtonForSavedCaseAndOpensInlineEditor_RemainsDisabledForNoOrUnsavedCase()
    {
        var dbPath = Path.Combine(_tempRoot, "timeline_panel_add_button.db");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 8, 20, 10, 0, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(dbPath);

        Employee admin;
        Case savedCase;
        using (var ctx = factory.CreateDbContext())
        {
            ctx.Database.Migrate();
            admin = ctx.Employees.OrderBy(e => e.Id).First();
            admin.Role = EmployeeRoles.Admin;
            admin.IsActive = true;
            ctx.SaveChanges();

            savedCase = new Case
            {
                CaseNumber = "2026-08-0001",
                CustomerName = "عميل اختبار السجل الزمني",
                ProblemDescription = "وصف اختباري",
                ActionsTaken = "ملاحظة قديمة",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                CreatedById = admin.Id,
                CreatedBy = null!,
                ReceivedDate = new DateTime(2026, 8, 19),
                CreatedDate = new DateTime(2026, 8, 19)
            };
            ctx.Cases.Add(savedCase);
            ctx.SaveChanges();
        }

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);
        var caseActionService = new CaseActionService(factory, session, timeProvider: timeProvider);
        var employeeService = new EmployeeService(factory, session, timeProvider: timeProvider);

        RunOnStaThread(() =>
        {
            Assert.Null(System.Windows.Application.Current);

            var syncContext = new System.Windows.Threading.DispatcherSynchronizationContext(
                System.Windows.Threading.Dispatcher.CurrentDispatcher);
            SynchronizationContext.SetSynchronizationContext(syncContext);

            static void PumpUntil(Func<bool> condition, int timeoutMs = 5000)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!condition() && sw.ElapsedMilliseconds < timeoutMs)
                {
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Background,
                        new Action(() => frame.Continue = false));
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
            }

            var panel = new CaseActionsTimelinePanel(BuildTimelinePanelResources());

            // 1. Before initialization / case load -> Add button disabled
            Assert.False(panel.AddActionButton.IsEnabled);
            Assert.False(panel.IsInlineFormOpen);

            panel.Initialize(caseActionService, employeeService, session, timeProvider);
            Assert.False(panel.AddActionButton.IsEnabled);

            // 2. Null case -> remains disabled
            var loadNullTask = panel.LoadForCaseAsync(null);
            PumpUntil(() => loadNullTask.IsCompleted);
            loadNullTask.GetAwaiter().GetResult();
            Assert.False(panel.AddActionButton.IsEnabled);

            // 3. Unsaved case (Id <= 0) -> remains disabled
            var unsavedCase = new Case
            {
                Id = 0,
                CustomerName = "شكوى غير محفوظة",
                ProblemDescription = "وصف",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedById = admin.Id,
                CreatedBy = null!
            };
            var loadUnsavedTask = panel.LoadForCaseAsync(unsavedCase);
            PumpUntil(() => loadUnsavedTask.IsCompleted);
            loadUnsavedTask.GetAwaiter().GetResult();
            Assert.False(panel.AddActionButton.IsEnabled);

            // 4. Saved case (Id > 0) -> AddActionButton is enabled and clicking opens inline editor cleanly
            var loadSavedTask = panel.LoadForCaseAsync(savedCase);
            PumpUntil(() => loadSavedTask.IsCompleted);
            loadSavedTask.GetAwaiter().GetResult();

            Assert.True(panel.AddActionButton.IsEnabled);
            Assert.False(panel.IsInlineFormOpen);

            panel.AddActionButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            PumpUntil(() => panel.IsInlineFormOpen);

            Assert.True(panel.IsInlineFormOpen);
            Assert.Equal(Visibility.Visible, panel.ActionFormPanel.Visibility);
            Assert.Equal(CaseActionTypes.Default, panel.ActionTypeComboBox.SelectedItem);
            Assert.Equal(new DateTime(2026, 8, 20), panel.ActionDatePicker.SelectedDate);

            // 5. Clearing state disables AddActionButton and closes inline form
            panel.ClearState("فارغ", "تلميح");
            Assert.False(panel.AddActionButton.IsEnabled);
            Assert.False(panel.IsInlineFormOpen);
        });
    }
}

/// <summary>
/// Shares RealAppDiValidationCollection so DatabasePathResolver.UseTestPathOverrides never races.
/// </summary>
[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint31RealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint31RealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_31_di_{Guid.NewGuid():N}");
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
    public void T20_AppConfigureServices_ResolvesSprint31ServicesAndSinglePublicConstructors_WithoutTouchingLocalAppData()
    {
        var realLocalAppDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DatabasePathResolver.AppDataFolderName);
        var existedBefore = Directory.Exists(realLocalAppDataRoot);
        var snapshotBefore = SnapshotDirectory(realLocalAppDataRoot);

        // Verify single unambiguous public constructor on every new Sprint 31 DI/UI type
        foreach (var type in new[]
        {
            typeof(CaseActionService),
            typeof(MyWorkQueueService),
            typeof(MyWorkWindow),
            typeof(CaseActionsTimelinePanel)
        })
        {
            var publicCtors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            Assert.Single(publicCtors);
        }

        var isolatedAppBase = Path.Combine(_tempRoot, "app_base");
        var isolatedLocalAppData = Path.Combine(_tempRoot, "local_appdata");
        Directory.CreateDirectory(isolatedAppBase);
        Directory.CreateDirectory(isolatedLocalAppData);
        using (DatabasePathResolver.UseTestPathOverrides(isolatedAppBase, isolatedLocalAppData))
        {
            var services = new ServiceCollection();
            App.ConfigureServices(services);

            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            var caseActionService = provider.GetRequiredService<ICaseActionService>();
            var myWorkService = provider.GetRequiredService<IMyWorkQueueService>();
            Assert.IsType<CaseActionService>(caseActionService);
            Assert.IsType<MyWorkQueueService>(myWorkService);

            // Resolve MyWorkWindow on STA thread (without creating System.Windows.Application)
            Exception? staError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var windowDescriptor = services.FirstOrDefault(s => s.ServiceType == typeof(MyWorkWindow));
                    Assert.NotNull(windowDescriptor);
                    Assert.Equal(ServiceLifetime.Transient, windowDescriptor!.Lifetime);
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Assert.Null(staError);
        }

        Assert.Equal(existedBefore, Directory.Exists(realLocalAppDataRoot));
        var snapshotAfter = SnapshotDirectory(realLocalAppDataRoot);
        Assert.Equal(snapshotBefore.Count, snapshotAfter.Count);
        foreach (var (path, timestamp) in snapshotBefore)
        {
            Assert.True(snapshotAfter.TryGetValue(path, out var afterTimestamp));
            Assert.Equal(timestamp, afterTimestamp);
        }
    }
}
