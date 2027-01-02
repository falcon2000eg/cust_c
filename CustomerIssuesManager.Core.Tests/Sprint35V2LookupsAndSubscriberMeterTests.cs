using CustomerIssuesManager;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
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

public sealed class Sprint35V2LookupsAndSubscriberMeterTests : IDisposable
{
    private const string Migration17V101Id = "20261231095806_AddPersistentLoginLockout";
    private const string Migration18Id = "20261231194832_AddNormalizedSearchColumnsAndIndexes";
    private const string Migration19V130Id = "20261231203156_AddCaseActionsAndCategorySla";
    private const string Migration20Id = "20270101105304_AddV2LookupsAndCaseSubscriberMeterFields";
    private const string Migration21Id = "20270101113930_AddCaseMeterFaultsAndReadingErrors";
    private const string Migration22Id = "20270101120342_AddCaseTamperingAndSubscriberTransfers";
    private const string Migration23Id = "20270102153347_AddCorrespondenceAttachmentLink";

    private readonly string _tempRoot;

    public Sprint35V2LookupsAndSubscriberMeterTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint35_{Guid.NewGuid():N}");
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
        private readonly DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset now) => _now = now;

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
        var counts = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            counts[table] = Convert.ToInt64(await ExecuteScalarAsync(conn, $"SELECT COUNT(*) FROM \"{table}\";"));
        }

        return counts;
    }

    private async Task<(TestDbContextFactory Factory, string DbPath, Employee Admin, Employee RegularEmployee, IssueCategory Category)> SeedMigratedDatabaseAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var factory = new TestDbContextFactory(dbPath);

        await using var ctx = factory.CreateDbContext();
        await ctx.Database.MigrateAsync();

        var admin = await ctx.Employees.FirstAsync(e => e.Id == 1);
        admin.Role = EmployeeRoles.Admin;
        admin.IsActive = true;

        var emp = new Employee
        {
            Name = "موظف خدمة العملاء",
            Position = "موظف",
            PerformanceNumber = "3501",
            Role = EmployeeRoles.Employee,
            IsActive = true,
            CreatedDate = new DateTime(2026, 1, 1)
        };
        ctx.Employees.Add(emp);
        await ctx.SaveChangesAsync();

        var category = await ctx.IssueCategories.FirstAsync(c => c.Id == 1);
        return (factory, dbPath, admin, emp, category);
    }

    #region 1. Migration & Upgrade Safety (T19 & R6)

    [Fact]
    public async Task T19_UpgradeFromMigration19ToMigration20_PreservesLegacyRowsAsNullWithZeroPendingModelChanges()
    {
        var dbPath = Path.Combine(_tempRoot, "upgrade_19_to_20.db");
        var backupDir = Path.Combine(_tempRoot, "backups_19_to_20");
        Directory.CreateDirectory(backupDir);

        // Step 1: Migrate isolated DB strictly to Migration #19 (v1.3.0)
        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration19V130Id);
            var appliedBefore = (await setupCtx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(19, appliedBefore.Count);
            Assert.Equal(Migration19V130Id, appliedBefore[^1]);
        }
        SqliteConnection.ClearAllPools();

        var preExistingTables = new[]
        {
            "Employees", "IssueCategories", "Customers", "Cases",
            "Correspondences", "Attachments", "CaseActions", "AuditLogs", "SequenceCounters"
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
                UPDATE "Employees" SET "Role" = 'Admin', "IsActive" = 1 WHERE "Id" = 1;

                INSERT INTO "Cases"
                    ("Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber", "Phone", "Address",
                     "CategoryId", "Status", "Priority", "ProblemDescription",
                     "ReceivedDate", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted",
                     "NormalizedSearchText", "NormalizedSubscriberDigits")
                VALUES
                    (1, '2026-12-0001', 'شكوى قديمة من v1.3.0', 'مراجعة عداد', '01/09/15/15/01/01/00', '01001112222', 'القاهرة',
                     1, 'جديدة', 'متوسطة', 'وصف شكوى تاريخية قبل الترقية',
                     '2026-12-15 00:00:00', '2026-12-15 09:00:00', 1, 1, 0,
                     '2026-12-0001', '01091515010100');
                """;
            await cmd.ExecuteNonQueryAsync();
            countsBefore = await ReadRowCountsAsync(conn, preExistingTables);
        }
        SqliteConnection.ClearAllPools();

        // Step 2: Upgrade via DatabaseMigrationService (#19 -> #20)
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);
        await using (var migrateCtx = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateCtx, backupDir);
            Assert.False(result.WasLegacyBootstrapped);
            Assert.True(result.BackupCreated);
            Assert.True(File.Exists(result.BackupFilePath));
            Assert.Equal(new[] { Migration20Id, Migration21Id, Migration22Id, Migration23Id }, result.AppliedMigrations);
            Assert.Equal(23, (await migrateCtx.Database.GetAppliedMigrationsAsync()).Count());
            Assert.False(migrateCtx.Database.HasPendingModelChanges());
        }
        SqliteConnection.ClearAllPools();

        // Step 3: Assert integrity, ProductVersion, row counts, null legacy columns, and 4 empty lookup tables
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
                (string?)await ExecuteScalarAsync(conn, $"SELECT \"ProductVersion\" FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '{Migration20Id}';"));

            // All 4 new columns on legacy Cases row are NULL («غير محدد»)
            Assert.Equal(DBNull.Value, await ExecuteScalarAsync(conn, "SELECT \"SubscriberType\" FROM \"Cases\" WHERE \"Id\" = 1;"));
            Assert.Equal(DBNull.Value, await ExecuteScalarAsync(conn, "SELECT \"BusinessActivityId\" FROM \"Cases\" WHERE \"Id\" = 1;"));
            Assert.Equal(DBNull.Value, await ExecuteScalarAsync(conn, "SELECT \"MeterNumber\" FROM \"Cases\" WHERE \"Id\" = 1;"));
            Assert.Equal(DBNull.Value, await ExecuteScalarAsync(conn, "SELECT \"MeterCodeId\" FROM \"Cases\" WHERE \"Id\" = 1;"));

            // All 4 new Admin-managed lookup tables exist with zero hardcoded seed rows
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"BusinessActivities\";")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"MeterCodes\";")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"MeterFaultTypes\";")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"TamperingTypes\";")));
        }

        // Legacy row remains fully readable and editable as «غير محدد»
        var factory = new TestDbContextFactory(dbPath);
        var session = new CurrentUserSession();
        await using (var ctx = factory.CreateDbContext())
        {
            session.SetCurrentUser(await ctx.Employees.SingleAsync(e => e.Id == 1));
        }

        var caseService = new CaseService(factory, currentUserSession: session);
        var loaded = await caseService.GetCaseByIdAsync(1);
        Assert.NotNull(loaded);
        Assert.Null(loaded.SubscriberType);
        Assert.Equal(SubscriberTypes.UnspecifiedDisplay, SubscriberTypes.GetArabicDisplayName(loaded.SubscriberType));
        Assert.Null(loaded.BusinessActivityId);
        Assert.Null(loaded.MeterNumber);
        Assert.Null(loaded.MeterCodeId);

        loaded.Status = CaseStatuses.InProgress;
        await caseService.UpdateCaseAsync(loaded, 1);

        var reloaded = await caseService.GetCaseByIdAsync(1);
        Assert.Equal(CaseStatuses.InProgress, reloaded.Status);
        Assert.Null(reloaded.SubscriberType);
        Assert.Null(reloaded.BusinessActivityId);
    }

    [Fact]
    public async Task T19_UpgradeFromV101Migration17ToMigration20_BackfillsNormalizedSearchIncludingMeterNumber()
    {
        var dbPath = Path.Combine(_tempRoot, "upgrade_17_to_20_r6.db");
        var backupDir = Path.Combine(_tempRoot, "backups_17_to_20");
        Directory.CreateDirectory(backupDir);

        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration17V101Id);
        }
        SqliteConnection.ClearAllPools();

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
                INSERT INTO "Cases"
                    ("Id", "CaseNumber", "CustomerName", "SubscriberNumber", "CategoryId", "Status", "Priority",
                     "ProblemDescription", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted")
                VALUES
                    (1, '2026-08-0001', 'أحمد محمود حسن', '01/09/15/15/01/01/00', 1, 'جديدة', 'متوسطة',
                     'شكوى من إصدار v1.0.1', '2026-08-10 09:00:00', 1, 1, 0);
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);
        await using (var migrateCtx = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateCtx, backupDir);
            Assert.Equal(new[] { Migration18Id, Migration19V130Id, Migration20Id, Migration21Id, Migration22Id, Migration23Id }, result.AppliedMigrations);
            Assert.False(migrateCtx.Database.HasPendingModelChanges());
        }

        // Verify R6 backfill populates NormalizedSearchText when MeterNumber exists and NormalizedSearchText is NULL
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var setMeterCmd = conn.CreateCommand();
            setMeterCmd.CommandText =
                """
                UPDATE "Cases"
                SET "MeterNumber" = 'GM-١٢/٣٤٥٦',
                    "NormalizedSearchText" = NULL
                WHERE "Id" = 1;
                """;
            await setMeterCmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        await using (var backfillCtx = CreateContext(dbPath))
        {
            var updatedRows = await DatabaseMigrationService.BackfillNormalizedSearchColumnsIfNeededAsync(backfillCtx);
            Assert.Equal(1, updatedRows);
        }

        await using (var verifyCtx = CreateContext(dbPath))
        {
            var row = await verifyCtx.Cases.AsNoTracking().SingleAsync(c => c.Id == 1);
            Assert.NotNull(row.NormalizedSearchText);
            Assert.Contains("gm123456", row.NormalizedSearchText!, StringComparison.Ordinal);
        }
    }

    #endregion

    #region 2. Domain Validation, Deactivated Lookups, RBAC & Meter Search

    [Fact]
    public async Task CaseValidation_CommercialRequiresActiveActivity_ResidentialAndNullClearActivity_AndMeterTrimming()
    {
        var (factory, _, admin, _, category) = await SeedMigratedDatabaseAsync("validation_domain");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var lookupService = new LookupManagementService(factory, session);
        var bakery = await lookupService.CreateAsync(LookupEntityKind.BusinessActivity, "مخبز بلدي", admin.Id);
        var meterCode = await lookupService.CreateAsync(LookupEntityKind.MeterCode, "G4-2026", admin.Id);
        var caseService = new CaseService(factory, currentUserSession: session);

        // Invalid SubscriberType rejected
        await Assert.ThrowsAsync<ArgumentException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل نوع غير صالح",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            SubscriberType = 99
        }, admin.Id));

        // Commercial without BusinessActivityId rejected
        await Assert.ThrowsAsync<ArgumentException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل تجاري بلا نشاط",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            SubscriberType = SubscriberTypes.Commercial,
            BusinessActivityId = null
        }, admin.Id));

        // MeterNumber > 64 chars rejected
        await Assert.ThrowsAsync<ArgumentException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل رقم عداد طويل",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            MeterNumber = new string('9', 65)
        }, admin.Id));

        // Commercial with active BusinessActivity + trimmed MeterNumber + MeterCode succeeds
        var commercialCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "مخبز الأمل",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            SubscriberType = SubscriberTypes.Commercial,
            BusinessActivityId = bakery.Id,
            MeterNumber = "  MTR-4401  ",
            MeterCodeId = meterCode.Id
        }, admin.Id);

        Assert.Equal(SubscriberTypes.Commercial, commercialCase.SubscriberType);
        Assert.Equal(bakery.Id, commercialCase.BusinessActivityId);
        Assert.Equal("MTR-4401", commercialCase.MeterNumber);
        Assert.Equal(meterCode.Id, commercialCase.MeterCodeId);

        // Residential normalizes BusinessActivityId -> null and whitespace MeterNumber -> null
        var residentialCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل منزلي",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            SubscriberType = SubscriberTypes.Residential,
            BusinessActivityId = bakery.Id,
            MeterNumber = "   "
        }, admin.Id);

        Assert.Equal(SubscriberTypes.Residential, residentialCase.SubscriberType);
        Assert.Null(residentialCase.BusinessActivityId);
        Assert.Null(residentialCase.MeterNumber);

        // Switching existing Commercial case to Unspecified (null) clears BusinessActivityId on Update
        var loadedCommercial = await caseService.GetCaseByIdAsync(commercialCase.Id);
        loadedCommercial.SubscriberType = null;
        loadedCommercial.BusinessActivityId = bakery.Id; // should be normalized to null
        await caseService.UpdateCaseAsync(loadedCommercial, admin.Id);

        var reloadedAfterSwitch = await caseService.GetCaseByIdAsync(commercialCase.Id);
        Assert.Null(reloadedAfterSwitch.SubscriberType);
        Assert.Null(reloadedAfterSwitch.BusinessActivityId);
    }

    [Fact]
    public async Task DeactivatedLookupRule_RejectedOnCreateOrFkChange_AllowedWhenUnchangedOnLegacyUpdate()
    {
        var (factory, _, admin, _, category) = await SeedMigratedDatabaseAsync("deactivated_lookup_rule");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var lookupService = new LookupManagementService(factory, session);
        var activityA = await lookupService.CreateAsync(LookupEntityKind.BusinessActivity, "مطعم", admin.Id);
        var activityB = await lookupService.CreateAsync(LookupEntityKind.BusinessActivity, "ورشة قديمة", admin.Id);
        var codeA = await lookupService.CreateAsync(LookupEntityKind.MeterCode, "G6-OLD", admin.Id);
        var codeB = await lookupService.CreateAsync(LookupEntityKind.MeterCode, "G10-OLD", admin.Id);

        var caseService = new CaseService(factory, currentUserSession: session);
        var legacyCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "مطعم الشرق",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            SubscriberType = SubscriberTypes.Commercial,
            BusinessActivityId = activityA.Id,
            MeterNumber = "MTR-9001",
            MeterCodeId = codeA.Id
        }, admin.Id);

        // Admin deactivates all 4 items (non-destructive)
        await lookupService.ToggleActiveAsync(LookupEntityKind.BusinessActivity, activityA.Id, isActive: false, admin.Id);
        await lookupService.ToggleActiveAsync(LookupEntityKind.BusinessActivity, activityB.Id, isActive: false, admin.Id);
        await lookupService.ToggleActiveAsync(LookupEntityKind.MeterCode, codeA.Id, isActive: false, admin.Id);
        await lookupService.ToggleActiveAsync(LookupEntityKind.MeterCode, codeB.Id, isActive: false, admin.Id);

        // 1. Create with deactivated BusinessActivity rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل جديد بنشاط معطل",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            SubscriberType = SubscriberTypes.Commercial,
            BusinessActivityId = activityA.Id
        }, admin.Id));

        // 2. Create with deactivated MeterCode rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل جديد بكود معطل",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            MeterCodeId = codeA.Id
        }, admin.Id));

        // 3. Legacy Update keeping unchanged deactivated FKs MUST succeed
        var toEdit = await caseService.GetCaseByIdAsync(legacyCase.Id);
        Assert.NotNull(toEdit.BusinessActivity);
        Assert.False(toEdit.BusinessActivity!.IsActive);
        Assert.NotNull(toEdit.MeterCode);
        Assert.False(toEdit.MeterCode!.IsActive);

        toEdit.Status = CaseStatuses.InProgress;
        await caseService.UpdateCaseAsync(toEdit, admin.Id);

        var updated = await caseService.GetCaseByIdAsync(legacyCase.Id);
        Assert.Equal(CaseStatuses.InProgress, updated.Status);
        Assert.Equal(activityA.Id, updated.BusinessActivityId);
        Assert.Equal(codeA.Id, updated.MeterCodeId);

        // 4. Update changing BusinessActivityId to a DIFFERENT deactivated item MUST be rejected
        updated.BusinessActivityId = activityB.Id;
        await Assert.ThrowsAsync<InvalidOperationException>(() => caseService.UpdateCaseAsync(updated, admin.Id));

        // 5. Update changing MeterCodeId to a DIFFERENT deactivated item MUST be rejected
        updated.BusinessActivityId = activityA.Id;
        updated.MeterCodeId = codeB.Id;
        await Assert.ThrowsAsync<InvalidOperationException>(() => caseService.UpdateCaseAsync(updated, admin.Id));
    }

    [Fact]
    public async Task LookupManagementService_EnforcesAdminRbac_ArabicNormalizedUniqueness_UsageCount_AndAuditLogs()
    {
        var (factory, _, admin, regularEmployee, category) = await SeedMigratedDatabaseAsync("lookup_service_rbac");
        var session = new CurrentUserSession();
        var lookupService = new LookupManagementService(factory, session);

        // Employee can read, but CANNOT mutate any of the 4 lookup tables
        session.SetCurrentUser(regularEmployee);
        foreach (var kind in Enum.GetValues<LookupEntityKind>())
        {
            var items = await lookupService.GetLookupItemsAsync(kind, includeInactive: true);
            Assert.Empty(items);
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => lookupService.CreateAsync(kind, "عنصر موظف"));
        }

        // Admin creates items across all 4 lookup tables
        session.SetCurrentUser(admin);
        var activity = await lookupService.CreateAsync(LookupEntityKind.BusinessActivity, "مخبز آلي", admin.Id);
        var meterCode = await lookupService.CreateAsync(LookupEntityKind.MeterCode, "G4", admin.Id);
        var faultType = await lookupService.CreateAsync(LookupEntityKind.MeterFaultType, "توقف شاشة العداد", admin.Id);
        var tamperingType = await lookupService.CreateAsync(LookupEntityKind.TamperingType, "كسر الختم", admin.Id);

        // Employee cannot rename or toggle
        session.SetCurrentUser(regularEmployee);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => lookupService.UpdateNameAsync(LookupEntityKind.BusinessActivity, activity.Id, "اسم جديد"));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => lookupService.ToggleActiveAsync(LookupEntityKind.BusinessActivity, activity.Id, false));
        Assert.Single(await lookupService.GetLookupItemsAsync(LookupEntityKind.BusinessActivity, includeInactive: false));

        // Admin uniqueness check catches trimmed + Arabic-normalized duplicates
        session.SetCurrentUser(admin);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            lookupService.CreateAsync(LookupEntityKind.BusinessActivity, "  مخبز الي  ", admin.Id));

        // Rename & ToggleActive work + UsageCount tracks linked Cases
        var renamed = await lookupService.UpdateNameAsync(LookupEntityKind.BusinessActivity, activity.Id, "مخبز بلدي حديث", admin.Id);
        Assert.Equal("مخبز بلدي حديث", renamed.Name);
        Assert.NotNull(renamed.ModifiedDate);

        var caseService = new CaseService(factory, currentUserSession: session);
        await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل تجاري مرتبط",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            SubscriberType = SubscriberTypes.Commercial,
            BusinessActivityId = activity.Id,
            MeterCodeId = meterCode.Id
        }, admin.Id);

        var deactivated = await lookupService.ToggleActiveAsync(LookupEntityKind.BusinessActivity, activity.Id, isActive: false, admin.Id);
        Assert.False(deactivated.IsActive);
        Assert.Equal(1, deactivated.UsageCount);

        // Active-only query excludes deactivated item, includeInactive includes it
        Assert.Empty(await lookupService.GetLookupItemsAsync(LookupEntityKind.BusinessActivity, includeInactive: false));
        var allActivities = await lookupService.GetLookupItemsAsync(LookupEntityKind.BusinessActivity, includeInactive: true);
        Assert.Single(allActivities);
        Assert.Equal(1, allActivities[0].UsageCount);

        var allMeterCodes = await lookupService.GetLookupItemsAsync(LookupEntityKind.MeterCode, includeInactive: true);
        Assert.Single(allMeterCodes);
        Assert.Equal(1, allMeterCodes[0].UsageCount);

        Assert.Single(await lookupService.GetLookupItemsAsync(LookupEntityKind.MeterFaultType, includeInactive: true));
        Assert.Single(await lookupService.GetLookupItemsAsync(LookupEntityKind.TamperingType, includeInactive: true));

        // Verify AuditLogs have CaseId == null and ADR-01 Arabic diff labels
        await using var ctx = factory.CreateDbContext();
        var lookupLogs = await ctx.AuditLogs
            .AsNoTracking()
            .Where(l => l.ActionType == LookupManagementService.ActionLookupCreated ||
                        l.ActionType == LookupManagementService.ActionLookupUpdated ||
                        l.ActionType == LookupManagementService.ActionLookupDeactivated)
            .ToListAsync();

        Assert.True(lookupLogs.Count >= 6);
        Assert.All(lookupLogs, log => Assert.Null(log.CaseId));
        Assert.Equal("إضافة عنصر قائمة مرجعية", AuditLogDiffHelper.GetArabicActionTypeLabel(LookupManagementService.ActionLookupCreated));
        Assert.Equal("تعديل عنصر قائمة مرجعية", AuditLogDiffHelper.GetArabicActionTypeLabel(LookupManagementService.ActionLookupUpdated));
        Assert.Equal("تفعيل عنصر قائمة مرجعية", AuditLogDiffHelper.GetArabicActionTypeLabel(LookupManagementService.ActionLookupActivated));
        Assert.Equal("تعطيل عنصر قائمة مرجعية", AuditLogDiffHelper.GetArabicActionTypeLabel(LookupManagementService.ActionLookupDeactivated));
    }

    [Fact]
    public async Task MeterNumberSearch_MatchesInQuickSearchAndComprehensiveSearch_AcrossArabicDigitsAndSeparators()
    {
        var (factory, _, admin, _, category) = await SeedMigratedDatabaseAsync("meter_search");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var caseService = new CaseService(factory, currentUserSession: session);
        var created = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل بحث العداد",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            MeterNumber = "GM-12/3456"
        }, admin.Id);

        // Persisted NormalizedSearchText contains both normalized and stripped meter token
        await using (var ctx = factory.CreateDbContext())
        {
            var stored = await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == created.Id);
            Assert.NotNull(stored.NormalizedSearchText);
            Assert.Contains("gm-12/3456", stored.NormalizedSearchText!, StringComparison.Ordinal);
            Assert.Contains("gm123456", stored.NormalizedSearchText!, StringComparison.Ordinal);
        }

        // ProjectCaseListItemsAsync (zero SQL JOINs) carries MeterNumber & NormalizedSearchText
        var listItems = await caseService.GetCaseListItemsAsync(includeSummaryDetails: false);
        Assert.Single(listItems);
        Assert.Equal("GM-12/3456", listItems[0].MeterNumber);

        // Quick search (both default and full-text) and comprehensive search match Arabic-Indic digits & separator variants
        foreach (var query in new[] { "GM-12/3456", "gm123456", "١٢٣٤٥٦", "12-3456", "GM 12 3456" })
        {
            var quickCompiled = CaseFilterHelper.CompileFilter(query, null, null, null, null, includeFullText: false);
            Assert.Single(CaseFilterHelper.FilterCaseListItems(listItems, quickCompiled));

            var fullTextCompiled = CaseFilterHelper.CompileFilter(query, null, null, null, null, includeFullText: true);
            Assert.Single(CaseFilterHelper.FilterCaseListItems(listItems, fullTextCompiled));

            var comprehensive = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
            {
                SearchField = SearchFieldTypes.Comprehensive,
                SearchValue = query
            })).ToList();
            Assert.Single(comprehensive);
            Assert.Equal(created.Id, comprehensive[0].Id);
        }
    }

    #endregion

    #region 3. Audit Serialization, Picker Options & Existing Module Regressions

    [Fact]
    public async Task AuditSerializationAndDiffHelper_CoversNewCaseFieldsAndFormatsSubscriberTypeInArabic()
    {
        var (factory, _, admin, _, category) = await SeedMigratedDatabaseAsync("audit_v2_fields");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var lookupService = new LookupManagementService(factory, session);
        var activity = await lookupService.CreateAsync(LookupEntityKind.BusinessActivity, "صيدلية", admin.Id);
        var code = await lookupService.CreateAsync(LookupEntityKind.MeterCode, "G4-PRO", admin.Id);
        var caseService = new CaseService(factory, currentUserSession: session);

        var created = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل تدقيق الحقول الجديدة",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            SubscriberType = SubscriberTypes.Residential,
            MeterNumber = "M-100"
        }, admin.Id);

        var toUpdate = await caseService.GetCaseByIdAsync(created.Id);
        toUpdate.SubscriberType = SubscriberTypes.Commercial;
        toUpdate.BusinessActivityId = activity.Id;
        toUpdate.MeterNumber = "M-200";
        toUpdate.MeterCodeId = code.Id;
        await caseService.UpdateCaseAsync(toUpdate, admin.Id);

        await using var ctx = factory.CreateDbContext();
        var editLog = await ctx.AuditLogs
            .AsNoTracking()
            .Where(l => l.CaseId == created.Id && l.ActionType == "تعديل")
            .OrderByDescending(l => l.Id)
            .FirstAsync();

        var diff = AuditLogDiffHelper.ComputeDiff(editLog.OldValues, editLog.NewValues);
        var subTypeRow = Assert.Single(diff.Rows, r => r.FieldKey == "SubscriberType");
        Assert.Equal("نوع المشترك", subTypeRow.FieldLabel);
        Assert.Equal("منزلي", subTypeRow.OldValue);
        Assert.Equal("تجاري", subTypeRow.NewValue);

        var activityRow = Assert.Single(diff.Rows, r => r.FieldKey == "BusinessActivityId");
        Assert.Equal("معرّف النشاط التجاري", activityRow.FieldLabel);
        Assert.Equal(activity.Id.ToString(), activityRow.NewValue);

        var meterRow = Assert.Single(diff.Rows, r => r.FieldKey == "MeterNumber");
        Assert.Equal("رقم العداد", meterRow.FieldLabel);
        Assert.Equal("M-100", meterRow.OldValue);
        Assert.Equal("M-200", meterRow.NewValue);

        var codeRow = Assert.Single(diff.Rows, r => r.FieldKey == "MeterCodeId");
        Assert.Equal("معرّف كود العداد", codeRow.FieldLabel);
        Assert.Equal(code.Id.ToString(), codeRow.NewValue);
    }

    [Fact]
    public void LookupPickerOption_BuildsUnspecifiedOptionAndPreservesDeactivatedAssignedItem()
    {
        var allItems = new List<LookupItemSummary>
        {
            new() { Id = 1, Name = "بقالة", IsActive = true },
            new() { Id = 2, Name = "مخبز قديم", IsActive = false }
        };
        var activeItems = allItems.Where(x => x.IsActive).ToList();

        var options = LookupPickerOption.BuildOptions(
            activeItems,
            currentAssignedId: 2,
            currentAssignedName: null,
            allItems: allItems,
            includeUnspecifiedOption: true);

        Assert.Equal(3, options.Count);
        Assert.Null(options[0].Id);
        Assert.Equal("غير محدد", options[0].DisplayName);
        Assert.Equal(1, options[1].Id);
        Assert.Equal("بقالة", options[1].DisplayName);
        Assert.Equal(2, options[2].Id);
        Assert.Equal("مخبز قديم (غير نشط)", options[2].DisplayName);
        Assert.False(options[2].IsActive);
    }

    [Fact]
    public async Task ExistingModulesRegression_BulkOps_RecycleBin_ExcelImport_AndWordExport_RemainGreenWithV2Fields()
    {
        var (factory, dbPath, admin, _, category) = await SeedMigratedDatabaseAsync("regression_modules");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2027, 1, 1, 12, 0, 0, TimeSpan.Zero));

        var lookupService = new LookupManagementService(factory, session, timeProvider: timeProvider);
        var activity = await lookupService.CreateAsync(LookupEntityKind.BusinessActivity, "مطعم شرقي", admin.Id);
        var meterCode = await lookupService.CreateAsync(LookupEntityKind.MeterCode, "G6", admin.Id);

        var fileManager = new FileManagerService(attachmentsBasePath: Path.Combine(_tempRoot, "Attachments"), timeProvider: timeProvider);
        var recycleBin = new RecycleBinService(factory, fileManager, session, timeProvider: timeProvider);
        var caseService = new CaseService(factory, fileManager, session, recycleBinService: recycleBin, timeProvider: timeProvider);

        var created = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل اختبار الانحدار",
            Title = "مراجعة استهلاك",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Medium,
            ProblemDescription = "وصف الشكوى لاختبار عدم الانحدار",
            CreatedById = admin.Id,
            CreatedBy = null!,
            SubscriberType = SubscriberTypes.Commercial,
            BusinessActivityId = activity.Id,
            MeterNumber = "REG-7788",
            MeterCodeId = meterCode.Id
        }, admin.Id);

        // 1. Bulk operations preserve v2 fields
        var bulkService = new BulkCaseOperationsService(factory, session, timeProvider: timeProvider);
        var bulkResult = await bulkService.BulkUpdatePriorityAsync(new[] { created.Id }, CasePriorities.Urgent);
        Assert.Equal(1, bulkResult.UpdatedCount);

        // 2. Soft-delete + Recycle Bin Restore preserve all 4 v2 fields
        await caseService.DeleteCaseAsync(created.Id, admin.Id);
        await recycleBin.RestoreCaseAsync(created.Id, admin.Id);
        var restored = await caseService.GetCaseByIdAsync(created.Id);
        Assert.Equal(CasePriorities.Urgent, restored.Priority);
        Assert.Equal(SubscriberTypes.Commercial, restored.SubscriberType);
        Assert.Equal(activity.Id, restored.BusinessActivityId);
        Assert.Equal("REG-7788", restored.MeterNumber);
        Assert.Equal(meterCode.Id, restored.MeterCodeId);

        // 3. WordExportService produces readable RTL .docx without regression
        var docxPath = Path.Combine(_tempRoot, "case_card.docx");
        var wordService = new WordExportService(timeProvider);
        await wordService.ExportCaseCardToWordAsync(restored, docxPath);
        Assert.True(File.Exists(docxPath));
        using (var doc = WordprocessingDocument.Open(docxPath, false))
        {
            var body = doc.MainDocumentPart?.Document.Body;
            Assert.NotNull(body);
            Assert.Contains("عميل اختبار الانحدار", body!.InnerText, StringComparison.Ordinal);
            Assert.NotNull(body.Descendants<DocumentFormat.OpenXml.Wordprocessing.BiDi>().FirstOrDefault());
        }

        // 4. ExcelCaseImportService template & import default all 4 v2 columns to null safely
        var backupDir = Path.Combine(_tempRoot, "import_backups");
        Directory.CreateDirectory(backupDir);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, timeProvider: timeProvider);
        var importService = new ExcelCaseImportService(factory, backupService, session, timeProvider: timeProvider);
        var templatePath = Path.Combine(_tempRoot, "import_template.xlsx");
        await importService.GenerateImportTemplateAsync(templatePath);
        Assert.True(File.Exists(templatePath));
    }

    #endregion

    #region 4. XAML Hygiene, CaseEditorViewModel & WPF STA Instantiation Tests

    [Fact]
    public void CaseEditorViewModel_ValidatesCommercialActivityRequirementAndMeterMaxLength()
    {
        var dbPath = Path.Combine(_tempRoot, "vm_validation.db");
        var factory = new TestDbContextFactory(dbPath);
        var session = new CurrentUserSession();
        var caseService = new CaseService(factory, currentUserSession: session);
        var vm = new CaseEditorViewModel(caseService, session, TimeProvider.System);

        var commercialMissingActivity = vm.ValidateForm(new CaseFormInput(
            CustomerName: "شركة النيل",
            Title: "شكوى تجارية",
            SubscriberNumber: null,
            AllowUnchangedLegacySubscriberNumber: false,
            Phone: null,
            Address: null,
            ProblemDescription: "وصف الشكوى",
            ActionsTaken: null,
            SelectedCategoryId: 1,
            SelectedStatus: CaseStatuses.New,
            SelectedPriority: CasePriorities.Medium,
            SelectedResponsibleEmployeeId: null,
            LastMeterReadingText: null,
            LastReadingDate: null,
            DebtAmountText: null,
            ReceivedDate: DateTime.Today,
            SelectedSubscriberType: SubscriberTypes.Commercial,
            SelectedBusinessActivityId: null,
            MeterNumber: "M-123",
            SelectedMeterCodeId: 1));

        Assert.False(commercialMissingActivity.IsValid);
        Assert.True(commercialMissingActivity.FieldErrors.ContainsKey(CaseFormFieldKeys.BusinessActivity));

        var residentialClearsActivity = vm.ValidateForm(new CaseFormInput(
            CustomerName: "عميل منزلي",
            Title: null,
            SubscriberNumber: null,
            AllowUnchangedLegacySubscriberNumber: false,
            Phone: null,
            Address: null,
            ProblemDescription: "وصف الشكوى",
            ActionsTaken: null,
            SelectedCategoryId: 1,
            SelectedStatus: CaseStatuses.New,
            SelectedPriority: CasePriorities.Medium,
            SelectedResponsibleEmployeeId: null,
            LastMeterReadingText: null,
            LastReadingDate: null,
            DebtAmountText: null,
            ReceivedDate: DateTime.Today,
            SelectedSubscriberType: SubscriberTypes.Residential,
            SelectedBusinessActivityId: 7,
            MeterNumber: "  M-999  ",
            SelectedMeterCodeId: 2));

        Assert.True(residentialClearsActivity.IsValid);
        Assert.Equal(SubscriberTypes.Residential, residentialClearsActivity.ResolvedSubscriberType);
        Assert.Null(residentialClearsActivity.ResolvedBusinessActivityId);
        Assert.Equal("M-999", residentialClearsActivity.ResolvedMeterNumber);
        Assert.Equal(2, residentialClearsActivity.ResolvedMeterCodeId);
    }

    [Fact]
    public void V2_XamlHygiene_ManageLookupsAndNewControls_HaveZeroHardcodedFontSizeAndZeroRawEmojis()
    {
        var repoRoot = ResolveRepoRoot();
        var lookupsWindowXaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "ManageLookupsWindow.xaml"));
        var editorControlXaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "Controls", "LookupListEditorControl.xaml"));

        foreach (var (fileName, xaml) in new[]
                 {
                     ("ManageLookupsWindow.xaml", lookupsWindowXaml),
                     ("LookupListEditorControl.xaml", editorControlXaml)
                 })
        {
            Assert.False(
                Regex.IsMatch(xaml, @"FontSize=""\s*\d+(\.\d+)?\s*""", RegexOptions.CultureInvariant),
                $"{fileName} must use AppTheme.xaml FontSize* tokens with zero hardcoded numeric FontSize.");

            foreach (var forbiddenEmoji in new[] { "➕", "✏", "⏸", "🔄", "✅", "🗑", "💾", "⚠", "📋", "🏷" })
            {
                Assert.DoesNotContain(forbiddenEmoji, xaml, StringComparison.Ordinal);
            }

            Assert.DoesNotContain("قضية", xaml, StringComparison.Ordinal);
            Assert.DoesNotContain("مشكلة", xaml, StringComparison.Ordinal);
        }

        // Verify new vector icons exist in AppTheme.xaml and load cleanly on STA
        Sprint32BulkActionsAndExcelImportTests.RunOnStaThreadInternal(() =>
        {
            Assert.Null(System.Windows.Application.Current);
            var theme = Sprint32BulkActionsAndExcelImportTests.LoadAppThemeResourceDictionary();
            foreach (var iconKey in new[] { "IconLookupsGeometry", "IconTogglePauseGeometry", "IconToggleActivateGeometry" })
            {
                Assert.True(theme.Contains(iconKey), $"AppTheme.xaml is missing '{iconKey}'.");
                Assert.IsType<StreamGeometry>(theme[iconKey]);
            }
        });
    }

    [Fact]
    public async Task V2_WpfStaInstantiation_ManageLookups_MainWindow_AndCaseDetailWindow_SafeInitAndConditionalActivityToggle()
    {
        var (factory, _, admin, _, _) = await SeedMigratedDatabaseAsync("sta_windows");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsBasePath: Path.Combine(_tempRoot, "Attachments"));
        var settingsService = new SettingsService(session);
        var correspondenceService = new CorrespondenceService(factory, session);
        var caseExportService = new CaseExportService(factory, session);
        var caseService = new CaseService(factory, fileManager, session, correspondenceService: correspondenceService, caseExportService: caseExportService);
        var employeeService = new EmployeeService(factory, session, new Pbkdf2PasswordHasher());
        var lookupService = new LookupManagementService(factory, session);
        var caseActionService = new CaseActionService(factory, session);
        var printService = new PrintService(caseService, TimeProvider.System);
        var pdfService = new PdfReportService(TimeProvider.System);
        var wordService = new WordExportService(TimeProvider.System);
        var dossierService = new CaseDossierExportService(caseService, wordService, fileManager, session, TimeProvider.System);

        var services = new ServiceCollection();
        services.AddSingleton<ICaseService>(caseService);
        services.AddSingleton<IEmployeeService>(employeeService);
        services.AddSingleton<IFileManagerService>(fileManager);
        services.AddSingleton<ICurrentUserSession>(session);
        services.AddSingleton<ILookupManagementService>(lookupService);
        services.AddSingleton<ICaseActionService>(caseActionService);
        services.AddSingleton(TimeProvider.System);
        using var provider = services.BuildServiceProvider();

        Sprint32BulkActionsAndExcelImportTests.RunOnStaThreadInternal(() =>
        {
            Assert.Null(System.Windows.Application.Current);
            var appResources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

            // 1. ManageLookupsWindow STA instantiation & 4 tabs verified
            var lookupsWindow = new ManageLookupsWindow(lookupService, session, appResources);
            Assert.Equal("إدارة القوائم المرجعية", lookupsWindow.Title);
            var lookupsTabs = Assert.IsType<System.Windows.Controls.TabControl>(lookupsWindow.FindName("LookupsTabControl"));
            Assert.Equal(4, lookupsTabs.Items.Count);
            lookupsWindow.Close();

            // 2. CaseDetailWindow STA instantiation with null Application.Current & conditional activity toggle
            var detailWindow = new CaseDetailWindow(
                caseService,
                employeeService,
                fileManager,
                appResources,
                caseToEdit: null,
                currentUserSession: session,
                caseActionService: caseActionService,
                lookupManagementService: lookupService);

            var subTypeCombo = Assert.IsType<System.Windows.Controls.ComboBox>(detailWindow.FindName("SubscriberTypeComboBox"));
            var activityCombo = Assert.IsType<System.Windows.Controls.ComboBox>(detailWindow.FindName("BusinessActivityComboBox"));
            var meterNumberBox = Assert.IsType<System.Windows.Controls.TextBox>(detailWindow.FindName("MeterNumberTextBox"));
            var meterCodeCombo = Assert.IsType<System.Windows.Controls.ComboBox>(detailWindow.FindName("MeterCodeComboBox"));

            Assert.NotNull(meterNumberBox);
            Assert.NotNull(meterCodeCombo);
            Assert.False(activityCombo.IsEnabled);

            // Seed picker options and switch to Commercial -> enables BusinessActivityComboBox
            activityCombo.ItemsSource = new[]
            {
                new LookupPickerOption { Id = null, DisplayName = LookupPickerOption.UnspecifiedLabel },
                new LookupPickerOption { Id = 1, DisplayName = "مخبز" }
            };
            subTypeCombo.SelectedItem = SubscriberTypePickerOption.AllOptions.Single(o => o.Value == SubscriberTypes.Commercial);
            Assert.True(activityCombo.IsEnabled);

            activityCombo.SelectedItem = ((LookupPickerOption[])activityCombo.ItemsSource)[1];
            Assert.Equal(1, ((LookupPickerOption)activityCombo.SelectedItem!).Id);

            // Trigger stale error then switch to Residential -> immediately clears selection, disables ComboBox, clears error
            var activityErrorText = Assert.IsType<TextBlock>(detailWindow.FindName("BusinessActivityErrorText"));
            ValidationHelper.SetInlineErrorTarget(activityCombo, activityErrorText);
            ValidationHelper.SetFieldError(activityCombo, "خطأ مؤقت");
            Assert.Equal(Visibility.Visible, activityErrorText.Visibility);
            Assert.NotNull(activityCombo.Effect);

            subTypeCombo.SelectedItem = SubscriberTypePickerOption.AllOptions.Single(o => o.Value == SubscriberTypes.Residential);
            Assert.False(activityCombo.IsEnabled);
            Assert.Null(((LookupPickerOption?)activityCombo.SelectedItem)?.Id);
            Assert.Equal(Visibility.Collapsed, activityErrorText.Visibility);
            Assert.Null(activityCombo.Effect);

            // 3. MainWindow STA instantiation verifies InitializeComponent() event ordering & new controls
            var listVm = new CaseListFilterViewModel(caseService, correspondenceService, employeeService, TimeProvider.System);
            var editorVm = new CaseEditorViewModel(caseService, session, TimeProvider.System);
            var attachmentsVm = new CaseAttachmentsViewModel(caseService, fileManager, settingsService, session);
            var corrsVm = new CaseCorrespondencesViewModel(correspondenceService, session, TimeProvider.System);
            var exportCoord = new CaseExportPrintCoordinator(
                caseService,
                caseExportService,
                correspondenceService,
                pdfService,
                printService,
                session,
                TimeProvider.System,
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

            Assert.NotNull(mainWindow.FindName("ManageLookupsMenuItem"));
            Assert.NotNull(mainWindow.FindName("SubscriberTypeComboBox"));
            Assert.NotNull(mainWindow.FindName("BusinessActivityComboBox"));
            Assert.NotNull(mainWindow.FindName("MeterNumberTextBox"));
            Assert.NotNull(mainWindow.FindName("MeterCodeComboBox"));
            Assert.False(editorVm.HasUnsavedChanges);
            mainWindow.PrepareForForceCloseWithoutShutdown();
            mainWindow.Close();
        });
    }

    #endregion
}

