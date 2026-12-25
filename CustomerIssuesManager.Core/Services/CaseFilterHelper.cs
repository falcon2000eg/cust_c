using System;
using System.Collections.Generic;
using System.Linq;
using CustomerIssuesManager.Core.Models;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// منطق الفلترة الموحد لقائمة المشاكل (البحث السريع، نوع البحث، السنة، الحالة، التصنيف، الأولوية، الموظف المسؤول).
/// </summary>
public static class CaseFilterHelper
{
    public const string AllSentinel = "الكل";
    public const string UnassignedSentinel = "غير محدد";

    public static bool HasActiveFilter(
        string? searchText,
        string? yearFilter,
        string? statusFilter,
        string? categoryFilter,
        string? priorityFilter = null,
        string? responsibleEmployeeFilter = null)
    {
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            return true;
        }

        return IsSpecificFilter(yearFilter) ||
               IsSpecificFilter(statusFilter) ||
               IsSpecificFilter(categoryFilter) ||
               IsSpecificFilter(priorityFilter) ||
               IsSpecificFilter(responsibleEmployeeFilter);
    }

    public static bool MatchesFilter(
        Case? caseItem,
        string? searchText,
        string? searchType,
        string? yearFilter,
        string? statusFilter,
        string? categoryFilter,
        string? priorityFilter = null,
        string? responsibleEmployeeFilter = null)
    {
        if (caseItem == null)
        {
            return false;
        }

        var normalizedPriority = CasePriorities.Normalize(caseItem.Priority);
        var responsibleName = caseItem.ResponsibleEmployee?.Name?.Trim() ?? string.Empty;

        var trimmedSearch = searchText?.Trim();
        bool matchesSearch = string.IsNullOrEmpty(trimmedSearch);
        if (!matchesSearch)
        {
            var customerName = caseItem.CustomerName ?? string.Empty;
            var caseTitle = caseItem.Title ?? string.Empty;
            var categoryName = caseItem.Category?.CategoryName ?? string.Empty;
            var status = caseItem.Status ?? string.Empty;

            matchesSearch = searchType switch
            {
                "اسم العميل" => customerName.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase),
                "عنوان القضية" => caseTitle.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase),
                "رقم المشترك" => SubscriberNumberFormatter.MatchesSearch(caseItem.SubscriberNumber, trimmedSearch),
                "التصنيف" => categoryName.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase),
                "حالة المشكلة" => status.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase),
                "الأولوية" => normalizedPriority.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase),
                "الموظف المسؤول" => responsibleName.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase),
                _ => customerName.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase) ||
                     caseTitle.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase) ||
                     SubscriberNumberFormatter.MatchesSearch(caseItem.SubscriberNumber, trimmedSearch) ||
                     categoryName.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase) ||
                     status.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase) ||
                     normalizedPriority.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase) ||
                     responsibleName.Contains(trimmedSearch!, StringComparison.OrdinalIgnoreCase)
            };
        }

        var trimmedYear = yearFilter?.Trim();
        bool matchesYear = !IsSpecificFilter(trimmedYear) ||
                           (caseItem.CreatedDate.HasValue &&
                            caseItem.CreatedDate.Value != DateTime.MinValue &&
                            caseItem.CreatedDate.Value.Year.ToString() == trimmedYear);

        var trimmedStatus = statusFilter?.Trim();
        bool matchesStatus = !IsSpecificFilter(trimmedStatus) ||
                             string.Equals(caseItem.Status, trimmedStatus, StringComparison.Ordinal);

        var trimmedCategory = categoryFilter?.Trim();
        bool matchesCategory = !IsSpecificFilter(trimmedCategory) ||
                               string.Equals(caseItem.Category?.CategoryName, trimmedCategory, StringComparison.Ordinal);

        var trimmedPriority = priorityFilter?.Trim();
        bool matchesPriority = !IsSpecificFilter(trimmedPriority) ||
                               string.Equals(normalizedPriority, trimmedPriority, StringComparison.Ordinal);

        var trimmedResponsible = responsibleEmployeeFilter?.Trim();
        bool matchesResponsible;
        if (!IsSpecificFilter(trimmedResponsible))
        {
            matchesResponsible = true;
        }
        else if (string.Equals(trimmedResponsible, UnassignedSentinel, StringComparison.Ordinal))
        {
            matchesResponsible = !caseItem.ResponsibleEmployeeId.HasValue &&
                                 string.IsNullOrEmpty(responsibleName);
        }
        else
        {
            matchesResponsible = string.Equals(responsibleName, trimmedResponsible, StringComparison.Ordinal);
        }

        return matchesSearch && matchesYear && matchesStatus && matchesCategory && matchesPriority && matchesResponsible;
    }

    public static List<Case> FilterCases(
        IEnumerable<Case> cases,
        string? searchText,
        string? searchType,
        string? yearFilter,
        string? statusFilter,
        string? categoryFilter,
        string? priorityFilter = null,
        string? responsibleEmployeeFilter = null)
    {
        ArgumentNullException.ThrowIfNull(cases);

        return cases
            .Where(c => MatchesFilter(c, searchText, searchType, yearFilter, statusFilter, categoryFilter, priorityFilter, responsibleEmployeeFilter))
            .ToList();
    }

    private static bool IsSpecificFilter(string? filterValue)
    {
        var trimmed = filterValue?.Trim();
        return !string.IsNullOrEmpty(trimmed) &&
               !string.Equals(trimmed, AllSentinel, StringComparison.Ordinal);
    }
}
