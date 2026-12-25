using CustomerIssuesManager.Core.Models;
using System;

namespace CustomerIssuesManager.Core.Services;

public interface ICurrentUserSession
{
    Employee? CurrentUser { get; }
    int? CurrentUserId { get; }
    string? CurrentUserRole { get; }
    bool IsAuthenticated { get; }
    bool IsAdmin { get; }

    event EventHandler? SessionChanged;

    void SetCurrentUser(Employee employee);
    void Clear();
    void EnsureAdmin();
}
