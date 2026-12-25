using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public class EmployeeService : IEmployeeService
    {
        private readonly IDbContextFactory<AppDbContext>? _contextFactory;
        private readonly AppDbContext? _sharedContext;

        [ActivatorUtilitiesConstructor]
        public EmployeeService(IDbContextFactory<AppDbContext> contextFactory)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        }

        public EmployeeService(AppDbContext context)
        {
            _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
        }

        private ValueTask<DbContextLease> AcquireContextAsync()
        {
            return DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
        }

        public async Task<IEnumerable<Employee>> GetAllEmployeesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Employees
                .AsNoTracking()
                .OrderBy(e => e.Name)
                .ToListAsync();
        }

        public async Task<Employee> GetEmployeeByIdAsync(int id)
        {
            await using var lease = await AcquireContextAsync();
            return (await lease.Context.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == id))!;
        }

        public async Task<Employee> CreateEmployeeAsync(Employee employee)
        {
            if (employee == null)
            {
                throw new ArgumentNullException(nameof(employee));
            }

            await using var lease = await AcquireContextAsync();
            lease.Context.Employees.Add(employee);
            await lease.Context.SaveChangesAsync();
            return employee;
        }

        public async Task UpdateEmployeeAsync(Employee employee)
        {
            if (employee == null)
            {
                throw new ArgumentNullException(nameof(employee));
            }

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var existing = await context.Employees.FindAsync(employee.Id);
            if (existing == null)
            {
                throw new KeyNotFoundException($"الموظف رقم {employee.Id} غير موجود.");
            }

            var entry = context.Entry(existing);
            var originalCreatedDate = entry.Property(e => e.CreatedDate).OriginalValue;

            existing.Name = employee.Name;
            existing.Position = employee.Position;
            existing.PerformanceNumber = employee.PerformanceNumber;
            existing.IsActive = employee.IsActive;

            entry.Property(e => e.CreatedDate).CurrentValue = originalCreatedDate;
            entry.Property(e => e.CreatedDate).IsModified = false;

            employee.CreatedDate = originalCreatedDate;

            await context.SaveChangesAsync();
        }

        public async Task DeleteEmployeeAsync(int id)
        {
            await using var lease = await AcquireContextAsync();
            var context = lease.Context;
            var employee = await context.Employees.FindAsync(id);
            if (employee != null)
            {
                // Soft delete - mark as inactive instead of hard delete
                employee.IsActive = false;
                await context.SaveChangesAsync();
            }
        }

        public async Task<IEnumerable<Employee>> GetActiveEmployeesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Employees
                .AsNoTracking()
                .Where(e => e.IsActive)
                .OrderBy(e => e.Name)
                .ToListAsync();
        }

        public async Task<bool> EmployeeExistsAsync(string name)
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Employees
                .AsNoTracking()
                .AnyAsync(e => e.Name == name && e.IsActive);
        }

        public async Task<bool> PerformanceNumberExistsAsync(string performanceNumber)
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Employees
                .AsNoTracking()
                .AnyAsync(e => e.PerformanceNumber == performanceNumber && e.IsActive);
        }

        public async Task<Employee> GetEmployeeByPerformanceNumberAsync(string performanceNumber)
        {
            await using var lease = await AcquireContextAsync();
            return (await lease.Context.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.PerformanceNumber == performanceNumber && e.IsActive))!;
        }

        public async Task<IEnumerable<Employee>> SearchEmployeesAsync(string searchTerm)
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Employees
                .AsNoTracking()
                .Where(e => e.IsActive &&
                           (e.Name.Contains(searchTerm) ||
                            (e.Position != null && e.Position.Contains(searchTerm)) ||
                            e.PerformanceNumber.Contains(searchTerm)))
                .OrderBy(e => e.Name)
                .ToListAsync();
        }

        public async Task<int> GetEmployeeCaseCountAsync(int employeeId)
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Cases
                .AsNoTracking()
                .CountAsync(c => c.CreatedById == employeeId);
        }

        public async Task<IEnumerable<Employee>> GetTopEmployeesAsync(int count = 5)
        {
            await using var lease = await AcquireContextAsync();
            var context = lease.Context;
            return await context.Employees
                .AsNoTracking()
                .Where(e => e.IsActive)
                .Select(e => new
                {
                    Employee = e,
                    CaseCount = context.Cases.Count(c => c.CreatedById == e.Id)
                })
                .OrderByDescending(x => x.CaseCount)
                .Take(count)
                .Select(x => x.Employee)
                .ToListAsync();
        }
    }
}
