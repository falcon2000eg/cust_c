using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Input;
using WpfCursors = System.Windows.Input.Cursors;

namespace CustomerIssuesManager;

/// <summary>
/// Lightweight, nestable busy-state scope that displays a Wait cursor and disables
/// specified UI elements during async operations, always restoring both on Dispose.
/// Never hold a BusyScope across modal ShowDialog() or MessageBox.Show() calls.
/// </summary>
internal sealed class BusyScope : IDisposable
{
    private static int _activeDepth;
    private static readonly Dictionary<UIElement, int> ActiveControlLocks = new();
    private static readonly Dictionary<UIElement, bool> OriginalControlStates = new();

    private readonly List<UIElement> _lockedControls = new();
    private bool _disposed;

    private BusyScope(IEnumerable<UIElement?>? controlsToDisable)
    {
        if (_activeDepth == 0)
        {
            Mouse.OverrideCursor = WpfCursors.Wait;
        }
        _activeDepth++;

        if (controlsToDisable == null)
        {
            return;
        }

        foreach (var control in controlsToDisable)
        {
            if (control == null || _lockedControls.Contains(control))
            {
                continue;
            }

            if (!ActiveControlLocks.TryGetValue(control, out int count) || count == 0)
            {
                OriginalControlStates[control] = control.IsEnabled;
                ActiveControlLocks[control] = 1;
                control.IsEnabled = false;
            }
            else
            {
                ActiveControlLocks[control] = count + 1;
            }

            _lockedControls.Add(control);
        }
    }

    public static BusyScope Enter(params UIElement?[] controlsToDisable)
    {
        return new BusyScope(controlsToDisable);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        foreach (var control in _lockedControls)
        {
            if (!ActiveControlLocks.TryGetValue(control, out int count))
            {
                continue;
            }

            if (count <= 1)
            {
                ActiveControlLocks.Remove(control);
                if (OriginalControlStates.TryGetValue(control, out bool originalEnabled))
                {
                    OriginalControlStates.Remove(control);
                    control.IsEnabled = originalEnabled;
                }
            }
            else
            {
                ActiveControlLocks[control] = count - 1;
            }
        }

        _lockedControls.Clear();

        if (_activeDepth > 0)
        {
            _activeDepth--;
        }

        if (_activeDepth == 0)
        {
            Mouse.OverrideCursor = null;
        }
    }
}
