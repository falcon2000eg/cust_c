using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class ResponsibleEmployeeTests : IDisposable
{
    private readonly string _tempRoot;

    public ResponsibleEmployeeTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"ResponsibleEmployeeTests_{Guid.NewGuid():N}");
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
                // Best-effort cleanup of temp directory
            }
        }
    }

    private (AppDbContext Context, CaseService Service, SqliteConnection Connection) CreateSqliteService()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        using (var pragmaCmd = connection.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA foreign_keys = ON;";
            pragmaCmd.ExecuteNonQuery();
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new AppDbContext(options);
        context.Database.EnsureCreated();
        return (context, new CaseService(context), connection);
    }

    private static AppDbContext CreateFileContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;

        return new AppDbContext(options);
    }

    [Fact]
    public async Task CreateAndUpdateCase_AssignsChangesAndClearsResponsibleEmployee_AndEagerLoadsEverywhere()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var creator = await context.Employees.SingleAsync(e => e.Id == 1);
        var category = await context.IssueCategories.SingleAsync(c => c.Id == 1);

        var empA = new Employee { Name = "أحمد سمير", PerformanceNumber = "RESP-001", IsActive = true };
        var empB = new Employee { Name = "ندى عادل", PerformanceNumber = "RESP-002", IsActive = true };
        context.Employees.AddRange(empA, empB);
        await context.SaveChangesAsync();

        // 1. Create unassigned case
        var unassigned = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل بدون مسؤول",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.New,
            CreatedById = creator.Id,
            CreatedBy = creator,
            CreatedDate = new DateTime(2026, 6, 1)
        }, creator.Id);

        Assert.Null(unassigned.ResponsibleEmployeeId);
        Assert.Null(unassigned.ResponsibleEmployee);

        // 2. Create assigned case passing a detached ResponsibleEmployee copy (must NOT attempt duplicate insert)
        var detachedEmpA = new Employee
        {
            Id = empA.Id,
            Name = empA.Name,
            PerformanceNumber = empA.PerformanceNumber,
            IsActive = true
        };

        var assigned = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل مع موظف مسؤول",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.InProgress,
            ResponsibleEmployeeId = empA.Id,
            ResponsibleEmployee = detachedEmpA,
            CreatedById = creator.Id,
            CreatedBy = creator,
            CreatedDate = new DateTime(2026, 6, 2)
        }, creator.Id);

        context.ChangeTracker.Clear();

        // Verify eager loading across ALL query methods feeding UI, Dashboard, AllCases, Search, and Exports
        var allCases = (await service.GetAllCasesAsync()).ToList();
        var fromAll = Assert.Single(allCases, c => c.Id == assigned.Id);
        Assert.Equal(empA.Id, fromAll.ResponsibleEmployeeId);
        Assert.NotNull(fromAll.ResponsibleEmployee);
        Assert.Equal("أحمد سمير", fromAll.ResponsibleEmployee!.Name);

        context.ChangeTracker.Clear();
        var byId = await service.GetCaseByIdAsync(assigned.Id);
        Assert.NotNull(byId.ResponsibleEmployee);
        Assert.Equal("أحمد سمير", byId.ResponsibleEmployee!.Name);

        context.ChangeTracker.Clear();
        var bySearch = (await service.SearchCasesAsync("أحمد سمير")).ToList();
        Assert.Single(bySearch);
        Assert.Equal(assigned.Id, bySearch[0].Id);
        Assert.Equal("أحمد سمير", bySearch[0].ResponsibleEmployee?.Name);

        context.ChangeTracker.Clear();
        var byComprehensive = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            EmployeeName = "أحمد سمير"
        })).ToList();
        Assert.Single(byComprehensive);
        Assert.Equal("أحمد سمير", byComprehensive[0].ResponsibleEmployee?.Name);

        context.ChangeTracker.Clear();
        var byYear = (await service.GetCasesByYearAsync(2026)).ToList();
        Assert.Equal("أحمد سمير", byYear.Single(c => c.Id == assigned.Id).ResponsibleEmployee?.Name);

        context.ChangeTracker.Clear();
        var forExport = (await service.GetCasesForExportAsync()).ToList();
        Assert.Equal("أحمد سمير", forExport.Single(c => c.Id == assigned.Id).ResponsibleEmployee?.Name);

        // 3. Reassign from empA to empB (even with stale navigation pointing to empA)
        context.ChangeTracker.Clear();
        var loadedForReassign = await service.GetCaseByIdAsync(assigned.Id);
        loadedForReassign.ResponsibleEmployeeId = empB.Id;
        await service.UpdateCaseAsync(loadedForReassign, creator.Id);

        context.ChangeTracker.Clear();
        var afterReassign = await service.GetCaseByIdAsync(assigned.Id);
        Assert.Equal(empB.Id, afterReassign.ResponsibleEmployeeId);
        Assert.Equal("ندى عادل", afterReassign.ResponsibleEmployee?.Name);

        // 4. Clear responsible employee back to null (even with stale navigation pointing to empB)
        afterReassign.ResponsibleEmployeeId = null;
        await service.UpdateCaseAsync(afterReassign, creator.Id);

        context.ChangeTracker.Clear();
        var afterClear = await service.GetCaseByIdAsync(assigned.Id);
        Assert.Null(afterClear.ResponsibleEmployeeId);
        Assert.Null(afterClear.ResponsibleEmployee);
    }

    [Fact]
    public async Task UpdateCaseAsync_WritesResponsibleEmployeeAuditLogOnlyWhenChanged()
    {
        var dbPath = Path.Combine(_tempRoot, "responsible_audit.db");
        var backupDir = Path.Combine(_tempRoot, "backups_audit");

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        int caseId;
        int empAId;
        int empBId;

        await using (var setupContext = CreateFileContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(setupContext, backupDir);

            var empA = new Employee { Name = "سلمى طارق", PerformanceNumber = "AUD-101", IsActive = true };
            var empB = new Employee { Name = "كريم محمود", PerformanceNumber = "AUD-102", IsActive = true };
            setupContext.Employees.AddRange(empA, empB);
            await setupContext.SaveChangesAsync();

            empAId = empA.Id;
            empBId = empB.Id;

            var creator = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);
            var caseService = new CaseService(setupContext);

            var created = await caseService.CreateCaseAsync(new Case
            {
                CustomerName = "عميل اختبار التدقيق",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = creator.Id,
                CreatedBy = creator
            }, creator.Id);
            caseId = created.Id;

            // Update without changing ResponsibleEmployeeId -> must NOT write "تغيير الموظف المسؤول"
            created.ProblemDescription = "تعديل الوصف فقط";
            await caseService.UpdateCaseAsync(created, creator.Id);
        }

        await using (var verifyNoChange = CreateFileContext(dbPath))
        {
            var logs = await verifyNoChange.AuditLogs.Where(l => l.CaseId == caseId).ToListAsync();
            Assert.Equal(2, logs.Count); // إنشاء + تعديل
            Assert.DoesNotContain(logs, l => l.ActionType == "تغيير الموظف المسؤول");
        }

        // Assign null -> empA
        await using (var assignContext = CreateFileContext(dbPath))
        {
            var caseService = new CaseService(assignContext);
            var loaded = await assignContext.Cases.SingleAsync(c => c.Id == caseId);
            loaded.ResponsibleEmployeeId = empAId;
            await caseService.UpdateCaseAsync(loaded, modifierId: 1);
        }

        // Update again keeping empA unchanged -> must NOT add a second "تغيير الموظف المسؤول"
        await using (var noopContext = CreateFileContext(dbPath))
        {
            var caseService = new CaseService(noopContext);
            var loaded = await noopContext.Cases.SingleAsync(c => c.Id == caseId);
            loaded.ActionsTaken = "إجراء متابعة";
            await caseService.UpdateCaseAsync(loaded, modifierId: 1);
        }

        // Reassign empA -> empB
        await using (var reassignContext = CreateFileContext(dbPath))
        {
            var caseService = new CaseService(reassignContext);
            var loaded = await reassignContext.Cases.SingleAsync(c => c.Id == caseId);
            loaded.ResponsibleEmployeeId = empBId;
            await caseService.UpdateCaseAsync(loaded, modifierId: 1);
        }

        // Clear empB -> null
        await using (var clearContext = CreateFileContext(dbPath))
        {
            var caseService = new CaseService(clearContext);
            var loaded = await clearContext.Cases.SingleAsync(c => c.Id == caseId);
            loaded.ResponsibleEmployeeId = null;
            await caseService.UpdateCaseAsync(loaded, modifierId: 1);
        }

        await using (var verifyFinal = CreateFileContext(dbPath))
        {
            var responsibleLogs = await verifyFinal.AuditLogs
                .Where(l => l.CaseId == caseId && l.ActionType == "تغيير الموظف المسؤول")
                .OrderBy(l => l.Id)
                .ToListAsync();

            Assert.Equal(3, responsibleLogs.Count);

            Assert.Contains("غير محدد", responsibleLogs[0].ActionDescription);
            Assert.Contains("سلمى طارق", responsibleLogs[0].ActionDescription);
            Assert.Contains("غير محدد", responsibleLogs[0].OldValues);
            Assert.Contains("سلمى طارق", responsibleLogs[0].NewValues);

            Assert.Contains("سلمى طارق", responsibleLogs[1].ActionDescription);
            Assert.Contains("كريم محمود", responsibleLogs[1].ActionDescription);
            Assert.Contains("سلمى طارق", responsibleLogs[1].OldValues);
            Assert.Contains("كريم محمود", responsibleLogs[1].NewValues);

            Assert.Contains("كريم محمود", responsibleLogs[2].ActionDescription);
            Assert.Contains("غير محدد", responsibleLogs[2].ActionDescription);
            Assert.Contains("كريم محمود", responsibleLogs[2].OldValues);
            Assert.Contains("غير محدد", responsibleLogs[2].NewValues);
        }
    }

    [Fact]
    public void CaseFilterHelper_FiltersByResponsibleEmployeeUnassignedAllQuickSearchAndCombined()
    {
        var categoryBilling = new IssueCategory { Id = 1, CategoryName = "فواتير" };
        var categoryMeter = new IssueCategory { Id = 2, CategoryName = "عدادات" };
        var creator = new Employee { Id = 1, Name = "مدير النظام", PerformanceNumber = "1", IsActive = true };
        var empA = new Employee { Id = 2, Name = "أحمد سمير", PerformanceNumber = "E-2", IsActive = true };
        var empB = new Employee { Id = 3, Name = "منى حسن", PerformanceNumber = "E-3", IsActive = false };

        var cases = new[]
        {
            new Case
            {
                Id = 1,
                CustomerName = "عميل ١",
                CategoryId = 1,
                Category = categoryBilling,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Urgent,
                CreatedDate = new DateTime(2026, 4, 1),
                CreatedById = 1,
                CreatedBy = creator,
                ResponsibleEmployeeId = empA.Id,
                ResponsibleEmployee = empA
            },
            new Case
            {
                Id = 2,
                CustomerName = "عميل ٢",
                CategoryId = 2,
                Category = categoryMeter,
                Status = CaseStatuses.InProgress,
                Priority = CasePriorities.Medium,
                CreatedDate = new DateTime(2026, 5, 1),
                CreatedById = 1,
                CreatedBy = creator,
                ResponsibleEmployeeId = empB.Id,
                ResponsibleEmployee = empB
            },
            new Case
            {
                Id = 3,
                CustomerName = "عميل ٣",
                CategoryId = 1,
                Category = categoryBilling,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                CreatedDate = new DateTime(2025, 10, 1),
                CreatedById = 1,
                CreatedBy = creator,
                ResponsibleEmployeeId = null,
                ResponsibleEmployee = null
            }
        };

        Assert.False(CaseFilterHelper.HasActiveFilter("", "الكل", "الكل", "الكل", "الكل", "الكل"));
        Assert.True(CaseFilterHelper.HasActiveFilter("", "الكل", "الكل", "الكل", "الكل", "أحمد سمير"));
        Assert.True(CaseFilterHelper.HasActiveFilter("", "الكل", "الكل", "الكل", "الكل", CaseFilterHelper.UnassignedSentinel));

        // Filter by specific active employee
        var empACases = CaseFilterHelper.FilterCases(cases, "", "الكل", "الكل", "الكل", "الكل", "الكل", "أحمد سمير");
        Assert.Single(empACases);
        Assert.Equal("عميل ١", empACases[0].CustomerName);

        // Filter by specific inactive employee using actual name (never "(غير نشط)")
        var empBCases = CaseFilterHelper.FilterCases(cases, "", "الكل", "الكل", "الكل", "الكل", "الكل", "منى حسن");
        Assert.Single(empBCases);
        Assert.Equal("عميل ٢", empBCases[0].CustomerName);

        // Filter by unassigned ("غير محدد")
        var unassignedCases = CaseFilterHelper.FilterCases(cases, "", "الكل", "الكل", "الكل", "الكل", "الكل", CaseFilterHelper.UnassignedSentinel);
        Assert.Single(unassignedCases);
        Assert.Equal("عميل ٣", unassignedCases[0].CustomerName);

        // Filter by "الكل" returns all
        var allCases = CaseFilterHelper.FilterCases(cases, "", "الكل", "الكل", "الكل", "الكل", "الكل", CaseFilterHelper.AllSentinel);
        Assert.Equal(3, allCases.Count);

        // Quick search by "الموظف المسؤول" and by "الكل"
        var searchByType = CaseFilterHelper.FilterCases(cases, "منى", "الموظف المسؤول", "الكل", "الكل", "الكل");
        Assert.Single(searchByType);
        Assert.Equal("عميل ٢", searchByType[0].CustomerName);

        var searchComprehensive = CaseFilterHelper.FilterCases(cases, "سمير", "الكل", "الكل", "الكل", "الكل");
        Assert.Single(searchComprehensive);
        Assert.Equal("عميل ١", searchComprehensive[0].CustomerName);

        // Combined with year + status + category + priority
        var combined = CaseFilterHelper.FilterCases(cases, "", "الكل", "2026", CaseStatuses.New, "فواتير", CasePriorities.Urgent, "أحمد سمير");
        Assert.Single(combined);
        Assert.Equal("عميل ١", combined[0].CustomerName);
    }

    [Fact]
    public async Task DeletingEmployeeInSqlite_SetsResponsibleEmployeeIdToNull_WithoutDeletingCases()
    {
        var dbPath = Path.Combine(_tempRoot, "set_null_delete.db");
        var backupDir = Path.Combine(_tempRoot, "backups_set_null");

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        int assignedEmployeeId;
        int softDeletedEmployeeId;
        int case1Id;
        int case2Id;
        int case3Id;

        await using (var setupContext = CreateFileContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(setupContext, backupDir);

            var creator = await setupContext.Employees.SingleAsync(e => e.Id == 1);
            var category = await setupContext.IssueCategories.SingleAsync(c => c.Id == 1);

            var empHardDelete = new Employee
            {
                Name = "موظف للحذف الفعلي",
                Position = "فني",
                PerformanceNumber = "DEL-101",
                IsActive = true
            };
            var empSoftDelete = new Employee
            {
                Name = "موظف للتعطيل",
                Position = "مراجع",
                PerformanceNumber = "DEL-102",
                IsActive = true
            };
            setupContext.Employees.AddRange(empHardDelete, empSoftDelete);
            await setupContext.SaveChangesAsync();

            assignedEmployeeId = empHardDelete.Id;
            softDeletedEmployeeId = empSoftDelete.Id;

            var caseService = new CaseService(setupContext);
            var c1 = await caseService.CreateCaseAsync(new Case
            {
                CustomerName = "عميل مرتبط ١",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                ResponsibleEmployeeId = assignedEmployeeId,
                CreatedById = creator.Id,
                CreatedBy = creator
            }, creator.Id);
            var c2 = await caseService.CreateCaseAsync(new Case
            {
                CustomerName = "عميل مرتبط ٢",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.InProgress,
                ResponsibleEmployeeId = assignedEmployeeId,
                CreatedById = creator.Id,
                CreatedBy = creator
            }, creator.Id);
            var c3 = await caseService.CreateCaseAsync(new Case
            {
                CustomerName = "عميل لموظف معطل",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                ResponsibleEmployeeId = softDeletedEmployeeId,
                CreatedById = creator.Id,
                CreatedBy = creator
            }, creator.Id);

            case1Id = c1.Id;
            case2Id = c2.Id;
            case3Id = c3.Id;
        }

        // Verify SQLite FK metadata is strictly ON DELETE SET NULL (never CASCADE)
        await using (var rawConnection = new SqliteConnection(DatabasePathResolver.BuildConnectionString(dbPath)))
        {
            await rawConnection.OpenAsync();
            await using var fkCmd = rawConnection.CreateCommand();
            fkCmd.CommandText = "PRAGMA foreign_key_list(\"Cases\");";
            string? responsibleOnDelete = null;
            await using var reader = await fkCmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                if (string.Equals(reader.GetString(3), "ResponsibleEmployeeId", StringComparison.OrdinalIgnoreCase))
                {
                    responsibleOnDelete = reader.GetString(6);
                }
            }

            Assert.Equal("SET NULL", responsibleOnDelete);

            // Enable and verify foreign keys enforcement on this connection before hard-deleting
            await using (var pragmaCmd = rawConnection.CreateCommand())
            {
                pragmaCmd.CommandText = "PRAGMA foreign_keys = ON;";
                await pragmaCmd.ExecuteNonQueryAsync();
            }

            await using (var verifyPragmaCmd = rawConnection.CreateCommand())
            {
                verifyPragmaCmd.CommandText = "PRAGMA foreign_keys;";
                var fkEnabled = Convert.ToInt64(await verifyPragmaCmd.ExecuteScalarAsync());
                Assert.Equal(1L, fkEnabled);
            }

            // Hard-delete employee directly in SQLite with PRAGMA foreign_keys = ON
            await using var deleteCmd = rawConnection.CreateCommand();
            deleteCmd.CommandText = "DELETE FROM \"Employees\" WHERE \"Id\" = $empId;";
            deleteCmd.Parameters.AddWithValue("$empId", assignedEmployeeId);
            var rowsDeleted = await deleteCmd.ExecuteNonQueryAsync();
            Assert.Equal(1, rowsDeleted);
        }

        // Verify cases survived intact with ResponsibleEmployeeId = NULL
        await using (var verifyContext = CreateFileContext(dbPath))
        {
            Assert.False(await verifyContext.Employees.AnyAsync(e => e.Id == assignedEmployeeId));

            var survivingCase1 = await verifyContext.Cases
                .Include(c => c.ResponsibleEmployee)
                .SingleOrDefaultAsync(c => c.Id == case1Id);
            var survivingCase2 = await verifyContext.Cases
                .Include(c => c.ResponsibleEmployee)
                .SingleOrDefaultAsync(c => c.Id == case2Id);

            Assert.NotNull(survivingCase1);
            Assert.NotNull(survivingCase2);
            Assert.Equal("عميل مرتبط ١", survivingCase1!.CustomerName);
            Assert.Equal("عميل مرتبط ٢", survivingCase2!.CustomerName);
            Assert.Null(survivingCase1.ResponsibleEmployeeId);
            Assert.Null(survivingCase1.ResponsibleEmployee);
            Assert.Null(survivingCase2.ResponsibleEmployeeId);
            Assert.Null(survivingCase2.ResponsibleEmployee);

            // Also verify EmployeeService soft-delete deactivates employee without breaking assigned case
            var employeeService = new EmployeeService(verifyContext);
            await employeeService.DeleteEmployeeAsync(softDeletedEmployeeId);

            var activeEmployees = (await employeeService.GetActiveEmployeesAsync()).ToList();
            Assert.DoesNotContain(activeEmployees, e => e.Id == softDeletedEmployeeId);

            var survivingCase3 = await verifyContext.Cases
                .Include(c => c.ResponsibleEmployee)
                .SingleAsync(c => c.Id == case3Id);
            Assert.Equal(softDeletedEmployeeId, survivingCase3.ResponsibleEmployeeId);
            Assert.Equal("موظف للتعطيل", survivingCase3.ResponsibleEmployee?.Name);
            Assert.False(survivingCase3.ResponsibleEmployee!.IsActive);
        }
    }

    [Fact]
    public async Task ExportsAndReports_IncludeResponsibleEmployee_InTextCsvExcelAndPdf()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var creator = await context.Employees.SingleAsync(e => e.Id == 1);
        var category = await context.IssueCategories.SingleAsync(c => c.Id == 1);
        var responsible = new Employee { Name = "سلمى طارق", PerformanceNumber = "EXP-501", IsActive = true };
        context.Employees.Add(responsible);
        await context.SaveChangesAsync();

        var assignedCase = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل بتكليف",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Urgent,
            ResponsibleEmployeeId = responsible.Id,
            CreatedById = creator.Id,
            CreatedBy = creator,
            ReceivedDate = new DateTime(2026, 6, 10)
        }, creator.Id);

        var unassignedCase = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل بدون تكليف",
            SubscriberNumber = "02/03/04/05/06/07/08",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.New,
            CreatedById = creator.Id,
            CreatedBy = creator,
            ReceivedDate = new DateTime(2026, 6, 11)
        }, creator.Id);

        // Text reports
        var assignedText = await service.GenerateCaseReportAsync(assignedCase.Id);
        Assert.Contains("الموظف المسؤول: سلمى طارق", assignedText);

        var unassignedText = await service.GenerateCaseReportAsync(unassignedCase.Id);
        Assert.Contains("الموظف المسؤول: غير محدد", unassignedText);

        // CSV & Excel exports
        var csvPath = Path.Combine(_tempRoot, "responsible_export.csv");
        var xlsxPath = Path.Combine(_tempRoot, "responsible_export.xlsx");
        await service.ExportCasesToCsvAsync(new[] { assignedCase, unassignedCase }, csvPath);
        await service.ExportCasesToExcelAsync(new[] { assignedCase, unassignedCase }, xlsxPath);

        var csvContent = await File.ReadAllTextAsync(csvPath, Encoding.UTF8);
        Assert.Contains("الموظف المسؤول", csvContent);
        Assert.Contains("سلمى طارق", csvContent);

        using (var workbook = new XLWorkbook(xlsxPath))
        {
            var ws = workbook.Worksheets.First();
            Assert.Equal("الموظف المسؤول", ws.Cell(1, 11).GetString());
            Assert.Equal("سلمى طارق", ws.Cell(2, 11).GetString());
            Assert.Equal(string.Empty, ws.Cell(3, 11).GetString());
        }

        // PDF Single Case & Filtered Summary reports
        var pdfService = new PdfReportService();
        using var singleAssignedStream = new MemoryStream();
        await pdfService.GenerateSingleCaseReportAsync(assignedCase, singleAssignedStream);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(singleAssignedStream.ToArray(), 0, 5));

        using var singleUnassignedStream = new MemoryStream();
        await pdfService.GenerateSingleCaseReportAsync(unassignedCase, singleUnassignedStream);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(singleUnassignedStream.ToArray(), 0, 5));

        using var summaryStream = new MemoryStream();
        await pdfService.GenerateFilteredCasesSummaryReportAsync(
            new[] { assignedCase, unassignedCase },
            summaryStream,
            filterSummary: "الموظف المسؤول: سلمى طارق");
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(summaryStream.ToArray(), 0, 5));
    }
}
