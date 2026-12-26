using CustomerIssuesManager.Core.Services;
using System;
using System.Globalization;
using System.Windows.Data;

namespace CustomerIssuesManager.Converters;

public sealed class CaseMonthGroupConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return CaseNumberHelper.GetMonthGroupKey(value as DateTime?);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotSupportedException();
    }
}
