using CustomerIssuesManager;
using CustomerIssuesManager.Controls;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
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
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint37V2TamperingAndTransferTests : IDisposable
{
    private const string Migration21Id = "20270101113930_AddCaseMeterFaultsAndReadingErrors";
    private const string Migration22Id = "20270101120342_AddCaseTamperingAndSubscriberTransfers";
    private const string Migration23Id = "20270102153347_AddCorrespondenceAttachmentLink";

    private readonly string _tempRoot;

    public Sprint37V2TamperingAndTransferTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint37_{Guid.NewGuid():N}");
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

    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly string _connectionString;

        public TestDbContextFactory(string dbPath)
        {
            _connectionString = DatabasePathResolver.BuildConnectionString(dbPath);
        }

        public AppDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connectionString)
                .Options;
            return new AppDbContext(options);
        }
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset now) => _now = now;

        public void SetNow(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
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

        throw new DirectoryNotFoundException("Could not locate CustomerIssuesManager.sln.");
    }

    private async Task<(TestDbContextFactory Factory, string DbPath, Employee Admin, IssueCategory Category)> SeedMigratedDatabaseAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var backupDir = Path.Combine(_tempRoot, $"backups_{name}");
        Directory.CreateDirectory(backupDir);

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);
        await using (var ctx = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(ctx, backupDir);
        }

        var factory = new TestDbContextFactory(dbPath);
        await using var verifyCtx = factory.CreateDbContext();
        var admin = await verifyCtx.Employees.SingleAsync(e => e.Id == 1);
        admin.Role = EmployeeRoles.Admin;
        admin.IsActive = true;
        await verifyCtx.SaveChangesAsync();

        var category = await verifyCtx.IssueCategories.OrderBy(c => c.Id).FirstAsync();
        return (factory, dbPath, admin, category);
    }

    private static async Task<Case> CreateSampleCaseAsync(
        CaseService caseService,
        int categoryId,
        int adminId,
        string customerName,
        string subscriberNumber,
        string? phone = "01001234567",
        string? address = "عنوان تجريبي")
    {
        return await caseService.CreateCaseAsync(new Case
        {
            CustomerName = customerName,
            SubscriberNumber = subscriberNumber,
            Phone = phone,
            Address = address,
            Title = $"شكوى اختبار — {customerName}",
            CategoryId = categoryId,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Default,
            ReceivedDate = new DateTime(2026, 6, 1),
            CreatedById = adminId,
            CreatedBy = null!
        }, adminId);
    }

    private static async Task<object?> ExecuteScalarAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task<Dictionary<string, long>> ReadRowCountsAsync(SqliteConnection conn, IEnumerable<string> tables)
    {
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            counts[table] = Convert.ToInt64(await ExecuteScalarAsync(conn, $"SELECT COUNT(*) FROM \"{table}\";"));
        }
        return counts;
    }

    #region 1. Migration #22 & Recycle Bin Cascade (T19)

    [Fact]
    public async Task T19_UpgradeFromMigration21ToMigration22_PreservesDataWithZeroPendingChanges()
    {
        var dbPath = Path.Combine(_tempRoot, "upgrade_21_to_22.db");
        var backupDir = Path.Combine(_tempRoot, "backups_21_to_22");
        Directory.CreateDirectory(backupDir);

        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration21Id);
            var appliedBefore = (await setupCtx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(21, appliedBefore.Count);
            Assert.Equal(Migration21Id, appliedBefore[^1]);
        }
        SqliteConnection.ClearAllPools();

        var preExistingTables = new[]
        {
            "Employees", "IssueCategories", "BusinessActivities", "MeterCodes",
            "MeterFaultTypes", "TamperingTypes", "Customers", "Cases",
            "CaseMeterFaults", "CaseMeterReadingErrors"
        };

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
                INSERT INTO "TamperingTypes" ("Id", "Name", "IsActive", "CreatedDate")
                VALUES (1, 'فك برشام العداد', 1, '2026-06-01 09:00:00');

                INSERT INTO "Cases"
                    ("Id", "CaseNumber", "CustomerName", "SubscriberNumber", "CategoryId", "Status", "Priority",
                     "CreatedDate", "CreatedById", "RowVersion", "IsDeleted")
                VALUES
                    (1, '2026-06-0001', 'مواطن ترقية 21 إلى 22', '01/09/15/15/01/01/00', 1, 'جديدة', 'متوسطة',
                     '2026-06-01 09:00:00', 1, 1, 0);
                """;
            await cmd.ExecuteNonQueryAsync();
            countsBefore = await ReadRowCountsAsync(conn, preExistingTables);
        }
        SqliteConnection.ClearAllPools();

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);
        await using (var migrateCtx = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateCtx, backupDir);
            Assert.False(result.WasLegacyBootstrapped);
            Assert.True(result.BackupCreated);
            Assert.True(File.Exists(result.BackupFilePath));
            Assert.Equal(new[] { Migration22Id, Migration23Id }, result.AppliedMigrations);
            Assert.Equal(23, (await migrateCtx.Database.GetAppliedMigrationsAsync()).Count());
            Assert.False(migrateCtx.Database.HasPendingModelChanges());
        }
        SqliteConnection.ClearAllPools();

        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            Assert.Equal("ok", (string?)await ExecuteScalarAsync(conn, "PRAGMA integrity_check;"));
            Assert.Null(await ExecuteScalarAsync(conn, "PRAGMA foreign_key_check;"));

            var countsAfter = await ReadRowCountsAsync(conn, preExistingTables);
            foreach (var table in preExistingTables)
            {
                Assert.Equal(countsBefore[table], countsAfter[table]);
            }

            Assert.Equal(
                DatabaseMigrationService.EfCoreProductVersion,
                (string?)await ExecuteScalarAsync(conn, $"SELECT \"ProductVersion\" FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '{Migration22Id}';"));

            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"CaseMeterTamperings\";")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"CaseSubscriberTransfers\";")));
        }
    }

    [Fact]
    public async Task T19_RecycleBin_SoftDeleteHides_RestoreRestores_PermanentDeleteCascadesTamperingAndTransfer()
    {
        var (factory, dbPath, admin, category) = await SeedMigratedDatabaseAsync("recycle_bin_tampering_transfer");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 8, 20, 10, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsBasePath: Path.Combine(_tempRoot, "Attachments_rb"));
        var caseService = new CaseService(factory, fileManager, session, timeProvider: timeProvider);
        var recycleBinService = new RecycleBinService(factory, fileManager, session, timeProvider: timeProvider);
        var lookupService = new LookupManagementService(factory, session, timeProvider: timeProvider);
        var techService = new CaseTechnicalDetailsService(factory, session, timeProvider);

        var tamperingType = await lookupService.CreateAsync(LookupEntityKind.TamperingType, "تلاعب بالوصلات", admin.Id);
        var createdCase = await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "أحمد سلة المحذوفات", "01/09/15/15/01/01/00");

        await techService.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
        {
            CaseId = createdCase.Id,
            TamperingTypeId = tamperingType.Id,
            DetectedDate = new DateTime(2026, 8, 10),
            Details = "ضبط عبث بالعداد أثناء المعاينة الميدانية"
        }, admin.Id);

        await techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
        {
            CaseId = createdCase.Id,
            SubscriberNumber = "01/09/15/15/01/01/00",
            PreviousCustomerName = "أحمد سلة المحذوفات",
            NewCustomerName = "خالد المشترك الجديد",
            TransferDate = new DateTime(2026, 8, 12),
            Notes = "نقل مشترك معلق للمراجعة"
        }, admin.Id);

        // Soft-delete hides both tampering and transfer (including from history & latest queries)
        await caseService.DeleteCaseAsync(createdCase.Id, admin.Id);

        Assert.Null(await techService.GetTamperingForCaseAsync(createdCase.Id));
        Assert.Null(await techService.GetTransferForCaseAsync(createdCase.Id));
        Assert.Empty(await techService.GetTransferHistoryBySubscriberNumberAsync("01/09/15/15/01/01/00"));
        Assert.Null(await techService.GetLatestTransferForSubscriberAsync("01/09/15/15/01/01/00"));

        // Restore brings both records back intact
        await recycleBinService.RestoreCaseAsync(createdCase.Id, admin.Id);

        var restoredTampering = await techService.GetTamperingForCaseAsync(createdCase.Id);
        Assert.NotNull(restoredTampering);
        Assert.Equal(tamperingType.Id, restoredTampering.TamperingTypeId);
        Assert.Equal("ضبط عبث بالعداد أثناء المعاينة الميدانية", restoredTampering.Details);

        var restoredTransfer = await techService.GetTransferForCaseAsync(createdCase.Id);
        Assert.NotNull(restoredTransfer);
        Assert.Equal("خالد المشترك الجديد", restoredTransfer.NewCustomerName);

        var restoredHistory = await techService.GetTransferHistoryBySubscriberNumberAsync("01/09/15/15/01/01/00");
        Assert.Single(restoredHistory);
        var restoredLatest = await techService.GetLatestTransferForSubscriberAsync("01/09/15/15/01/01/00");
        Assert.NotNull(restoredLatest);
        Assert.Equal("خالد المشترك الجديد", restoredLatest.NewCustomerName);

        // Permanent delete cascades both child tables cleanly with zero orphaned rows
        await caseService.DeleteCaseAsync(createdCase.Id, admin.Id);
        await recycleBinService.PermanentDeleteCaseAsync(createdCase.Id, admin.Id);

        await using var checkCtx = CreateContext(dbPath);
        Assert.Equal(0, await checkCtx.CaseMeterTamperings.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await checkCtx.CaseSubscriberTransfers.IgnoreQueryFilters().CountAsync());
    }

    #endregion

    #region 2. Meter Tampering Service, Deactivated Lookup Rule, UsageCount & Audit

    [Fact]
    public async Task MeterTampering_Upsert_Validation_DeactivatedTypeRule_UsageCount_Delete_AndAudit()
    {
        var (factory, dbPath, admin, category) = await SeedMigratedDatabaseAsync("tampering_service");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 8, 20, 10, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var caseService = new CaseService(factory, currentUserSession: session, timeProvider: timeProvider);
        var lookupService = new LookupManagementService(factory, session, timeProvider: timeProvider);
        var techService = new CaseTechnicalDetailsService(factory, session, timeProvider);

        var typeA = await lookupService.CreateAsync(LookupEntityKind.TamperingType, "فك البرشام", admin.Id);
        var typeB = await lookupService.CreateAsync(LookupEntityKind.TamperingType, "ثقب جسم العداد", admin.Id);
        var inactiveType = await lookupService.CreateAsync(LookupEntityKind.TamperingType, "تلاعب قديم موقوف", admin.Id);
        await lookupService.ToggleActiveAsync(LookupEntityKind.TamperingType, inactiveType.Id, isActive: false, admin.Id);

        var c1 = await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "عميل عبث أول", "01/02/03/04/05/06/07");
        var c2 = await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "عميل عبث ثانٍ", "01/02/03/04/05/06/08");

        // Reject missing parent case
        await Assert.ThrowsAsync<KeyNotFoundException>(() =>
            techService.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
            {
                CaseId = 99999,
                TamperingTypeId = typeA.Id,
                DetectedDate = new DateTime(2026, 8, 10)
            }, admin.Id));

        // Reject future DetectedDate via FakeTimeProvider
        await Assert.ThrowsAsync<ArgumentException>(() =>
            techService.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
            {
                CaseId = c1.Id,
                TamperingTypeId = typeA.Id,
                DetectedDate = new DateTime(2026, 8, 21)
            }, admin.Id));

        // Reject deactivated TamperingType on Create
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            techService.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
            {
                CaseId = c1.Id,
                TamperingTypeId = inactiveType.Id,
                DetectedDate = new DateTime(2026, 8, 10)
            }, admin.Id));

        // Create 1:0..1 tampering on c1
        var created = await techService.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
        {
            CaseId = c1.Id,
            TamperingTypeId = typeA.Id,
            DetectedDate = new DateTime(2026, 8, 10, 14, 30, 0),
            Details = "   ضبط مبدئي لفك البرشام   "
        }, admin.Id);

        Assert.True(created.Id > 0);
        Assert.Equal(c1.Id, created.CaseId);
        Assert.Equal(typeA.Id, created.TamperingTypeId);
        Assert.Equal("فك البرشام", created.TamperingTypeName);
        Assert.True(created.TamperingTypeIsActive);
        Assert.Equal(new DateTime(2026, 8, 10), created.DetectedDate); // .Date normalized
        Assert.Equal("ضبط مبدئي لفك البرشام", created.Details); // trimmed

        // LookupManagementService UsageCount reflects CaseMeterTamperings
        var lookupItems = await lookupService.GetLookupItemsAsync(LookupEntityKind.TamperingType, includeInactive: true);
        Assert.Equal(1, lookupItems.Single(x => x.Id == typeA.Id).UsageCount);
        Assert.Equal(0, lookupItems.Single(x => x.Id == typeB.Id).UsageCount);

        // Deactivate typeA after assignment -> ToggleActiveAsync returns accurate UsageCount == 1
        var deactivatedA = await lookupService.ToggleActiveAsync(LookupEntityKind.TamperingType, typeA.Id, isActive: false, admin.Id);
        Assert.False(deactivatedA.IsActive);
        Assert.Equal(1, deactivatedA.UsageCount);

        // Reject changing to another deactivated type on Update
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            techService.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
            {
                CaseId = c1.Id,
                TamperingTypeId = inactiveType.Id,
                DetectedDate = new DateTime(2026, 8, 11),
                Details = "محاولة تغيير لنوع غير نشط"
            }, admin.Id));

        // ACCEPT unchanged deactivated TamperingTypeId on legacy Update (1:0..1 stays 1 row!)
        var updatedLegacy = await techService.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
        {
            CaseId = c1.Id,
            TamperingTypeId = typeA.Id,
            DetectedDate = new DateTime(2026, 8, 11),
            Details = "تحديث تفاصيل الشكوى مع الإبقاء على النوع القديم"
        }, admin.Id);

        Assert.Equal(created.Id, updatedLegacy.Id);
        Assert.Equal(typeA.Id, updatedLegacy.TamperingTypeId);
        Assert.False(updatedLegacy.TamperingTypeIsActive);
        Assert.Equal(new DateTime(2026, 8, 11), updatedLegacy.DetectedDate);
        Assert.Equal("تحديث تفاصيل الشكوى مع الإبقاء على النوع القديم", updatedLegacy.Details);
        Assert.NotNull(updatedLegacy.ModifiedDate);

        // Reject assigning deactivated typeA to a NEW case c2
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            techService.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
            {
                CaseId = c2.Id,
                TamperingTypeId = typeA.Id,
                DetectedDate = new DateTime(2026, 8, 12)
            }, admin.Id));

        // Delete & verify AuditLogs + AuditLogDiffHelper Arabic labels
        Assert.True(await techService.DeleteTamperingAsync(c1.Id, admin.Id));
        Assert.False(await techService.DeleteTamperingAsync(c1.Id, admin.Id));
        Assert.Null(await techService.GetTamperingForCaseAsync(c1.Id));

        await using var auditCtx = CreateContext(dbPath);
        var tamperingAudits = await auditCtx.AuditLogs
            .AsNoTracking()
            .Where(l => l.CaseId == c1.Id && l.ActionType.StartsWith("MeterTampering"))
            .OrderBy(l => l.Id)
            .Select(l => l.ActionType)
            .ToListAsync();

        Assert.Equal(
            new[]
            {
                CaseTechnicalDetailsService.ActionTamperingCreated,
                CaseTechnicalDetailsService.ActionTamperingUpdated,
                CaseTechnicalDetailsService.ActionTamperingDeleted
            },
            tamperingAudits);

        Assert.Equal("تسجيل واقعة عبث بالعداد", AuditLogDiffHelper.GetArabicActionTypeLabel(CaseTechnicalDetailsService.ActionTamperingCreated));
        Assert.Equal("نوع العبث بالعداد", AuditLogDiffHelper.GetArabicFieldLabel("TamperingTypeName"));
        Assert.Equal("تاريخ ضبط العبث", AuditLogDiffHelper.GetArabicFieldLabel("DetectedDate"));
    }

    #endregion

    #region 3. Subscriber Transfer Chain, Historical Immutability, Empty-Digits Safety & Audit

    [Fact]
    public async Task SubscriberTransfer_RepeatedChainABC_ChronologicalOrder_AndHistoricalCustomerImmutability()
    {
        var (factory, dbPath, admin, category) = await SeedMigratedDatabaseAsync("transfer_chain_immutability");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 9, 15, 10, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var caseService = new CaseService(factory, currentUserSession: session, timeProvider: timeProvider);
        var techService = new CaseTechnicalDetailsService(factory, session, timeProvider);

        const string sharedSub = "01/09/15/15/01/01/00";

        // Guardrail #1: empty/whitespace/punctuation queries return empty / null immediately
        Assert.Empty(await techService.GetTransferHistoryBySubscriberNumberAsync(""));
        Assert.Empty(await techService.GetTransferHistoryBySubscriberNumberAsync("   "));
        Assert.Empty(await techService.GetTransferHistoryBySubscriberNumberAsync("///---"));
        Assert.Null(await techService.GetLatestTransferForSubscriberAsync(""));
        Assert.Null(await techService.GetLatestTransferForSubscriberAsync("   "));
        Assert.Null(await techService.GetLatestTransferForSubscriberAsync("///---"));

        // Complaint #1: Customer A (creates Customers registry row with Customer A's details)
        var case1 = await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "أحمد العميل الأول (A)", sharedSub, phone: "01001111111", address: "شارع النيل ١");
        // Complaint #2: Transfer A -> B
        var case2 = await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "أحمد العميل الأول (A)", sharedSub, phone: "01001111111", address: "شارع النيل ١");
        // Complaint #3: Customer B (after first transfer)
        var case3 = await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "باسم العميل الثاني (B)", sharedSub, phone: "01112222222", address: "شارع النيل ٢");
        // Complaint #4: Transfer B -> C (recorded out-of-order date test: earlier vs later date)
        var case4 = await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "باسم العميل الثاني (B)", sharedSub, phone: "01112222222", address: "شارع النيل ٢");

        // Snapshot Customers row before any transfer
        var customerBefore = await caseService.GetCustomerBySubscriberNumberAsync(sharedSub);
        Assert.NotNull(customerBefore);
        Assert.Equal("أحمد العميل الأول (A)", customerBefore.CustomerName);
        Assert.Equal("01001111111", customerBefore.Phone);
        Assert.Equal("شارع النيل ١", customerBefore.Address);

        // Save second transfer first (2026-08-10) and first transfer second (2026-07-05) to verify chronological sorting by TransferDate ASC, Id ASC
        var trBC = await techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
        {
            CaseId = case4.Id,
            SubscriberNumber = "01091515010100", // raw 14 digits -> formatted canonically
            PreviousCustomerName = "باسم العميل الثاني (B)",
            PreviousContractDate = new DateTime(2026, 7, 1),
            NewCustomerName = "جمال العميل الثالث (C)",
            NewContractDate = new DateTime(2026, 8, 12), // contract formalized after transfer date -> allowed
            TransferDate = new DateTime(2026, 8, 10, 16, 45, 0),
            ActualGasConsumptionStartDate = new DateTime(2026, 8, 11),
            Notes = "نقل ثانٍ للرقم"
        }, admin.Id);

        Assert.Equal(sharedSub, trBC.SubscriberNumber);
        Assert.Equal("01091515010100", trBC.NormalizedSubscriberDigits);
        Assert.Equal(new DateTime(2026, 8, 10), trBC.TransferDate);

        var trAB = await techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
        {
            CaseId = case2.Id,
            SubscriberNumber = sharedSub,
            PreviousCustomerName = "أحمد العميل الأول (A)",
            PreviousContractDate = new DateTime(2024, 1, 15),
            NewCustomerName = "باسم العميل الثاني (B)",
            NewContractDate = new DateTime(2026, 7, 5),
            TransferDate = new DateTime(2026, 7, 5),
            ActualGasConsumptionStartDate = new DateTime(2026, 7, 6),
            Notes = "نقل أول للرقم"
        }, admin.Id);

        // Verify chronological order A -> B -> C
        var history = await techService.GetTransferHistoryBySubscriberNumberAsync("01091515010100");
        Assert.Equal(2, history.Count);
        Assert.Equal(case2.Id, history[0].CaseId);
        Assert.Equal(case2.CaseNumber, history[0].CaseNumber);
        Assert.Equal("أحمد العميل الأول (A)", history[0].PreviousCustomerName);
        Assert.Equal("باسم العميل الثاني (B)", history[0].NewCustomerName);
        Assert.Equal(new DateTime(2026, 7, 5), history[0].TransferDate);

        Assert.Equal(case4.Id, history[1].CaseId);
        Assert.Equal(case4.CaseNumber, history[1].CaseNumber);
        Assert.Equal("باسم العميل الثاني (B)", history[1].PreviousCustomerName);
        Assert.Equal("جمال العميل الثالث (C)", history[1].NewCustomerName);
        Assert.Equal(new DateTime(2026, 8, 10), history[1].TransferDate);

        // Verify GetLatestTransferForSubscriberAsync returns C
        var latest = await techService.GetLatestTransferForSubscriberAsync(sharedSub);
        Assert.NotNull(latest);
        Assert.Equal(trBC.Id, latest.Id);
        Assert.Equal("جمال العميل الثالث (C)", latest.NewCustomerName);

        // IMMUTABILITY PROOF: Historical complaints #1 ("A"), #3 ("B"), and Customers registry row remain 100% unmodified
        var case1After = await caseService.GetCaseByIdAsync(case1.Id);
        var case3After = await caseService.GetCaseByIdAsync(case3.Id);
        var customerAfter = await caseService.GetCustomerBySubscriberNumberAsync(sharedSub);

        Assert.Equal("أحمد العميل الأول (A)", case1After.CustomerName);
        Assert.Equal("01001111111", case1After.Phone);
        Assert.Equal("شارع النيل ١", case1After.Address);

        Assert.Equal("باسم العميل الثاني (B)", case3After.CustomerName);
        Assert.Equal("01112222222", case3After.Phone);
        Assert.Equal("شارع النيل ٢", case3After.Address);

        Assert.NotNull(customerAfter);
        Assert.Equal(customerBefore.Id, customerAfter.Id);
        Assert.Equal("أحمد العميل الأول (A)", customerAfter.CustomerName);
        Assert.Equal("01001111111", customerAfter.Phone);
        Assert.Equal("شارع النيل ١", customerAfter.Address);

        // Update + Delete + Legacy non-conforming subscriber number + Validation tests
        var updatedTr = await techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
        {
            CaseId = case2.Id,
            SubscriberNumber = "LEGACY-SUB-77",
            PreviousCustomerName = "أحمد العميل الأول (A)",
            NewCustomerName = "باسم العميل الثاني (B)",
            TransferDate = new DateTime(2026, 7, 5),
            Notes = "تحديث إلى رقم قديم"
        }, admin.Id);
        Assert.Equal(trAB.Id, updatedTr.Id);
        Assert.Equal("LEGACY-SUB-77", updatedTr.SubscriberNumber);
        Assert.Equal(SearchNormalizationHelper.BuildNormalizedSubscriberDigits("LEGACY-SUB-77"), updatedTr.NormalizedSubscriberDigits);

        // Validation guards: blank names/sub and future dates
        await Assert.ThrowsAsync<ArgumentException>(() =>
            techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
            {
                CaseId = case1.Id,
                SubscriberNumber = "   ",
                PreviousCustomerName = "A",
                NewCustomerName = "B",
                TransferDate = new DateTime(2026, 8, 1)
            }, admin.Id));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
            {
                CaseId = case1.Id,
                SubscriberNumber = sharedSub,
                PreviousCustomerName = "   ",
                NewCustomerName = "B",
                TransferDate = new DateTime(2026, 8, 1)
            }, admin.Id));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
            {
                CaseId = case1.Id,
                SubscriberNumber = sharedSub,
                PreviousCustomerName = "A",
                NewCustomerName = "  ",
                TransferDate = new DateTime(2026, 8, 1)
            }, admin.Id));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
            {
                CaseId = case1.Id,
                SubscriberNumber = sharedSub,
                PreviousCustomerName = "A",
                NewCustomerName = "B",
                TransferDate = new DateTime(2026, 9, 16) // future
            }, admin.Id));

        await Assert.ThrowsAsync<ArgumentException>(() =>
            techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
            {
                CaseId = case1.Id,
                SubscriberNumber = sharedSub,
                PreviousCustomerName = "A",
                NewCustomerName = "B",
                TransferDate = new DateTime(2026, 9, 10),
                ActualGasConsumptionStartDate = new DateTime(2026, 9, 20) // future
            }, admin.Id));

        // Delete & AuditLog verification
        Assert.True(await techService.DeleteTransferAsync(case2.Id, admin.Id));
        Assert.False(await techService.DeleteTransferAsync(case2.Id, admin.Id));
        Assert.Null(await techService.GetTransferForCaseAsync(case2.Id));

        await using var auditCtx = CreateContext(dbPath);
        var transferAudits = await auditCtx.AuditLogs
            .AsNoTracking()
            .Where(l => l.CaseId == case2.Id && l.ActionType.StartsWith("SubscriberTransfer"))
            .OrderBy(l => l.Id)
            .Select(l => l.ActionType)
            .ToListAsync();

        Assert.Equal(
            new[]
            {
                CaseTechnicalDetailsService.ActionTransferCreated,
                CaseTechnicalDetailsService.ActionTransferUpdated,
                CaseTechnicalDetailsService.ActionTransferDeleted
            },
            transferAudits);

        Assert.Equal("تسجيل نقل رقم مشترك", AuditLogDiffHelper.GetArabicActionTypeLabel(CaseTechnicalDetailsService.ActionTransferCreated));
        Assert.Equal("اسم العميل الجديد", AuditLogDiffHelper.GetArabicFieldLabel("NewCustomerName"));
        Assert.Equal("تاريخ بدء الاستهلاك الفعلي للغاز", AuditLogDiffHelper.GetArabicFieldLabel("ActualGasConsumptionStartDate"));
    }

    #endregion

    #region 4. XAML Hygiene, Headless STA Instantiation & Post-Transfer Autofill Tests

    [Fact]
    public void V2_XamlHygiene_Sprint37PanelsAndThemeIcons_HaveZeroHardcodedFontSizeZeroEmojisAndAdr01Terminology()
    {
        var repoRoot = ResolveRepoRoot();
        var controlFiles = new[]
        {
            "CaseTechnicalDetailsPanel.xaml",
            "CaseTamperingPanel.xaml",
            "CaseSubscriberTransferPanel.xaml"
        };

        foreach (var fileName in controlFiles)
        {
            var xaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "Controls", fileName));

            Assert.False(
                Regex.IsMatch(xaml, @"FontSize=""\s*\d+(\.\d+)?\s*""", RegexOptions.CultureInvariant),
                $"{fileName} must use AppTheme.xaml FontSize* tokens with zero hardcoded numeric FontSize.");

            foreach (var forbiddenEmoji in new[] { "➕", "✏", "⏸", "🔄", "✅", "🗑", "💾", "⚠", "📋", "🏷", "🕒", "📎", "✉", "🔧", "📊", "👤", "📂" })
            {
                Assert.DoesNotContain(forbiddenEmoji, xaml, StringComparison.Ordinal);
            }

            Assert.DoesNotContain("قضية", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("مشكلة", xaml, StringComparison.Ordinal);
        }

        // Verify new transfer history section & customer column in SubscriberProfileWindow.xaml follow ADR-01
        var profileXaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "SubscriberProfileWindow.xaml"));
        Assert.Contains("سجل نقل رقم المشترك", profileXaml, StringComparison.Ordinal);
        Assert.Contains("اسم العميل بالشكوى", profileXaml, StringComparison.Ordinal);
        Assert.Contains("IconTransferGeometry", profileXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("قضية", profileXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("مشكلة", profileXaml, StringComparison.Ordinal);

        // Verify new vector icons exist in AppTheme.xaml and load cleanly on STA
        Sprint32BulkActionsAndExcelImportTests.RunOnStaThreadInternal(() =>
        {
            Assert.Null(System.Windows.Application.Current);
            var theme = Sprint32BulkActionsAndExcelImportTests.LoadAppThemeResourceDictionary();
            foreach (var iconKey in new[] { "IconTamperingGeometry", "IconTransferGeometry" })
            {
                Assert.True(theme.Contains(iconKey), $"AppTheme.xaml is missing '{iconKey}'.");
                Assert.IsType<StreamGeometry>(theme[iconKey]);
            }
        });
    }

    [Fact]
    public async Task V2_WpfStaInstantiation_AllSprint37Controls_PostTransferAutofill_AndSubscriberProfileWindow()
    {
        var (factory, _, admin, category) = await SeedMigratedDatabaseAsync("sta_sprint37");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 9, 15, 10, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsBasePath: Path.Combine(_tempRoot, "Attachments_sta37"));
        var settingsService = new SettingsService(session);
        var correspondenceService = new CorrespondenceService(factory, session);
        var caseExportService = new CaseExportService(factory, session);
        var caseService = new CaseService(factory, fileManager, session, correspondenceService: correspondenceService, caseExportService: caseExportService, timeProvider: timeProvider);
        var employeeService = new EmployeeService(factory, session, new Pbkdf2PasswordHasher());
        var lookupService = new LookupManagementService(factory, session, timeProvider: timeProvider);
        var caseActionService = new CaseActionService(factory, session, timeProvider: timeProvider);
        var meterFaultService = new CaseMeterFaultService(factory, session, timeProvider);
        var technicalDetailsService = new CaseTechnicalDetailsService(factory, session, timeProvider);
        var printService = new PrintService(caseService, timeProvider);
        var pdfService = new PdfReportService(timeProvider);
        var wordService = new WordExportService(timeProvider);
        var dossierService = new CaseDossierExportService(caseService, wordService, fileManager, session, timeProvider);

        const string transferredSub = "01/09/15/15/01/01/00";
        const string untrackedSub = "02/03/04/05/06/07/08";

        var case1 = await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "أحمد (العميل السابق)", transferredSub, phone: "01009998888", address: "عنوان العميل السابق");
        var case2 = await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "أحمد (العميل السابق)", transferredSub, phone: "01009998888", address: "عنوان العميل السابق");
        await technicalDetailsService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
        {
            CaseId = case2.Id,
            SubscriberNumber = transferredSub,
            PreviousCustomerName = "أحمد (العميل السابق)",
            NewCustomerName = "محمود (العميل الجديد)",
            TransferDate = new DateTime(2026, 8, 15),
            ActualGasConsumptionStartDate = new DateTime(2026, 8, 16)
        }, admin.Id);

        // Pre-seed another customer with NO transfer history to verify banner clears cleanly
        await CreateSampleCaseAsync(caseService, category.Id, admin.Id, "سعيد بدون نقل", untrackedSub, phone: "01223334444", address: "عنوان سعيد");

        var services = new ServiceCollection();
        services.AddSingleton<ICaseService>(caseService);
        services.AddSingleton<IEmployeeService>(employeeService);
        services.AddSingleton<IFileManagerService>(fileManager);
        services.AddSingleton<ICurrentUserSession>(session);
        services.AddSingleton<ILookupManagementService>(lookupService);
        services.AddSingleton<ICaseActionService>(caseActionService);
        services.AddSingleton<ICaseMeterFaultService>(meterFaultService);
        services.AddSingleton<ICaseTechnicalDetailsService>(technicalDetailsService);
        services.AddSingleton<TimeProvider>(timeProvider);
        using var provider = services.BuildServiceProvider();

        Sprint32BulkActionsAndExcelImportTests.RunOnStaThreadInternal(() =>
        {
            Assert.Null(System.Windows.Application.Current);
            var appResources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

            // 1. Standalone CaseTamperingPanel, CaseSubscriberTransferPanel & CaseTechnicalDetailsPanel (4 sub-tabs)
            var tamperingPanel = new CaseTamperingPanel(appResources);
            tamperingPanel.Initialize(technicalDetailsService, lookupService, session, timeProvider);
            Assert.False(tamperingPanel.HasUnsavedChanges);

            var transferPanel = new CaseSubscriberTransferPanel(appResources);
            transferPanel.Initialize(technicalDetailsService, session, timeProvider);
            Assert.False(transferPanel.HasUnsavedChanges);

            var techPanel = new CaseTechnicalDetailsPanel(appResources);
            techPanel.Initialize(meterFaultService, technicalDetailsService, lookupService, session, timeProvider);
            var subTabs = Assert.IsType<System.Windows.Controls.TabControl>(techPanel.FindName("TechnicalSubTabControl"));
            Assert.Equal(4, subTabs.Items.Count);
            Assert.Equal("العبث بالعداد", Assert.IsType<TabItem>(techPanel.FindName("TamperingSubTabItem")).Header);
            Assert.Equal("نقل رقم المشترك", Assert.IsType<TabItem>(techPanel.FindName("SubscriberTransferSubTabItem")).Header);
            Assert.False(techPanel.HasUnsavedChanges);

            // Dirty tracking aggregation across Tampering & Transfer sub-tabs
            var innerTampering = Assert.IsType<CaseTamperingPanel>(techPanel.FindName("TamperingPanel"));
            Assert.IsType<System.Windows.Controls.TextBox>(innerTampering.FindName("DetailsTextBox")).Text = "تفاصيل عبث تجريبية";
            Assert.True(techPanel.HasUnsavedChanges);
            techPanel.DiscardUnsavedChanges();
            Assert.False(techPanel.HasUnsavedChanges);

            var innerTransfer = Assert.IsType<CaseSubscriberTransferPanel>(techPanel.FindName("SubscriberTransferPanel"));
            Assert.IsType<System.Windows.Controls.TextBox>(innerTransfer.FindName("NewCustomerNameTextBox")).Text = "عميل جديد مؤقت";
            Assert.True(techPanel.HasUnsavedChanges);
            techPanel.DiscardUnsavedChanges();
            Assert.False(techPanel.HasUnsavedChanges);

            // 2. Post-Transfer Autofill on CaseDetailWindow (Risk #1 mitigation)
            var detailWindow = new CaseDetailWindow(
                caseService,
                employeeService,
                fileManager,
                appResources,
                caseToEdit: null,
                currentUserSession: session,
                timeProvider: timeProvider,
                caseActionService: caseActionService,
                lookupManagementService: lookupService,
                meterFaultService: meterFaultService,
                technicalDetailsService: technicalDetailsService);

            var subBox = Assert.IsType<System.Windows.Controls.TextBox>(detailWindow.FindName("SubscriberNumberTextBox"));
            var nameBox = Assert.IsType<System.Windows.Controls.TextBox>(detailWindow.FindName("CustomerNameTextBox"));
            var phoneBox = Assert.IsType<System.Windows.Controls.TextBox>(detailWindow.FindName("PhoneTextBox"));
            var addressBox = Assert.IsType<System.Windows.Controls.TextBox>(detailWindow.FindName("AddressTextBox"));
            var banner = Assert.IsType<Border>(detailWindow.FindName("TransferAutofillInfoBanner"));
            var bannerText = Assert.IsType<TextBlock>(detailWindow.FindName("TransferAutofillInfoTextBlock"));

            SubscriberNumberInputHelper.SetTextWithoutMasking(subBox, transferredSub);
            detailWindow.TryAutoFillCustomerBySubscriberInternalAsync(transferredSub, bypassIsLoadedCheck: true).GetAwaiter().GetResult();

            // Must suggest NewCustomerName WITHOUT leaking old customer's Phone/Address
            Assert.Equal("محمود (العميل الجديد)", nameBox.Text);
            Assert.Equal(string.Empty, phoneBox.Text);
            Assert.Equal(string.Empty, addressBox.Text);
            Assert.Equal(Visibility.Visible, banner.Visibility);
            Assert.Contains("يوجد سجل نقل لرقم المشترك", bannerText.Text, StringComparison.Ordinal);
            Assert.Contains("محمود (العميل الجديد)", bannerText.Text, StringComparison.Ordinal);

            // Must NOT overwrite non-empty CustomerNameTextBox on subsequent lookup, and must hide banner when cleared or switched to non-transferred subscriber
            SubscriberNumberInputHelper.SetTextWithoutMasking(subBox, string.Empty);
            detailWindow.TryAutoFillCustomerBySubscriberInternalAsync(string.Empty, bypassIsLoadedCheck: true).GetAwaiter().GetResult();
            Assert.Equal(Visibility.Collapsed, banner.Visibility);

            nameBox.Text = "اسم أدخله المستخدم يدوياً";
            SubscriberNumberInputHelper.SetTextWithoutMasking(subBox, transferredSub);
            detailWindow.TryAutoFillCustomerBySubscriberInternalAsync(transferredSub, bypassIsLoadedCheck: true).GetAwaiter().GetResult();
            Assert.Equal("اسم أدخله المستخدم يدوياً", nameBox.Text);
            Assert.Equal(Visibility.Visible, banner.Visibility);

            // Switch to subscriber without transfer -> banner hides cleanly
            nameBox.Text = string.Empty;
            SubscriberNumberInputHelper.SetTextWithoutMasking(subBox, untrackedSub);
            detailWindow.TryAutoFillCustomerBySubscriberInternalAsync(untrackedSub, bypassIsLoadedCheck: true).GetAwaiter().GetResult();
            Assert.Equal(Visibility.Collapsed, banner.Visibility);
            Assert.Equal("سعيد بدون نقل", nameBox.Text);
            Assert.Equal("01223334444", phoneBox.Text);
            detailWindow.PrepareForTestCloseWithoutPrompt();
            detailWindow.Close();

            // 3. SubscriberProfileWindow STA instantiation + Transfer History & Historical CustomerName column
            var profileWindow = new SubscriberProfileWindow(
                caseService,
                employeeService,
                fileManager,
                appResources,
                settingsService,
                session,
                technicalDetailsService);
            profileWindow.InitializeForSubscriberNumber(transferredSub);
            profileWindow.LoadProfileInternalAsync().GetAwaiter().GetResult();

            var transferSection = Assert.IsType<Border>(profileWindow.FindName("TransferHistorySectionBorder"));
            var transferGrid = Assert.IsType<DataGrid>(profileWindow.FindName("TransferHistoryDataGrid"));
            var casesGrid = Assert.IsType<DataGrid>(profileWindow.FindName("CasesTimelineDataGrid"));

            Assert.Equal(Visibility.Visible, transferSection.Visibility);
            var transferRows = Assert.IsAssignableFrom<IReadOnlyList<SubscriberTransferHistoryItemDto>>(transferGrid.ItemsSource);
            Assert.Single(transferRows);
            Assert.Equal("محمود (العميل الجديد)", transferRows[0].NewCustomerName);
            Assert.Contains(casesGrid.Columns, c => Equals(c.Header, "اسم العميل بالشكوى"));
            profileWindow.Close();

            // 4. MainWindow STA instantiation verifies 4 sub-tabs inside 6th tab
            var listVm = new CaseListFilterViewModel(caseService, correspondenceService, employeeService, timeProvider);
            var editorVm = new CaseEditorViewModel(caseService, session, timeProvider);
            var attachmentsVm = new CaseAttachmentsViewModel(caseService, fileManager, settingsService, session);
            var corrsVm = new CaseCorrespondencesViewModel(correspondenceService, session, timeProvider);
            var exportCoord = new CaseExportPrintCoordinator(
                caseService,
                caseExportService,
                correspondenceService,
                pdfService,
                printService,
                session,
                timeProvider,
                wordService,
                wordTemplateService: null,
                caseDossierExportService: dossierService);

            var mainWindow = new MainWindow(
                caseService,
                provider,
                listVm,
                editorVm,
                attachmentsVm,
                corrsVm,
                exportCoord,
                appResources);

            var mainTechPanel = Assert.IsType<CaseTechnicalDetailsPanel>(mainWindow.FindName("TechnicalDetailsPanel"));
            var mainSubTabs = Assert.IsType<System.Windows.Controls.TabControl>(mainTechPanel.FindName("TechnicalSubTabControl"));
            Assert.Equal(4, mainSubTabs.Items.Count);
            mainWindow.PrepareForForceCloseWithoutShutdown();
            mainWindow.Close();
        });

        // Confirm Customers table was NEVER mutated by autofill or transfer
        var customerStillOriginal = await caseService.GetCustomerBySubscriberNumberAsync(transferredSub);
        Assert.NotNull(customerStillOriginal);
        Assert.Equal("أحمد (العميل السابق)", customerStillOriginal.CustomerName);
        Assert.Equal("01009998888", customerStillOriginal.Phone);
        Assert.Equal("عنوان العميل السابق", customerStillOriginal.Address);
    }

    #endregion
}

