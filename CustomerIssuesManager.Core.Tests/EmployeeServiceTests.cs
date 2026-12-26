using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class EmployeeServiceTests : IDisposable
{
    private readonly string _tempRoot;

    public EmployeeServiceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CustomerIssuesEmployeeTests_{Guid.NewGuid():N}");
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
                // Ignore best-effort cleanup failure in temp directory
            }
        }
    }

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        return new AppDbContext(options);
    }

    private async Task<string> InitializeTestDatabaseAsync(string fileName)
    {
        var dbPath = Path.Combine(_tempRoot, fileName);
        var backupDir = Path.Combine(_tempRoot, "backups");
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        await using var context = CreateContext(dbPath);
        await migrationService.InitializeDatabaseAsync(context, backupDir);
        return dbPath;
    }

    [Fact]
    public async Task UpdateEmployeeAsync_InactiveEmployee_PreservesIsActiveFalseAndOriginalCreatedDate()
    {
        var dbPath = await InitializeTestDatabaseAsync("employee_inactive_detached.db");
        var originalCreatedDate = new DateTime(2023, 5, 14, 10, 30, 0);
        int employeeId;

        await using (var setupContext = CreateContext(dbPath))
        {
            var service = new EmployeeService(setupContext);
            var created = await service.CreateEmployeeAsync(new Employee
            {
                Name = "أحمد محمود",
                Position = "فني أول",
                PerformanceNumber = "5001",
                IsActive = false,
                CreatedDate = originalCreatedDate
            });
            employeeId = created.Id;
        }

        // Update using a newly constructed detached instance (with default CreatedDate = DateTime.Now)
        await using (var updateContext = CreateContext(dbPath))
        {
            var service = new EmployeeService(updateContext);
            // Preload to ensure tracked-entity collision does not happen either
            _ = await service.GetAllEmployeesAsync();

            var detachedUpdate = new Employee
            {
                Id = employeeId,
                Name = "أحمد محمود المعدل",
                Position = "رئيس قسم",
                PerformanceNumber = "5002",
                IsActive = false,
                CreatedDate = DateTime.Now.AddDays(5)
            };

            await service.UpdateEmployeeAsync(detachedUpdate);
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var reloaded = await verifyContext.Employees.AsNoTracking().SingleAsync(e => e.Id == employeeId);
            Assert.Equal("أحمد محمود المعدل", reloaded.Name);
            Assert.Equal("رئيس قسم", reloaded.Position);
            Assert.Equal("5002", reloaded.PerformanceNumber);
            Assert.False(reloaded.IsActive);
            Assert.Equal(originalCreatedDate, reloaded.CreatedDate);
        }
    }

    [Fact]
    public async Task UpdateEmployeeAsync_TrackedInactiveEmployeeWithMutatedCreatedDate_RestoresOriginalCreatedDate()
    {
        var dbPath = await InitializeTestDatabaseAsync("employee_inactive_tracked.db");
        var originalCreatedDate = new DateTime(2022, 11, 20, 8, 15, 0);
        int employeeId;

        await using (var setupContext = CreateContext(dbPath))
        {
            var service = new EmployeeService(setupContext);
            var created = await service.CreateEmployeeAsync(new Employee
            {
                Name = "سعيد حسن",
                Position = "محصل",
                PerformanceNumber = "6001",
                IsActive = false,
                CreatedDate = originalCreatedDate
            });
            employeeId = created.Id;
        }

        await using (var updateContext = CreateContext(dbPath))
        {
            var service = new EmployeeService(updateContext);
            var tracked = await service.GetEmployeeByIdAsync(employeeId);
            Assert.NotNull(tracked);

            tracked.Name = "سعيد حسن المحدث";
            tracked.CreatedDate = DateTime.Now.AddYears(2); // Attempted in-memory overwrite

            await service.UpdateEmployeeAsync(tracked);
            Assert.Equal(originalCreatedDate, tracked.CreatedDate);
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var reloaded = await verifyContext.Employees.AsNoTracking().SingleAsync(e => e.Id == employeeId);
            Assert.Equal("سعيد حسن المحدث", reloaded.Name);
            Assert.False(reloaded.IsActive);
            Assert.Equal(originalCreatedDate, reloaded.CreatedDate);
        }
    }

    [Fact]
    public async Task UpdateEmployeeAsync_ActiveEmployee_PreservesOriginalCreatedDate()
    {
        var dbPath = await InitializeTestDatabaseAsync("employee_active.db");
        var originalCreatedDate = new DateTime(2024, 2, 10, 14, 0, 0);
        int employeeId;

        await using (var setupContext = CreateContext(dbPath))
        {
            var service = new EmployeeService(setupContext);
            var created = await service.CreateEmployeeAsync(new Employee
            {
                Name = "منى إبراهيم",
                Position = "خدمة عملاء",
                PerformanceNumber = "7001",
                IsActive = true,
                CreatedDate = originalCreatedDate
            });
            employeeId = created.Id;
        }

        await using (var updateContext = CreateContext(dbPath))
        {
            var service = new EmployeeService(updateContext);
            await service.UpdateEmployeeAsync(new Employee
            {
                Id = employeeId,
                Name = "منى إبراهيم علي",
                Position = "مشرف خدمة عملاء",
                PerformanceNumber = "7009",
                IsActive = true,
                CreatedDate = DateTime.Now.AddDays(10)
            });
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var reloaded = await verifyContext.Employees.AsNoTracking().SingleAsync(e => e.Id == employeeId);
            Assert.Equal("منى إبراهيم علي", reloaded.Name);
            Assert.Equal("مشرف خدمة عملاء", reloaded.Position);
            Assert.Equal("7009", reloaded.PerformanceNumber);
            Assert.True(reloaded.IsActive);
            Assert.Equal(originalCreatedDate, reloaded.CreatedDate);
        }
    }

    [Fact]
    public async Task UpdateEmployeeAsync_ExplicitlyTogglingIsActive_UpdatesIsActiveWhilePreservingCreatedDate()
    {
        var dbPath = await InitializeTestDatabaseAsync("employee_toggle.db");
        var originalCreatedDate = new DateTime(2023, 8, 1, 9, 45, 0);
        int employeeId;

        await using (var setupContext = CreateContext(dbPath))
        {
            var service = new EmployeeService(setupContext);
            var created = await service.CreateEmployeeAsync(new Employee
            {
                Name = "خالد عمر",
                Position = "مهندس",
                PerformanceNumber = "8001",
                IsActive = false,
                CreatedDate = originalCreatedDate
            });
            employeeId = created.Id;
        }

        await using (var updateContext = CreateContext(dbPath))
        {
            var service = new EmployeeService(updateContext);
            await service.UpdateEmployeeAsync(new Employee
            {
                Id = employeeId,
                Name = "خالد عمر",
                Position = "مهندس أول",
                PerformanceNumber = "8001",
                IsActive = true
            });
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var reloaded = await verifyContext.Employees.AsNoTracking().SingleAsync(e => e.Id == employeeId);
            Assert.Equal("مهندس أول", reloaded.Position);
            Assert.True(reloaded.IsActive);
            Assert.Equal(originalCreatedDate, reloaded.CreatedDate);
        }
    }

    [Fact]
    public async Task UpdateEmployeeAsync_NonExistentEmployee_ThrowsKeyNotFoundException()
    {
        var dbPath = await InitializeTestDatabaseAsync("employee_missing.db");

        await using var context = CreateContext(dbPath);
        var service = new EmployeeService(context);

        await Assert.ThrowsAsync<KeyNotFoundException>(() => service.UpdateEmployeeAsync(new Employee
        {
            Id = 999999,
            Name = "غير موجود",
            PerformanceNumber = "999999",
            IsActive = true
        }));
    }

    [Fact]
    public async Task PerformanceNumberExistsAsync_AndCreateUpdate_CatchSoftDeletedInactiveEmployees()
    {
        var dbPath = await InitializeTestDatabaseAsync("employee_perf_inactive.db");

        await using var context = CreateContext(dbPath);
        var service = new EmployeeService(context);

        var created = await service.CreateEmployeeAsync(new Employee
        {
            Name = "موظف سيتم إيقافه",
            Position = "فني",
            PerformanceNumber = "PERF-SOFT-1",
            IsActive = true
        });

        // Soft-delete the employee (IsActive -> false)
        await service.DeleteEmployeeAsync(created.Id);

        // PerformanceNumberExistsAsync MUST still detect the inactive employee's performance number
        Assert.True(await service.PerformanceNumberExistsAsync("PERF-SOFT-1"));
        Assert.True(await service.PerformanceNumberExistsAsync("  PERF-SOFT-1  "));
        Assert.False(await service.PerformanceNumberExistsAsync("PERF-UNUSED"));

        // Reusing it in CreateEmployeeAsync throws a clear Arabic InvalidOperationException (not DbUpdateException)
        var createEx = await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateEmployeeAsync(new Employee
        {
            Name = "موظف جديد",
            Position = "فني",
            PerformanceNumber = "PERF-SOFT-1",
            IsActive = true
        }));
        Assert.Contains("غير نشط", createEx.Message);

        // Reusing it in UpdateEmployeeAsync on another employee also throws a clear Arabic InvalidOperationException
        var other = await service.CreateEmployeeAsync(new Employee
        {
            Name = "موظف آخر",
            Position = "محصل",
            PerformanceNumber = "PERF-OTHER-2",
            IsActive = true
        });

        var updateEx = await Assert.ThrowsAsync<InvalidOperationException>(() => service.UpdateEmployeeAsync(new Employee
        {
            Id = other.Id,
            Name = other.Name,
            Position = other.Position,
            PerformanceNumber = "PERF-SOFT-1",
            IsActive = true
        }));
        Assert.Contains("غير نشط", updateEx.Message);
    }
}
