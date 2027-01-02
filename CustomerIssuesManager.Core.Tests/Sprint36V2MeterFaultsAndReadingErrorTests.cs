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

public sealed class Sprint36V2MeterFaultsAndReadingErrorTests : IDisposable
{
    private const string Migration20Id = "20270101105304_AddV2LookupsAndCaseSubscriberMeterFields";
    private const string Migration21Id = "20270101113930_AddCaseMeterFaultsAndReadingErrors";
    private const string Migration22Id = "20270101120342_AddCaseTamperingAndSubscriberTransfers";
    private const string Migration23Id = "20270102153347_AddCorrespondenceAttachmentLink";

    private readonly string _tempRoot;

    public Sprint36V2MeterFaultsAndReadingErrorTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint36_{Guid.NewGuid():N}");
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
            PerformanceNumber = "3601",
            Role = EmployeeRoles.Employee,
            IsActive = true,
            CreatedDate = new DateTime(2026, 1, 1)
        };
        ctx.Employees.Add(emp);
        await ctx.SaveChangesAsync();

        var category = await ctx.IssueCategories.FirstAsync(c => c.Id == 9); // عطل عداد
        return (factory, dbPath, admin, emp, category);
    }

    private static async Task<Case> CreateSampleCaseAsync(
        CaseService caseService,
        int categoryId,
        int actorId,
        string customerName = "مشترك تجريبي")
    {
        var newCase = new Case
        {
            CustomerName = customerName,
            Title = "شكوى عداد",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = categoryId,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Medium,
            ProblemDescription = "وصف شكوى تجريبية لاختبار أعطال العداد وخطأ القراءة",
            ReceivedDate = new DateTime(2026, 1, 1),
            CreatedById = actorId,
            CreatedBy = null!
        };

        return await caseService.CreateCaseAsync(newCase, actorId);
    }

    #region 1. Migration #21 & Recycle Bin Cascade (T19)

    [Fact]
    public async Task T19_UpgradeFromMigration20ToMigration21_PreservesDataWithZeroPendingChanges()
    {
        var dbPath = Path.Combine(_tempRoot, "upgrade_20_to_21.db");
        var backupDir = Path.Combine(_tempRoot, "backups_20_to_21");
        Directory.CreateDirectory(backupDir);

        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration20Id);
            var appliedBefore = (await setupCtx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(20, appliedBefore.Count);
            Assert.Equal(Migration20Id, appliedBefore[^1]);
        }
        SqliteConnection.ClearAllPools();

        var preExistingTables = new[]
        {
            "Employees", "IssueCategories", "BusinessActivities", "MeterCodes", "MeterFaultTypes", "TamperingTypes",
            "Customers", "Cases", "Correspondences", "Attachments", "CaseActions", "AuditLogs", "SequenceCounters"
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
                INSERT INTO "MeterFaultTypes" ("Id", "Name", "IsActive", "CreatedDate")
                VALUES (1, 'توقف عداد', 1, '2026-01-01 08:00:00');
                INSERT INTO "Cases"
                    ("Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber", "CategoryId", "Status", "Priority",
                     "ProblemDescription", "ReceivedDate", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted",
                     "NormalizedSearchText", "NormalizedSubscriberDigits")
                VALUES
                    (1, '2026-01-0001', 'عميل من الترحيل 20', 'عطل عداد', '01/09/15/15/01/01/00', 9, 'جديدة', 'متوسطة',
                     'وصف الشكوى قبل الترحيل 21', '2026-01-01 00:00:00', '2026-01-01 09:00:00', 1, 1, 0,
                     '2026-01-0001', '01091515010100');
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
            Assert.Equal(new[] { Migration21Id, Migration22Id, Migration23Id }, result.AppliedMigrations);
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
                (string?)await ExecuteScalarAsync(conn, $"SELECT \"ProductVersion\" FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '{Migration21Id}';"));

            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"CaseMeterFaults\";")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"CaseMeterReadingErrors\";")));
        }
    }

    [Fact]
    public async Task T19_RecycleBin_SoftDeleteHides_RestoreRestores_PermanentDeleteCascadesFaultsAndReadingError()
    {
        var (factory, dbPath, admin, _, category) = await SeedMigratedDatabaseAsync("recycle_bin_cascade");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 6, 20, 10, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsBasePath: Path.Combine(_tempRoot, "Attachments"));
        var caseService = new CaseService(factory, fileManager, session, timeProvider: timeProvider);
        var recycleBinService = new RecycleBinService(factory, fileManager, session, timeProvider: timeProvider);
        var lookupService = new LookupManagementService(factory, session, timeProvider: timeProvider);
        var faultService = new CaseMeterFaultService(factory, session, timeProvider);
        var techService = new CaseTechnicalDetailsService(factory, session, timeProvider);

        var faultType = await lookupService.CreateAsync(LookupEntityKind.MeterFaultType, "توقف تام");
        var createdCase = await CreateSampleCaseAsync(caseService, category.Id, admin.Id);

        var fault = await faultService.AddFaultAsync(createdCase.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = faultType.Id,
            FaultStartDate = new DateTime(2026, 6, 1),
            MeterReturnDate = new DateTime(2026, 6, 10),
            Notes = "عطل قبل الحذف المؤقت"
        });

        await techService.SaveReadingErrorAsync(createdCase.Id, new SaveMeterReadingErrorRequest
        {
            WrongReading = 1200.50m,
            CorrectReading = 1100.25m,
            ErrorStartDate = new DateTime(2026, 5, 1),
            CorrectReadingDate = new DateTime(2026, 6, 1),
            CausedBy = "قارئ العداد",
            ConsumptionDifferenceHandling = "خصم الفرق في الفاتورة القادمة"
        });

        // Soft-delete the parent complaint -> global query filters hide both child tables & block mutations
        await caseService.DeleteCaseAsync(createdCase.Id, admin.Id);

        var hiddenFaults = await faultService.GetFaultsForCaseAsync(createdCase.Id);
        Assert.Empty(hiddenFaults.Faults);
        Assert.Null(await techService.GetReadingErrorForCaseAsync(createdCase.Id));

        await Assert.ThrowsAsync<KeyNotFoundException>(() => faultService.AddFaultAsync(createdCase.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = faultType.Id,
            FaultStartDate = new DateTime(2026, 6, 15)
        }));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => faultService.UpdateFaultAsync(fault.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = faultType.Id,
            FaultStartDate = new DateTime(2026, 6, 1),
            MeterReturnDate = new DateTime(2026, 6, 10)
        }));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => faultService.SoftDeleteFaultAsync(fault.Id));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => techService.SaveReadingErrorAsync(createdCase.Id, new SaveMeterReadingErrorRequest
        {
            WrongReading = 10m,
            CorrectReading = 5m,
            ErrorStartDate = new DateTime(2026, 6, 1),
            CorrectReadingDate = new DateTime(2026, 6, 2)
        }));
        await Assert.ThrowsAsync<KeyNotFoundException>(() => techService.DeleteReadingErrorAsync(createdCase.Id));

        // Restore -> both child records reappear intact
        await recycleBinService.RestoreCaseAsync(createdCase.Id, admin.Id);

        var restoredFaults = await faultService.GetFaultsForCaseAsync(createdCase.Id);
        var restoredFault = Assert.Single(restoredFaults.Faults);
        Assert.Equal(fault.Id, restoredFault.Id);
        Assert.Equal(9, restoredFault.FaultDays);

        var restoredError = await techService.GetReadingErrorForCaseAsync(createdCase.Id);
        Assert.NotNull(restoredError);
        Assert.Equal(100.25m, restoredError!.AbsoluteDifference);

        // Soft-delete then PermanentDelete -> cascades cleanly with zero orphaned rows
        await caseService.DeleteCaseAsync(createdCase.Id, admin.Id);
        await recycleBinService.PermanentDeleteCaseAsync(createdCase.Id, admin.Id);

        await using var verifyCtx = factory.CreateDbContext();
        Assert.Equal(0, await verifyCtx.CaseMeterFaults.IgnoreQueryFilters().CountAsync());
        Assert.Equal(0, await verifyCtx.CaseMeterReadingErrors.IgnoreQueryFilters().CountAsync());

        SqliteConnection.ClearAllPools();
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath)) { Pooling = false }.ToString();
        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        Assert.Null(await ExecuteScalarAsync(conn, "PRAGMA foreign_key_check;"));
    }

    #endregion

    #region 2. Meter Fault Calculator & Service Boundary Tests

    [Fact]
    public void MeterFaultCalculator_ClosedZeroDayOngoingAndOverlapBoundaries_WorkAccurately()
    {
        var today = new DateTime(2026, 1, 15);

        // Closed [Jan 1, Jan 10) = 9 days; zero-day [Jan 10, Jan 10) = 0 days; Return < Start rejected
        Assert.Equal(9, CaseMeterFaultCalculator.ComputeFaultDays(new DateTime(2026, 1, 1), new DateTime(2026, 1, 10), today));
        Assert.Equal(0, CaseMeterFaultCalculator.ComputeFaultDays(new DateTime(2026, 1, 10), new DateTime(2026, 1, 10), today));
        Assert.Throws<ArgumentException>(() =>
            CaseMeterFaultCalculator.ComputeFaultDays(new DateTime(2026, 1, 10), new DateTime(2026, 1, 9), today));

        // Ongoing [Jan 10, null) on Jan 10 = 1 day, on Jan 15 = 6 days; future Start rejected
        Assert.Equal(1, CaseMeterFaultCalculator.ComputeFaultDays(new DateTime(2026, 1, 10), null, new DateTime(2026, 1, 10)));
        Assert.Equal(6, CaseMeterFaultCalculator.ComputeFaultDays(new DateTime(2026, 1, 10), null, today));
        Assert.Throws<ArgumentException>(() =>
            CaseMeterFaultCalculator.ComputeFaultDays(new DateTime(2026, 1, 16), null, today));

        // Adjacent closed [Jan 1, Jan 10) + [Jan 10, Jan 20) -> valid
        Assert.False(CaseMeterFaultCalculator.DoIntervalsOverlap(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 10),
            new DateTime(2026, 1, 10), new DateTime(2026, 1, 20)));

        // Adjacent closed [Jan 1, Jan 10) + ongoing [Jan 10, null) -> valid
        Assert.False(CaseMeterFaultCalculator.DoIntervalsOverlap(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 10),
            new DateTime(2026, 1, 10), null));

        // Overlapping [Jan 1, Jan 11) + [Jan 10, Jan 20) -> overlap
        Assert.True(CaseMeterFaultCalculator.DoIntervalsOverlap(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 11),
            new DateTime(2026, 1, 10), new DateTime(2026, 1, 20)));

        // Overlapping [Jan 1, Jan 11) + ongoing [Jan 10, null) -> overlap
        Assert.True(CaseMeterFaultCalculator.DoIntervalsOverlap(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 11),
            new DateTime(2026, 1, 10), null));

        // Zero-day [Jan 5, Jan 5) inside [Jan 1, Jan 10) -> overlap; at boundary [Jan 10, Jan 10) -> adjacent (valid); same day -> overlap
        Assert.True(CaseMeterFaultCalculator.DoIntervalsOverlap(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 10),
            new DateTime(2026, 1, 5), new DateTime(2026, 1, 5)));
        Assert.False(CaseMeterFaultCalculator.DoIntervalsOverlap(
            new DateTime(2026, 1, 1), new DateTime(2026, 1, 10),
            new DateTime(2026, 1, 10), new DateTime(2026, 1, 10)));
        Assert.True(CaseMeterFaultCalculator.DoIntervalsOverlap(
            new DateTime(2026, 1, 10), new DateTime(2026, 1, 10),
            new DateTime(2026, 1, 10), new DateTime(2026, 1, 10)));

        // Total days sums closed + ongoing accurately
        var total = CaseMeterFaultCalculator.ComputeTotalFaultDays(new[]
        {
            new MeterFaultInterval(1, new DateTime(2026, 1, 1), new DateTime(2026, 1, 10)), // 9
            new MeterFaultInterval(2, new DateTime(2026, 1, 10), null)                     // 6 on Jan 15
        }, today);
        Assert.Equal(15, total);
    }

    [Fact]
    public async Task MeterFaultService_CrudValidationPartialUniqueIndexSoftDeleteAndDeactivatedLookup_EnforcedCorrectly()
    {
        var (factory, dbPath, admin, employee, category) = await SeedMigratedDatabaseAsync("meter_faults_service");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var caseService = new CaseService(factory, currentUserSession: session, timeProvider: timeProvider);
        var lookupService = new LookupManagementService(factory, session, timeProvider: timeProvider);
        var faultService = new CaseMeterFaultService(factory, session, timeProvider);

        var typeActive = await lookupService.CreateAsync(LookupEntityKind.MeterFaultType, "توقف شاشة");
        var typeToDeactivate = await lookupService.CreateAsync(LookupEntityKind.MeterFaultType, "توقف ميكانيكي قديم");

        // Switch to regular employee to confirm authenticated Employee can manage faults
        session.SetCurrentUser(employee);
        var c = await CreateSampleCaseAsync(caseService, category.Id, employee.Id);

        // 1. Add closed fault [Jan 1, Jan 10) with future BillingPeriodTo (allowed per guardrail #1!)
        var f1 = await faultService.AddFaultAsync(c.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeToDeactivate.Id,
            FaultStartDate = new DateTime(2026, 1, 1),
            MeterReturnDate = new DateTime(2026, 1, 10),
            BillingPeriodFrom = new DateTime(2026, 1, 1),
            BillingPeriodTo = new DateTime(2026, 1, 31), // future relative to Jan 15 -> MUST be accepted
            Notes = "فترة أولى"
        });
        Assert.Equal(9, f1.FaultDays);
        Assert.False(f1.IsOngoing);
        Assert.Equal("2026/01/10", f1.ReturnDateDisplay);

        // Reject BillingPeriodTo < BillingPeriodFrom
        await Assert.ThrowsAsync<ArgumentException>(() => faultService.AddFaultAsync(c.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeActive.Id,
            FaultStartDate = new DateTime(2026, 1, 10),
            MeterReturnDate = new DateTime(2026, 1, 12),
            BillingPeriodFrom = new DateTime(2026, 1, 20),
            BillingPeriodTo = new DateTime(2026, 1, 10)
        }));

        // Reject future FaultStartDate & Return < Start
        await Assert.ThrowsAsync<ArgumentException>(() => faultService.AddFaultAsync(c.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeActive.Id,
            FaultStartDate = new DateTime(2026, 1, 16)
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => faultService.AddFaultAsync(c.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeActive.Id,
            FaultStartDate = new DateTime(2026, 1, 12),
            MeterReturnDate = new DateTime(2026, 1, 11)
        }));

        // Reject overlapping closed period [Jan 5, Jan 12)
        await Assert.ThrowsAsync<ArgumentException>(() => faultService.AddFaultAsync(c.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeActive.Id,
            FaultStartDate = new DateTime(2026, 1, 5),
            MeterReturnDate = new DateTime(2026, 1, 12)
        }));

        // 2. Add adjacent ongoing fault [Jan 10, null) -> accepted, 6 days on Jan 15, «مستمر»
        var f2 = await faultService.AddFaultAsync(c.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeActive.Id,
            FaultStartDate = new DateTime(2026, 1, 10),
            MeterReturnDate = null
        });
        Assert.True(f2.IsOngoing);
        Assert.Equal("مستمر", f2.ReturnDateDisplay);
        Assert.Equal(6, f2.FaultDays);

        // Overview dynamically computes 9 + 6 = 15 days on Jan 15, and 9 + 7 = 16 days when TimeProvider advances to Jan 16
        var overviewJan15 = await faultService.GetFaultsForCaseAsync(c.Id);
        Assert.Equal(2, overviewJan15.Faults.Count);
        Assert.Equal(15, overviewJan15.TotalFaultDays);
        Assert.True(overviewJan15.HasOngoingFault);

        timeProvider.SetNow(new DateTimeOffset(2026, 1, 16, 12, 0, 0, TimeSpan.Zero));
        var overviewJan16 = await faultService.GetFaultsForCaseAsync(c.Id);
        Assert.Equal(16, overviewJan16.TotalFaultDays);
        Assert.Equal(7, overviewJan16.Faults[1].FaultDays);
        timeProvider.SetNow(new DateTimeOffset(2026, 1, 15, 12, 0, 0, TimeSpan.Zero));

        // 3. Second ongoing fault rejected by service AND enforced by SQLite partial unique index
        await Assert.ThrowsAsync<ArgumentException>(() => faultService.AddFaultAsync(c.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeActive.Id,
            FaultStartDate = new DateTime(2026, 1, 14),
            MeterReturnDate = null
        }));

        SqliteConnection.ClearAllPools();
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath)) { Pooling = false }.ToString();
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                $"""
                INSERT INTO "CaseMeterFaults"
                    ("CaseId", "FaultTypeId", "FaultStartDate", "MeterReturnDate", "CreatedDate", "IsDeleted")
                VALUES
                    ({c.Id}, {typeActive.Id}, '2026-01-14 00:00:00', NULL, '2026-01-15 12:00:00', 0);
                """;
            var sqliteEx = await Assert.ThrowsAsync<SqliteException>(() => cmd.ExecuteNonQueryAsync());
            Assert.Equal(19, sqliteEx.SqliteErrorCode); // SQLITE_CONSTRAINT
        }

        // 4. Guardrail #2: Soft-deleting the ongoing fault allows adding a new ongoing fault under partial unique index
        await faultService.SoftDeleteFaultAsync(f2.Id);
        var f3Ongoing = await faultService.AddFaultAsync(c.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeActive.Id,
            FaultStartDate = new DateTime(2026, 1, 12),
            MeterReturnDate = null,
            Notes = "عطل مستمر جديد بعد حذف السابق"
        });
        Assert.True(f3Ongoing.IsOngoing);
        Assert.Equal(4, f3Ongoing.FaultDays); // Jan 12..15 inclusive = 4 days

        // 5. Deactivated MeterFaultType rules & LookupManagementService UsageCount
        session.SetCurrentUser(admin);
        await lookupService.ToggleActiveAsync(LookupEntityKind.MeterFaultType, typeToDeactivate.Id, isActive: false);

        // LookupManagementService counts referencing rows in CaseMeterFaults.IgnoreQueryFilters()
        var faultTypeSummaries = await lookupService.GetLookupItemsAsync(LookupEntityKind.MeterFaultType, includeInactive: true);
        Assert.Equal(1, faultTypeSummaries.Single(x => x.Id == typeToDeactivate.Id).UsageCount);
        Assert.Equal(2, faultTypeSummaries.Single(x => x.Id == typeActive.Id).UsageCount); // f2 (soft-deleted) + f3 (active)

        session.SetCurrentUser(employee);

        // Reject deactivated FaultType on Add
        await Assert.ThrowsAsync<InvalidOperationException>(() => faultService.AddFaultAsync(c.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeToDeactivate.Id,
            FaultStartDate = new DateTime(2025, 12, 1),
            MeterReturnDate = new DateTime(2025, 12, 5)
        }));

        // Reject switching FK to deactivated FaultType on Update
        await Assert.ThrowsAsync<InvalidOperationException>(() => faultService.UpdateFaultAsync(f3Ongoing.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeToDeactivate.Id,
            FaultStartDate = new DateTime(2026, 1, 12),
            MeterReturnDate = null
        }));

        // Allow unchanged deactivated FaultTypeId on legacy Update (self-edit excludes own Id!)
        var updatedLegacy = await faultService.UpdateFaultAsync(f1.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = typeToDeactivate.Id,
            FaultStartDate = new DateTime(2026, 1, 1),
            MeterReturnDate = new DateTime(2026, 1, 11), // extends to Jan 11 (still adjacent to Jan 12)
            Notes = "تم تحديث الملاحظة مع الاحتفاظ بنوع العطل المعطّل"
        });
        Assert.Equal(10, updatedLegacy.FaultDays);
        Assert.Equal(typeToDeactivate.Id, updatedLegacy.FaultTypeId);

        // Verify AuditLogs written and AuditLogDiffHelper labels
        await using var auditCtx = factory.CreateDbContext();
        var faultAudits = await auditCtx.AuditLogs
            .Where(l => l.CaseId == c.Id && l.ActionType.StartsWith("MeterFault"))
            .ToListAsync();
        Assert.True(faultAudits.Count >= 4); // f1 add, f2 add, f2 delete, f3 add, f1 update
        Assert.Equal("إضافة عطل عداد", AuditLogDiffHelper.GetArabicActionTypeLabel(CaseMeterFaultService.ActionMeterFaultCreated));
        Assert.Equal("تعديل عطل عداد", AuditLogDiffHelper.GetArabicActionTypeLabel(CaseMeterFaultService.ActionMeterFaultUpdated));
        Assert.Equal("حذف عطل عداد", AuditLogDiffHelper.GetArabicActionTypeLabel(CaseMeterFaultService.ActionMeterFaultDeleted));
        Assert.Equal("نوع عطل العداد", AuditLogDiffHelper.GetArabicFieldLabel("FaultTypeName"));
    }

    #endregion

    #region 3. Reading Error Calculator & Service Boundary Tests

    [Fact]
    public void MeterReadingErrorCalculator_CalendarMonthsLeapYearsAndDecimalDirections_WorkAccurately()
    {
        // Leap year Feb (29 days) vs non-leap Feb (28 days)
        var leapMonth = MeterReadingErrorCalculator.Calculate(100m, 100m, new DateTime(2024, 1, 31), new DateTime(2024, 2, 29));
        Assert.Equal(29, leapMonth.TotalDays);
        Assert.Equal(1, leapMonth.CalendarMonths);
        Assert.Equal(0, leapMonth.RemainingDays);
        Assert.Equal("شهر واحد (29 يوماً)", leapMonth.DurationDisplayArabic);
        Assert.Equal(0m, leapMonth.AbsoluteDifference);
        Assert.Equal(MeterReadingErrorDirection.NoDifference, leapMonth.Direction);
        Assert.Equal("لا يوجد فرق", leapMonth.DirectionDisplayArabic);

        var nonLeapMonth = MeterReadingErrorCalculator.Calculate(100m, 100m, new DateTime(2025, 1, 31), new DateTime(2025, 2, 28));
        Assert.Equal(28, nonLeapMonth.TotalDays);
        Assert.Equal(1, nonLeapMonth.CalendarMonths);
        Assert.Equal(0, nonLeapMonth.RemainingDays);

        // 2 calendar months across leap vs non-leap
        var twoMonthsLeap = MeterReadingErrorCalculator.Calculate(200m, 150m, new DateTime(2024, 1, 15), new DateTime(2024, 3, 15));
        Assert.Equal(60, twoMonthsLeap.TotalDays);
        Assert.Equal(2, twoMonthsLeap.CalendarMonths);
        Assert.Equal(0, twoMonthsLeap.RemainingDays);

        var twoMonthsNonLeap = MeterReadingErrorCalculator.Calculate(200m, 150m, new DateTime(2025, 1, 15), new DateTime(2025, 3, 15));
        Assert.Equal(59, twoMonthsNonLeap.TotalDays);
        Assert.Equal(2, twoMonthsNonLeap.CalendarMonths);
        Assert.Equal(0, twoMonthsNonLeap.RemainingDays);

        // 3 months + 12 days across 31/30-day months (May 1 -> Aug 13 = 31 + 30 + 31 + 12 = 104 days)
        var multi = MeterReadingErrorCalculator.Calculate(1250.75m, 1100.25m, new DateTime(2026, 5, 1), new DateTime(2026, 8, 13));
        Assert.Equal(104, multi.TotalDays);
        Assert.Equal(3, multi.CalendarMonths);
        Assert.Equal(12, multi.RemainingDays);
        Assert.Equal("3 أشهر و12 يوماً (104 يوماً)", multi.DurationDisplayArabic);
        Assert.Equal(150.50m, multi.AbsoluteDifference);
        Assert.Equal(MeterReadingErrorDirection.InFavorOfSubscriber, multi.Direction);
        Assert.Equal("لصالح المشترك (يُرد له)", multi.DirectionDisplayArabic);

        // Reversed -> AgainstSubscriber («عليه») + short duration (15 days)
        var against = MeterReadingErrorCalculator.Calculate(1100.25m, 1250.75m, new DateTime(2026, 6, 1), new DateTime(2026, 6, 16));
        Assert.Equal(15, against.TotalDays);
        Assert.Equal(0, against.CalendarMonths);
        Assert.Equal(15, against.RemainingDays);
        Assert.Equal("15 يوماً", against.DurationDisplayArabic);
        Assert.Equal(150.50m, against.AbsoluteDifference);
        Assert.Equal(MeterReadingErrorDirection.AgainstSubscriber, against.Direction);
        Assert.Equal("عليه", against.DirectionDisplayArabic);

        // Reject invalid bounds
        Assert.Throws<ArgumentException>(() =>
            MeterReadingErrorCalculator.Calculate(-1m, 10m, new DateTime(2026, 1, 1), new DateTime(2026, 1, 2)));
        Assert.Throws<ArgumentException>(() =>
            MeterReadingErrorCalculator.Calculate(10m, -0.5m, new DateTime(2026, 1, 1), new DateTime(2026, 1, 2)));
        Assert.Throws<ArgumentException>(() =>
            MeterReadingErrorCalculator.Calculate(10m, 10m, new DateTime(2026, 1, 10), new DateTime(2026, 1, 9)));
    }

    [Fact]
    public async Task TechnicalDetailsService_ReadingErrorUpsertOptionalFieldsDeleteAndAudit_WorkAccurately()
    {
        var (factory, _, _, employee, category) = await SeedMigratedDatabaseAsync("reading_error_service");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 8, 20, 10, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(employee);

        var caseService = new CaseService(factory, currentUserSession: session, timeProvider: timeProvider);
        var techService = new CaseTechnicalDetailsService(factory, session, timeProvider);

        var c = await CreateSampleCaseAsync(caseService, category.Id, employee.Id);
        Assert.Null(await techService.GetReadingErrorForCaseAsync(c.Id));

        // Reject future dates, reversed dates, and negative readings
        await Assert.ThrowsAsync<ArgumentException>(() => techService.SaveReadingErrorAsync(c.Id, new SaveMeterReadingErrorRequest
        {
            WrongReading = 100m,
            CorrectReading = 90m,
            ErrorStartDate = new DateTime(2026, 8, 21),
            CorrectReadingDate = new DateTime(2026, 8, 22)
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => techService.SaveReadingErrorAsync(c.Id, new SaveMeterReadingErrorRequest
        {
            WrongReading = 100m,
            CorrectReading = 90m,
            ErrorStartDate = new DateTime(2026, 8, 10),
            CorrectReadingDate = new DateTime(2026, 8, 9)
        }));
        await Assert.ThrowsAsync<ArgumentException>(() => techService.SaveReadingErrorAsync(c.Id, new SaveMeterReadingErrorRequest
        {
            WrongReading = -5m,
            CorrectReading = 90m,
            ErrorStartDate = new DateTime(2026, 8, 1),
            CorrectReadingDate = new DateTime(2026, 8, 10)
        }));

        // Create with optional CausedBy & ConsumptionDifferenceHandling left blank/whitespace -> normalized to null
        var created = await techService.SaveReadingErrorAsync(c.Id, new SaveMeterReadingErrorRequest
        {
            WrongReading = 1250.75m,
            CorrectReading = 1100.25m,
            CausedBy = "   ",
            ErrorStartDate = new DateTime(2026, 5, 1),
            CorrectReadingDate = new DateTime(2026, 8, 13),
            ConsumptionDifferenceHandling = "  "
        });
        Assert.Null(created.CausedBy);
        Assert.Null(created.ConsumptionDifferenceHandling);
        Assert.Equal(150.50m, created.AbsoluteDifference);
        Assert.Equal("لصالح المشترك (يُرد له)", created.DirectionDisplayArabic);
        Assert.Equal("3 أشهر و12 يوماً (104 يوماً)", created.DurationDisplayArabic);

        // Upsert updates the same 1:0..1 row (no duplicate row)
        var updated = await techService.SaveReadingErrorAsync(c.Id, new SaveMeterReadingErrorRequest
        {
            WrongReading = 1100.25m,
            CorrectReading = 1250.75m,
            CausedBy = "  خطأ إدخال  ",
            ErrorStartDate = new DateTime(2026, 8, 1),
            CorrectReadingDate = new DateTime(2026, 8, 16),
            ConsumptionDifferenceHandling = "  تعديل القراءة بالنظام  "
        });
        Assert.Equal(created.Id, updated.Id);
        Assert.Equal("خطأ إدخال", updated.CausedBy);
        Assert.Equal("تعديل القراءة بالنظام", updated.ConsumptionDifferenceHandling);
        Assert.Equal("عليه", updated.DirectionDisplayArabic);
        Assert.Equal("15 يوماً", updated.DurationDisplayArabic);

        await using (var checkCtx = factory.CreateDbContext())
        {
            Assert.Equal(1, await checkCtx.CaseMeterReadingErrors.CountAsync(e => e.CaseId == c.Id));
        }

        // Delete removes the record and returns false on second delete
        Assert.True(await techService.DeleteReadingErrorAsync(c.Id));
        Assert.False(await techService.DeleteReadingErrorAsync(c.Id));
        Assert.Null(await techService.GetReadingErrorForCaseAsync(c.Id));

        // Verify AuditLogs & AuditLogDiffHelper labels
        await using var auditCtx = factory.CreateDbContext();
        var readingAudits = await auditCtx.AuditLogs
            .Where(l => l.CaseId == c.Id && l.ActionType.StartsWith("MeterReadingError"))
            .OrderBy(l => l.Id)
            .Select(l => l.ActionType)
            .ToListAsync();
        Assert.Equal(
            new[]
            {
                CaseTechnicalDetailsService.ActionReadingErrorCreated,
                CaseTechnicalDetailsService.ActionReadingErrorUpdated,
                CaseTechnicalDetailsService.ActionReadingErrorDeleted
            },
            readingAudits);
        Assert.Equal("تسجيل خطأ قراءة عداد", AuditLogDiffHelper.GetArabicActionTypeLabel(CaseTechnicalDetailsService.ActionReadingErrorCreated));
        Assert.Equal("القراءة الخاطئة", AuditLogDiffHelper.GetArabicFieldLabel("WrongReading"));
        Assert.Equal("اتجاه الفرق", AuditLogDiffHelper.GetArabicFieldLabel("Direction"));
    }

    #endregion

    #region 4. XAML Hygiene & Headless STA Instantiation Tests

    [Fact]
    public void V2_XamlHygiene_TechnicalDetailsPanels_HaveZeroHardcodedFontSizeZeroEmojisAndAdr01Terminology()
    {
        var repoRoot = ResolveRepoRoot();
        var controlFiles = new[]
        {
            "CaseTechnicalDetailsPanel.xaml",
            "CaseMeterFaultsPanel.xaml",
            "CaseReadingErrorPanel.xaml"
        };

        foreach (var fileName in controlFiles)
        {
            var xaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "Controls", fileName));

            Assert.False(
                Regex.IsMatch(xaml, @"FontSize=""\s*\d+(\.\d+)?\s*""", RegexOptions.CultureInvariant),
                $"{fileName} must use AppTheme.xaml FontSize* tokens with zero hardcoded numeric FontSize.");

            foreach (var forbiddenEmoji in new[] { "➕", "✏", "⏸", "🔄", "✅", "🗑", "💾", "⚠", "📋", "🏷", "🕒", "📎", "✉", "🔧", "📊" })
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
            foreach (var iconKey in new[] { "IconMeterFaultGeometry", "IconReadingErrorGeometry", "IconTechnicalDetailsGeometry" })
            {
                Assert.True(theme.Contains(iconKey), $"AppTheme.xaml is missing '{iconKey}'.");
                Assert.IsType<StreamGeometry>(theme[iconKey]);
            }
        });
    }

    [Fact]
    public async Task V2_WpfStaInstantiation_TechnicalDetailsPanel_MainWindow_AndCaseDetailWindow_WorkCleanlyWithNullAppCurrent()
    {
        var (factory, _, admin, _, _) = await SeedMigratedDatabaseAsync("sta_sprint36");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 8, 20, 10, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsBasePath: Path.Combine(_tempRoot, "Attachments"));
        var settingsService = new SettingsService(session);
        var correspondenceService = new CorrespondenceService(factory, session);
        var caseExportService = new CaseExportService(factory, session);
        var caseService = new CaseService(factory, fileManager, session, correspondenceService: correspondenceService, caseExportService: caseExportService);
        var employeeService = new EmployeeService(factory, session, new Pbkdf2PasswordHasher());
        var lookupService = new LookupManagementService(factory, session, timeProvider: timeProvider);
        var caseActionService = new CaseActionService(factory, session, timeProvider: timeProvider);
        var meterFaultService = new CaseMeterFaultService(factory, session, timeProvider);
        var technicalDetailsService = new CaseTechnicalDetailsService(factory, session, timeProvider);
        var printService = new PrintService(caseService, timeProvider);
        var pdfService = new PdfReportService(timeProvider);
        var wordService = new WordExportService(timeProvider);
        var dossierService = new CaseDossierExportService(caseService, wordService, fileManager, session, timeProvider);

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

            // 1. Standalone CaseTechnicalDetailsPanel STA instantiation + live computed summary + dirty tracking
            var techPanel = new CaseTechnicalDetailsPanel(appResources);
            techPanel.Initialize(meterFaultService, technicalDetailsService, lookupService, session, timeProvider);
            Assert.False(techPanel.HasUnsavedChanges);
            var subTabs = Assert.IsType<System.Windows.Controls.TabControl>(techPanel.FindName("TechnicalSubTabControl"));
            Assert.Equal(4, subTabs.Items.Count);
            Assert.False(subTabs.IsEnabled);

            var readingPanel = Assert.IsType<CaseReadingErrorPanel>(techPanel.FindName("ReadingErrorPanel"));
            var wrongBox = Assert.IsType<System.Windows.Controls.TextBox>(readingPanel.FindName("WrongReadingTextBox"));
            var correctBox = Assert.IsType<System.Windows.Controls.TextBox>(readingPanel.FindName("CorrectReadingTextBox"));
            var startPicker = Assert.IsType<DatePicker>(readingPanel.FindName("ErrorStartDatePicker"));
            var endPicker = Assert.IsType<DatePicker>(readingPanel.FindName("CorrectReadingDatePicker"));
            var diffText = Assert.IsType<TextBlock>(readingPanel.FindName("ComputedDifferenceTextBlock"));
            var dirText = Assert.IsType<TextBlock>(readingPanel.FindName("ComputedDirectionTextBlock"));
            var durText = Assert.IsType<TextBlock>(readingPanel.FindName("ComputedDurationTextBlock"));

            wrongBox.Text = "1250.75";
            correctBox.Text = "1100.25";
            startPicker.SelectedDate = new DateTime(2026, 5, 1);
            endPicker.SelectedDate = new DateTime(2026, 8, 13);

            Assert.True(techPanel.HasUnsavedChanges);
            Assert.Equal("150.5", diffText.Text);
            Assert.Equal("لصالح المشترك (يُرد له)", dirText.Text);
            Assert.Equal("3 أشهر و12 يوماً (104 يوماً)", durText.Text);

            techPanel.DiscardUnsavedChanges();
            Assert.False(techPanel.HasUnsavedChanges);

            // 2. CaseDetailWindow STA instantiation with null Application.Current (including omitted optional services fallback)
            var detailWindowFallback = new CaseDetailWindow(
                caseService,
                employeeService,
                fileManager,
                appResources,
                caseToEdit: null,
                currentUserSession: session,
                caseActionService: caseActionService,
                lookupManagementService: lookupService);

            var detailTabs = Assert.IsType<System.Windows.Controls.TabControl>(detailWindowFallback.FindName("DetailTabControl"));
            Assert.Equal(6, detailTabs.Items.Count);
            var detailTechTab = Assert.IsType<TabItem>(detailWindowFallback.FindName("TechnicalDetailsTabItem"));
            Assert.Equal("بيانات العداد والنقل", detailTechTab.Header);
            var detailTechPanel = Assert.IsType<CaseTechnicalDetailsPanel>(detailWindowFallback.FindName("TechnicalDetailsPanel"));
            var detailEmptyTitle = Assert.IsType<TextBlock>(detailTechPanel.FindName("EmptyStateTitleTextBlock"));
            Assert.Equal("احفظ الشكوى أولاً لإضافة بيانات العداد أو النقل", detailEmptyTitle.Text);
            detailWindowFallback.Close();

            // 3. MainWindow STA instantiation verifies 6th tab & clean initial dirty state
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

            var mainTabs = Assert.IsType<System.Windows.Controls.TabControl>(mainWindow.FindName("CaseDetailsTabControl"));
            Assert.Equal(6, mainTabs.Items.Count);
            var mainTechTab = Assert.IsType<TabItem>(mainWindow.FindName("TechnicalDetailsTabItem"));
            Assert.Equal("بيانات العداد والنقل", mainTechTab.Header);
            var mainTechPanel = Assert.IsType<CaseTechnicalDetailsPanel>(mainWindow.FindName("TechnicalDetailsPanel"));
            Assert.False(mainTechPanel.HasUnsavedChanges);
            Assert.False(editorVm.HasUnsavedChanges);
            mainWindow.PrepareForForceCloseWithoutShutdown();
            mainWindow.Close();
        });
    }

    #endregion
}

[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint36RealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint36RealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint36_di_{Guid.NewGuid():N}");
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
    public void RealAppConfigureServices_ValidatesScopesAndResolvesSprint36ServicesAsSingletons()
    {
        Assert.Single(typeof(CaseMeterFaultService).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Single(typeof(CaseTechnicalDetailsService).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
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

            var fault1 = provider.GetRequiredService<ICaseMeterFaultService>();
            var fault2 = provider.GetRequiredService<ICaseMeterFaultService>();
            Assert.Same(fault1, fault2);
            Assert.IsType<CaseMeterFaultService>(fault1);

            var tech1 = provider.GetRequiredService<ICaseTechnicalDetailsService>();
            var tech2 = provider.GetRequiredService<ICaseTechnicalDetailsService>();
            Assert.Same(tech1, tech2);
            Assert.IsType<CaseTechnicalDetailsService>(tech1);

            foreach (var windowType in new[] { typeof(CaseDetailWindow), typeof(MainWindow) })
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
