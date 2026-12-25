using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// ثوابت وأدوات مساعدة لصلاحيات الموظفين في النظام
/// </summary>
public static class EmployeeRoles
{
    public const string Employee = "Employee";
    public const string Admin = "Admin";
    public const string Default = Employee;

    public const string EmployeeArabicName = "موظف";
    public const string AdminArabicName = "مدير النظام";

    public static readonly IReadOnlyList<string> All = new[]
    {
        Employee,
        Admin
    };

    public static bool IsValid(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return false;
        }

        var trimmed = role.Trim();
        return string.Equals(trimmed, Employee, StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, Admin, StringComparison.OrdinalIgnoreCase);
    }

    public static string Normalize(string? role)
    {
        if (string.IsNullOrWhiteSpace(role))
        {
            return Default;
        }

        var trimmed = role.Trim();
        if (string.Equals(trimmed, Admin, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, AdminArabicName, StringComparison.Ordinal))
        {
            return Admin;
        }

        return Employee;
    }

    public static bool IsAdmin(string? role)
    {
        return string.Equals(role?.Trim(), Admin, StringComparison.OrdinalIgnoreCase);
    }

    public static string GetArabicDisplayName(string? role)
    {
        return IsAdmin(role) ? AdminArabicName : EmployeeArabicName;
    }
}
