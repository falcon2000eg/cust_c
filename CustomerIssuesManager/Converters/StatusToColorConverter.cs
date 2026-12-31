using CustomerIssuesManager.Core.Models;
using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;

namespace CustomerIssuesManager.Converters
{
    public class StatusToColorConverter : IValueConverter
    {
        // WCAG AA (>= 5.0:1 with White) unified status brushes
        private static readonly SolidColorBrush NewBrush = CreateFrozenBrush(0x1D, 0x4E, 0xD8);        // #1D4ED8 (6.70:1)
        private static readonly SolidColorBrush InProgressBrush = CreateFrozenBrush(0xB4, 0x53, 0x09); // #B45309 (5.02:1)
        private static readonly SolidColorBrush SolvedBrush = CreateFrozenBrush(0x15, 0x80, 0x3D);     // #15803D (5.02:1)
        private static readonly SolidColorBrush ClosedBrush = CreateFrozenBrush(0x47, 0x55, 0x69);     // #475569 (7.58:1)

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string status)
            {
                return status switch
                {
                    CaseStatuses.New => NewBrush,
                    CaseStatuses.InProgress => InProgressBrush,
                    CaseStatuses.Solved => SolvedBrush,
                    CaseStatuses.Closed => ClosedBrush,
                    _ => ClosedBrush
                };
            }

            return ClosedBrush;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is SolidColorBrush brush)
            {
                var color = brush.Color;

                if (color.R == 0x1D && color.G == 0x4E && color.B == 0xD8)
                    return CaseStatuses.New;
                if (color.R == 0xB4 && color.G == 0x53 && color.B == 0x09)
                    return CaseStatuses.InProgress;
                if (color.R == 0x15 && color.G == 0x80 && color.B == 0x3D)
                    return CaseStatuses.Solved;
                if (color.R == 0x47 && color.G == 0x55 && color.B == 0x69)
                    return CaseStatuses.Closed;
            }

            return CaseStatuses.Closed;
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
