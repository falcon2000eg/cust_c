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

namespace CustomerIssuesManager.Core.Services;

public class AuthService : IAuthService
{
    public const string LastAdminGuardMessage = "لا يمكن تخفيض صلاحية أو إيقاف أو حذف آخر مدير نظام نشط في النظام.";
    public const int MaxFailedAttemptsBeforeLockout = 5;

    private const int LockoutStep1Seconds = 30;
    private const int LockoutStep2Minutes = 1;
    private const int LockoutStep3Minutes = 2;
    private const int LockoutStep4Minutes = 5;
    private const int LockoutStep5Minutes = 15;

    private static readonly TimeSpan[] ProgressiveLockoutDurations =
    {
        TimeSpan.FromSeconds(LockoutStep1Seconds),
        TimeSpan.FromMinutes(LockoutStep2Minutes),
        TimeSpan.FromMinutes(LockoutStep3Minutes),
        TimeSpan.FromMinutes(LockoutStep4Minutes),
        TimeSpan.FromMinutes(LockoutStep5Minutes)
    };

    private static readonly JsonSerializerOptions ReadableAuditJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly AppDbContext? _sharedContext;
    private readonly IPasswordHasher _passwordHasher;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggingService? _loggingService;

    [ActivatorUtilitiesConstructor]
    public AuthService(
        IDbContextFactory<AppDbContext> contextFactory,
        IPasswordHasher passwordHasher,
        ICurrentUserSession currentUserSession,
        TimeProvider? timeProvider = null,
        ILoggingService? loggingService = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _loggingService = loggingService;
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
        TimeProvider? timeProvider = null,
        ILoggingService? loggingService = null)
    {
        _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
        _passwordHasher = passwordHasher ?? new Pbkdf2PasswordHasher();
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _loggingService = loggingService;
    }

