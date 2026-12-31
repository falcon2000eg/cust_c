using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using CustomerIssuesManager.Core.Models;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// منطق الفلترة الموحد لقائمة المشاكل (البحث السريع، البحث الشامل، رقم الهاتف، نوع البحث، السنة، الشهر، الحالة، التصنيف، الأولوية، الموظف المسؤول، عمر الحالة).
/// </summary>
public static class CaseFilterHelper
{
    public const string AllSentinel = "الكل";
    public const string UnassignedSentinel = "غير محدد";
    public const string FullTextSearchType = "بحث شامل";
    public const string PhoneSearchType = "رقم الهاتف";

    public static bool HasActiveFilter(
        string? searchText,
        string? yearFilter,
        string? statusFilter,
        string? categoryFilter,
        string? priorityFilter = null,
        string? responsibleEmployeeFilter = null,
        string? monthFilter = null,
        string? agingFilter = null)
    {
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            return true;
        }

        return IsSpecificFilter(yearFilter) ||
               IsSpecificFilter(monthFilter) ||
               IsSpecificFilter(statusFilter) ||
               IsSpecificFilter(categoryFilter) ||
               IsSpecificFilter(priorityFilter) ||
               IsSpecificFilter(responsibleEmployeeFilter) ||
               CaseAgingHelper.IsSpecificAgingFilter(agingFilter);
    }

    public static string NormalizePhoneForSearch(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c is ' ' or '-' or '/' or '(' or ')' or '+' or '.' or '\t' or '\r' or '\n')
            {
                continue;
            }

            if (SubscriberNumberFormatter.TryNormalizeDigit(c, out char asciiDigit))
            {
                sb.Append(asciiDigit);
            }
            else
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    public static bool MatchesPhone(string? storedPhone, string? searchTerm)
    {
        if (string.IsNullOrWhiteSpace(storedPhone) || string.IsNullOrWhiteSpace(searchTerm))
        {
            return false;
        }

        var normalizedQuery = NormalizePhoneForSearch(searchTerm);
        if (string.IsNullOrEmpty(normalizedQuery))
        {
            return false;
        }

        return NormalizePhoneForSearch(storedPhone)
            .Contains(normalizedQuery, StringComparison.Ordinal);
    }

    public static bool MatchesFilter(
        Case? caseItem,
        string? searchText,
        string? searchType,
        string? yearFilter,
        string? statusFilter,
        string? categoryFilter,
        string? priorityFilter = null,
        string? responsibleEmployeeFilter = null,
        string? monthFilter = null,
        string? agingFilter = null,
        bool includeFullText = false,
        DateTime? referenceToday = null)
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
            var effectiveSearchType = string.Equals(searchType, FullTextSearchType, StringComparison.Ordinal)
                ? FullTextSearchType
                : searchType;
            bool fullTextActive = includeFullText || string.Equals(effectiveSearchType, FullTextSearchType, StringComparison.Ordinal);

            matchesSearch = effectiveSearchType switch
            {
                "رقم الشكوى" => CaseNumberHelper.MatchesSearch(caseItem.CaseNumber, trimmedSearch),
                "اسم العميل" => ArabicTextNormalizer.ContainsNormalized(customerName, trimmedSearch),
                "موضوع الشكوى" or "عنوان القضية" => ArabicTextNormalizer.ContainsNormalized(caseTitle, trimmedSearch),
                "رقم المشترك" => SubscriberNumberFormatter.MatchesSearch(caseItem.SubscriberNumber, trimmedSearch),
                PhoneSearchType => MatchesPhone(caseItem.Phone, trimmedSearch),
                "التصنيف" => ArabicTextNormalizer.ContainsNormalized(categoryName, trimmedSearch),
                "حالة الشكوى" or "حالة المشكلة" => ArabicTextNormalizer.ContainsNormalized(status, trimmedSearch),
                "الأولوية" => ArabicTextNormalizer.ContainsNormalized(normalizedPriority, trimmedSearch),
                "الموظف المسؤول" => ArabicTextNormalizer.ContainsNormalized(responsibleName, trimmedSearch),
                _ => CaseNumberHelper.MatchesSearch(caseItem.CaseNumber, trimmedSearch) ||
                     ArabicTextNormalizer.ContainsNormalized(customerName, trimmedSearch) ||
                     ArabicTextNormalizer.ContainsNormalized(caseTitle, trimmedSearch) ||
                     SubscriberNumberFormatter.MatchesSearch(caseItem.SubscriberNumber, trimmedSearch) ||
                     MatchesPhone(caseItem.Phone, trimmedSearch) ||
                     ArabicTextNormalizer.ContainsNormalized(categoryName, trimmedSearch) ||
                     ArabicTextNormalizer.ContainsNormalized(status, trimmedSearch) ||
                     ArabicTextNormalizer.ContainsNormalized(normalizedPriority, trimmedSearch) ||
                     ArabicTextNormalizer.ContainsNormalized(responsibleName, trimmedSearch) ||
                     (fullTextActive &&
                      (ArabicTextNormalizer.ContainsNormalized(caseItem.ProblemDescription, trimmedSearch) ||
                       ArabicTextNormalizer.ContainsNormalized(caseItem.ActionsTaken, trimmedSearch) ||
                       ArabicTextNormalizer.ContainsNormalized(caseItem.Address, trimmedSearch)))
            };
        }

        var trimmedYear = yearFilter?.Trim();
        var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(caseItem);
        bool matchesYear = !IsSpecificFilter(trimmedYear) ||
                           (effectiveDate.HasValue &&
                            effectiveDate.Value.Year.ToString() == trimmedYear);

        bool matchesMonth = !CaseNumberHelper.TryParseMonthFilter(monthFilter, out int targetMonth) ||
                            (effectiveDate.HasValue &&
                             effectiveDate.Value.Month == targetMonth);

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

        bool matchesAging = CaseAgingHelper.MatchesAgingFilter(caseItem, agingFilter, referenceToday);

        return matchesSearch && matchesYear && matchesMonth && matchesStatus && matchesCategory && matchesPriority && matchesResponsible && matchesAging;
    }

    public static List<Case> FilterCases(
        IEnumerable<Case> cases,
        string? searchText,
        string? searchType,
        string? yearFilter,
        string? statusFilter,
        string? categoryFilter,
        string? priorityFilter = null,
        string? responsibleEmployeeFilter = null,
        string? monthFilter = null,
        string? agingFilter = null,
        bool includeFullText = false,
        DateTime? referenceToday = null)
    {
        ArgumentNullException.ThrowIfNull(cases);

        return cases
            .Where(c => MatchesFilter(
                c,
                searchText,
                searchType,
                yearFilter,
                statusFilter,
                categoryFilter,
                priorityFilter,
                responsibleEmployeeFilter,
                monthFilter,
                agingFilter,
                includeFullText,
                referenceToday))
            .ToList();
    }

    private static bool IsSpecificFilter(string? filterValue)
    {
        var trimmed = filterValue?.Trim();
        return !string.IsNullOrEmpty(trimmed) &&
               !string.Equals(trimmed, AllSentinel, StringComparison.Ordinal);
    }
}
