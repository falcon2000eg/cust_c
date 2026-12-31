using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomerIssuesManager;

/// <summary>
/// عنصر اختيار الموظف المسؤول في قوائم WPF، يفصل اسم العرض (مثل إضافة "غير نشط")
/// عن الاسم الفعلي للموظف ومعرّفه القابل للقيمة الفارغة.
/// </summary>
public sealed class EmployeePickerOption
{
    public const string UnassignedLabel = CaseFilterHelper.UnassignedSentinel;

    public int? Id { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string ActualName { get; init; } = string.Empty;
    public bool IsActive { get; init; } = true;

    public override string ToString() => DisplayName;

    public static List<EmployeePickerOption> BuildOptions(
        IEnumerable<Employee>? activeEmployees,
        int? currentAssignedId = null,
        Employee? currentAssignedEmployee = null,
        IEnumerable<Employee>? allEmployees = null)
    {
        var options = new List<EmployeePickerOption>
        {
            new()
            {
                Id = null,
                DisplayName = UnassignedLabel,
                ActualName = string.Empty,
                IsActive = true
            }
        };

        var activeList = (activeEmployees ?? Enumerable.Empty<Employee>())
            .Where(e => e != null && e.IsActive)
            .OrderBy(e => e.Name, StringComparer.CurrentCulture)
            .ToList();

        foreach (var employee in activeList)
        {
            options.Add(new EmployeePickerOption
            {
                Id = employee.Id,
                DisplayName = employee.Name,
                ActualName = employee.Name,
                IsActive = true
            });
        }

        if (currentAssignedId.HasValue && options.All(o => o.Id != currentAssignedId.Value))
        {
            var inactiveEmployee = currentAssignedEmployee
                ?? allEmployees?.FirstOrDefault(e => e.Id == currentAssignedId.Value);

            var actualName = !string.IsNullOrWhiteSpace(inactiveEmployee?.Name)
                ? inactiveEmployee.Name.Trim()
                : $"موظف #{currentAssignedId.Value}";

            options.Add(new EmployeePickerOption
            {
                Id = currentAssignedId.Value,
                DisplayName = $"{actualName} (غير نشط)",
                ActualName = actualName,
                IsActive = false
            });
        }

        return options;
    }

    public static List<EmployeePickerOption> BuildAuthorOptions(
        IEnumerable<Employee>? activeEmployees,
        int? existingAuthorId = null,
        Employee? existingAuthor = null,
        IEnumerable<Employee>? allEmployees = null)
    {
        var options = new List<EmployeePickerOption>();

        var activeList = (activeEmployees ?? Enumerable.Empty<Employee>())
            .Where(e => e != null && e.IsActive)
            .OrderBy(e => e.Name, StringComparer.CurrentCulture)
            .ToList();

        foreach (var employee in activeList)
        {
            options.Add(new EmployeePickerOption
            {
                Id = employee.Id,
                DisplayName = employee.Name,
                ActualName = employee.Name,
                IsActive = true
            });
        }

        if (existingAuthorId.HasValue &&
            existingAuthorId.Value > 0 &&
            options.All(o => o.Id != existingAuthorId.Value))
        {
            var inactiveEmployee = existingAuthor
                ?? allEmployees?.FirstOrDefault(e => e.Id == existingAuthorId.Value);

            var actualName = !string.IsNullOrWhiteSpace(inactiveEmployee?.Name)
                ? inactiveEmployee.Name.Trim()
                : $"موظف #{existingAuthorId.Value}";

            options.Add(new EmployeePickerOption
            {
                Id = existingAuthorId.Value,
                DisplayName = $"{actualName} (غير نشط)",
                ActualName = actualName,
                IsActive = false
            });
        }

        return options;
    }

    public static List<string> BuildFilterOptions(
        IEnumerable<Employee>? activeEmployees,
        IEnumerable<Case>? loadedCases = null)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        if (activeEmployees != null)
        {
            foreach (var employee in activeEmployees)
            {
                if (employee != null && employee.IsActive && !string.IsNullOrWhiteSpace(employee.Name))
                {
                    names.Add(employee.Name.Trim());
                }
            }
        }

        if (loadedCases != null)
        {
            foreach (var caseItem in loadedCases)
            {
                var assignedName = caseItem?.ResponsibleEmployee?.Name?.Trim();
                if (!string.IsNullOrWhiteSpace(assignedName))
                {
                    names.Add(assignedName);
                }
            }
        }

        var result = new List<string>
        {
            CaseFilterHelper.AllSentinel,
            CaseFilterHelper.UnassignedSentinel
        };

        result.AddRange(names.OrderBy(n => n, StringComparer.CurrentCulture));
        return result;
    }

    public static List<string> BuildFilterOptions(
        IEnumerable<Employee>? activeEmployees,
        IEnumerable<CaseListItem>? loadedItems)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);

        if (activeEmployees != null)
        {
            foreach (var employee in activeEmployees)
            {
                if (employee != null && employee.IsActive && !string.IsNullOrWhiteSpace(employee.Name))
                {
                    names.Add(employee.Name.Trim());
                }
            }
        }

        if (loadedItems != null)
        {
            foreach (var item in loadedItems)
            {
                var assignedName = item?.ResponsibleEmployeeName?.Trim();
                if (!string.IsNullOrWhiteSpace(assignedName))
                {
                    names.Add(assignedName);
                }
            }
        }

        var result = new List<string>
        {
            CaseFilterHelper.AllSentinel,
            CaseFilterHelper.UnassignedSentinel
        };

        result.AddRange(names.OrderBy(n => n, StringComparer.CurrentCulture));
        return result;
    }
}
