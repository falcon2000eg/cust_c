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

    public static bool MatchesPhonePreNormalized(string? storedPhone, string normalizedPhoneQuery)
    {
        if (string.IsNullOrWhiteSpace(storedPhone) || string.IsNullOrEmpty(normalizedPhoneQuery))
        {
            return false;
        }

        return NormalizePhoneForSearch(storedPhone)
            .Contains(normalizedPhoneQuery, StringComparison.Ordinal);
    }

    public sealed class CompiledSearchContext
    {
        public string TrimmedSearch { get; }
        public string NormalizedSearch { get; }
        public string NormalizedPhone { get; }
        public string StrippedSubscriber { get; }
        public string NormalizedMeterToken { get; }
        public bool HasSearch { get; }
        public string? EffectiveSearchType { get; }
        public bool FullTextActive { get; }
        public bool HasYear { get; }
        public int TargetYear { get; }
        public bool HasMonth { get; }
        public int TargetMonth { get; }
        public string? TrimmedStatus { get; }
        public bool HasStatus { get; }
        public string? TrimmedCategory { get; }
        public bool HasCategory { get; }
        public string? TrimmedPriority { get; }
        public bool HasPriority { get; }
        public string? TrimmedResponsible { get; }
        public bool HasResponsible { get; }
        public bool FilterUnassignedResponsible { get; }
        public string? AgingFilter { get; }
        public bool HasAging { get; }
        public DateTime ReferenceToday { get; }

        public CompiledSearchContext(
            string? searchText,
            string? searchType,
            string? yearFilter,
            string? statusFilter,
            string? categoryFilter,
            string? priorityFilter,
            string? responsibleEmployeeFilter,
            string? monthFilter,
            string? agingFilter,
            bool includeFullText,
            DateTime? referenceToday)
        {
            TrimmedSearch = searchText?.Trim() ?? string.Empty;
            HasSearch = !string.IsNullOrEmpty(TrimmedSearch);
            NormalizedSearch = HasSearch ? ArabicTextNormalizer.Normalize(TrimmedSearch) : string.Empty;
            NormalizedPhone = HasSearch ? NormalizePhoneForSearch(TrimmedSearch) : string.Empty;
            StrippedSubscriber = HasSearch ? SubscriberNumberFormatter.StripSlashes(TrimmedSearch) : string.Empty;
            NormalizedMeterToken = HasSearch ? SearchNormalizationHelper.BuildNormalizedMeterToken(TrimmedSearch) : string.Empty;
            EffectiveSearchType = string.Equals(searchType, FullTextSearchType, StringComparison.Ordinal)
                ? FullTextSearchType
                : searchType;
            FullTextActive = includeFullText || string.Equals(EffectiveSearchType, FullTextSearchType, StringComparison.Ordinal);

            var trimmedYear = yearFilter?.Trim();
            HasYear = IsSpecificFilter(trimmedYear) && int.TryParse(trimmedYear, out int parsedYear);
            TargetYear = HasYear ? int.Parse(trimmedYear!) : 0;

            HasMonth = CaseNumberHelper.TryParseMonthFilter(monthFilter, out int parsedMonth);
            TargetMonth = parsedMonth;

            TrimmedStatus = statusFilter?.Trim();
            HasStatus = IsSpecificFilter(TrimmedStatus);

            TrimmedCategory = categoryFilter?.Trim();
            HasCategory = IsSpecificFilter(TrimmedCategory);

            TrimmedPriority = priorityFilter?.Trim();
            HasPriority = IsSpecificFilter(TrimmedPriority);

            TrimmedResponsible = responsibleEmployeeFilter?.Trim();
            HasResponsible = IsSpecificFilter(TrimmedResponsible);
            FilterUnassignedResponsible = HasResponsible && string.Equals(TrimmedResponsible, UnassignedSentinel, StringComparison.Ordinal);

            AgingFilter = agingFilter;
            HasAging = CaseAgingHelper.IsSpecificAgingFilter(agingFilter);
            ReferenceToday = (referenceToday ?? DateTime.Today).Date;
        }
    }

    public static CompiledSearchContext CompileFilter(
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
        DateTime? referenceToday = null) =>
        new(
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
            referenceToday);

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

        var compiled = CompileFilter(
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
            referenceToday);

        return MatchesCompiledFilter(caseItem, compiled);
    }

    public static bool MatchesCompiledFilter(Case? caseItem, CompiledSearchContext ctx)
    {
        if (caseItem == null)
        {
            return false;
        }

        // Evaluate cheap structured predicates FIRST to short-circuit before any text normalization
        if (ctx.HasStatus && !string.Equals(caseItem.Status, ctx.TrimmedStatus, StringComparison.Ordinal))
        {
            return false;
        }

        var normalizedPriority = CasePriorities.Normalize(caseItem.Priority);
        if (ctx.HasPriority && !string.Equals(normalizedPriority, ctx.TrimmedPriority, StringComparison.Ordinal))
        {
            return false;
        }

        if (ctx.HasCategory && !string.Equals(caseItem.Category?.CategoryName, ctx.TrimmedCategory, StringComparison.Ordinal))
        {
            return false;
        }

        var responsibleName = caseItem.ResponsibleEmployee?.Name?.Trim() ?? string.Empty;
        if (ctx.HasResponsible)
        {
            if (ctx.FilterUnassignedResponsible)
            {
                if (caseItem.ResponsibleEmployeeId.HasValue || !string.IsNullOrEmpty(responsibleName))
                {
                    return false;
                }
            }
            else if (!string.Equals(responsibleName, ctx.TrimmedResponsible, StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (ctx.HasYear || ctx.HasMonth)
        {
            var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(caseItem);
            if (ctx.HasYear && (!effectiveDate.HasValue || effectiveDate.Value.Year != ctx.TargetYear))
            {
                return false;
            }

            if (ctx.HasMonth && (!effectiveDate.HasValue || effectiveDate.Value.Month != ctx.TargetMonth))
            {
                return false;
            }
        }

        if (ctx.HasAging && !CaseAgingHelper.MatchesAgingFilter(caseItem, ctx.AgingFilter, ctx.ReferenceToday))
        {
            return false;
        }

        if (!ctx.HasSearch)
        {
            return true;
        }

        return MatchesSearchFields(
            caseItem.CaseNumber,
            caseItem.CustomerName,
            caseItem.Title,
            caseItem.SubscriberNumber,
            caseItem.Phone,
            caseItem.MeterNumber,
            caseItem.Category?.CategoryName,
            caseItem.Status,
            normalizedPriority,
            responsibleName,
            caseItem.ProblemDescription,
            caseItem.ActionsTaken,
            caseItem.Address,
            caseItem.NormalizedSearchText,
            ctx);
    }

    public static bool MatchesCompiledFilter(CaseListItem? item, CompiledSearchContext ctx)
    {
        if (item == null)
        {
            return false;
        }

        if (ctx.HasStatus && !string.Equals(item.Status, ctx.TrimmedStatus, StringComparison.Ordinal))
        {
            return false;
        }

        var normalizedPriority = CasePriorities.Normalize(item.Priority);
        if (ctx.HasPriority && !string.Equals(normalizedPriority, ctx.TrimmedPriority, StringComparison.Ordinal))
        {
            return false;
        }

        if (ctx.HasCategory && !string.Equals(item.CategoryName, ctx.TrimmedCategory, StringComparison.Ordinal))
        {
            return false;
        }

        var responsibleName = item.ResponsibleEmployeeName?.Trim() ?? string.Empty;
        if (ctx.HasResponsible)
        {
            if (ctx.FilterUnassignedResponsible)
            {
                if (item.ResponsibleEmployeeId.HasValue || !string.IsNullOrEmpty(responsibleName))
                {
                    return false;
                }
            }
            else if (!string.Equals(responsibleName, ctx.TrimmedResponsible, StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (ctx.HasYear || ctx.HasMonth)
        {
            var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(item.ReceivedDate, item.CreatedDate);
            if (ctx.HasYear && (!effectiveDate.HasValue || effectiveDate.Value.Year != ctx.TargetYear))
            {
                return false;
            }

            if (ctx.HasMonth && (!effectiveDate.HasValue || effectiveDate.Value.Month != ctx.TargetMonth))
            {
                return false;
            }
        }

        if (ctx.HasAging)
        {
            var effDate = CaseAgingHelper.GetEffectiveCaseDate(item.ReceivedDate, item.CreatedDate);
            var bucket = CaseStatuses.IsTerminal(item.Status) || !effDate.HasValue
                ? null
                : CaseAgingHelper.ClassifyEffectiveDate(effDate.Value, ctx.ReferenceToday);
            if (!string.Equals(bucket, ctx.AgingFilter?.Trim(), StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (!ctx.HasSearch)
        {
            return true;
        }

        return MatchesSearchFields(
            item.CaseNumber,
            item.CustomerName,
            item.Title,
            item.SubscriberNumber,
            item.Phone,
            item.MeterNumber,
            item.CategoryName,
            item.Status,
            normalizedPriority,
            responsibleName,
            item.ProblemDescription,
            actionsTaken: null,
            item.Address,
            item.NormalizedSearchText,
            ctx);
    }

    private static bool MatchesSearchFields(
        string? caseNumber,
        string? customerName,
        string? title,
        string? subscriberNumber,
        string? phone,
        string? meterNumber,
        string? categoryName,
        string? status,
        string normalizedPriority,
        string responsibleName,
        string? problemDescription,
        string? actionsTaken,
        string? address,
        string? normalizedSearchBlob,
        CompiledSearchContext ctx)
    {
        var trimmedSearch = ctx.TrimmedSearch;
        var normSearch = ctx.NormalizedSearch;

        switch (ctx.EffectiveSearchType)
        {
            case "رقم الشكوى":
                return CaseNumberHelper.MatchesSearch(caseNumber, trimmedSearch);
            case "اسم العميل":
                return ArabicTextNormalizer.ContainsPreNormalized(customerName, normSearch);
            case "موضوع الشكوى":
            case "عنوان القضية":
                return ArabicTextNormalizer.ContainsPreNormalized(title, normSearch);
            case "رقم المشترك":
                return SubscriberNumberFormatter.MatchesSearch(subscriberNumber, trimmedSearch);
            case PhoneSearchType:
                return MatchesPhonePreNormalized(phone, ctx.NormalizedPhone);
            case "رقم العداد":
                return SearchNormalizationHelper.MatchesMeterNumberPreNormalized(meterNumber, normSearch, ctx.NormalizedMeterToken);
            case "التصنيف":
            case "تصنيف الشكوى":
            case "تصنيف المشكلة":
                return ArabicTextNormalizer.ContainsPreNormalized(categoryName, normSearch);
            case "حالة الشكوى":
            case "حالة المشكلة":
                return ArabicTextNormalizer.ContainsPreNormalized(status, normSearch);
            case "الأولوية":
                return ArabicTextNormalizer.ContainsPreNormalized(normalizedPriority, normSearch);
            case "الموظف المسؤول":
                return ArabicTextNormalizer.ContainsPreNormalized(responsibleName, normSearch);
            default:
                // Fast path when FullText is active and pre-normalized blob is populated:
                // 1 single Ordinal substring check covers CaseNumber, CustomerName, Title, SubscriberNumber,
                // Phone, MeterNumber, Address, ProblemDescription, and ActionsTaken with zero allocations!
                if (ctx.FullTextActive && !string.IsNullOrEmpty(normalizedSearchBlob))
                {
                    if (!string.IsNullOrEmpty(normSearch) &&
                        normalizedSearchBlob.Contains(normSearch, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    if (!string.IsNullOrEmpty(ctx.NormalizedMeterToken) &&
                        normalizedSearchBlob.Contains(ctx.NormalizedMeterToken, StringComparison.Ordinal))
                    {
                        return true;
                    }

                    return CaseNumberHelper.MatchesSearch(caseNumber, trimmedSearch) ||
                           SubscriberNumberFormatter.MatchesSearch(subscriberNumber, trimmedSearch) ||
                           MatchesPhonePreNormalized(phone, ctx.NormalizedPhone) ||
                           SearchNormalizationHelper.MatchesMeterNumberPreNormalized(meterNumber, normSearch, ctx.NormalizedMeterToken) ||
                           ArabicTextNormalizer.ContainsPreNormalized(categoryName, normSearch) ||
                           ArabicTextNormalizer.ContainsPreNormalized(status, normSearch) ||
                           ArabicTextNormalizer.ContainsPreNormalized(normalizedPriority, normSearch) ||
                           ArabicTextNormalizer.ContainsPreNormalized(responsibleName, normSearch);
                }

                return CaseNumberHelper.MatchesSearch(caseNumber, trimmedSearch) ||
                       ArabicTextNormalizer.ContainsPreNormalized(customerName, normSearch) ||
                       ArabicTextNormalizer.ContainsPreNormalized(title, normSearch) ||
                       SubscriberNumberFormatter.MatchesSearch(subscriberNumber, trimmedSearch) ||
                       MatchesPhonePreNormalized(phone, ctx.NormalizedPhone) ||
                       SearchNormalizationHelper.MatchesMeterNumberPreNormalized(meterNumber, normSearch, ctx.NormalizedMeterToken) ||
                       ArabicTextNormalizer.ContainsPreNormalized(categoryName, normSearch) ||
                       ArabicTextNormalizer.ContainsPreNormalized(status, normSearch) ||
                       ArabicTextNormalizer.ContainsPreNormalized(normalizedPriority, normSearch) ||
                       ArabicTextNormalizer.ContainsPreNormalized(responsibleName, normSearch) ||
                       (ctx.FullTextActive &&
                        (ArabicTextNormalizer.ContainsPreNormalized(problemDescription, normSearch) ||
                         ArabicTextNormalizer.ContainsPreNormalized(actionsTaken, normSearch) ||
                         ArabicTextNormalizer.ContainsPreNormalized(address, normSearch)));
        }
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

        var compiled = CompileFilter(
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
            referenceToday);

        return cases.Where(c => MatchesCompiledFilter(c, compiled)).ToList();
    }

    public static List<CaseListItem> FilterCaseListItems(
        IEnumerable<CaseListItem> items,
        CompiledSearchContext compiled)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(compiled);
        return items.Where(i => MatchesCompiledFilter(i, compiled)).ToList();
    }

    private static bool IsSpecificFilter(string? filterValue)
    {
        var trimmed = filterValue?.Trim();
        return !string.IsNullOrEmpty(trimmed) &&
               !string.Equals(trimmed, AllSentinel, StringComparison.Ordinal);
    }
}
