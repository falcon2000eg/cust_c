using CustomerIssuesManager.Core.Services;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace CustomerIssuesManager;

public partial class BackupProgressDialog : Window
{
    private readonly Func<IProgress<FullBackupProgressInfo>, CancellationToken, Task<FullBackupResult>> _backupOperation;
    private readonly CancellationTokenSource _cts = new();
    private bool _isRunning;
    private bool _canClose;

    public bool IsCompleted { get; private set; }
    public bool WasCancelled { get; private set; }
    public FullBackupResult? Result { get; private set; }
    public Exception? BackupException { get; private set; }

    public BackupProgressDialog(
        string dialogTitle,
        Func<IProgress<FullBackupProgressInfo>, CancellationToken, Task<FullBackupResult>> backupOperation)
        : this(dialogTitle, backupOperation, testResources: null)
    {
    }

    internal BackupProgressDialog(
        string dialogTitle,
        Func<IProgress<FullBackupProgressInfo>, CancellationToken, Task<FullBackupResult>> backupOperation,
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

        _backupOperation = backupOperation ?? throw new ArgumentNullException(nameof(backupOperation));

        if (!string.IsNullOrWhiteSpace(dialogTitle))
        {
            Title = dialogTitle;
            TitleTextBlock.Text = dialogTitle;
        }

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += BackupProgressDialog_Loaded;
        Closing += BackupProgressDialog_Closing;
    }

    internal void PrepareForTestClose()
    {
        _canClose = true;
        if (!_isRunning)
        {
            _cts.Dispose();
        }
    }

    private async void BackupProgressDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        if (_isRunning)
        {
            return;
        }

        _isRunning = true;

        var progress = new Progress<FullBackupProgressInfo>(UpdateProgressUi);
        try
        {
            Result = await _backupOperation(progress, _cts.Token);
            IsCompleted = true;
        }
        catch (OperationCanceledException)
        {
            WasCancelled = true;
        }
        catch (Exception ex)
        {
            BackupException = ex;
        }
        finally
        {
            _isRunning = false;
            _canClose = true;
            _cts.Dispose();

            try
            {
                DialogResult = IsCompleted;
            }
            catch (InvalidOperationException)
            {
                Close();
            }
        }
    }

    private void UpdateProgressUi(FullBackupProgressInfo info)
    {
        if (!IsLoaded || _canClose || _cts.IsCancellationRequested)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(info.StageMessage))
        {
            StageTextBlock.Text = info.StageMessage;
        }

        BackupProgressBar.IsIndeterminate = info.IsIndeterminate;
        if (!info.IsIndeterminate)
        {
            var clamped = Math.Clamp(info.Percentage, 0, 100);
            BackupProgressBar.Value = clamped;
            PercentTextBlock.Text = string.Create(CultureInfo.InvariantCulture, $"{clamped:F0}%");
        }
        else
        {
            PercentTextBlock.Text = "...";
        }

        if (info.TotalFiles > 0)
        {
            var processedSize = FileManagerService.FormatFileSizeBytes(info.ProcessedBytes);
            var totalSize = FileManagerService.FormatFileSizeBytes(info.TotalBytes);
            DetailsTextBlock.Text = $"الملفات: {info.ProcessedFiles:N0} من {info.TotalFiles:N0}  |  الحجم: {processedSize} من {totalSize}";
        }
        else
        {
            DetailsTextBlock.Text = "جاري التحضير...";
        }
    }

    private void RequestCancellation()
    {
        if (!_isRunning || _canClose)
        {
            return;
        }

        try
        {
            if (!_cts.IsCancellationRequested)
            {
                _cts.Cancel();
            }
        }
        catch (ObjectDisposedException)
        {
            // Already finished
        }

        CancelBackupButton.IsEnabled = false;
        CancelBackupButton.Content = "جاري الإلغاء...";
        StageTextBlock.Text = "جاري إلغاء النسخ الاحتياطي وتنظيف الملفات المؤقتة...";
        BackupProgressBar.IsIndeterminate = true;
        PercentTextBlock.Text = "...";
    }

    private void CancelBackupButton_Click(object sender, RoutedEventArgs e)
    {
        RequestCancellation();
    }

    private void BackupProgressDialog_Closing(object? sender, CancelEventArgs e)
    {
        // Guardrail: never allow closing via X / Alt+F4 mid-write; trigger cancellation and wait for .tmp cleanup
        if (!_canClose)
        {
            e.Cancel = true;
            RequestCancellation();
        }
    }
}
