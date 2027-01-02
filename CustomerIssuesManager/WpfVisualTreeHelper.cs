using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace CustomerIssuesManager;

/// <summary>
/// مساعد مشترك للبحث عن العنصر الأب في شجرة WPF المرئية والمنطقية بأمان (بما في ذلك العناصر غير المرئية مثل Run/Hyperlink).
/// </summary>
internal static class WpfVisualTreeHelper
{
    public static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
    {
        var current = child;
        while (current != null)
        {
            if (current is T match)
            {
                return match;
            }

            current = current is Visual || current is Visual3D
                ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }
}
