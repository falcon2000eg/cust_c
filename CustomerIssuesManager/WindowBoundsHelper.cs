using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace CustomerIssuesManager;

internal static class WindowBoundsHelper
{
    private const uint MonitorDefaultToPrimary = 1;
    private const uint MonitorDefaultToNearest = 2;
    private const int MdtEffectiveDpi = 0;

    private sealed class WindowBoundsTracker
    {
        public WindowState LastState;
        public double Margin;
        public bool IsClamping;
        public EventHandler? StateChangedHandler;
        public DpiChangedEventHandler? DpiChangedHandler;
        public RoutedEventHandler? LoadedHandler;
        public EventHandler? ClosedHandler;
    }

    private static readonly ConditionalWeakTable<Window, WindowBoundsTracker> TrackedWindows = new();

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hMonitor, int dpiType, out uint dpiX, out uint dpiY);

    /// <summary>
    /// Clamps window MinWidth/MinHeight, MaxWidth/MaxHeight (for SizeToContent windows),
    /// and restore Width/Height to fit comfortably within the target monitor's work area
    /// (PerMonitorV2 multi-monitor aware), preserving CenterOwner placement on the owner's monitor
    /// and guarding Maximized -> Normal restore-down and DPI transitions.
    /// </summary>
    public static void ClampToWorkArea(Window window, double margin = 24)
    {
        if (window == null)
        {
            return;
        }

        EnsureWindowTracked(window, margin);
        ClampToWorkAreaCore(window, margin, recenter: true, preferWindowSource: false);
    }

    private static void EnsureWindowTracked(Window window, double margin)
    {
        if (TrackedWindows.TryGetValue(window, out var existingTracker))
        {
            existingTracker.Margin = margin;
            existingTracker.LastState = window.WindowState;
            return;
        }

        var tracker = new WindowBoundsTracker
        {
            LastState = window.WindowState,
            Margin = margin
        };

        tracker.StateChangedHandler = (_, _) =>
        {
            var previousState = tracker.LastState;
            var currentState = window.WindowState;
            tracker.LastState = currentState;

            if (previousState == WindowState.Maximized && currentState == WindowState.Normal)
            {
                ClampRestoredBounds(window, tracker);
                window.Dispatcher.BeginInvoke(
                    DispatcherPriority.Loaded,
                    () => ClampRestoredBounds(window, tracker));
            }
        };

        tracker.DpiChangedHandler = (_, _) =>
        {
            window.Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                () => ClampRestoredBounds(window, tracker));
        };

        tracker.LoadedHandler = (_, _) =>
        {
            tracker.LastState = window.WindowState;
            ClampToWorkAreaCore(window, tracker.Margin, recenter: true, preferWindowSource: window.Owner == null);
        };

        tracker.ClosedHandler = (_, _) =>
        {
            if (tracker.StateChangedHandler != null)
            {
                window.StateChanged -= tracker.StateChangedHandler;
            }
            if (tracker.DpiChangedHandler != null)
            {
                window.DpiChanged -= tracker.DpiChangedHandler;
            }
            if (tracker.LoadedHandler != null)
            {
                window.Loaded -= tracker.LoadedHandler;
            }
            if (tracker.ClosedHandler != null)
            {
                window.Closed -= tracker.ClosedHandler;
            }
            TrackedWindows.Remove(window);
        };

        window.StateChanged += tracker.StateChangedHandler;
        window.DpiChanged += tracker.DpiChangedHandler;
        window.Loaded += tracker.LoadedHandler;
        window.Closed += tracker.ClosedHandler;
        TrackedWindows.Add(window, tracker);
    }

    private static void ClampRestoredBounds(Window window, WindowBoundsTracker tracker)
    {
        if (tracker.IsClamping || !window.IsLoaded || window.WindowState == WindowState.Minimized)
        {
            return;
        }

        tracker.IsClamping = true;
        try
        {
            ClampToWorkAreaCore(window, tracker.Margin, recenter: false, preferWindowSource: true);
        }
        finally
        {
            tracker.IsClamping = false;
        }
    }

    private static void ClampToWorkAreaCore(Window window, double margin, bool recenter, bool preferWindowSource)
    {
        if (!TryGetTargetWorkAreaDip(window, preferWindowSource, out var workArea) ||
            workArea.Width <= 0 || workArea.Height <= 0)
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

        if (window.SizeToContent != SizeToContent.Manual)
        {
            double clampedMaxWidth = double.IsInfinity(window.MaxWidth) || double.IsNaN(window.MaxWidth)
                ? maxWidth
                : Math.Min(window.MaxWidth, maxWidth);
            double clampedMaxHeight = double.IsInfinity(window.MaxHeight) || double.IsNaN(window.MaxHeight)
                ? maxHeight
                : Math.Min(window.MaxHeight, maxHeight);

            window.MaxWidth = Math.Max(window.MinWidth, clampedMaxWidth);
            window.MaxHeight = Math.Max(window.MinHeight, clampedMaxHeight);
        }

        // Safely clamp restore Width/Height even when Maximized so un-maximizing stays on-screen
        if (!double.IsNaN(window.Width) && window.Width > maxWidth)
        {
            window.Width = maxWidth;
        }

        if (!double.IsNaN(window.Height) && window.Height > maxHeight)
        {
            window.Height = maxHeight;
        }

        if (window.WindowState == WindowState.Maximized || window.WindowState == WindowState.Minimized)
        {
            return;
        }

        double currentWidth = !double.IsNaN(window.Width) && window.Width > 0
            ? window.Width
            : window.ActualWidth;
        double currentHeight = !double.IsNaN(window.Height) && window.Height > 0
            ? window.Height
            : window.ActualHeight;

        if (currentWidth > maxWidth)
        {
            if (window.SizeToContent == SizeToContent.Manual || window.SizeToContent == SizeToContent.Height)
            {
                window.Width = maxWidth;
            }
            currentWidth = maxWidth;
        }

        if (currentHeight > maxHeight)
        {
            if (window.SizeToContent == SizeToContent.Manual || window.SizeToContent == SizeToContent.Width)
            {
                window.Height = maxHeight;
            }
            currentHeight = maxHeight;
        }

        if (currentWidth <= 0 || currentHeight <= 0)
        {
            return;
        }

        double targetLeft;
        double targetTop;

        if (!recenter && !double.IsNaN(window.Left) && !double.IsNaN(window.Top))
        {
            // Keep restored window near its normal position, clamping strictly inside work area
            targetLeft = window.Left;
            targetTop = window.Top;
        }
        else if (window.WindowStartupLocation == WindowStartupLocation.CenterOwner && window.Owner != null)
        {
            var owner = window.Owner;
            if (owner.WindowState == WindowState.Maximized)
            {
                targetLeft = workArea.Left + (workArea.Width - currentWidth) / 2.0;
                targetTop = workArea.Top + (workArea.Height - currentHeight) / 2.0;
            }
            else
            {
                double ownerWidth = owner.ActualWidth > 0
                    ? owner.ActualWidth
                    : (!double.IsNaN(owner.Width) && owner.Width > 0 ? owner.Width : workArea.Width);
                double ownerHeight = owner.ActualHeight > 0
                    ? owner.ActualHeight
                    : (!double.IsNaN(owner.Height) && owner.Height > 0 ? owner.Height : workArea.Height);

                targetLeft = owner.Left + (ownerWidth - currentWidth) / 2.0;
                targetTop = owner.Top + (ownerHeight - currentHeight) / 2.0;
            }
        }
        else
        {
            targetLeft = workArea.Left + Math.Max(0, (workArea.Width - currentWidth) / 2.0);
            targetTop = workArea.Top + Math.Max(0, (workArea.Height - currentHeight) / 2.0);
        }

        double maxLeft = Math.Max(workArea.Left, workArea.Right - currentWidth);
        double maxTop = Math.Max(workArea.Top, workArea.Bottom - currentHeight);

        window.Left = Math.Max(workArea.Left, Math.Min(targetLeft, maxLeft));
        window.Top = Math.Max(workArea.Top, Math.Min(targetTop, maxTop));
    }

    private static bool TryGetTargetWorkAreaDip(Window window, bool preferWindowSource, out Rect workArea)
    {
        workArea = Rect.Empty;

        IntPtr hMonitor = ResolveTargetMonitor(window, preferWindowSource);
        if (hMonitor == IntPtr.Zero)
        {
            return false;
        }

        var monitorInfo = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(hMonitor, ref monitorInfo))
        {
            return false;
        }

        var rcWork = monitorInfo.rcWork;
        int physicalWidth = rcWork.Right - rcWork.Left;
        int physicalHeight = rcWork.Bottom - rcWork.Top;
        if (physicalWidth <= 0 || physicalHeight <= 0)
        {
            return false;
        }

        // Compute accurate target monitor DIP dimensions using the target monitor's effective DPI
        var referenceVisual = preferWindowSource ? (Visual)window : (window.Owner ?? (Visual)window);
        var (targetScaleX, targetScaleY) = GetMonitorDpiScale(hMonitor, referenceVisual);
        double workWidth = physicalWidth / targetScaleX;
        double workHeight = physicalHeight / targetScaleY;

        // Convert physical rcWork origin into WPF's virtual-screen DIP coordinates using
        // PresentationSource.TransformFromDevice (avoiding mixed-DPI origin distortion)
        PresentationSource? source = preferWindowSource
            ? PresentationSource.FromVisual(window) ?? (window.Owner != null ? PresentationSource.FromVisual(window.Owner) : null)
            : (window.Owner != null ? PresentationSource.FromVisual(window.Owner) : null) ?? PresentationSource.FromVisual(window);

        Point workOriginDip;
        if (source?.CompositionTarget != null)
        {
            workOriginDip = source.CompositionTarget.TransformFromDevice.Transform(
                new Point(rcWork.Left, rcWork.Top));
        }
        else
        {
            var visualDpi = VisualTreeHelper.GetDpi(referenceVisual);
            double fallbackScaleX = visualDpi.DpiScaleX > 0 ? visualDpi.DpiScaleX : targetScaleX;
            double fallbackScaleY = visualDpi.DpiScaleY > 0 ? visualDpi.DpiScaleY : targetScaleY;
            workOriginDip = new Point(rcWork.Left / fallbackScaleX, rcWork.Top / fallbackScaleY);
        }

        workArea = new Rect(workOriginDip.X, workOriginDip.Y, workWidth, workHeight);
        return true;
    }

    private static IntPtr ResolveTargetMonitor(Window window, bool preferWindowSource)
    {
        if (preferWindowSource)
        {
            IntPtr ownHwnd = new WindowInteropHelper(window).Handle;
            if (ownHwnd != IntPtr.Zero)
            {
                IntPtr ownMonitor = MonitorFromWindow(ownHwnd, MonitorDefaultToNearest);
                if (ownMonitor != IntPtr.Zero)
                {
                    return ownMonitor;
                }
            }
        }

        if (window.Owner != null)
        {
            IntPtr ownerHwnd = new WindowInteropHelper(window.Owner).Handle;
            if (ownerHwnd != IntPtr.Zero)
            {
                IntPtr ownerMonitor = MonitorFromWindow(ownerHwnd, MonitorDefaultToNearest);
                if (ownerMonitor != IntPtr.Zero)
                {
                    return ownerMonitor;
                }
            }
        }

        IntPtr windowHwnd = new WindowInteropHelper(window).Handle;
        if (windowHwnd != IntPtr.Zero)
        {
            IntPtr windowMonitor = MonitorFromWindow(windowHwnd, MonitorDefaultToNearest);
            if (windowMonitor != IntPtr.Zero)
            {
                return windowMonitor;
            }
        }

        if (GetCursorPos(out var cursorPt))
        {
            IntPtr cursorMonitor = MonitorFromPoint(cursorPt, MonitorDefaultToNearest);
            if (cursorMonitor != IntPtr.Zero)
            {
                return cursorMonitor;
            }
        }

        return MonitorFromPoint(new POINT { X = 0, Y = 0 }, MonitorDefaultToPrimary);
    }

    private static (double ScaleX, double ScaleY) GetMonitorDpiScale(IntPtr hMonitor, Visual referenceVisual)
    {
        try
        {
            if (GetDpiForMonitor(hMonitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0 &&
                dpiX > 0 && dpiY > 0)
            {
                return (dpiX / 96.0, dpiY / 96.0);
            }
        }
        catch (DllNotFoundException)
        {
            // Fallback for environments without shcore.dll
        }
        catch (EntryPointNotFoundException)
        {
            // Fallback for environments without GetDpiForMonitor
        }

        var dpi = VisualTreeHelper.GetDpi(referenceVisual);
        double scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1.0;
        double scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1.0;
        return (scaleX, scaleY);
    }
}
