using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class AuthService : IAuthService
{
    public const string LastAdminGuardMessage = "لا يمكن تخفيض صلاحية أو إيقاف أو حذف آخر مدير نظام نشط في النظام.";
    public const int MaxFailedAttemptsBeforeLockout = 5;

    private static readonly TimeSpan[] ProgressiveLockoutDurations =
    {
        TimeSpan.FromSeconds(30),
        TimeSpan.FromMinutes(1),
        TimeSpan.FromMinutes(2),
        TimeSpan.FromMinutes(5),
        TimeSpan.FromMinutes(15)
    };

    private sealed class LoginLockoutState
    {
        public int ConsecutiveFailures { get; set; }
        public DateTimeOffset? LockoutUntilUtc { get; set; }
    }

    private static readonly JsonSerializerOptions ReadableAuditJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly AppDbContext? _sharedContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly TimeProvider _timeProvider;
    private readonly object _lockoutSync = new();
    private readonly Dictionary<int, LoginLockoutState> _lockoutStates = new();

    [ActivatorUtilitiesConstructor]
    public AuthService(
        IDbContextFactory<AppDbContext> contextFactory,
        IPasswordHasher passwordHasher,
        ICurrentUserSession currentUserSession,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public AuthService(IDbContextFactory<AppDbContext> contextFactory)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _passwordHasher = new Pbkdf2PasswordHasher();
        _timeProvider = TimeProvider.System;
    }

    public AuthService(
        AppDbContext context,
        IPasswordHasher? passwordHasher = null,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null)
    {
        _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
        _passwordHasher = passwordHasher ?? new Pbkdf2PasswordHasher();
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public void ClearLoginLockout(int employeeId)
    {
        lock (_lockoutSync)
        {
            _lockoutStates.Remove(employeeId);
        }
    }

    private static string FormatArabicDuration(TimeSpan duration)
    {
        var totalSeconds = Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds));
        if (totalSeconds < 60)
        {
            return totalSeconds == 1
                ? "ثانية واحدة"
                : totalSeconds == 2
                    ? "ثانيتين"
                    : $"{totalSeconds} ثانية";
        }

        var minutes = totalSeconds / 60;
        var remainingSeconds = totalSeconds % 60;
        string minutePart = minutes == 1
            ? "دقيقة واحدة"
            : minutes == 2
                ? "دقيقتين"
                : minutes <= 10
                    ? $"{minutes} دقائق"
                    : $"{minutes} دقيقة";

        if (remainingSeconds == 0)
        {
            return minutePart;
        }

        return $"{minutePart} و {remainingSeconds} ثانية";
    }

    private static string FormatRemainingAttemptsMessage(int remainingAttempts)
    {
        string attemptsText = remainingAttempts switch
        {
            1 => "محاولة واحدة متبقية",
            2 => "محاولتان متبقيتان",
            _ => $"{remainingAttempts} محاولات متبقية"
        };

        return $"كلمة المرور غير صحيحة. ({attemptsText} قبل الإيقاف المؤقت لمحاولات الدخول).";
    }

    private static string FormatLockoutMessage(TimeSpan remaining)
    {
        return $"تم إيقاف محاولات الدخول مؤقتاً بسبب تكرار كلمة المرور الخاطئة. يرجى الانتظار {FormatArabicDuration(remaining)} ثم المحاولة مرة أخرى.";
    }

    public async Task<IReadOnlyList<LoginEmployeeOption>> GetActiveEmployeesForLoginAsync()
    {
        await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
        return await lease.Context.Employees
            .AsNoTracking()
            .Where(e => e.IsActive)
            .OrderBy(e => e.Name)
            .Select(e => new LoginEmployeeOption
            {
                Id = e.Id,
                Name = e.Name,
                Position = e.Position,
                PerformanceNumber = e.PerformanceNumber,
                Role = e.Role,
                RequiresInitialPasswordSetup = string.IsNullOrEmpty(e.PasswordHash),
                MustChangePassword = e.MustChangePassword
            })
            .ToListAsync();
    }

    public async Task<bool> HasActiveAdminAsync()
    {
        await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
        return await lease.Context.Employees
            .AsNoTracking()
            .AnyAsync(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == AdminGuardLock.AdminRoleUpper);
    }

    public async Task<Employee> CompleteInitialAdminSetupAsync(
        int? existingEmployeeId,
        string? newAdminName,
        string? newAdminPerformanceNumber,
        string? newAdminPosition,
        string password)
    {
        var policy = _passwordHasher.ValidatePasswordPolicy(password);
        if (!policy.IsValid)
        {
            throw new ArgumentException(policy.ErrorMessage ?? "كلمة المرور غير صالحة.", nameof(password));
        }

        var dbLock = await AdminGuardLock.AcquireAsync(_contextFactory, _sharedContext);
        try
        {
            await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                var alreadyHasAdmin = await context.Employees
                    .AsNoTracking()
                    .AnyAsync(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == AdminGuardLock.AdminRoleUpper);

                if (alreadyHasAdmin)
                {
                    throw new InvalidOperationException("يوجد مدير نظام نشط بالفعل. لا يمكن إعادة تشغيل الإعداد الأولي.");
                }

                var passwordHash = _passwordHasher.HashPassword(password);
                Employee adminEntity;
                string mode;
                string? previousRole = null;

                if (existingEmployeeId.HasValue)
                {
                    adminEntity = await context.Employees.FirstOrDefaultAsync(e => e.Id == existingEmployeeId.Value)
                        ?? throw new KeyNotFoundException("الموظف المحدد غير موجود.");

                    if (!adminEntity.IsActive)
                    {
                        throw new InvalidOperationException("لا يمكن ترقية حساب غير نشط ليكون مدير النظام.");
                    }

                    previousRole = adminEntity.Role;
                    adminEntity.Role = EmployeeRoles.Admin;
                    adminEntity.PasswordHash = passwordHash;
                    adminEntity.MustChangePassword = false;
                    mode = "PromotedExisting";
                    await context.SaveChangesAsync();
                }
                else
                {
                    var trimmedName = newAdminName?.Trim() ?? string.Empty;
                    var trimmedPerf = newAdminPerformanceNumber?.Trim() ?? string.Empty;
                    var trimmedPosition = string.IsNullOrWhiteSpace(newAdminPosition) ? "مدير النظام" : newAdminPosition.Trim();

                    if (string.IsNullOrWhiteSpace(trimmedName))
                    {
                        throw new ArgumentException("يرجى إدخال اسم مدير النظام.", nameof(newAdminName));
                    }

                    if (string.IsNullOrWhiteSpace(trimmedPerf))
                    {
                        throw new ArgumentException("يرجى إدخال رقم الأداء لمدير النظام.", nameof(newAdminPerformanceNumber));
                    }

                    var normalizedPerfUpper = trimmedPerf.ToUpper();
                    var perfExists = await context.Employees
                        .AsNoTracking()
                        .AnyAsync(e => e.PerformanceNumber != null && e.PerformanceNumber.ToUpper() == normalizedPerfUpper);

                    if (perfExists)
                    {
                        throw new InvalidOperationException("رقم الأداء مستخدم بالفعل لموظف آخر.");
                    }

                    adminEntity = new Employee
                    {
                        Name = trimmedName,
                        Position = trimmedPosition,
                        PerformanceNumber = trimmedPerf,
                        CreatedDate = DateTime.Now,
                        IsActive = true,
                        Role = EmployeeRoles.Admin,
                        PasswordHash = passwordHash,
                        MustChangePassword = false
                    };

                    context.Employees.Add(adminEntity);
                    mode = "CreatedNew";
                    await context.SaveChangesAsync();
                }

                context.AuditLogs.Add(new AuditLog
                {
                    CaseId = null,
                    ActionType = "InitialAdminSetup",
                    ActionDescription = $"تم إتمام الإعداد الأولي لمدير النظام: {adminEntity.Name}",
                    PerformedById = adminEntity.Id,
                    PerformedBy = null!,
                    PerformedByName = adminEntity.Name,
                    Timestamp = DateTime.Now,
                    OldValues = previousRole != null
                        ? JsonSerializer.Serialize(new { targetEmployeeId = adminEntity.Id, role = previousRole })
                        : null,
                    NewValues = JsonSerializer.Serialize(new
                    {
                        targetEmployeeId = adminEntity.Id,
                        targetEmployeeName = adminEntity.Name,
                        mode,
                        role = EmployeeRoles.Admin,
                        mustChangePassword = false
                    })
                });

                await context.SaveChangesAsync();

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                return CurrentUserSession.CloneSanitized(adminEntity);
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<AuthResult> AuthenticateAsync(int employeeId, string? password)
    {
        await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
        var context = lease.Context;

        var employee = await context.Employees
            .FirstOrDefaultAsync(e => e.Id == employeeId);

        if (employee == null)
        {
            return AuthResult.Failed(AuthStatus.InvalidCredentials, "بيانات تسجيل الدخول غير صحيحة.");
        }

        if (!employee.IsActive)
        {
            return AuthResult.Failed(AuthStatus.InactiveEmployee, "هذا الحساب غير نشط ولا يمكن تسجيل الدخول به.");
        }

        if (string.IsNullOrWhiteSpace(employee.PasswordHash))
        {
            return AuthResult.RequireInitialPasswordSetup(CurrentUserSession.CloneSanitized(employee));
        }

        var nowUtc = _timeProvider.GetUtcNow();
        TimeSpan? activeLockoutRemaining = null;
        lock (_lockoutSync)
        {
            if (_lockoutStates.TryGetValue(employee.Id, out var existingState) &&
                existingState.LockoutUntilUtc.HasValue &&
                existingState.LockoutUntilUtc.Value > nowUtc)
            {
                activeLockoutRemaining = existingState.LockoutUntilUtc.Value - nowUtc;
            }
        }

        if (activeLockoutRemaining.HasValue)
        {
            return AuthResult.LockedOut(
                activeLockoutRemaining.Value,
                FormatLockoutMessage(activeLockoutRemaining.Value));
        }

        if (!_passwordHasher.VerifyPassword(password, employee.PasswordHash))
        {
            int failureCount;
            TimeSpan? appliedLockout = null;
            lock (_lockoutSync)
            {
                if (!_lockoutStates.TryGetValue(employee.Id, out var state))
                {
                    state = new LoginLockoutState();
                    _lockoutStates[employee.Id] = state;
                }

                state.ConsecutiveFailures++;
                failureCount = state.ConsecutiveFailures;

                if (failureCount >= MaxFailedAttemptsBeforeLockout)
                {
                    var tierIndex = Math.Min(
                        failureCount - MaxFailedAttemptsBeforeLockout,
                        ProgressiveLockoutDurations.Length - 1);
                    appliedLockout = ProgressiveLockoutDurations[tierIndex];
                    state.LockoutUntilUtc = _timeProvider.GetUtcNow() + appliedLockout.Value;
                }
                else
                {
                    state.LockoutUntilUtc = null;
                }
            }

            if (appliedLockout.HasValue)
            {
                var lockoutSeconds = Math.Max(1, (int)Math.Ceiling(appliedLockout.Value.TotalSeconds));
                context.AuditLogs.Add(new AuditLog
                {
                    CaseId = null,
                    ActionType = "قفل مؤقت لتسجيل الدخول",
                    ActionDescription = $"تم إيقاف محاولات الدخول مؤقتاً للموظف '{employee.Name}' بعد {failureCount} محاولات فاشلة لمدة {FormatArabicDuration(appliedLockout.Value)}",
                    PerformedById = employee.Id,
                    PerformedBy = null!,
                    PerformedByName = employee.Name,
                    Timestamp = DateTime.Now,
                    OldValues = null,
                    NewValues = JsonSerializer.Serialize(new
                    {
                        targetEmployeeId = employee.Id,
                        targetEmployeeName = employee.Name,
                        FailedAttemptsCount = failureCount,
                        LockoutSeconds = lockoutSeconds,
                        IsLockedOut = true
                    }, ReadableAuditJsonOptions)
                });
                await context.SaveChangesAsync();

                return AuthResult.LockedOut(
                    appliedLockout.Value,
                    FormatLockoutMessage(appliedLockout.Value));
            }

            var remainingAttempts = Math.Max(0, MaxFailedAttemptsBeforeLockout - failureCount);
            context.AuditLogs.Add(new AuditLog
            {
                CaseId = null,
                ActionType = "فشل تسجيل الدخول",
                ActionDescription = $"محاولة تسجيل دخول فاشلة للموظف '{employee.Name}' (المحاولة {failureCount} من {MaxFailedAttemptsBeforeLockout})",
                PerformedById = employee.Id,
                PerformedBy = null!,
                PerformedByName = employee.Name,
                Timestamp = DateTime.Now,
                OldValues = null,
                NewValues = JsonSerializer.Serialize(new
                {
                    targetEmployeeId = employee.Id,
                    targetEmployeeName = employee.Name,
                    FailedAttemptsCount = failureCount,
                    RemainingAttempts = remainingAttempts,
                    IsLockedOut = false
                }, ReadableAuditJsonOptions)
            });
            await context.SaveChangesAsync();

            return AuthResult.Failed(
                AuthStatus.InvalidCredentials,
                FormatRemainingAttemptsMessage(remainingAttempts),
                remainingAttempts);
        }

        // Successful password verification resets consecutive failure counter & lockout
        ClearLoginLockout(employee.Id);

        // Transparently upgrade legacy lower-iteration hashes (e.g., 100k -> 600k OWASP PBKDF2)
        if (_passwordHasher.NeedsRehash(employee.PasswordHash))
        {
            employee.PasswordHash = _passwordHasher.HashPassword(password!);
            await context.SaveChangesAsync();
        }

        var sanitized = CurrentUserSession.CloneSanitized(employee);
        if (employee.MustChangePassword)
        {
            return AuthResult.RequirePasswordChange(sanitized);
        }

        return AuthResult.Succeeded(sanitized);
    }

    public async Task<Employee> SetInitialPasswordAsync(int employeeId, string newPassword)
    {
        var policy = _passwordHasher.ValidatePasswordPolicy(newPassword);
        if (!policy.IsValid)
        {
            throw new ArgumentException(policy.ErrorMessage ?? "كلمة المرور غير صالحة.", nameof(newPassword));
        }

        await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
        var context = lease.Context;

        var employee = await context.Employees.FirstOrDefaultAsync(e => e.Id == employeeId)
            ?? throw new KeyNotFoundException("الموظف المحدد غير موجود.");

        if (!employee.IsActive)
        {
            throw new InvalidOperationException("هذا الحساب غير نشط ولا يمكن تعيين كلمة مرور له.");
        }

        if (!string.IsNullOrWhiteSpace(employee.PasswordHash))
        {
            throw new InvalidOperationException("تم تعيين كلمة مرور لهذا الحساب مسبقاً.");
        }

        employee.PasswordHash = _passwordHasher.HashPassword(newPassword);
        employee.MustChangePassword = false;

        context.AuditLogs.Add(new AuditLog
        {
            CaseId = null,
            ActionType = "PasswordChanged",
            ActionDescription = $"تم تعيين كلمة المرور لأول مرة للموظف: {employee.Name}",
            PerformedById = employee.Id,
            PerformedBy = null!,
            PerformedByName = employee.Name,
            Timestamp = DateTime.Now,
            OldValues = null,
            NewValues = JsonSerializer.Serialize(new
            {
                targetEmployeeId = employee.Id,
                targetEmployeeName = employee.Name,
                flow = "InitialSetup",
                passwordChanged = true,
                mustChangePassword = false
            }, ReadableAuditJsonOptions)
        });

        await context.SaveChangesAsync();
        ClearLoginLockout(employee.Id);
        return CurrentUserSession.CloneSanitized(employee);
    }

    public async Task<Employee> ChangeOwnPasswordAsync(int employeeId, string currentPassword, string newPassword)
    {
        if (_currentUserSession?.CurrentUserId is int loggedInUserId && loggedInUserId != employeeId)
        {
            throw new UnauthorizedAccessException("يمكنك تغيير كلمة المرور الخاصة بحسابك فقط.");
        }

        var policy = _passwordHasher.ValidatePasswordPolicy(newPassword);
        if (!policy.IsValid)
        {
            throw new ArgumentException(policy.ErrorMessage ?? "كلمة المرور الجديدة غير صالحة.", nameof(newPassword));
        }

        await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
        var context = lease.Context;

        var employee = await context.Employees.FirstOrDefaultAsync(e => e.Id == employeeId)
            ?? throw new KeyNotFoundException("الموظف المحدد غير موجود.");

        if (!employee.IsActive)
        {
            throw new InvalidOperationException("هذا الحساب غير نشط ولا يمكن تغيير كلمة المرور الخاصة به.");
        }

        if (string.IsNullOrWhiteSpace(employee.PasswordHash))
        {
            throw new InvalidOperationException("لم يتم تعيين كلمة مرور لهذا الحساب بعد. يرجى إعداد كلمة المرور أولاً.");
        }

        if (!_passwordHasher.VerifyPassword(currentPassword, employee.PasswordHash))
        {
            throw new InvalidOperationException("كلمة المرور الحالية غير صحيحة.");
        }

        var wasForced = employee.MustChangePassword;
        employee.PasswordHash = _passwordHasher.HashPassword(newPassword);
        employee.MustChangePassword = false;

        context.AuditLogs.Add(new AuditLog
        {
            CaseId = null,
            ActionType = "PasswordChanged",
            ActionDescription = wasForced
                ? $"تم تغيير كلمة المرور الإجباري للموظف: {employee.Name}"
                : $"تم تغيير كلمة المرور بواسطة الموظف: {employee.Name}",
            PerformedById = employee.Id,
            PerformedBy = null!,
            PerformedByName = employee.Name,
            Timestamp = DateTime.Now,
            OldValues = JsonSerializer.Serialize(new
            {
                targetEmployeeId = employee.Id,
                mustChangePassword = wasForced
            }, ReadableAuditJsonOptions),
            NewValues = JsonSerializer.Serialize(new
            {
                targetEmployeeId = employee.Id,
                targetEmployeeName = employee.Name,
                flow = wasForced ? "ForcedChange" : "SelfChange",
                passwordChanged = true,
                mustChangePassword = false
            }, ReadableAuditJsonOptions)
        });

        await context.SaveChangesAsync();
        ClearLoginLockout(employee.Id);

        var sanitized = CurrentUserSession.CloneSanitized(employee);
        if (_currentUserSession?.CurrentUserId == employee.Id)
        {
            _currentUserSession.SetCurrentUser(sanitized);
        }

        return sanitized;
    }

    public async Task AdminResetPasswordAsync(int targetEmployeeId, string temporaryPassword)
    {
        _currentUserSession?.EnsureAdmin();

        var policy = _passwordHasher.ValidatePasswordPolicy(temporaryPassword);
        if (!policy.IsValid)
        {
            throw new ArgumentException(policy.ErrorMessage ?? "كلمة المرور المؤقتة غير صالحة.", nameof(temporaryPassword));
        }

        await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
        var context = lease.Context;

        var target = await context.Employees.FirstOrDefaultAsync(e => e.Id == targetEmployeeId)
            ?? throw new KeyNotFoundException("الموظف المحدد غير موجود.");

        target.PasswordHash = _passwordHasher.HashPassword(temporaryPassword);
        target.MustChangePassword = true;

        var actorId = _currentUserSession?.CurrentUserId ?? target.Id;
        var actorName = _currentUserSession?.CurrentUser?.Name ?? target.Name;

        context.AuditLogs.Add(new AuditLog
        {
            CaseId = null,
            ActionType = "PasswordResetByAdmin",
            ActionDescription = $"تم إعادة تعيين كلمة المرور للموظف: {target.Name}",
            PerformedById = actorId,
            PerformedBy = null!,
            PerformedByName = actorName,
            Timestamp = DateTime.Now,
            OldValues = null,
            NewValues = JsonSerializer.Serialize(new
            {
                targetEmployeeId = target.Id,
                targetEmployeeName = target.Name,
                passwordChanged = true,
                mustChangePassword = true
            }, ReadableAuditJsonOptions)
        });

        await context.SaveChangesAsync();
        ClearLoginLockout(target.Id);

        if (_currentUserSession?.CurrentUserId == target.Id)
        {
            _currentUserSession.SetCurrentUser(CurrentUserSession.CloneSanitized(target));
        }
    }

    public async Task<Employee> UpdateEmployeeRoleAsync(int targetEmployeeId, string newRole)
    {
        _currentUserSession?.EnsureAdmin();

        if (!EmployeeRoles.IsValid(newRole))
        {
            throw new ArgumentException("الصلاحية المحددة غير صالحة.", nameof(newRole));
        }

        var normalizedRole = EmployeeRoles.Normalize(newRole);
        Employee sanitized;

        var dbLock = await AdminGuardLock.AcquireAsync(_contextFactory, _sharedContext);
        try
        {
            await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext);
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync()
                : null;

            try
            {
                var target = await context.Employees.FirstOrDefaultAsync(e => e.Id == targetEmployeeId)
                    ?? throw new KeyNotFoundException("الموظف المحدد غير موجود.");

                var oldRole = EmployeeRoles.Normalize(target.Role);

                if (target.IsActive &&
                    EmployeeRoles.IsAdmin(oldRole) &&
                    !EmployeeRoles.IsAdmin(normalizedRole))
                {
                    var activeAdminCount = await context.Employees
                        .AsNoTracking()
                        .CountAsync(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == AdminGuardLock.AdminRoleUpper);

                    if (activeAdminCount <= 1)
                    {
                        throw new InvalidOperationException(LastAdminGuardMessage);
                    }
                }

                if (!string.Equals(oldRole, normalizedRole, StringComparison.Ordinal))
                {
                    target.Role = normalizedRole;

                    var actorId = _currentUserSession?.CurrentUserId ?? target.Id;
                    var actorName = _currentUserSession?.CurrentUser?.Name ?? target.Name;

                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = "EmployeeRoleChanged",
                        ActionDescription = $"تم تغيير صلاحية الموظف '{target.Name}' من '{EmployeeRoles.GetArabicDisplayName(oldRole)}' إلى '{EmployeeRoles.GetArabicDisplayName(normalizedRole)}'",
                        PerformedById = actorId,
                        PerformedBy = null!,
                        PerformedByName = actorName,
                        Timestamp = DateTime.Now,
                        OldValues = JsonSerializer.Serialize(new
                        {
                            targetEmployeeId = target.Id,
                            targetEmployeeName = target.Name,
                            role = oldRole
                        }),
                        NewValues = JsonSerializer.Serialize(new
                        {
                            targetEmployeeId = target.Id,
                            targetEmployeeName = target.Name,
                            role = normalizedRole
                        })
                    });

                    await context.SaveChangesAsync();
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                sanitized = CurrentUserSession.CloneSanitized(target);
            }
            catch
            {
                if (transaction != null)
                {
                    try
                    {
                        await transaction.RollbackAsync();
                    }
                    catch
                    {
                        // Preserve original exception
                    }
                }

                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }

        // Fire SessionChanged only AFTER releasing AdminGuardLock to prevent any re-entrant deadlock
        if (_currentUserSession?.CurrentUserId == sanitized.Id)
        {
            _currentUserSession.SetCurrentUser(sanitized);
        }

        return sanitized;
    }
}
