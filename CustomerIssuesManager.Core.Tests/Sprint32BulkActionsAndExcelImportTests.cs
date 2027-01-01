using ClosedXML.Excel;
using CustomerIssuesManager;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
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
using System.Xml.Linq;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint32BulkActionsAndExcelImportTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint32BulkActionsAndExcelImportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint32_{Guid.NewGuid():N}");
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

        public FakeTimeProvider(DateTimeOffset initial) => _now = initial;

        public void SetNow(DateTimeOffset value) => _now = value;
        public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class FailingBackupService : IBackupService
    {
        private readonly string _backupDir;
        public int PreImportCallCount { get; private set; }

        public FailingBackupService(string backupDir) => _backupDir = backupDir;

        public string GetBackupDirectory() => _backupDir;
        public Task CreateBackupAsync() => throw new NotImplementedException();
        public Task CreateAutomaticBackupAsync() => throw new NotImplementedException();
        public Task<AutomaticBackupResult> CreateStartupBackupIfNeededAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<AutomaticBackupResult> CreateExitBackupIfChangedAsync(IProgress<string>? progress = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public bool HasDatabaseChangedSinceLastBackup() => false;
        public Task<FullBackupEstimate> EstimateFullBackupAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<FullBackupResult> CreateFullBackupAsync(string? destinationZipPath = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<FullBackupResult> CreateFullBackupAsync(string? destinationZipPath, IProgress<FullBackupProgressInfo>? progress, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<string> CreatePreMigrationBackupAsync(string databasePath, string? backupDirectory = null) => throw new NotImplementedException();
        public Task<string> CreatePreMaintenanceBackupAsync(string? databasePath = null, string? backupDirectory = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<string> CreatePreImportBackupAsync(string? databasePath = null, string? backupDirectory = null, CancellationToken cancellationToken = default)
        {
            PreImportCallCount++;
            throw new IOException("محاكاة فشل القرص أثناء النسخ الاحتياطي الإلزامي");
        }
        public IReadOnlyList<BackupFileInfo> GetAvailableBackups() => Array.Empty<BackupFileInfo>();
        public BackupHealthStatus GetBackupHealthStatus() => new();
        public Task<BackupValidationResult> ValidateBackupFileAsync(string backupFilePath, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BackupRestorePreview> InspectRestoreImpactAsync(string backupFilePath, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<BackupRestoreResult> RestoreBackupAsync(string backupFilePath, Func<Task>? releaseConnectionsAsync = null, Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public void CleanupOldBackups() { }
        public void CleanupOldBackupsOnStartup() { }
        public Task<BackupArtifactCleanupResult> CleanupBackupArtifactsAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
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

        throw new InvalidOperationException("Could not locate repository root containing CustomerIssuesManager.sln.");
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
            throw new AggregateException("STA test failed.", captured);
        }
    }

    internal static ResourceDictionary LoadAppThemeResourceDictionary()
    {
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        var themePath = Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager", "Styles", "AppTheme.xaml");
        var xaml = File.ReadAllText(themePath);
        var qualifiedXaml = xaml.Replace(
            "xmlns:local=\"clr-namespace:CustomerIssuesManager\"",
            "xmlns:local=\"clr-namespace:CustomerIssuesManager;assembly=CustomerIssuesManager\"",
            StringComparison.Ordinal);
        return Assert.IsType<ResourceDictionary>(XamlReader.Parse(qualifiedXaml));
    }

    internal static ResourceDictionary LoadMergedAppResources()
    {
        var theme = LoadAppThemeResourceDictionary();
        var appXamlPath = Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager", "App.xaml");
        var appDoc = XDocument.Load(appXamlPath);

        XNamespace wpfNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        var appDictElement = appDoc.Root?
            .Element(wpfNs + "Application.Resources")?
            .Element(wpfNs + "ResourceDictionary");
        Assert.NotNull(appDictElement);

        var clonedDictElement = new XElement(appDictElement!);
        clonedDictElement.Elements(wpfNs + "ResourceDictionary.MergedDictionaries").Remove();

        // Carry namespace declarations from <Application> onto <ResourceDictionary>
        foreach (var attr in appDoc.Root!.Attributes().Where(a => a.IsNamespaceDeclaration))
        {
            if (clonedDictElement.Attribute(attr.Name) == null)
            {
                clonedDictElement.SetAttributeValue(attr.Name, attr.Value);
            }
        }

        // Qualify all CustomerIssuesManager clr-namespace declarations with assembly=CustomerIssuesManager for standalone XamlReader.Parse
        var qualifiedAppDictXaml = Regex.Replace(
            clonedDictElement.ToString(),
            @"clr-namespace:(CustomerIssuesManager(?:\.[^"";\s]+)?)(?="")",
            "clr-namespace:$1;assembly=CustomerIssuesManager",
            RegexOptions.CultureInvariant);

        var merged = Assert.IsType<ResourceDictionary>(XamlReader.Parse(qualifiedAppDictXaml));
        merged.MergedDictionaries.Add(theme);
        return merged;
    }

    internal static void RunOnStaThreadInternal(Action action) => RunOnStaThread(action);

    private async Task<(TestDbContextFactory Factory, string DbPath, string BackupDir, Employee Admin, Employee RegularEmployee, Employee InactiveEmployee)> SeedDatabaseAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var backupDir = Path.Combine(_tempRoot, $"{name}_backups");
        Directory.CreateDirectory(backupDir);

        var factory = new TestDbContextFactory(dbPath);
        await using var ctx = factory.CreateDbContext();
        await ctx.Database.MigrateAsync();

        var admin = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
        admin.Role = EmployeeRoles.Admin;
        admin.IsActive = true;

        var emp = new Employee
        {
            Name = "موظف متابعة نشط",
            Position = "موظف",
            PerformanceNumber = "EMP-32-ACTIVE",
            Role = EmployeeRoles.Employee,
            IsActive = true
        };

        var inactiveEmp = new Employee
        {
            Name = "موظف موقوف",
            Position = "موظف",
            PerformanceNumber = "EMP-32-INACTIVE",
            Role = EmployeeRoles.Employee,
            IsActive = false
        };

        ctx.Employees.AddRange(emp, inactiveEmp);
        await ctx.SaveChangesAsync();

        return (factory, dbPath, backupDir, admin, emp, inactiveEmp);
    }

    // =========================================================================
    // T30 — Admin RBAC Enforcement on ALL Bulk Actions & Excel Import
    // =========================================================================

    [Fact]
    public async Task T30_AdminRbacEnforcement_RejectsEmployeeAndUnauthenticated_WithZeroDbMutations()
    {
        var (factory, dbPath, backupDir, admin, regularEmp, _) = await SeedDatabaseAsync("rbac_gate");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 10, 9, 0, 0, TimeSpan.Zero));

        int seededCaseId;
        await using (var ctx = factory.CreateDbContext())
        {
            var c = new Case
            {
                CaseNumber = "2026-11-0001",
                CustomerName = "عميل اختبار صلاحيات",
                Title = "موضوع اختبار",
                ProblemDescription = "وصف اختبار",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                CreatedById = admin.Id,
                CreatedBy = null!,
                CreatedDate = timeProvider.GetLocalNow().DateTime
            };
            ctx.Cases.Add(c);
            await ctx.SaveChangesAsync();
            seededCaseId = c.Id;
        }

        var dummyXlsx = Path.Combine(_tempRoot, "rbac_test.xlsx");

        foreach (var sessionMode in new[] { "Unauthenticated", "Employee" })
        {
            var session = new CurrentUserSession();
            if (sessionMode == "Employee")
            {
                session.SetCurrentUser(regularEmp);
            }

            var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, timeProvider: timeProvider);
            var bulkService = new BulkCaseOperationsService(factory, session, timeProvider: timeProvider);
            var importService = new ExcelCaseImportService(factory, backupService, session, timeProvider: timeProvider);

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                bulkService.BulkUpdateStatusAsync(new[] { seededCaseId }, CaseStatuses.Solved));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                bulkService.BulkAssignEmployeeAsync(new[] { seededCaseId }, regularEmp.Id));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                bulkService.BulkUpdateCategoryAsync(new[] { seededCaseId }, 2));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                bulkService.BulkUpdatePriorityAsync(new[] { seededCaseId }, CasePriorities.Urgent));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                bulkService.BulkSoftDeleteAsync(new[] { seededCaseId }));

            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                importService.GenerateImportTemplateAsync(dummyXlsx));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                importService.PreviewImportAsync(dummyXlsx));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
                importService.ExecuteImportAsync(dummyXlsx));
        }

        // Verify 0 DB mutations occurred
        await using (var verifyCtx = factory.CreateDbContext())
        {
            var reloaded = await verifyCtx.Cases.AsNoTracking().SingleAsync(c => c.Id == seededCaseId);
            Assert.Equal(CaseStatuses.New, reloaded.Status);
            Assert.Equal(CasePriorities.Normal, reloaded.Priority);
            Assert.Equal(1, reloaded.CategoryId);
            Assert.Null(reloaded.ResponsibleEmployeeId);
            Assert.False(reloaded.IsDeleted);
            Assert.Equal(1, reloaded.RowVersion);
            Assert.Equal(0, await verifyCtx.AuditLogs.CountAsync());
        }
    }

    // =========================================================================
    // T30 — Bulk Actions: Status/SolvedDate, Employee, Category, Priority, No-Ops & AuditLogs
    // =========================================================================

    [Fact]
    public async Task T30_BulkActions_StatusTransitions_Employee_Category_Priority_MetadataAndAuditLogs()
    {
        var (factory, _, _, admin, regularEmp, inactiveEmp) = await SeedDatabaseAsync("bulk_ops");
        var initialTime = new DateTimeOffset(2026, 11, 12, 10, 30, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(initialTime);
        var existingSolvedDate = new DateTime(2026, 10, 1, 8, 0, 0);

        int newCaseId;
        int alreadySolvedCaseId;
        int newToCloseCaseId;
        int archivedCategoryId;

        await using (var ctx = factory.CreateDbContext())
        {
            var archivedCat = new IssueCategory
            {
                CategoryName = "تصنيف مؤرشف لاختبار 32",
                IsActive = false,
                ColorCode = "#64748B"
            };
            ctx.IssueCategories.Add(archivedCat);
            await ctx.SaveChangesAsync();
            archivedCategoryId = archivedCat.Id;

            var c1 = new Case
            {
                CaseNumber = "2026-11-0001",
                CustomerName = "العميل الأول",
                Title = "شكوى أولى",
                ProblemDescription = "وصف أول",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                CreatedById = admin.Id,
                CreatedBy = null!,
                CreatedDate = new DateTime(2026, 11, 1)
            };

            var c2 = new Case
            {
                CaseNumber = "2026-11-0002",
                CustomerName = "العميل الثاني",
                Title = "شكوى محلولة مسبقاً",
                ProblemDescription = "وصف ثانٍ",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.Solved,
                SolvedDate = existingSolvedDate,
                SolvedById = regularEmp.Id,
                Priority = CasePriorities.Urgent,
                CreatedById = admin.Id,
                CreatedBy = null!,
                CreatedDate = new DateTime(2026, 10, 1)
            };

            var c3 = new Case
            {
                CaseNumber = "2026-11-0003",
                CustomerName = "العميل الثالث",
                Title = "شكوى للإغلاق المباشر",
                ProblemDescription = "وصف ثالث",
                CategoryId = 2,
                Category = null!,
                Status = CaseStatuses.InProgress,
                Priority = CasePriorities.Medium,
                CreatedById = admin.Id,
                CreatedBy = null!,
                CreatedDate = new DateTime(2026, 11, 2)
            };

            ctx.Cases.AddRange(c1, c2, c3);
            await ctx.SaveChangesAsync();
            newCaseId = c1.Id;
            alreadySolvedCaseId = c2.Id;
            newToCloseCaseId = c3.Id;
        }

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);
        var bulkService = new BulkCaseOperationsService(factory, session, timeProvider: timeProvider);

        // 1. BulkUpdateStatusAsync -> Solved (c1 updated & stamped, c2 skipped no-op preserving SolvedDate, 99999 not found)
        var statusRes = await bulkService.BulkUpdateStatusAsync(
            new[] { newCaseId, alreadySolvedCaseId, 99999 },
            CaseStatuses.Solved);

        Assert.Equal(3, statusRes.RequestedCount);
        Assert.Equal(1, statusRes.UpdatedCount);
        Assert.Equal(1, statusRes.SkippedCount);
        Assert.Equal(1, statusRes.NotFoundCount);
        Assert.Equal(new[] { newCaseId }, statusRes.AffectedCaseIds);

        await using (var ctx = factory.CreateDbContext())
        {
            var c1 = await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == newCaseId);
            var c2 = await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == alreadySolvedCaseId);

            Assert.Equal(CaseStatuses.Solved, c1.Status);
            Assert.Equal(initialTime.DateTime, c1.SolvedDate);
            Assert.Equal(admin.Id, c1.SolvedById);
            Assert.Equal(initialTime.DateTime, c1.ModifiedDate);
            Assert.Equal(admin.Id, c1.ModifiedById);
            Assert.Equal(2, c1.RowVersion);
            Assert.False(string.IsNullOrWhiteSpace(c1.NormalizedSearchText));

            // c2 preserved original SolvedDate & SolvedById untouched
            Assert.Equal(existingSolvedDate, c2.SolvedDate);
            Assert.Equal(regularEmp.Id, c2.SolvedById);
            Assert.Equal(1, c2.RowVersion);
        }

        // 2. BulkUpdateStatusAsync -> Closed (c2 preserves existingSolvedDate; c3 stamps now & admin.Id)
        timeProvider.SetNow(initialTime.AddHours(1));
        var closeRes = await bulkService.BulkUpdateStatusAsync(
            new[] { alreadySolvedCaseId, newToCloseCaseId },
            CaseStatuses.Closed);
        Assert.Equal(2, closeRes.UpdatedCount);

        await using (var ctx = factory.CreateDbContext())
        {
            var c2 = await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == alreadySolvedCaseId);
            var c3 = await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == newToCloseCaseId);
            Assert.Equal(CaseStatuses.Closed, c2.Status);
            Assert.Equal(existingSolvedDate, c2.SolvedDate);
            Assert.Equal(regularEmp.Id, c2.SolvedById);

            Assert.Equal(CaseStatuses.Closed, c3.Status);
            Assert.Equal(initialTime.AddHours(1).DateTime, c3.SolvedDate);
            Assert.Equal(admin.Id, c3.SolvedById);
        }

        // 3. Reopen to InProgress -> clears SolvedDate & SolvedById
        var reopenRes = await bulkService.BulkUpdateStatusAsync(new[] { newCaseId, newToCloseCaseId }, CaseStatuses.InProgress);
        Assert.Equal(2, reopenRes.UpdatedCount);

        await using (var ctx = factory.CreateDbContext())
        {
            var c1 = await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == newCaseId);
            var c3 = await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == newToCloseCaseId);
            Assert.Null(c1.SolvedDate);
            Assert.Null(c1.SolvedById);
            Assert.Null(c3.SolvedDate);
            Assert.Null(c3.SolvedById);
        }

        // 4. BulkAssignEmployeeAsync (assign, reject inactive, unassign)
        await Assert.ThrowsAsync<ArgumentException>(() =>
            bulkService.BulkAssignEmployeeAsync(new[] { newCaseId }, inactiveEmp.Id));

        var assignRes = await bulkService.BulkAssignEmployeeAsync(new[] { newCaseId, newToCloseCaseId }, regularEmp.Id);
        Assert.Equal(2, assignRes.UpdatedCount);

        var unassignRes = await bulkService.BulkAssignEmployeeAsync(new[] { newCaseId }, null);
        Assert.Equal(1, unassignRes.UpdatedCount);

        await using (var ctx = factory.CreateDbContext())
        {
            Assert.Null((await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == newCaseId)).ResponsibleEmployeeId);
            Assert.Equal(regularEmp.Id, (await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == newToCloseCaseId)).ResponsibleEmployeeId);
        }

        // 5. BulkUpdateCategoryAsync (reject archived, apply active)
        await Assert.ThrowsAsync<ArgumentException>(() =>
            bulkService.BulkUpdateCategoryAsync(new[] { newCaseId }, archivedCategoryId));

        var catRes = await bulkService.BulkUpdateCategoryAsync(new[] { newCaseId, newToCloseCaseId }, 3);
        Assert.Equal(2, catRes.UpdatedCount);

        // 6. BulkUpdatePriorityAsync (reject invalid, apply valid, skip matching)
        await Assert.ThrowsAsync<ArgumentException>(() =>
            bulkService.BulkUpdatePriorityAsync(new[] { newCaseId }, "أولوية وهمية"));

        var prioRes = await bulkService.BulkUpdatePriorityAsync(new[] { newCaseId, alreadySolvedCaseId }, CasePriorities.Urgent);
        Assert.Equal(1, prioRes.UpdatedCount);
        Assert.Equal(1, prioRes.SkippedCount);

        // Verify per-case & batch summary AuditLogs and AuditLogDiffHelper labels
        await using (var ctx = factory.CreateDbContext())
        {
            var summaryLogs = await ctx.AuditLogs.AsNoTracking().Where(l => l.CaseId == null).ToListAsync();
            var perCaseLogs = await ctx.AuditLogs.AsNoTracking().Where(l => l.CaseId != null).ToListAsync();

            Assert.True(summaryLogs.Count >= 6);
            Assert.True(perCaseLogs.Count >= 10);
            Assert.All(summaryLogs, log =>
            {
                Assert.Contains("BULK-", log.NewValues ?? string.Empty);
                var diff = AuditLogDiffHelper.ComputeDiff(log.OldValues, log.NewValues);
                Assert.Contains(diff.Rows, r => r.FieldLabel == "معرّف الدفعة");
            });
        }
    }

    // =========================================================================
    // T30 — Bulk Soft-Delete, Recycle Bin Restore, Batched >500 IDs & Cancellation Rollback
    // =========================================================================

    [Fact]
    public async Task T30_BulkSoftDelete_PreservesNumbersAndRestoresCleanly_HandlesLargeBatchesAndRollback()
    {
        var (factory, _, _, admin, _, _) = await SeedDatabaseAsync("bulk_soft_delete");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var createdIds = new List<int>(515);
        await using (var ctx = factory.CreateDbContext())
        {
            for (int i = 1; i <= 515; i++)
            {
                ctx.Cases.Add(new Case
                {
                    CaseNumber = $"2026-11-{i:D4}",
                    CustomerName = $"عميل دفعة {i}",
                    Title = $"موضوع {i}",
                    ProblemDescription = "وصف اختباري",
                    CategoryId = 1,
                    Category = null!,
                    Status = CaseStatuses.New,
                    Priority = CasePriorities.Medium,
                    CreatedById = admin.Id,
                    CreatedBy = null!,
                    CreatedDate = timeProvider.GetLocalNow().DateTime
                });
            }

            await ctx.SaveChangesAsync();
            createdIds.AddRange(await ctx.Cases.AsNoTracking().OrderBy(c => c.Id).Select(c => c.Id).ToListAsync());
        }

        var bulkService = new BulkCaseOperationsService(factory, session, timeProvider: timeProvider);

        // 1. Pre-cancelled token must leave 0 DB changes
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                bulkService.BulkUpdatePriorityAsync(createdIds.Take(10).ToList(), CasePriorities.Urgent, cancellationToken: cts.Token));
        }

        // 2. Bulk update across >500 IDs (tests Chunk(500) SQLite parameter batching)
        var batchUpdateResult = await bulkService.BulkUpdatePriorityAsync(createdIds, CasePriorities.Urgent);
        Assert.Equal(515, batchUpdateResult.UpdatedCount);

        // 3. Bulk soft-delete first 3 cases -> verify CaseNumbers preserved & restorable via RecycleBinService
        var toDeleteIds = createdIds.Take(3).ToList();
        var deleteResult = await bulkService.BulkSoftDeleteAsync(toDeleteIds);
        Assert.Equal(3, deleteResult.UpdatedCount);

        await using (var ctx = factory.CreateDbContext())
        {
            Assert.Equal(512, await ctx.Cases.CountAsync());
            var deletedRows = await ctx.Cases.IgnoreQueryFilters().Where(c => toDeleteIds.Contains(c.Id)).ToListAsync();
            Assert.All(deletedRows, row =>
            {
                Assert.True(row.IsDeleted);
                Assert.Equal(timeProvider.GetLocalNow().DateTime, row.DeletedAt);
                Assert.Equal(admin.Id, row.DeletedById);
                Assert.Equal(admin.Id, row.ModifiedById);
                Assert.False(string.IsNullOrWhiteSpace(row.CaseNumber));
            });
        }

        // Restore one via RecycleBinService to confirm T22 parity
        var fileManager = new FileManagerService(timeProvider: timeProvider);
        var recycleBin = new RecycleBinService(factory, fileManager, session, timeProvider: timeProvider);
        await recycleBin.RestoreCaseAsync(toDeleteIds[0], admin.Id);

        await using (var ctx = factory.CreateDbContext())
        {
            var restored = await ctx.Cases.AsNoTracking().SingleAsync(c => c.Id == toDeleteIds[0]);
            Assert.False(restored.IsDeleted);
            Assert.Equal("2026-11-0001", restored.CaseNumber);
        }
    }

    // =========================================================================
    // T30 — Excel Import: Template Generation, Formula Hygiene & Zero-Write Preview
    // =========================================================================

    [Fact]
    public async Task T30_ExcelImport_TemplateGeneration_FormulaHygiene_OpenFilePreview_ValidationAndDuplicates()
    {
        var (factory, dbPath, backupDir, admin, regularEmp, inactiveEmp) = await SeedDatabaseAsync("excel_preview");
        var today = new DateTime(2026, 11, 20);
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(today, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        // Seed a formula-like active category to verify Sheet 2 formula-injection hygiene, plus an existing active complaint for DB duplicate check
        await using (var ctx = factory.CreateDbContext())
        {
            ctx.IssueCategories.Add(new IssueCategory
            {
                CategoryName = "=تصنيف_تست",
                IsActive = true,
                ColorCode = "#1D4ED8"
            });

            ctx.Cases.Add(new Case
            {
                CaseNumber = "2026-11-0001",
                CustomerName = "مشترك قديم",
                Title = "انقطاع غاز متكرر",
                SubscriberNumber = "01/02/03/04/05/06/07",
                ProblemDescription = "وصف قديم",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Medium,
                ReceivedDate = today.AddDays(-2),
                CreatedDate = today.AddDays(-2),
                CreatedById = admin.Id,
                CreatedBy = null!
            });
            await ctx.SaveChangesAsync();
        }

        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, timeProvider: timeProvider);
        var importService = new ExcelCaseImportService(factory, backupService, session, timeProvider: timeProvider);

        // 1. Generate official template and verify RTL, headers, example row, Sheet 2 formula-injection hygiene & no leftover .tmp
        var templatePath = Path.Combine(_tempRoot, "official_template.xlsx");
        var savedTemplate = await importService.GenerateImportTemplateAsync(templatePath);
        Assert.True(File.Exists(savedTemplate));
        Assert.Empty(Directory.GetFiles(_tempRoot, "*.tmp"));

        using (var wb = new XLWorkbook(savedTemplate))
        {
            var sheet1 = wb.Worksheet(ExcelCaseImportService.TemplateSheetName);
            Assert.True(sheet1.RightToLeft);
            Assert.Equal("اسم العميل *", sheet1.Cell(1, 1).GetString());
            Assert.Equal("موضوع الشكوى *", sheet1.Cell(1, 2).GetString());
            Assert.Equal("تصنيف الشكوى *", sheet1.Cell(1, 3).GetString());
            Assert.Equal("وصف الشكوى *", sheet1.Cell(1, 4).GetString());
            Assert.Contains(ExcelCaseImportService.ExampleRowMarker, sheet1.Cell(2, 15).GetString());

            var sheet2 = wb.Worksheet(ExcelCaseImportService.ReferenceSheetName);
            Assert.True(sheet2.RightToLeft);

            // Verify formula-like category name on Sheet 2 has IncludeQuotePrefix = true
            var formulaCatCell = sheet2.CellsUsed().FirstOrDefault(c => c.GetString() == "=تصنيف_تست");
            Assert.NotNull(formulaCatCell);
            Assert.True(formulaCatCell!.Style.IncludeQuotePrefix);
        }

        // 2. Append diverse test rows into a copy of the template (Valid, In-File Duplicate, DB Duplicate, Validation Errors)
        var importFilePath = Path.Combine(_tempRoot, "preview_cases.xlsx");
        File.Copy(savedTemplate, importFilePath, overwrite: true);

        using (var wb = new XLWorkbook(importFilePath))
        {
            var ws = wb.Worksheet(ExcelCaseImportService.TemplateSheetName);

            // Row 3: Valid row
            ws.Cell(3, 1).Value = "سامي محمود";
            ws.Cell(3, 2).Value = "تأخر فحص العداد";
            ws.Cell(3, 3).Value = "عطل عداد";
            ws.Cell(3, 4).Value = "العداد متوقف عن التسجيل منذ أسبوع";
            ws.Cell(3, 5).Value = "01091515010101"; // 14 digits without slashes -> auto-formatted!
            ws.Cell(3, 6).Value = "01012345678";
            ws.Cell(3, 7).Value = "حي المعادي";
            ws.Cell(3, 8).Value = ""; // Default New
            ws.Cell(3, 9).Value = CasePriorities.Urgent;
            ws.Cell(3, 10).Value = "2026/11/19";
            ws.Cell(3, 11).Value = regularEmp.Name;
            ws.Cell(3, 12).Value = "345.5";
            ws.Cell(3, 13).Value = "2026/11/18";
            ws.Cell(3, 14).Value = "120.25";

            // Row 4: In-File Duplicate of Row 3
            ws.Cell(4, 1).Value = "سامي محمود";
            ws.Cell(4, 2).Value = "تأخر فحص العداد";
            ws.Cell(4, 3).Value = "عطل عداد";
            ws.Cell(4, 4).Value = "نسخة مكررة داخل نفس الملف";
            ws.Cell(4, 5).Value = "01/09/15/15/01/01/01";
            ws.Cell(4, 10).Value = "2026/11/19";

            // Row 5: DB Duplicate (matches existing active complaint 2026-11-0001)
            ws.Cell(5, 1).Value = "مشترك قديم";
            ws.Cell(5, 2).Value = "شكوى جديدة لنفس المشترك النشط";
            ws.Cell(5, 3).Value = "خطأ قراءة";
            ws.Cell(5, 4).Value = "تفاصيل إضافية";
            ws.Cell(5, 5).Value = "01/02/03/04/05/06/07";

            // Row 6: Blocking Errors (unknown category, future date, invalid subscriber, inactive employee, negative debt)
            ws.Cell(6, 1).Value = "عميل بأخطاء";
            ws.Cell(6, 2).Value = "موضوع به أخطاء";
            ws.Cell(6, 3).Value = "تصنيف غير موجود";
            ws.Cell(6, 4).Value = "وصف";
            ws.Cell(6, 5).Value = "12345"; // Invalid subscriber
            ws.Cell(6, 8).Value = "حالة مجهولة";
            ws.Cell(6, 9).Value = "أولوية مجهولة";
            ws.Cell(6, 10).Value = "2026/11/25"; // Future date
            ws.Cell(6, 11).Value = inactiveEmp.Name;
            ws.Cell(6, 14).Value = "-50";

            wb.Save();
        }

        // Snapshot DB counts before preview
        int casesBefore;
        int customersBefore;
        int auditBefore;
        await using (var ctx = factory.CreateDbContext())
        {
            casesBefore = await ctx.Cases.CountAsync();
            customersBefore = await ctx.Customers.CountAsync();
            auditBefore = await ctx.AuditLogs.CountAsync();
        }

        // Open file simultaneously with FileShare.ReadWrite to verify preview does NOT fail on an open Excel workbook!
        ExcelImportPreviewResult preview;
        using (var openExcelLock = new FileStream(importFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            preview = await importService.PreviewImportAsync(importFilePath);
        }

        Assert.False(preview.HasBlockingFileError);
        Assert.Equal(5, preview.TotalRows); // Row 2 (example) + Rows 3..6
        Assert.Equal(1, preview.SkippedExampleCount);
        Assert.Equal(1, preview.ValidCount);
        Assert.Equal(2, preview.DuplicateWarningCount);
        Assert.Equal(1, preview.ErrorCount);

        var validRow = preview.Rows.Single(r => r.RowNumber == 3);
        Assert.Equal(ExcelImportRowStatus.Valid, validRow.Status);
        Assert.Equal("01/09/15/15/01/01/01", validRow.SubscriberNumber);
        Assert.Equal(CaseStatuses.New, validRow.CaseStatus);
        Assert.Equal(regularEmp.Id, validRow.ResolvedResponsibleEmployeeId);

        var inFileDup = preview.Rows.Single(r => r.RowNumber == 4);
        Assert.Equal(ExcelImportRowStatus.DuplicateWarning, inFileDup.Status);
        Assert.True(inFileDup.IsInFileDuplicate);

        var dbDup = preview.Rows.Single(r => r.RowNumber == 5);
        Assert.Equal(ExcelImportRowStatus.DuplicateWarning, dbDup.Status);
        Assert.True(dbDup.IsDatabaseDuplicate);

        var errRow = preview.Rows.Single(r => r.RowNumber == 6);
        Assert.Equal(ExcelImportRowStatus.Error, errRow.Status);
        Assert.True(errRow.Errors.Count >= 6);

        // Guaranteed 0 DB writes during preview
        await using (var ctx = factory.CreateDbContext())
        {
            Assert.Equal(casesBefore, await ctx.Cases.CountAsync());
            Assert.Equal(customersBefore, await ctx.Customers.CountAsync());
            Assert.Equal(auditBefore, await ctx.AuditLogs.CountAsync());
        }
    }

    // =========================================================================
    // T30 — Mandatory Pre-Import Backup Failure Aborts (0 Rows) + Atomic Commit + Cancellation Rollback
    // =========================================================================

    [Fact]
    public async Task T30_ExcelImport_MandatoryPreImportBackup_FailureAborts_AndAtomicCommitWithSequenceAndCustomers()
    {
        var (factory, dbPath, backupDir, admin, regularEmp, _) = await SeedDatabaseAsync("excel_commit");
        var now = new DateTimeOffset(2026, 11, 22, 14, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(now);
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        // Seed 1 existing case so sequential numbering starts at 0002
        await using (var ctx = factory.CreateDbContext())
        {
            ctx.Cases.Add(new Case
            {
                CaseNumber = "2026-11-0001",
                CustomerName = "عميل مسبق",
                Title = "شكوى مسبقة",
                SubscriberNumber = "01/01/01/01/01/01/01",
                ProblemDescription = "وصف",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Medium,
                CreatedById = admin.Id,
                CreatedBy = null!,
                CreatedDate = now.DateTime.AddDays(-1)
            });
            await ctx.SaveChangesAsync();
        }

        // Build import workbook with:
        // - Row 2: Valid new subscriber (New)
        // - Row 3: Valid same new subscriber with different title (Solved -> stamps SolvedDate & deduplicates Customer insert!)
        // - Row 4: DuplicateWarning (matches DB active subscriber 01/01/01/01/01/01/01)
        var importPath = Path.Combine(_tempRoot, "commit_import.xlsx");
        using (var wb = new XLWorkbook())
        {
            var ws = wb.Worksheets.Add(ExcelCaseImportService.TemplateSheetName);
            for (int c = 0; c < ExcelCaseImportService.OfficialTemplateHeaders.Count; c++)
            {
                ws.Cell(1, c + 1).Value = ExcelCaseImportService.OfficialTemplateHeaders[c];
            }

            // Row 2: Valid #1
            ws.Cell(2, 1).Value = "خالد حسن";
            ws.Cell(2, 2).Value = "مراجعة فاتورة نوفمبر";
            ws.Cell(2, 3).Value = "مشكلة فواتير";
            ws.Cell(2, 4).Value = "ارتفاع غير معتاد في الفاتورة";
            ws.Cell(2, 5).Value = "02/03/04/05/06/07/08";
            ws.Cell(2, 8).Value = CaseStatuses.New;
            ws.Cell(2, 10).Value = "2026/11/20";
            ws.Cell(2, 11).Value = regularEmp.PerformanceNumber;

            // Row 3: Valid #2 (same new subscriber 02/03/04/05/06/07/08, different title, Solved status)
            ws.Cell(3, 1).Value = "خالد حسن";
            ws.Cell(3, 2).Value = "استبدال شاشة العداد";
            ws.Cell(3, 3).Value = "كسر بالشاشة";
            ws.Cell(3, 4).Value = "تم الفحص والإصلاح";
            ws.Cell(3, 5).Value = "02/03/04/05/06/07/08";
            ws.Cell(3, 8).Value = CaseStatuses.Solved;
            ws.Cell(3, 10).Value = "2026/11/21";

            // Row 4: DuplicateWarning against DB active subscriber 01/01/01/01/01/01/01
            ws.Cell(4, 1).Value = "عميل مسبق";
            ws.Cell(4, 2).Value = "شكوى ثانية للمشترك النشط";
            ws.Cell(4, 3).Value = "عطل عداد";
            ws.Cell(4, 4).Value = "وصف شكوى ثانية";
            ws.Cell(4, 5).Value = "01/01/01/01/01/01/01";

            wb.SaveAs(importPath);
        }

        // 1. Failing pre-import backup MUST abort immediately with 0 rows inserted!
        var failingBackup = new FailingBackupService(backupDir);
        var failingImportService = new ExcelCaseImportService(factory, failingBackup, session, timeProvider: timeProvider);
        var failedResult = await failingImportService.ExecuteImportAsync(importPath);

        Assert.False(failedResult.Succeeded);
        Assert.Equal(1, failingBackup.PreImportCallCount);
        Assert.Equal(0, failedResult.ImportedCount);
        Assert.Contains("النسخة الاحتياطية", failedResult.ErrorMessage ?? string.Empty);

        await using (var ctx = factory.CreateDbContext())
        {
            Assert.Equal(1, await ctx.Cases.CountAsync());
            Assert.Equal(0, await ctx.Customers.CountAsync());
            Assert.Equal(0, await ctx.AuditLogs.CountAsync());
        }

        // 2. Real BackupService -> Pre-import backup created & verified, default skips duplicate row, imports 2 valid rows atomically
        var realBackupService = new BackupService(dbPath, backupDir, currentUserSession: session, timeProvider: timeProvider);
        var importService = new ExcelCaseImportService(factory, realBackupService, session, timeProvider: timeProvider);

        var commitResult = await importService.ExecuteImportAsync(importPath);
        Assert.True(commitResult.Succeeded);
        Assert.Equal(2, commitResult.ImportedCount);
        Assert.Equal(1, commitResult.SkippedDuplicateCount);
        Assert.Equal(0, commitResult.SkippedErrorCount);
        Assert.False(string.IsNullOrWhiteSpace(commitResult.PreImportBackupPath));
        Assert.True(File.Exists(commitResult.PreImportBackupPath!));
        Assert.StartsWith("pre_import_", commitResult.PreImportBackupFileName!, StringComparison.OrdinalIgnoreCase);

        // Verify pre_import backup passes integrity validation & is marked as Safety Backup
        var backupValidation = await realBackupService.ValidateBackupFileAsync(commitResult.PreImportBackupPath!);
        Assert.True(backupValidation.IsValid);
        var availableBackups = realBackupService.GetAvailableBackups();
        Assert.Contains(availableBackups, b => b.FileName == commitResult.PreImportBackupFileName && b.IsSafetyBackup);

        // Verify sequential CaseNumbers, SequenceCounters, deduplicated Customer, NormalizedSearchText, SolvedDate & AuditLogs
        Assert.Equal(new[] { "2026-11-0002", "2026-11-0003" }, commitResult.CreatedCaseNumbers);

        await using (var ctx = factory.CreateDbContext())
        {
            Assert.Equal(3, await ctx.Cases.CountAsync());
            var customer = await ctx.Customers.AsNoTracking().SingleAsync();
            Assert.Equal("02/03/04/05/06/07/08", customer.NormalizedSubscriberNumber);

            var c2 = await ctx.Cases.AsNoTracking().SingleAsync(c => c.CaseNumber == "2026-11-0002");
            var c3 = await ctx.Cases.AsNoTracking().SingleAsync(c => c.CaseNumber == "2026-11-0003");
            Assert.Equal(customer.Id, c2.CustomerId);
            Assert.Equal(customer.Id, c3.CustomerId);
            Assert.Equal(regularEmp.Id, c2.ResponsibleEmployeeId);
            Assert.Null(c2.SolvedDate);
            Assert.Equal(now.DateTime, c3.SolvedDate);
            Assert.Equal(admin.Id, c3.SolvedById);
            Assert.Contains("خالد", c2.NormalizedSearchText);
            Assert.Equal("02030405060708", c2.NormalizedSubscriberDigits);

            var seqCounter = await ctx.SequenceCounters.AsNoTracking().SingleAsync(s => s.SequenceKey == "CASE:2026-11");
            Assert.Equal(3, seqCounter.LastValue);

            var summaryAudit = await ctx.AuditLogs.AsNoTracking().SingleAsync(l => l.CaseId == null && l.ActionType == "استيراد من Excel");
            Assert.Contains(commitResult.PreImportBackupFileName!, summaryAudit.NewValues);
            Assert.Equal(2, await ctx.AuditLogs.CountAsync(l => l.CaseId != null && l.ActionType == "إنشاء (استيراد Excel)"));
        }

        // 3. Opt-in IncludeDuplicates = true imports the duplicate-warning row cleanly
        var optInResult = await importService.ExecuteImportAsync(
            importPath,
            new ExcelImportExecutionOptions { IncludeDuplicates = true });
        Assert.True(optInResult.Succeeded);
        Assert.Equal(3, optInResult.ImportedCount); // All 3 rows are now DB-duplicates and opted in

        // 4. Cancelled token during ExecuteImportAsync rolls back cleanly with 0 additional rows
        int countBeforeCancel;
        await using (var ctx = factory.CreateDbContext())
        {
            countBeforeCancel = await ctx.Cases.CountAsync();
        }

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                importService.ExecuteImportAsync(
                    importPath,
                    new ExcelImportExecutionOptions { IncludeDuplicates = true },
                    cancellationToken: cts.Token));
        }

        await using (var ctx = factory.CreateDbContext())
        {
            Assert.Equal(countBeforeCancel, await ctx.Cases.CountAsync());
        }
    }

    // =========================================================================
    // T19 / T30 — Core WPF-Free, Zero Pending Migrations, New XAML Hygiene & STA Icon Load
    // =========================================================================

    [Fact]
    public void T19_T30_CoreWpfFree_ZeroPendingMigrations_NewXamlHygiene_AndStaAppThemeIcons()
    {
        var repoRoot = ResolveRepoRoot();

        // 1. Core remains 100% WPF-free
        foreach (var coreFile in new[]
        {
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Models", "BulkCaseOperationModels.cs"),
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Models", "ExcelImportModels.cs"),
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", "IBulkCaseOperationsService.cs"),
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", "BulkCaseOperationsService.cs"),
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", "IExcelCaseImportService.cs"),
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", "ExcelCaseImportService.cs")
        })
        {
            var src = File.ReadAllText(coreFile);
            Assert.DoesNotContain("using System.Windows", src, StringComparison.Ordinal);
            Assert.DoesNotContain("MessageBox.Show", src, StringComparison.Ordinal);
        }

        // 2. ExcelImportWindow.xaml: zero hardcoded numeric FontSize, zero raw emojis, formal Arabic terminology (zero "قضية")
        var importXaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "ExcelImportWindow.xaml"));
        var hardcodedFontSizeRegex = new Regex("FontSize=\"[0-9.]+\"", RegexOptions.CultureInvariant);
        Assert.DoesNotMatch(hardcodedFontSizeRegex, importXaml);
        Assert.DoesNotContain("قضية", importXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("⚠", importXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("📋", importXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("🗑", importXaml, StringComparison.Ordinal);

        // 3. Verify 19 migrations intact & zero pending model changes
        var dbPath = Path.Combine(_tempRoot, "migration_check.db");
        var factory = new TestDbContextFactory(dbPath);
        using (var ctx = factory.CreateDbContext())
        {
            Assert.Equal(20, ctx.Database.GetMigrations().Count());
            ctx.Database.Migrate();
            Assert.False(ctx.Database.HasPendingModelChanges());
        }

        // 4. STA runtime load of new AppTheme.xaml StreamGeometry icons without creating System.Windows.Application
        RunOnStaThread(() =>
        {
            Assert.Null(System.Windows.Application.Current);

            var theme = LoadAppThemeResourceDictionary();
            foreach (var iconKey in new[]
            {
                "IconBulkActionsGeometry",
                "IconExcelImportGeometry",
                "IconDownloadTemplateGeometry",
                "IconCheckAllGeometry"
            })
            {
                Assert.True(theme.Contains(iconKey), $"AppTheme.xaml is missing '{iconKey}'.");
                var geom = Assert.IsType<StreamGeometry>(theme[iconKey]);
                Assert.False(geom.Bounds.IsEmpty);
            }
        });
    }

    // =========================================================================
    // Regression — ExcelImportWindow StaticResource completeness & real STA instantiation
    // =========================================================================

    [Fact]
    public async Task T30_ExcelImportWindow_AllStaticResourcesResolve_AndStaInstantiationSucceeds()
    {
        var repoRoot = ResolveRepoRoot();
        var importXamlPath = Path.Combine(repoRoot, "CustomerIssuesManager", "ExcelImportWindow.xaml");
        var importXaml = File.ReadAllText(importXamlPath);

        var referencedResourceKeys = Regex.Matches(
                importXaml,
                @"\{(?:StaticResource|DynamicResource)\s+([^}\s,]+)")
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(referencedResourceKeys);

        var (factory, dbPath, backupDir, admin, _, _) = await SeedDatabaseAsync("excel_window_sta");
        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 11, 25, 10, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, timeProvider: timeProvider);
        var importService = new ExcelCaseImportService(factory, backupService, session, timeProvider: timeProvider);

        RunOnStaThread(() =>
        {
            // Never create a process-wide System.Windows.Application in tests
            Assert.Null(System.Windows.Application.Current);

            var mergedResources = LoadMergedAppResources();

            // 1. Verify EVERY StaticResource/DynamicResource key in ExcelImportWindow.xaml resolves in AppTheme.xaml + App.xaml
            var missingKeys = referencedResourceKeys
                .Where(key => !mergedResources.Contains(key) || mergedResources[key] == null)
                .ToList();
            Assert.True(
                missingKeys.Count == 0,
                $"ExcelImportWindow.xaml references missing resource key(s): {string.Join(", ", missingKeys)}");

            // 2. Instantiate ExcelImportWindow directly on STA with merged resources -> InitializeComponent() must NOT throw XamlParseException
            var window = new ExcelImportWindow(importService, session, mergedResources, timeProvider);

            Assert.NotNull(window.DownloadTemplateButton);
            Assert.True(window.DownloadTemplateButton.IsEnabled);

            Assert.NotNull(window.SelectFileButton);
            Assert.True(window.SelectFileButton.IsEnabled);

            Assert.NotNull(window.ExecuteImportButton);
            Assert.False(window.ExecuteImportButton.IsEnabled);

            Assert.NotNull(window.PreviewDataGrid);
            Assert.Equal(9, window.PreviewDataGrid.Columns.Count);

            Assert.NotNull(window.SkipDuplicatesCheckBox);
            Assert.True(window.SkipDuplicatesCheckBox.IsChecked);

            Assert.NotNull(window.RowFilterComboBox);
            Assert.Equal(4, window.RowFilterComboBox.Items.Count);
            Assert.Equal(0, window.RowFilterComboBox.SelectedIndex);

            Assert.NotNull(window.ExecutionSummaryTextBlock);
            Assert.False(string.IsNullOrWhiteSpace(window.ExecutionSummaryTextBlock.Text));

            // 3. Exercise interactive handlers that fire on CheckBox toggle & ComboBox filter switch
            window.SkipDuplicatesCheckBox.IsChecked = false;
            window.SkipDuplicatesCheckBox.IsChecked = true;
            window.RowFilterComboBox.SelectedIndex = 1;
            window.RowFilterComboBox.SelectedIndex = 0;
        });
    }
}

