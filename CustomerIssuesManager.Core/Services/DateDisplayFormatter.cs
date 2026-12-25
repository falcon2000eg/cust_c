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
    }
}
