using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;

namespace CustomerIssuesManager.Converters
{
    public class ColorCodeToBrushConverter : IValueConverter
    {
        private const double TargetWhiteContrastRatio = 4.6;
        private static readonly SolidColorBrush FallbackBrush = CreateFrozenBrush(0x47, 0x55, 0x69); // #475569 (7.58:1)
        private static readonly ConcurrentDictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            if (value is string rawCode && !string.IsNullOrWhiteSpace(rawCode))
            {
                var key = rawCode.Trim();
                return BrushCache.GetOrAdd(key, ParseAndEnsureContrast);
            }

            return FallbackBrush;
        }

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            return System.Windows.Data.Binding.DoNothing;
        }

        private static SolidColorBrush ParseAndEnsureContrast(string key)
        {
            try
            {
                var hex = key.StartsWith('#') ? key[1..] : key;
                if (hex.Length == 6)
                {
                    byte r = System.Convert.ToByte(hex.Substring(0, 2), 16);
                    byte g = System.Convert.ToByte(hex.Substring(2, 2), 16);
                    byte b = System.Convert.ToByte(hex.Substring(4, 2), 16);

                    var adjusted = EnsureWhiteTextContrast(r, g, b);
                    return CreateFrozenBrush(adjusted.R, adjusted.G, adjusted.B);
                }
            }
            catch
            {
                // Fall back cleanly if color code is malformed
            }

            return FallbackBrush;
        }

        private static WpfColor EnsureWhiteTextContrast(byte r, byte g, byte b)
        {
            if (ContrastWithWhite(r, g, b) >= TargetWhiteContrastRatio)
            {
                return WpfColor.FromRgb(r, g, b);
            }

            // Binary-search a brightness multiplier to darken proportionally while preserving hue
            double low = 0.0;
            double high = 1.0;
            byte bestR = r;
            byte bestG = g;
            byte bestB = b;

            for (int i = 0; i < 16; i++)
            {
                double mid = (low + high) / 2.0;
                byte mr = (byte)Math.Round(r * mid);
                byte mg = (byte)Math.Round(g * mid);
                byte mb = (byte)Math.Round(b * mid);

                if (ContrastWithWhite(mr, mg, mb) >= TargetWhiteContrastRatio)
                {
                    bestR = mr;
                    bestG = mg;
                    bestB = mb;
                    low = mid;
                }
                else
                {
                    high = mid;
                }
            }

            return WpfColor.FromRgb(bestR, bestG, bestB);
        }

        private static double ContrastWithWhite(byte r, byte g, byte b)
        {
            double lum = 0.2126 * Linearize(r / 255.0)
                       + 0.7152 * Linearize(g / 255.0)
                       + 0.0722 * Linearize(b / 255.0);
            return (1.0 + 0.05) / (lum + 0.05);
        }

        private static double Linearize(double channel)
        {
            return channel <= 0.03928
                ? channel / 12.92
                : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }
    }
}
