using System;
using System.Windows;

namespace CustomerIssuesManager;

internal static class WindowBoundsHelper
{
    /// <summary>
    /// Clamps window MinWidth/MinHeight and Width/Height to fit comfortably within
    /// the current screen's WorkArea (accounting for taskbar and DPI scaling) and
    /// centers the window within WorkArea bounds.
    /// </summary>
    public static void ClampToWorkArea(Window window, double margin = 24)
    {
        if (window == null)
        {
            return;
        }

        var workArea = SystemParameters.WorkArea;
        if (workArea.Width <= 0 || workArea.Height <= 0)
        {
            return;
        }

        double maxWidth = Math.Max(320, workArea.Width - margin);
        double maxHeight = Math.Max(280, workArea.Height - margin);

        if (window.MinWidth > maxWidth)
        {
            window.MinWidth = maxWidth;
        }

        if (window.MinHeight > maxHeight)
        {
            window.MinHeight = maxHeight;
        }

        if (window.WindowState == WindowState.Maximized)
        {
            return;
        }

        double currentWidth = double.IsNaN(window.Width) ? window.ActualWidth : window.Width;
        double currentHeight = double.IsNaN(window.Height) ? window.ActualHeight : window.Height;

        if (currentWidth > maxWidth)
        {
            window.Width = maxWidth;
            currentWidth = maxWidth;
        }

        if (currentHeight > maxHeight)
        {
            window.Height = maxHeight;
            currentHeight = maxHeight;
        }

        if (currentWidth > 0 && currentHeight > 0)
        {
            double targetLeft = workArea.Left + Math.Max(0, (workArea.Width - currentWidth) / 2);
            double targetTop = workArea.Top + Math.Max(0, (workArea.Height - currentHeight) / 2);

            window.Left = Math.Max(workArea.Left, Math.Min(targetLeft, workArea.Right - currentWidth));
            window.Top = Math.Max(workArea.Top, Math.Min(targetTop, workArea.Bottom - currentHeight));
        }
    }
}
