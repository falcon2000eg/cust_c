using CustomerIssuesManager.Core.Services;
using System;
using System.Globalization;
using System.Windows.Data;

namespace CustomerIssuesManager.Converters;

public sealed class CaseMonthGroupHeaderConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return CaseNumberHelper.FormatMonthGroupHeader(value?.ToString());
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
