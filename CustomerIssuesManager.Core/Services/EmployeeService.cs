using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public class EmployeeService : IEmployeeService
    {
        private readonly IDbContextFactory<AppDbContext>? _contextFactory;
        private readonly AppDbContext? _sharedContext;
        private readonly ICurrentUserSession? _currentUserSession;

        [ActivatorUtilitiesConstructor]
        public EmployeeService(
            IDbContextFactory<AppDbContext> contextFactory,
            ICurrentUserSession currentUserSession)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
            _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        }

        public EmployeeService(IDbContextFactory<AppDbContext> contextFactory)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        }

        public EmployeeService(AppDbContext context, ICurrentUserSession? currentUserSession = null)
        {
            _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
            _currentUserSession = currentUserSession;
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
            _currentUserSession?.EnsureAdmin();

            if (employee == null)
            {
                throw new ArgumentNullException(nameof(employee));
            }

            if (string.IsNullOrWhiteSpace(employee.Role))
            {
                employee.Role = EmployeeRoles.Default;
            }
            else if (!EmployeeRoles.IsValid(employee.Role))
            {
                throw new ArgumentException("الصلاحية المحددة غير صالحة.", nameof(employee));
            }
            else
            {
                employee.Role = EmployeeRoles.Normalize(employee.Role);
            }

            await using var lease = await AcquireContextAsync();
            lease.Context.Employees.Add(employee);
            await lease.Context.SaveChangesAsync();
            return employee;
        }

        public async Task UpdateEmployeeAsync(Employee employee)
        {
            _currentUserSession?.EnsureAdmin();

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

            var oldRole = EmployeeRoles.Normalize(existing.Role);
            string targetRole;
            if (string.IsNullOrWhiteSpace(employee.Role))
            {
                targetRole = oldRole;
            }
            else if (!EmployeeRoles.IsValid(employee.Role))
            {
                throw new ArgumentException("الصلاحية المحددة غير صالحة.", nameof(employee));
            }
            else
            {
                targetRole = EmployeeRoles.Normalize(employee.Role);
            }

            // Last-Admin Guard: never allow demoting or deactivating the sole active Admin
            var removingActiveAdmin = existing.IsActive
                && EmployeeRoles.IsAdmin(oldRole)
                && (!employee.IsActive || !EmployeeRoles.IsAdmin(targetRole));

            if (removingActiveAdmin)
            {
                var activeAdminCount = await context.Employees
                    .AsNoTracking()
                    .CountAsync(e => e.IsActive && e.Role == EmployeeRoles.Admin);

                if (activeAdminCount <= 1)
                {
                    throw new InvalidOperationException(AuthService.LastAdminGuardMessage);
                }
            }

            var entry = context.Entry(existing);
            var originalCreatedDate = entry.Property(e => e.CreatedDate).OriginalValue;
            var originalPasswordHash = entry.Property(e => e.PasswordHash).OriginalValue;
            var originalMustChangePassword = entry.Property(e => e.MustChangePassword).OriginalValue;

            existing.Name = employee.Name;
            existing.Position = employee.Position;
            existing.PerformanceNumber = employee.PerformanceNumber;
            existing.IsActive = employee.IsActive;
            existing.Role = targetRole;

            entry.Property(e => e.CreatedDate).CurrentValue = originalCreatedDate;
            entry.Property(e => e.CreatedDate).IsModified = false;
            entry.Property(e => e.PasswordHash).CurrentValue = originalPasswordHash;
            entry.Property(e => e.PasswordHash).IsModified = false;
            entry.Property(e => e.MustChangePassword).CurrentValue = originalMustChangePassword;
            entry.Property(e => e.MustChangePassword).IsModified = false;

            employee.CreatedDate = originalCreatedDate;
            employee.Role = targetRole;

            if (!string.Equals(oldRole, targetRole, StringComparison.Ordinal))
            {
                var actorId = _currentUserSession?.CurrentUserId ?? existing.Id;
                var actorName = _currentUserSession?.CurrentUser?.Name ?? existing.Name;

                context.AuditLogs.Add(new AuditLog
                {
                    CaseId = null,
                    ActionType = "EmployeeRoleChanged",
                    ActionDescription = $"تم تغيير صلاحية الموظف '{existing.Name}' من '{EmployeeRoles.GetArabicDisplayName(oldRole)}' إلى '{EmployeeRoles.GetArabicDisplayName(targetRole)}'",
                    PerformedById = actorId,
                    PerformedBy = null!,
                    PerformedByName = actorName,
                    Timestamp = DateTime.Now,
                    OldValues = JsonSerializer.Serialize(new
                    {
                        targetEmployeeId = existing.Id,
                        targetEmployeeName = existing.Name,
                        role = oldRole
                    }),
                    NewValues = JsonSerializer.Serialize(new
                    {
                        targetEmployeeId = existing.Id,
                        targetEmployeeName = existing.Name,
                        role = targetRole
                    })
                });
            }

            await context.SaveChangesAsync();

            if (_currentUserSession?.CurrentUserId == existing.Id)
            {
                if (existing.IsActive)
                {
                    _currentUserSession.SetCurrentUser(CurrentUserSession.CloneSanitized(existing));
                }
                else
                {
                    _currentUserSession.Clear();
                }
            }
        }

        public async Task DeleteEmployeeAsync(int id)
        {
            _currentUserSession?.EnsureAdmin();

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;
            var employee = await context.Employees.FindAsync(id);
            if (employee != null)
            {
                // Last-Admin Guard: never allow soft-deleting/deactivating the sole active Admin
                if (employee.IsActive && EmployeeRoles.IsAdmin(employee.Role))
                {
                    var activeAdminCount = await context.Employees
                        .AsNoTracking()
                        .CountAsync(e => e.IsActive && e.Role == EmployeeRoles.Admin);

                    if (activeAdminCount <= 1)
                    {
                        throw new InvalidOperationException(AuthService.LastAdminGuardMessage);
                    }
                }

                // Soft delete - mark as inactive instead of hard delete
                employee.IsActive = false;
                await context.SaveChangesAsync();

                if (_currentUserSession?.CurrentUserId == employee.Id)
                {
                    _currentUserSession.Clear();
                }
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
