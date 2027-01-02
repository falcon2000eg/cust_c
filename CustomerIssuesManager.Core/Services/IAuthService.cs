using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public enum AuthStatus
{
    Success,
    RequiresInitialPasswordSetup,
    RequiresPasswordChange,
    InvalidCredentials,
    InactiveEmployee,
    LockedOut
}

public sealed class AuthResult
{
    public AuthStatus Status { get; init; }
    public Employee? Employee { get; init; }
    public string? ErrorMessage { get; init; }
    public TimeSpan? LockoutRemaining { get; init; }
    public int? RemainingAttempts { get; init; }
    public bool IsAuthenticated => Status == AuthStatus.Success;

    public static AuthResult Succeeded(Employee employee) => new()
    {
        Status = AuthStatus.Success,
        Employee = employee
    };

    public static AuthResult RequireInitialPasswordSetup(Employee employee) => new()
    {
        Status = AuthStatus.RequiresInitialPasswordSetup,
        Employee = employee,
        ErrorMessage = "لا توجد كلمة مرور مُعينة لهذا الحساب حالياً. يرجى طلب تعيين كلمة مرور مؤقتة من مدير النظام عبر شاشة «إدارة الموظفين»."
    };

    public static AuthResult RequirePasswordChange(Employee employee) => new()
    {
        Status = AuthStatus.RequiresPasswordChange,
        Employee = employee,
        ErrorMessage = "مطلوب تغيير كلمة المرور قبل المتابعة."
    };

    public static AuthResult Failed(AuthStatus status, string errorMessage, int? remainingAttempts = null) => new()
    {
        Status = status,
        ErrorMessage = errorMessage,
        RemainingAttempts = remainingAttempts
    };

    public static AuthResult LockedOut(TimeSpan remaining, string errorMessage) => new()
    {
        Status = AuthStatus.LockedOut,
        LockoutRemaining = remaining,
        RemainingAttempts = 0,
        ErrorMessage = errorMessage
    };
}

public sealed class LoginEmployeeOption
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string? Position { get; init; }
    public string PerformanceNumber { get; init; } = string.Empty;
    public string Role { get; init; } = EmployeeRoles.Default;
    public bool RequiresInitialPasswordSetup { get; init; }
    public bool MustChangePassword { get; init; }

    public string RoleDisplayName => EmployeeRoles.GetArabicDisplayName(Role);

    public string DisplayLabel => string.IsNullOrWhiteSpace(PerformanceNumber)
        ? Name
        : $"{Name} ({PerformanceNumber})";
}

public interface IAuthService
{
    Task<IReadOnlyList<LoginEmployeeOption>> GetActiveEmployeesForLoginAsync();
    Task<bool> HasActiveAdminAsync();

    Task<Employee> CompleteInitialAdminSetupAsync(
        int? existingEmployeeId,
        string? newAdminName,
        string? newAdminPerformanceNumber,
        string? newAdminPosition,
        string password);

    Task<AuthResult> AuthenticateAsync(int employeeId, string? password);
    Task<Employee> SetInitialPasswordAsync(int employeeId, string newPassword);
    Task<Employee> ChangeOwnPasswordAsync(int employeeId, string currentPassword, string newPassword);
    Task AdminResetPasswordAsync(int targetEmployeeId, string temporaryPassword);
    Task AdminUnlockEmployeeAsync(int targetEmployeeId);
    Task<Employee> UpdateEmployeeRoleAsync(int targetEmployeeId, string newRole);
    void ClearLoginLockout(int employeeId);
}
