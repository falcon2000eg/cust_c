using System;
using System.Globalization;

namespace CustomerIssuesManager.Core.Services
{
    /// <summary>
    /// Culture-invariant UI date/time display formatter that prevents DateTime.MinValue / year 0001 artifacts.
    /// </summary>
    public static class DateDisplayFormatter
    {
        public const string DateFormat = "yyyy/MM/dd";
        public const string DateTimeFormat = "yyyy/MM/dd HH:mm";
        public const string DateTimeWithSecondsFormat = "yyyy/MM/dd HH:mm:ss";

        public static bool IsValidDisplayDate(DateTime value)
        {
            return value != DateTime.MinValue && value.Year > 1;
        }

        public static bool IsValidDisplayDate(DateTime? value)
        {
            return value.HasValue && IsValidDisplayDate(value.Value);
        }

        public static string FormatDate(DateTime value, string emptyFallback = "")
        {
            return IsValidDisplayDate(value)
                ? value.ToString(DateFormat, CultureInfo.InvariantCulture)
                : emptyFallback;
        }

        public static string FormatDate(DateTime? value, string emptyFallback = "")
        {
            return IsValidDisplayDate(value)
                ? value!.Value.ToString(DateFormat, CultureInfo.InvariantCulture)
                : emptyFallback;
        }

        public static string FormatDateTime(DateTime value, string emptyFallback = "")
        {
            return IsValidDisplayDate(value)
                ? value.ToString(DateTimeFormat, CultureInfo.InvariantCulture)
                : emptyFallback;
        }

        public static string FormatDateTime(DateTime? value, string emptyFallback = "")
        {
            return IsValidDisplayDate(value)
                ? value!.Value.ToString(DateTimeFormat, CultureInfo.InvariantCulture)
                : emptyFallback;
        }

        public static string FormatDateTimeWithSeconds(DateTime value, string emptyFallback = "")
        {
            return IsValidDisplayDate(value)
                ? value.ToString(DateTimeWithSecondsFormat, CultureInfo.InvariantCulture)
                : emptyFallback;
        }

        public static string FormatDateTimeWithSeconds(DateTime? value, string emptyFallback = "")
        {
            return IsValidDisplayDate(value)
                ? value!.Value.ToString(DateTimeWithSecondsFormat, CultureInfo.InvariantCulture)
                : emptyFallback;
        }

        private static readonly string[] UiDateInputFormats =
        {
            "yyyy/MM/dd",
            "yyyy/M/d",
            "yyyy-MM-dd",
            "yyyy-M-d"
        };

        /// <summary>
        /// Parses a user-entered UI date strictly in canonical Gregorian year-first formats
        /// (<c>yyyy/MM/dd</c>, <c>yyyy/M/d</c>, <c>yyyy-MM-dd</c>, <c>yyyy-M-d</c>) using
        /// <see cref="CultureInfo.InvariantCulture"/> so day/month are never swapped under
        /// <c>en-US</c> or <c>ar-SA</c> regional cultures. Supports Arabic-Indic/Persian digits.
        /// </summary>
        public static bool TryParseDisplayDate(string? input, out DateTime parsedDate)
        {
            parsedDate = default;
            if (string.IsNullOrWhiteSpace(input))
            {
                return false;
            }

            var trimmed = input.Trim();
            Span<char> buffer = trimmed.Length <= 64 ? stackalloc char[trimmed.Length] : new char[trimmed.Length];
            for (int i = 0; i < trimmed.Length; i++)
            {
                char ch = trimmed[i];
                if (SubscriberNumberFormatter.TryNormalizeDigit(ch, out char asciiDigit))
                {
                    buffer[i] = asciiDigit;
                }
                else
                {
                    buffer[i] = ch;
                }
            }

            var normalized = new string(buffer);
            if (DateTime.TryParseExact(
                    normalized,
                    UiDateInputFormats,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var result) &&
                IsValidDisplayDate(result))
            {
                parsedDate = result.Date;
                return true;
            }

            return false;
        }
    }
}
