using CustomerIssuesManager.Core.Services;
using System;
using System.Globalization;
using System.Windows.Data;

namespace CustomerIssuesManager.Converters
{
    public class SubscriberNumberDisplayConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return SubscriberNumberFormatter.FormatForDisplay(value as string);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            return value as string ?? string.Empty;
        }
    }
}
