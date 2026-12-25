using CustomerIssuesManager.Core.Models;
using System;

namespace CustomerIssuesManager.Core.Services;

public sealed class CurrentUserSession : ICurrentUserSession
{
    public const string AdminOnlyErrorMessage = "هذه العملية متاحة لمدير النظام فقط.";

    private readonly object _sync = new();
    private Employee? _currentUser;

    public event EventHandler? SessionChanged;

    public Employee? CurrentUser
    {
        get
        {
            lock (_sync)
            {
                return _currentUser == null ? null : CloneSanitized(_currentUser);
            }
        }
    }

    public int? CurrentUserId
    {
        get
        {
            lock (_sync)
            {
                return _currentUser?.Id;
            }
        }
    }

    public string? CurrentUserRole
    {
        get
        {
            lock (_sync)
            {
                return _currentUser?.Role;
            }
        }
    }

    public bool IsAuthenticated
    {
        get
        {
            lock (_sync)
            {
                return _currentUser != null && _currentUser.IsActive;
            }
        }
    }

    public bool IsAdmin
    {
        get
        {
            lock (_sync)
            {
                return _currentUser != null
                    && _currentUser.IsActive
                    && EmployeeRoles.IsAdmin(_currentUser.Role);
            }
        }
    }

    public void SetCurrentUser(Employee employee)
    {
        if (employee == null)
        {
            throw new ArgumentNullException(nameof(employee));
        }

        lock (_sync)
        {
            _currentUser = CloneSanitized(employee);
        }

        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        lock (_sync)
        {
            _currentUser = null;
        }

        SessionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void EnsureAdmin()
    {
        if (!IsAdmin)
        {
            throw new UnauthorizedAccessException(AdminOnlyErrorMessage);
        }
    }

    internal static Employee CloneSanitized(Employee source)
    {
        return new Employee
        {
            Id = source.Id,
            Name = source.Name,
            Position = source.Position,
            PerformanceNumber = source.PerformanceNumber,
            CreatedDate = source.CreatedDate,
            IsActive = source.IsActive,
            Role = EmployeeRoles.Normalize(source.Role),
            MustChangePassword = source.MustChangePassword,
            PasswordHash = null
        };
    }
}