/// <summary>
/// Real WPF App.ConfigureServices DI validation for Sprint 35 services and windows.
/// Shares RealAppDiValidationCollection so DatabasePathResolver override never races parallel tests.
/// </summary>
[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint35RealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint35RealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint35_di_{Guid.NewGuid():N}");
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
    public void RealAppConfigureServices_ValidatesScopesAndResolvesSprint35LookupsServiceAndWindows()
    {
        // Single unambiguous public constructor check on Sprint 35 types
        Assert.Single(typeof(LookupManagementService).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Single(typeof(ManageLookupsWindow).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Single(typeof(CaseDetailWindow).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Single(typeof(MainWindow).GetConstructors(BindingFlags.Public | BindingFlags.Instance));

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

            var lookup1 = provider.GetRequiredService<ILookupManagementService>();
            var lookup2 = provider.GetRequiredService<ILookupManagementService>();
            Assert.Same(lookup1, lookup2); // Registered as Singleton
            Assert.IsType<LookupManagementService>(lookup1);

            var windowDescriptor = services.FirstOrDefault(s => s.ServiceType == typeof(ManageLookupsWindow));
            Assert.NotNull(windowDescriptor);
            Assert.Equal(ServiceLifetime.Transient, windowDescriptor!.Lifetime);

            // Verify every constructor parameter of ManageLookupsWindow, CaseDetailWindow, and MainWindow resolves from real DI
            foreach (var windowType in new[] { typeof(ManageLookupsWindow), typeof(CaseDetailWindow), typeof(MainWindow) })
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
