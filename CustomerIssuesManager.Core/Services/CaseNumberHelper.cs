using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// أدوات تنسيق والبحث والتجميع الشهري لرقم الشكوى الرسمي (YYYY-MM-NNNN).
/// </summary>
public static class CaseNumberHelper
{
    public const int MaxCaseNumberLength = 20;
    public const string InvalidDateGroupKey = "0000-00";
    public const string InvalidDateGroupHeader = "تاريخ غير محدد";

    private static readonly string[] ArabicMonthNames =
    {
        "يناير",
        "فبراير",
        "مارس",
        "أبريل",
        "مايو",
        "يونيو",
        "يوليو",
        "أغسطس",
        "سبتمبر",
        "أكتوبر",
        "نوفمبر",
        "ديسمبر"
    };

    private static readonly string[] MonthFilterOptions = BuildMonthFilterOptions();

    private static string[] BuildMonthFilterOptions()
    {
        var options = new string[13];
        options[0] = CaseFilterHelper.AllSentinel;
        for (int month = 1; month <= 12; month++)
        {
            options[month] = $"{ArabicMonthNames[month - 1]} ({month:D2})";
        }
        return options;
    }

    public static IReadOnlyList<string> GetMonthFilterOptions() => MonthFilterOptions;

    public static string GetArabicMonthName(int month)
    {
        return month >= 1 && month <= 12
            ? ArabicMonthNames[month - 1]
            : string.Empty;
    }

    public static string FormatMonthFilterOption(int month)
    {
        return month >= 1 && month <= 12
            ? MonthFilterOptions[month]
            : CaseFilterHelper.AllSentinel;
    }

    public static bool TryParseMonthFilter(string? monthFilter, out int month)
    {
        month = 0;
        if (string.IsNullOrWhiteSpace(monthFilter))
        {
            return false;
        }

        var trimmed = monthFilter.Trim();
        if (string.Equals(trimmed, CaseFilterHelper.AllSentinel, StringComparison.Ordinal))
        {
            return false;
        }

        for (int m = 1; m <= 12; m++)
        {
            if (string.Equals(trimmed, MonthFilterOptions[m], StringComparison.Ordinal) ||
                string.Equals(trimmed, ArabicMonthNames[m - 1], StringComparison.Ordinal))
            {
                month = m;
                return true;
            }
        }

        var normalizedDigits = NormalizeDigits(trimmed);
        if (int.TryParse(normalizedDigits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) &&
            parsed >= 1 && parsed <= 12)
        {
            month = parsed;
            return true;
        }

        return false;
    }

    public static (int Year, int Month) ResolveYearMonth(DateTime? createdDate, DateTime? fallbackNow = null)
    {
        if (createdDate.HasValue && createdDate.Value.Year > 1900)
        {
            return (createdDate.Value.Year, createdDate.Value.Month);
        }

        var fallback = fallbackNow ?? DateTime.Now;
        return (fallback.Year, fallback.Month);
    }

    public static string Format(int year, int month, int sequence)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{month:D2}-{sequence:D4}");
    }

    public static string FormatPrefix(int year, int month)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{month:D2}-");
    }

    public static string GetMonthGroupKey(DateTime? createdDate)
    {
        if (createdDate.HasValue && createdDate.Value.Year > 1900)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{createdDate.Value.Year:D4}-{createdDate.Value.Month:D2}");
        }

        return InvalidDateGroupKey;
    }

    public static string GetMonthGroupKey(DateTime? receivedDate, DateTime? createdDate)
    {
        if (receivedDate.HasValue && receivedDate.Value.Year > 1900)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{receivedDate.Value.Year:D4}-{receivedDate.Value.Month:D2}");
        }

        return GetMonthGroupKey(createdDate);
    }

    public static string FormatMonthGroupHeader(string? groupKey)
    {
        if (string.IsNullOrWhiteSpace(groupKey) ||
            string.Equals(groupKey, InvalidDateGroupKey, StringComparison.Ordinal))
        {
            return InvalidDateGroupHeader;
        }

        var trimmed = groupKey.Trim();
        var parts = trimmed.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 2 &&
            int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int year) &&
            int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int month) &&
            year > 1900 && month >= 1 && month <= 12)
        {
            return $"{ArabicMonthNames[month - 1]} {year.ToString("D4", CultureInfo.InvariantCulture)}";
        }

        return InvalidDateGroupHeader;
    }

    public static string NormalizeDigits(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var trimmed = input.Trim();
        var sb = new StringBuilder(trimmed.Length);
        foreach (char c in trimmed)
        {
            sb.Append(SubscriberNumberFormatter.TryNormalizeDigit(c, out char asciiDigit) ? asciiDigit : c);
        }
        return sb.ToString();
    }

    public static bool MatchesSearch(string? storedCaseNumber, string? searchTerm)
    {
        if (string.IsNullOrWhiteSpace(storedCaseNumber) || string.IsNullOrWhiteSpace(searchTerm))
        {
            return false;
        }

        var normalizedStored = NormalizeDigits(storedCaseNumber);
        var normalizedQuery = NormalizeDigits(searchTerm);
        if (string.IsNullOrEmpty(normalizedStored) || string.IsNullOrEmpty(normalizedQuery))
        {
            return false;
        }

        // Exact or partial match (e.g., "2026-12-0142", "2026-12", "12-0142", "0142", "142")
        if (normalizedStored.Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Support unpadded sequence/month shorthands (e.g., "2026-12-1", "12-42", "00001")
        var storedParts = normalizedStored.Split('-');
        if (storedParts.Length != 3 ||
            !int.TryParse(storedParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int storedYear) ||
            !int.TryParse(storedParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int storedMonth) ||
            !int.TryParse(storedParts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int storedSeq))
        {
            return false;
        }

        var queryParts = normalizedQuery.Split('-');
        if (queryParts.Length == 3 &&
            int.TryParse(queryParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qYear) &&
            int.TryParse(queryParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qMonth) &&
            int.TryParse(queryParts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qSeq))
        {
            return storedYear == qYear && storedMonth == qMonth && storedSeq == qSeq;
        }

        if (queryParts.Length == 2 &&
            int.TryParse(queryParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qPart1) &&
            int.TryParse(queryParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qPart2))
        {
            // Could be MM-seq (e.g. "12-1") or YYYY-M (e.g. "2026-5")
            if (qPart1 >= 1 && qPart1 <= 12 && storedMonth == qPart1 && storedSeq == qPart2)
            {
                return true;
            }

            if (qPart1 > 1900 && storedYear == qPart1 && storedMonth == qPart2)
            {
                return true;
            }
        }

        if (queryParts.Length == 1 &&
            int.TryParse(queryParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qSeqOnly))
        {
            return storedSeq == qSeqOnly;
        }

        return false;
    }

    public static string GetDisplayNumber(Case? caseItem, string fallback = "—")
    {
        if (caseItem == null)
        {
            return fallback;
        }

        if (!string.IsNullOrWhiteSpace(caseItem.CaseNumber))
        {
            return caseItem.CaseNumber.Trim();
        }

        return caseItem.Id > 0
            ? $"#{caseItem.Id.ToString(CultureInfo.InvariantCulture)}"
            : fallback;
    }
}
