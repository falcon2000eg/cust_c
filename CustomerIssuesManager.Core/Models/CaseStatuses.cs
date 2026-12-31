using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// مصدر الحقيقة الموحّد لقيم حالة سير العمل المخزنة في قاعدة البيانات.
/// يُحظر تغيير القيم النصية المخزنة لضمان التوافق التام مع قواعد البيانات القائمة.
/// </summary>
public static class CaseStatuses
{
    public const string New = "جديدة";
    public const string InProgress = "قيد التنفيذ";
    public const string Solved = "تم حلها";
    public const string Closed = "مغلقة";
    public const string Default = New;

    public static IReadOnlyList<string> All { get; } = new[]
    {
        New,
        InProgress,
        Solved,
        Closed
    };

    public static bool IsNew(string? status) =>
        string.Equals(status?.Trim(), New, StringComparison.Ordinal);

    public static bool IsInProgress(string? status) =>
        string.Equals(status?.Trim(), InProgress, StringComparison.Ordinal);

    public static bool IsSolved(string? status) =>
        string.Equals(status?.Trim(), Solved, StringComparison.Ordinal);

    public static bool IsClosed(string? status) =>
        string.Equals(status?.Trim(), Closed, StringComparison.Ordinal);

    public static bool IsTerminal(string? status) =>
        IsSolved(status) || IsClosed(status);

    public static bool IsActive(string? status) =>
        !IsTerminal(status);

    public static string NormalizeOrDefault(string? status)
    {
        var trimmed = status?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? Default : trimmed;
    }
}
