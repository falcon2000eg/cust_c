using CustomerIssuesManager.Core.Services;
using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;

namespace CustomerIssuesManager;

public partial class ExitBackupStatusWindow : Window
{
    private readonly Func<IProgress<string>, Task<AutomaticBackupResult>> _exitBackupOperation;
    private bool _isRunning;
    private bool _canClose;

    public AutomaticBackupResult? Result { get; private set; }
    public Exception? BackupException { get; private set; }

    public ExitBackupStatusWindow(Func<IProgress<string>, Task<AutomaticBackupResult>> exitBackupOperation)
        : this(exitBackupOperation, testResources: null)
    {
    }

    internal ExitBackupStatusWindow(
        Func<IProgress<string>, Task<AutomaticBackupResult>> exitBackupOperation,
        ResourceDictionary? testResources)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        using (StaTestResourceContext.Push(testResources))
        {
            InitializeComponent();
        }

        _exitBackupOperation = exitBackupOperation ?? throw new ArgumentNullException(nameof(exitBackupOperation));

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += ExitBackupStatusWindow_Loaded;
        Closing += ExitBackupStatusWindow_Closing;
    }

    internal void PrepareForTestClose()
    {
        _canClose = true;
    }

    private async void ExitBackupStatusWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        if (_isRunning)
        {
            return;
        }

        _isRunning = true;
        var progress = new Progress<string>(status =>
        {
            if (IsLoaded && !_canClose && !string.IsNullOrWhiteSpace(status))
            {
                StageTextBlock.Text = status;
            }
        });

        try
        {
            Result = await _exitBackupOperation(progress);
        }
        catch (Exception ex)
        {
            BackupException = ex;
        }
        finally
        {
            _isRunning = false;
            _canClose = true;
            try
            {
                DialogResult = BackupException == null;
            }
            catch (InvalidOperationException)
            {
                Close();
            }
        }
    }

    private void ExitBackupStatusWindow_Closing(object? sender, CancelEventArgs e)
    {
        // Prevent truncating an in-progress atomic exit backup
        if (!_canClose)
        {
            e.Cancel = true;
        }
    }
}