    private static DateTime NormalizeUtc(DateTime value)
    {
        return value.Kind switch
        {
            DateTimeKind.Utc => value,
            DateTimeKind.Local => value.ToUniversalTime(),
            _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
        };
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

    public void ClearLoginLockout(int employeeId)
    {
        _currentUserSession?.EnsureAdmin();

        // Offload to ThreadPool so sync-over-async cannot deadlock when called on a UI SynchronizationContext
        Task.Run(() => ClearLoginLockoutInternalAsync(employeeId)).GetAwaiter().GetResult();
    }

    private async Task ClearLoginLockoutInternalAsync(int employeeId)
    {
        var dbLock = await AdminGuardLock.AcquireAsync(_contextFactory, _sharedContext).ConfigureAwait(false);
        try
        {
            await using var lease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext).ConfigureAwait(false);
            var context = lease.Context;

            var startedTransaction = context.Database.CurrentTransaction == null;
            await using var transaction = startedTransaction
                ? await context.Database.BeginTransactionAsync().ConfigureAwait(false)
                : null;

            try
            {
                var employee = await context.Employees.FirstOrDefaultAsync(e => e.Id == employeeId).ConfigureAwait(false);
                if (employee != null && (employee.FailedLoginAttempts != 0 || employee.LockoutEndUtc.HasValue))
                {
                    var previousFailedAttempts = employee.FailedLoginAttempts;
                    var previousLockoutEndUtc = employee.LockoutEndUtc.HasValue
                        ? NormalizeUtc(employee.LockoutEndUtc.Value)
                        : (DateTime?)null;

                    employee.FailedLoginAttempts = 0;
                    employee.LockoutEndUtc = null;

                    var actorId = _currentUserSession?.CurrentUserId ?? employee.Id;
                    var actorName = _currentUserSession?.CurrentUser?.Name ?? employee.Name;

                    context.AuditLogs.Add(new AuditLog
                    {
                        CaseId = null,
                        ActionType = "إلغاء قفل تسجيل الدخول",
                        ActionDescription = $"تم إلغاء قفل تسجيل الدخول للموظف '{employee.Name}' بواسطة مدير النظام",
                        PerformedById = actorId,
                        PerformedBy = null!,
                        PerformedByName = actorName,
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
                        OldValues = JsonSerializer.Serialize(new
                        {
                            targetEmployeeId = employee.Id,
                            targetEmployeeName = employee.Name,
                            FailedAttemptsCount = previousFailedAttempts,
                            LockoutEndUtc = previousLockoutEndUtc
                        }, ReadableAuditJsonOptions),
                        NewValues = JsonSerializer.Serialize(new
                        {
                            targetEmployeeId = employee.Id,
                            targetEmployeeName = employee.Name,
                            FailedAttemptsCount = 0,
                            LockoutEndUtc = (DateTime?)null,
                            UnlockedByAdmin = true
                        }, ReadableAuditJsonOptions)
                    });

                    await context.SaveChangesAsync().ConfigureAwait(false);
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync().ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                await RollbackTransactionSafelyAsync(transaction, ex, nameof(ClearLoginLockout)).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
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
                    adminEntity.FailedLoginAttempts = 0;
                    adminEntity.LockoutEndUtc = null;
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
                        CreatedDate = _timeProvider.GetLocalNow().DateTime,
                        IsActive = true,
                        Role = EmployeeRoles.Admin,
                        PasswordHash = passwordHash,
                        MustChangePassword = false,
                        FailedLoginAttempts = 0,
                        LockoutEndUtc = null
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
                    Timestamp = _timeProvider.GetLocalNow().DateTime,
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
            catch (Exception ex)
            {
                await RollbackTransactionSafelyAsync(transaction, ex, nameof(CompleteInitialAdminSetupAsync));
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
        // Phase 1: Fast read-only pre-check (avoids holding a write transaction during PBKDF2 verification)
        string? snapshotPasswordHash;
        await using (var preLease = await DbContextLease.AcquireAsync(_contextFactory, _sharedContext))
        {
            var preEmployee = await preLease.Context.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == employeeId);

            if (preEmployee == null)
            {
                return AuthResult.Failed(AuthStatus.InvalidCredentials, "بيانات تسجيل الدخول غير صحيحة.");
            }

            if (!preEmployee.IsActive)
            {
                return AuthResult.Failed(AuthStatus.InactiveEmployee, "هذا الحساب غير نشط ولا يمكن تسجيل الدخول به.");
            }

            if (string.IsNullOrWhiteSpace(preEmployee.PasswordHash))
            {
                return AuthResult.RequireInitialPasswordSetup(CurrentUserSession.CloneSanitized(preEmployee));
            }

            var preNowUtc = _timeProvider.GetUtcNow().UtcDateTime;
            if (preEmployee.LockoutEndUtc.HasValue)
            {
                var lockoutEndUtc = NormalizeUtc(preEmployee.LockoutEndUtc.Value);
                if (lockoutEndUtc > preNowUtc)
                {
                    var remaining = lockoutEndUtc - preNowUtc;
                    return AuthResult.LockedOut(remaining, FormatLockoutMessage(remaining));
                }
            }

            snapshotPasswordHash = preEmployee.PasswordHash;
        }

        var passwordValid = _passwordHasher.VerifyPassword(password, snapshotPasswordHash);

        // Phase 2: Serialized transactional state check & persistence in SQLite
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
                var employee = await context.Employees.FirstOrDefaultAsync(e => e.Id == employeeId);
                if (employee == null)
                {
                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }
                    return AuthResult.Failed(AuthStatus.InvalidCredentials, "بيانات تسجيل الدخول غير صحيحة.");
                }

                if (!employee.IsActive)
                {
                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }
                    return AuthResult.Failed(AuthStatus.InactiveEmployee, "هذا الحساب غير نشط ولا يمكن تسجيل الدخول به.");
                }

                if (string.IsNullOrWhiteSpace(employee.PasswordHash))
                {
                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }
                    return AuthResult.RequireInitialPasswordSetup(CurrentUserSession.CloneSanitized(employee));
                }

                var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
                if (employee.LockoutEndUtc.HasValue)
                {
                    var lockoutEndUtc = NormalizeUtc(employee.LockoutEndUtc.Value);
                    if (lockoutEndUtc > nowUtc)
                    {
                        var remaining = lockoutEndUtc - nowUtc;
                        if (transaction != null)
                        {
                            await transaction.CommitAsync();
                        }
                        return AuthResult.LockedOut(remaining, FormatLockoutMessage(remaining));
                    }
                }

                // Re-verify if password hash changed concurrently while Phase 1 verification ran
                if (!string.Equals(employee.PasswordHash, snapshotPasswordHash, StringComparison.Ordinal))
                {
                    passwordValid = _passwordHasher.VerifyPassword(password, employee.PasswordHash);
                }

                if (!passwordValid)
                {
                    var failureCount = Math.Max(0, employee.FailedLoginAttempts) + 1;
                    employee.FailedLoginAttempts = failureCount;

                    TimeSpan? appliedLockout = null;
                    if (failureCount >= MaxFailedAttemptsBeforeLockout)
                    {
                        var tierIndex = Math.Min(
                            failureCount - MaxFailedAttemptsBeforeLockout,
                            ProgressiveLockoutDurations.Length - 1);
                        appliedLockout = ProgressiveLockoutDurations[tierIndex];
                        employee.LockoutEndUtc = DateTime.SpecifyKind(nowUtc.Add(appliedLockout.Value), DateTimeKind.Utc);
                    }
                    else
                    {
                        employee.LockoutEndUtc = null;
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
                            Timestamp = _timeProvider.GetLocalNow().DateTime,
                            OldValues = null,
                            NewValues = JsonSerializer.Serialize(new
                            {
                                targetEmployeeId = employee.Id,
                                targetEmployeeName = employee.Name,
                                FailedAttemptsCount = failureCount,
                                LockoutSeconds = lockoutSeconds,
                                LockoutEndUtc = employee.LockoutEndUtc,
                                IsLockedOut = true
                            }, ReadableAuditJsonOptions)
                        });

                        await context.SaveChangesAsync();
                        if (transaction != null)
                        {
                            await transaction.CommitAsync();
                        }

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
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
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
                    if (transaction != null)
                    {
                        await transaction.CommitAsync();
                    }

                    return AuthResult.Failed(
                        AuthStatus.InvalidCredentials,
                        FormatRemainingAttemptsMessage(remainingAttempts),
                        remainingAttempts);
                }