/// <summary>
/// Shares RealAppDiValidationCollection so DatabasePathResolver.UseTestPathOverrides never races.
/// </summary>
[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint32RealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint32RealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_32_di_{Guid.NewGuid():N}");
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
    public void T20_AppConfigureServices_ResolvesSprint32ServicesAndSinglePublicConstructors_WithoutTouchingLocalAppData()
    {
        var realLocalAppDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DatabasePathResolver.AppDataFolderName);
        var existedBefore = Directory.Exists(realLocalAppDataRoot);
        var snapshotBefore = SnapshotDirectory(realLocalAppDataRoot);

        // Verify single unambiguous public constructor on every new/modified Sprint 32 DI type
        foreach (var type in new[]
        {
            typeof(BulkCaseOperationsService),
            typeof(ExcelCaseImportService),
            typeof(AllCasesWindow),
            typeof(ExcelImportWindow)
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

            var bulkService = provider.GetRequiredService<IBulkCaseOperationsService>();
            var importService = provider.GetRequiredService<IExcelCaseImportService>();
            Assert.IsType<BulkCaseOperationsService>(bulkService);
            Assert.IsType<ExcelCaseImportService>(importService);

            var allCasesDescriptor = services.FirstOrDefault(s => s.ServiceType == typeof(AllCasesWindow));
            Assert.NotNull(allCasesDescriptor);
            Assert.Equal(ServiceLifetime.Transient, allCasesDescriptor!.Lifetime);

            var importWindowDescriptor = services.FirstOrDefault(s => s.ServiceType == typeof(ExcelImportWindow));
            Assert.NotNull(importWindowDescriptor);
            Assert.Equal(ServiceLifetime.Transient, importWindowDescriptor!.Lifetime);

            // Verify every constructor parameter of ExcelImportWindow & AllCasesWindow resolves from real App.ConfigureServices
            foreach (var windowType in new[] { typeof(ExcelImportWindow), typeof(AllCasesWindow) })
            {
                var ctor = Assert.Single(windowType.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
                foreach (var param in ctor.GetParameters())
                {
                    var resolved = param.HasDefaultValue
                        ? provider.GetService(param.ParameterType)
                        : provider.GetRequiredService(param.ParameterType);
                    Assert.NotNull(resolved);
                }
            }

            // Instantiate both ExcelImportWindow and AllCasesWindow on STA using the real DI-resolved services
            Sprint32BulkActionsAndExcelImportTests.RunOnStaThreadInternal(() =>
            {
                Assert.Null(System.Windows.Application.Current);
                var mergedResources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

                var excelImportWindow = new ExcelImportWindow(
                    provider.GetRequiredService<IExcelCaseImportService>(),
                    provider.GetRequiredService<ICurrentUserSession>(),
                    mergedResources,
                    provider.GetRequiredService<TimeProvider>());
                Assert.NotNull(excelImportWindow.DownloadTemplateButton);
                Assert.NotNull(excelImportWindow.SelectFileButton);
                Assert.NotNull(excelImportWindow.ExecuteImportButton);
                Assert.NotNull(excelImportWindow.PreviewDataGrid);

                var allCasesWindow = new AllCasesWindow(
                    provider.GetRequiredService<ICaseService>(),
                    provider.GetRequiredService<ICaseExportService>(),
                    provider.GetRequiredService<IEmployeeService>(),
                    provider.GetRequiredService<IFileManagerService>(),
                    provider.GetRequiredService<IPrintService>(),
                    provider.GetRequiredService<ICurrentUserSession>(),
                    provider.GetRequiredService<IBulkCaseOperationsService>(),
                    provider,
                    mergedResources,
                    provider.GetService<IWordExportService>());
                Assert.NotNull(allCasesWindow.ImportExcelButton);
                Assert.NotNull(allCasesWindow.AdminBulkActionsBar);
                Assert.NotNull(allCasesWindow.CasesDataGrid);
            });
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
