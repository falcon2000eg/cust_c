using System;
using System.Windows;
using WpfApplication = System.Windows.Application;

namespace CustomerIssuesManager;

/// <summary>
/// Thread-local resource scope used exclusively during headless STA unit tests (when
/// <see cref="WpfApplication.Current"/> is <c>null</c>) so nested <see cref="System.Windows.Controls.UserControl"/>
/// instances constructed by parent <c>InitializeComponent()</c> can resolve <c>AppTheme.xaml</c>
/// <c>StaticResource</c> keys without instantiating a global <see cref="WpfApplication"/>.
/// Completely inactive at production runtime.
/// </summary>
internal static class StaTestResourceContext
{
    [ThreadStatic]
    private static ResourceDictionary? _current;

    public static ResourceDictionary? Current =>
        WpfApplication.Current == null ? _current : null;

    public static IDisposable Push(ResourceDictionary? resources)
    {
        if (resources == null || WpfApplication.Current != null)
        {
            return NoOpScope.Instance;
        }

        var previous = _current;
        _current = resources;
        return new RestoreScope(previous);
    }

    private sealed class NoOpScope : IDisposable
    {
        public static readonly NoOpScope Instance = new();
        public void Dispose() { }
    }

    private sealed class RestoreScope : IDisposable
    {
        private readonly ResourceDictionary? _previous;
        private bool _disposed;

        public RestoreScope(ResourceDictionary? previous) => _previous = previous;

        public void Dispose()
        {
            if (!_disposed)
            {
                _current = _previous;
                _disposed = true;
            }
        }
    }
}