                // Successful password verification: only write to SQLite if lockout state needs reset or hash needs upgrade
                var needsLockoutReset = employee.FailedLoginAttempts != 0 || employee.LockoutEndUtc.HasValue;
                var needsRehash = _passwordHasher.NeedsRehash(employee.PasswordHash);

                if (needsLockoutReset || needsRehash)
                {
                    if (needsLockoutReset)
                    {
                        employee.FailedLoginAttempts = 0;
                        employee.LockoutEndUtc = null;
                    }

                    if (needsRehash)
                    {
                        employee.PasswordHash = _passwordHasher.HashPassword(password!);
                    }

                    await context.SaveChangesAsync();
                }

                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                var sanitized = CurrentUserSession.CloneSanitized(employee);
                if (employee.MustChangePassword)
                {
                    return AuthResult.RequirePasswordChange(sanitized);
                }

                return AuthResult.Succeeded(sanitized);
            }
            catch (Exception ex)
            {
                await RollbackTransactionSafelyAsync(transaction, ex, nameof(AuthenticateAsync));
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    public async Task<Employee> SetInitialPasswordAsync(int employeeId, string newPassword)
    {
        var policy = _passwordHasher.ValidatePasswordPolicy(newPassword);
        if (!policy.IsValid)
        {
            throw new ArgumentException(policy.ErrorMessage ?? "كلمة المرور غير صالحة.", nameof(newPassword));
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
                employee.FailedLoginAttempts = 0;
                employee.LockoutEndUtc = null;

                context.AuditLogs.Add(new AuditLog
                {
                    CaseId = null,
                    ActionType = "PasswordChanged",
                    ActionDescription = $"تم تعيين كلمة المرور لأول مرة للموظف: {employee.Name}",
                    PerformedById = employee.Id,
                    PerformedBy = null!,
                    PerformedByName = employee.Name,
                    Timestamp = _timeProvider.GetLocalNow().DateTime,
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
                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                return CurrentUserSession.CloneSanitized(employee);
            }
            catch (Exception ex)
            {
                await RollbackTransactionSafelyAsync(transaction, ex, nameof(SetInitialPasswordAsync));
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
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
                employee.FailedLoginAttempts = 0;
                employee.LockoutEndUtc = null;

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
                    Timestamp = _timeProvider.GetLocalNow().DateTime,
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
                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                sanitized = CurrentUserSession.CloneSanitized(employee);
            }
            catch (Exception ex)
            {
                await RollbackTransactionSafelyAsync(transaction, ex, nameof(ChangeOwnPasswordAsync));
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }

        if (_currentUserSession?.CurrentUserId == sanitized.Id)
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

        Employee? updatedSessionTarget = null;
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

                var hadLockoutState = target.FailedLoginAttempts > 0 || target.LockoutEndUtc.HasValue;
                target.PasswordHash = _passwordHasher.HashPassword(temporaryPassword);
                target.MustChangePassword = true;
                target.FailedLoginAttempts = 0;
                target.LockoutEndUtc = null;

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
                    Timestamp = _timeProvider.GetLocalNow().DateTime,
                    OldValues = null,
                    NewValues = JsonSerializer.Serialize(new
                    {
                        targetEmployeeId = target.Id,
                        targetEmployeeName = target.Name,
                        passwordChanged = true,
                        mustChangePassword = true,
                        lockoutCleared = hadLockoutState
                    }, ReadableAuditJsonOptions)
                });

                await context.SaveChangesAsync();
                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }

                if (_currentUserSession?.CurrentUserId == target.Id)
                {
                    updatedSessionTarget = CurrentUserSession.CloneSanitized(target);
                }
            }
            catch (Exception ex)
            {
                await RollbackTransactionSafelyAsync(transaction, ex, nameof(AdminResetPasswordAsync));
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }

        if (updatedSessionTarget != null)
        {
            _currentUserSession?.SetCurrentUser(updatedSessionTarget);
        }
    }

    public async Task AdminUnlockEmployeeAsync(int targetEmployeeId)
    {
        _currentUserSession?.EnsureAdmin();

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

                var previousFailedAttempts = target.FailedLoginAttempts;
                var previousLockoutEndUtc = target.LockoutEndUtc.HasValue
                    ? NormalizeUtc(target.LockoutEndUtc.Value)
                    : (DateTime?)null;

                target.FailedLoginAttempts = 0;
                target.LockoutEndUtc = null;

                var actorId = _currentUserSession?.CurrentUserId ?? target.Id;
                var actorName = _currentUserSession?.CurrentUser?.Name ?? target.Name;

                context.AuditLogs.Add(new AuditLog
                {
                    CaseId = null,
                    ActionType = "إلغاء قفل تسجيل الدخول",
                    ActionDescription = $"تم إلغاء قفل تسجيل الدخول للموظف '{target.Name}' بواسطة مدير النظام",
                    PerformedById = actorId,
                    PerformedBy = null!,
                    PerformedByName = actorName,
                    Timestamp = _timeProvider.GetLocalNow().DateTime,
                    OldValues = JsonSerializer.Serialize(new
                    {
                        targetEmployeeId = target.Id,
                        targetEmployeeName = target.Name,
                        FailedAttemptsCount = previousFailedAttempts,
                        LockoutEndUtc = previousLockoutEndUtc
                    }, ReadableAuditJsonOptions),
                    NewValues = JsonSerializer.Serialize(new
                    {
                        targetEmployeeId = target.Id,
                        targetEmployeeName = target.Name,
                        FailedAttemptsCount = 0,
                        LockoutEndUtc = (DateTime?)null,
                        UnlockedByAdmin = true
                    }, ReadableAuditJsonOptions)
                });

                await context.SaveChangesAsync();
                if (transaction != null)
                {
                    await transaction.CommitAsync();
                }
            }
            catch (Exception ex)
            {
                await RollbackTransactionSafelyAsync(transaction, ex, nameof(AdminUnlockEmployeeAsync));
                throw;
            }
        }
        finally
        {
            dbLock.Release();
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
                        Timestamp = _timeProvider.GetLocalNow().DateTime,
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
            catch (Exception ex)
            {
                await RollbackTransactionSafelyAsync(transaction, ex, nameof(UpdateEmployeeRoleAsync));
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
