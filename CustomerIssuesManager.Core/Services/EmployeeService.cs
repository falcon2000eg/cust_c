using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public class EmployeeService : IEmployeeService
    {
        private static readonly JsonSerializerOptions ReadableAuditJsonOptions = new()
        {
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        };

        private static string SerializeEmployeeAuditSnapshot(Employee employee, bool? temporaryPasswordAssigned = null)
        {
            if (temporaryPasswordAssigned.HasValue)
            {
                return JsonSerializer.Serialize(new
                {
                    EmployeeId = employee.Id,
                    employee.Name,
                    employee.Position,
                    employee.PerformanceNumber,
                    Role = EmployeeRoles.Normalize(employee.Role),
                    employee.IsActive,
                    employee.MustChangePassword,
                    TemporaryPasswordAssigned = temporaryPasswordAssigned.Value
                }, ReadableAuditJsonOptions);
            }

            return JsonSerializer.Serialize(new
            {
                EmployeeId = employee.Id,
                employee.Name,
                employee.Position,
                employee.PerformanceNumber,
                Role = EmployeeRoles.Normalize(employee.Role),
                employee.IsActive,
                employee.MustChangePassword
            }, ReadableAuditJsonOptions);
        }
        private readonly IDbContextFactory<AppDbContext>? _contextFactory;
        private readonly AppDbContext? _sharedContext;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly IPasswordHasher _passwordHasher;
        private readonly ILoggingService? _loggingService;
        private readonly TimeProvider _timeProvider;

        [ActivatorUtilitiesConstructor]
        public EmployeeService(
            IDbContextFactory<AppDbContext> contextFactory,
            ICurrentUserSession currentUserSession,
            IPasswordHasher? passwordHasher = null,
            ILoggingService? loggingService = null,
            TimeProvider? timeProvider = null)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
            _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
            _passwordHasher = passwordHasher ?? new Pbkdf2PasswordHasher();
            _loggingService = loggingService;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public EmployeeService(IDbContextFactory<AppDbContext> contextFactory, TimeProvider? timeProvider = null)
        {
            _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
            _passwordHasher = new Pbkdf2PasswordHasher();
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        public EmployeeService(
            AppDbContext context,
            ICurrentUserSession? currentUserSession = null,
            IPasswordHasher? passwordHasher = null,
            ILoggingService? loggingService = null,
            TimeProvider? timeProvider = null)
        {
            _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
            _currentUserSession = currentUserSession;
            _passwordHasher = passwordHasher ?? new Pbkdf2PasswordHasher();
            _loggingService = loggingService;
            _timeProvider = timeProvider ?? TimeProvider.System;
        }

        private Task RollbackTransactionSafelyAsync(
            IDbContextTransaction? transaction,
            Exception originalException,
            string operationName) =>
            TransactionRollbackHelper.RollbackSafelyAsync(
                transaction,
                originalException,
                operationName,
                _loggingService,
                rethrowAsAggregateOnRollbackFailure: true);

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

        private static async Task EnsurePerformanceNumberUniqueAsync(
            AppDbContext context,
            string performanceNumber,
            int? excludeEmployeeId = null)
        {
            var normalizedPerfUpper = performanceNumber.Trim().ToUpper();
            var conflict = await context.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(e =>
                    e.PerformanceNumber != null &&
                    e.PerformanceNumber.ToUpper() == normalizedPerfUpper &&
                    (!excludeEmployeeId.HasValue || e.Id != excludeEmployeeId.Value));

            if (conflict != null)
            {
                throw new InvalidOperationException(conflict.IsActive
                    ? $"رقم الأداء '{performanceNumber}' مستخدم بالفعل للموظف '{conflict.Name}'."
                    : $"رقم الأداء '{performanceNumber}' مستخدم بالفعل لموظف غير نشط ('{conflict.Name}'). يمكنك إعادة تفعيل حسابه أو استخدام رقم أداء آخر.");
            }
        }

        public Task<Employee> CreateEmployeeAsync(Employee employee)
        {
            return CreateEmployeeInternalAsync(employee, temporaryPasswordAssigned: null);
        }

        public Task<Employee> CreateEmployeeAsync(Employee employee, string temporaryPassword)
        {
            _currentUserSession?.EnsureAdmin();

            if (employee == null)
            {
                throw new ArgumentNullException(nameof(employee));
            }

            var policy = _passwordHasher.ValidatePasswordPolicy(temporaryPassword);
            if (!policy.IsValid)
            {
                throw new ArgumentException(
                    policy.ErrorMessage ?? "يرجى إدخال كلمة مرور مؤقتة صالحة للموظف الجديد.",
                    nameof(temporaryPassword));
            }

            employee.PasswordHash = _passwordHasher.HashPassword(temporaryPassword);
            employee.MustChangePassword = true;

            return CreateEmployeeInternalAsync(employee, temporaryPasswordAssigned: true);
        }

        private async Task<Employee> CreateEmployeeInternalAsync(Employee employee, bool? temporaryPasswordAssigned)
        {
            _currentUserSession?.EnsureAdmin();

            if (employee == null)
            {
                throw new ArgumentNullException(nameof(employee));
            }

            var trimmedName = employee.Name?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("يرجى إدخال اسم الموظف.", nameof(employee));
            }
            employee.Name = trimmedName;

            var trimmedPerf = employee.PerformanceNumber?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedPerf))
            {
                throw new ArgumentException("يرجى إدخال رقم الأداء للموظف.", nameof(employee));
            }
            employee.PerformanceNumber = trimmedPerf;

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

            var dbLock = await AdminGuardLock.AcquireAsync(_contextFactory, _sharedContext);
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;
                await EnsurePerformanceNumberUniqueAsync(context, trimmedPerf);

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    context.Employees.Add(employee);
                    await context.SaveChangesAsync();

                    var actorId = _currentUserSession?.CurrentUserId ?? employee.Id;
                    var actorName = _currentUserSession?.CurrentUser?.Name ?? employee.Name;

                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = "إضافة موظف",
                        ActionDescription = $"تمت إضافة الموظف '{employee.Name}' بصلاحية '{EmployeeRoles.GetArabicDisplayName(employee.Role)}'",
                        PerformedById = actorId,
                        PerformedBy = null!,
                        PerformedByName = actorName,
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
                        OldValues = null,
                        NewValues = SerializeEmployeeAuditSnapshot(employee, temporaryPasswordAssigned)
                    });

                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return employee;
                }
                catch (Exception ex)
                {
                    await RollbackTransactionSafelyAsync(transaction, ex, nameof(CreateEmployeeInternalAsync));
                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }
        }

        public async Task UpdateEmployeeAsync(Employee employee)
        {
            _currentUserSession?.EnsureAdmin();

            if (employee == null)
            {
                throw new ArgumentNullException(nameof(employee));
            }

            var trimmedName = employee.Name?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedName))
            {
                throw new ArgumentException("يرجى إدخال اسم الموظف.", nameof(employee));
            }
            employee.Name = trimmedName;

            var trimmedPerf = employee.PerformanceNumber?.Trim() ?? string.Empty;
            if (string.IsNullOrWhiteSpace(trimmedPerf))
            {
                throw new ArgumentException("يرجى إدخال رقم الأداء للموظف.", nameof(employee));
            }
            employee.PerformanceNumber = trimmedPerf;

            Employee? updatedSessionSnapshot = null;
            bool shouldClearSession = false;

            var dbLock = await AdminGuardLock.AcquireAsync(_contextFactory, _sharedContext);
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var existing = await context.Employees.FindAsync(employee.Id);
                    if (existing == null)
                    {
                        throw new KeyNotFoundException($"الموظف رقم {employee.Id} غير موجود.");
                    }

                    await EnsurePerformanceNumberUniqueAsync(context, trimmedPerf, excludeEmployeeId: existing.Id);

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
                            .CountAsync(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == AdminGuardLock.AdminRoleUpper);

                        if (activeAdminCount <= 1)
                        {
                            throw new InvalidOperationException(AuthService.LastAdminGuardMessage);
                        }
                    }

                    var oldSnapshot = SerializeEmployeeAuditSnapshot(existing);
                    var oldName = existing.Name;
                    var oldPosition = existing.Position;
                    var oldPerf = existing.PerformanceNumber;
                    var oldIsActive = existing.IsActive;

                    var entry = context.Entry(existing);
                    var originalCreatedDate = entry.Property(e => e.CreatedDate).OriginalValue;
                    var originalPasswordHash = entry.Property(e => e.PasswordHash).OriginalValue;
                    var originalMustChangePassword = entry.Property(e => e.MustChangePassword).OriginalValue;
                    var originalFailedLoginAttempts = entry.Property(e => e.FailedLoginAttempts).OriginalValue;
                    var originalLockoutEndUtc = entry.Property(e => e.LockoutEndUtc).OriginalValue;

                    existing.Name = employee.Name;
                    existing.Position = employee.Position;
                    existing.PerformanceNumber = trimmedPerf;
                    existing.IsActive = employee.IsActive;
                    existing.Role = targetRole;

                    entry.Property(e => e.CreatedDate).CurrentValue = originalCreatedDate;
                    entry.Property(e => e.CreatedDate).IsModified = false;
                    entry.Property(e => e.PasswordHash).CurrentValue = originalPasswordHash;
                    entry.Property(e => e.PasswordHash).IsModified = false;
                    entry.Property(e => e.MustChangePassword).CurrentValue = originalMustChangePassword;
                    entry.Property(e => e.MustChangePassword).IsModified = false;

                    var isReactivating = !oldIsActive && existing.IsActive;
                    var lockoutClearedOnReactivation = false;
                    if (isReactivating)
                    {
                        lockoutClearedOnReactivation = originalFailedLoginAttempts > 0 || originalLockoutEndUtc.HasValue;
                        existing.FailedLoginAttempts = 0;
                        existing.LockoutEndUtc = null;
                    }
                    else
                    {
                        entry.Property(e => e.FailedLoginAttempts).CurrentValue = originalFailedLoginAttempts;
                        entry.Property(e => e.FailedLoginAttempts).IsModified = false;
                        entry.Property(e => e.LockoutEndUtc).CurrentValue = originalLockoutEndUtc;
                        entry.Property(e => e.LockoutEndUtc).IsModified = false;
                    }

                    employee.CreatedDate = originalCreatedDate;
                    employee.Role = targetRole;

                    var newSnapshot = SerializeEmployeeAuditSnapshot(existing);
                    var actorId = _currentUserSession?.CurrentUserId ?? existing.Id;
                    var actorName = _currentUserSession?.CurrentUser?.Name ?? existing.Name;
                    var now = _timeProvider.GetLocalNow().DateTime;

                    var roleChanged = !string.Equals(oldRole, targetRole, StringComparison.Ordinal);
                    var activeChanged = oldIsActive != existing.IsActive;
                    var profileChanged =
                        !string.Equals(oldName, existing.Name, StringComparison.Ordinal) ||
                        !string.Equals(oldPosition, existing.Position, StringComparison.Ordinal) ||
                        !string.Equals(oldPerf, existing.PerformanceNumber, StringComparison.Ordinal);

                    if (roleChanged)
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "EmployeeRoleChanged",
                            ActionDescription = $"تم تغيير صلاحية الموظف '{existing.Name}' من '{EmployeeRoles.GetArabicDisplayName(oldRole)}' إلى '{EmployeeRoles.GetArabicDisplayName(targetRole)}'",
                            PerformedById = actorId,
                            PerformedBy = null!,
                            PerformedByName = actorName,
                            Timestamp = now,
                            OldValues = JsonSerializer.Serialize(new
                            {
                                targetEmployeeId = existing.Id,
                                targetEmployeeName = existing.Name,
                                role = oldRole
                            }, ReadableAuditJsonOptions),
                            NewValues = JsonSerializer.Serialize(new
                            {
                                targetEmployeeId = existing.Id,
                                targetEmployeeName = existing.Name,
                                role = targetRole
                            }, ReadableAuditJsonOptions)
                        });
                    }

                    if (activeChanged)
                    {
                        var activationNewValues = existing.IsActive && lockoutClearedOnReactivation
                            ? JsonSerializer.Serialize(new
                            {
                                EmployeeId = existing.Id,
                                existing.Name,
                                existing.Position,
                                existing.PerformanceNumber,
                                Role = EmployeeRoles.Normalize(existing.Role),
                                existing.IsActive,
                                existing.MustChangePassword,
                                LockoutCleared = true
                            }, ReadableAuditJsonOptions)
                            : newSnapshot;

                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = existing.IsActive ? "تفعيل موظف" : "تعطيل موظف",
                            ActionDescription = existing.IsActive
                                ? (lockoutClearedOnReactivation
                                    ? $"تم إعادة تفعيل حساب الموظف '{existing.Name}' وإلغاء قفل تسجيل الدخول"
                                    : $"تم إعادة تفعيل حساب الموظف '{existing.Name}'")
                                : $"تم تعطيل حساب الموظف '{existing.Name}'",
                            PerformedById = actorId,
                            PerformedBy = null!,
                            PerformedByName = actorName,
                            Timestamp = now,
                            OldValues = oldSnapshot,
                            NewValues = activationNewValues
                        });
                    }

                    if (profileChanged || (!roleChanged && !activeChanged))
                    {
                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "تعديل موظف",
                            ActionDescription = $"تم تعديل بيانات الموظف '{existing.Name}'",
                            PerformedById = actorId,
                            PerformedBy = null!,
                            PerformedByName = actorName,
                            Timestamp = now,
                            OldValues = oldSnapshot,
                            NewValues = newSnapshot
                        });
                    }

                    await context.SaveChangesAsync();

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    if (_currentUserSession?.CurrentUserId == existing.Id)
                    {
                        if (existing.IsActive)
                        {
                            updatedSessionSnapshot = CurrentUserSession.CloneSanitized(existing);
                        }
                        else
                        {
                            shouldClearSession = true;
                        }
                    }
                }
                catch (Exception ex)
                {
                    await RollbackTransactionSafelyAsync(transaction, ex, nameof(UpdateEmployeeAsync));
                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }

            // Fire SessionChanged only AFTER releasing AdminGuardLock
            if (updatedSessionSnapshot != null)
            {
                _currentUserSession?.SetCurrentUser(updatedSessionSnapshot);
            }
            else if (shouldClearSession)
            {
                _currentUserSession?.Clear();
            }
        }

        public async Task DeleteEmployeeAsync(int id)
        {
            _currentUserSession?.EnsureAdmin();

            bool shouldClearSession = false;

            var dbLock = await AdminGuardLock.AcquireAsync(_contextFactory, _sharedContext);
            try
            {
                await using var lease = await AcquireContextAsync();
                var context = lease.Context;

                var startedTransaction = context.Database.CurrentTransaction == null;
                await using var transaction = startedTransaction
                    ? await context.Database.BeginTransactionAsync()
                    : null;

                try
                {
                    var employee = await context.Employees.FindAsync(id);
                    if (employee != null)
                    {
                        // Last-Admin Guard: never allow soft-deleting/deactivating the sole active Admin
                        if (employee.IsActive && EmployeeRoles.IsAdmin(employee.Role))
                        {
                            var activeAdminCount = await context.Employees
                                .AsNoTracking()
                                .CountAsync(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == AdminGuardLock.AdminRoleUpper);

                            if (activeAdminCount <= 1)
                            {
                                throw new InvalidOperationException(AuthService.LastAdminGuardMessage);
                            }
                        }

                        // Soft delete - mark as inactive instead of hard delete
                        var oldSnapshot = SerializeEmployeeAuditSnapshot(employee);
                        employee.IsActive = false;

                        var actorId = _currentUserSession?.CurrentUserId ?? employee.Id;
                        var actorName = _currentUserSession?.CurrentUser?.Name ?? employee.Name;

                        context.AuditLogs.Add(new AuditLog
                        {
                            CaseId = null,
                            ActionType = "حذف موظف",
                            ActionDescription = $"تم إيقاف/حذف حساب الموظف '{employee.Name}'",
                            PerformedById = actorId,
                            PerformedBy = null!,
                            PerformedByName = actorName,
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
                            OldValues = oldSnapshot,
                            NewValues = SerializeEmployeeAuditSnapshot(employee)
                        });

                        await context.SaveChangesAsync();

                        if (_currentUserSession?.CurrentUserId == employee.Id)
                        {
                            shouldClearSession = true;
                        }
                    }

                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }
                }
                catch (Exception ex)
                {
                    await RollbackTransactionSafelyAsync(transaction, ex, nameof(DeleteEmployeeAsync));
                    throw;
                }
            }
            finally
            {
                dbLock.Release();
            }

            // Fire SessionChanged only AFTER releasing AdminGuardLock
            if (shouldClearSession)
            {
                _currentUserSession?.Clear();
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
            var trimmed = performanceNumber?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return false;
            }

            var normalizedPerfUpper = trimmed.ToUpper();
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Employees
                .AsNoTracking()
                .AnyAsync(e => e.PerformanceNumber != null && e.PerformanceNumber.ToUpper() == normalizedPerfUpper);
        }

        public async Task<Employee> GetEmployeeByPerformanceNumberAsync(string performanceNumber)
        {
            var trimmed = performanceNumber?.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                return null!;
            }

            var normalizedPerfUpper = trimmed.ToUpper();
            await using var lease = await AcquireContextAsync();
            return (await lease.Context.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.PerformanceNumber != null && e.PerformanceNumber.ToUpper() == normalizedPerfUpper && e.IsActive))!;
        }

        public async Task<IEnumerable<Employee>> SearchEmployeesAsync(string searchTerm)
        {
            var normalizedQuery = ArabicTextNormalizer.Normalize(searchTerm);
            await using var lease = await AcquireContextAsync();
            var activeEmployees = await lease.Context.Employees
                .AsNoTracking()
                .Where(e => e.IsActive)
                .OrderBy(e => e.Name)
                .ToListAsync();

            if (string.IsNullOrEmpty(normalizedQuery))
            {
                return activeEmployees;
            }

            return activeEmployees
                .Where(e =>
                    ArabicTextNormalizer.ContainsPreNormalized(e.Name, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(e.Position, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(e.PerformanceNumber, normalizedQuery))
                .ToList();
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
