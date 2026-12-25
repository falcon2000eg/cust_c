using CustomerIssuesManager.Core.Services;
using System;
using System.Globalization;
using System.Windows.Data;

namespace CustomerIssuesManager.Converters
{
    public class SafeDateDisplayConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            DateTime? dateValue = value switch
            {
                DateTime dt => dt,
                _ => null
            };

            string mode = parameter?.ToString()?.Trim() ?? "Date";
            return mode.Equals("DateTime", StringComparison.OrdinalIgnoreCase)
                ? DateDisplayFormatter.FormatDateTime(dateValue)
                : mode.Equals("DateTimeSeconds", StringComparison.OrdinalIgnoreCase)
                    ? DateDisplayFormatter.FormatDateTimeWithSeconds(dateValue)
                    : DateDisplayFormatter.FormatDate(dateValue);
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return System.Windows.Data.Binding.DoNothing;
        }
    }
}