[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint37RealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint37RealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint37_di_{Guid.NewGuid():N}");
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
    public void V2_RealAppConfigureServices_ValidatesSprint37ServiceAndWindowConstructorsWithStrictValidation()
    {
        // Enforce single unambiguous public constructor on all DI-registered services & windows touched in Sprint 37
        Assert.Single(typeof(CaseTechnicalDetailsService).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Single(typeof(SubscriberProfileWindow).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Single(typeof(CustomersWindow).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Single(typeof(CaseDetailWindow).GetConstructors(BindingFlags.Public | BindingFlags.Instance));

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

            var tech1 = provider.GetRequiredService<ICaseTechnicalDetailsService>();
            var tech2 = provider.GetRequiredService<ICaseTechnicalDetailsService>();
            Assert.Same(tech1, tech2);
            Assert.IsType<CaseTechnicalDetailsService>(tech1);

            Assert.IsType<LookupManagementService>(provider.GetRequiredService<ILookupManagementService>());

            foreach (var windowType in new[]
                     {
                         typeof(SubscriberProfileWindow),
                         typeof(CustomersWindow),
                         typeof(CaseDetailWindow),
                         typeof(AllCasesWindow),
                         typeof(MainWindow)
                     })
            {
                var ctor = Assert.Single(windowType.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
                foreach (var param in ctor.GetParameters())
                {
                    if (!param.HasDefaultValue)
                    {
                        Assert.NotNull(provider.GetRequiredService(param.ParameterType));
                    }
                }
            }
        }
    }
}
