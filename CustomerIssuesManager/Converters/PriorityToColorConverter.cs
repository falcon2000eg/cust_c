using CustomerIssuesManager.Core.Models;
using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;

namespace CustomerIssuesManager.Converters
{
    public class PriorityToColorConverter : IValueConverter
    {
        // WCAG AA (>= 5.0:1 with White) unified priority brushes
        private static readonly SolidColorBrush UrgentBrush = CreateFrozenBrush(0xB9, 0x1C, 0x1C); // #B91C1C (6.47:1)
        private static readonly SolidColorBrush MediumBrush = CreateFrozenBrush(0xB4, 0x53, 0x09); // #B45309 (5.02:1)
        private static readonly SolidColorBrush NormalBrush = CreateFrozenBrush(0x0F, 0x76, 0x6E); // #0F766E (5.47:1)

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
                if (color.R == 0xB9 && color.G == 0x1C && color.B == 0x1C)
                    return CasePriorities.Urgent;
                if (color.R == 0x0F && color.G == 0x76 && color.B == 0x6E)
                    return CasePriorities.Normal;
            }

            return CasePriorities.Default;
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
