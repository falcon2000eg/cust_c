using CustomerIssuesManager.Core.Models;
using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace CustomerIssuesManager.Converters
{
    public class PriorityToColorConverter : IValueConverter
    {
        private static readonly SolidColorBrush UrgentBrush = CreateFrozenBrush(231, 76, 60);   // #e74c3c
        private static readonly SolidColorBrush MediumBrush = CreateFrozenBrush(243, 156, 18);  // #f39c12
        private static readonly SolidColorBrush NormalBrush = CreateFrozenBrush(22, 160, 133);  // #16a085

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var normalized = CasePriorities.Normalize(value as string);
            return normalized switch
            {
                CasePriorities.Urgent => UrgentBrush,
                CasePriorities.Normal => NormalBrush,
                _ => MediumBrush
            };
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is SolidColorBrush brush)
            {
                var color = brush.Color;
                if (color.R == 231 && color.G == 76 && color.B == 60)
                    return CasePriorities.Urgent;
                if (color.R == 22 && color.G == 160 && color.B == 133)
                    return CasePriorities.Normal;
            }

            return CasePriorities.Default;
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(System.Windows.Media.Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
