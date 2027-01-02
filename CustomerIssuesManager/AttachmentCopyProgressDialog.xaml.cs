using CustomerIssuesManager.Core.Services;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace CustomerIssuesManager;

public partial class AttachmentCopyProgressDialog : Window
{
    private readonly Func<IProgress<AttachmentCopyProgressInfo>, CancellationToken, Task<AttachmentBatchResult>> _copyOperation;
    private readonly CancellationTokenSource _cts = new();
    private bool _isRunning;
    private bool _canClose;

    public bool IsCompleted { get; private set; }
    public bool WasCancelled { get; private set; }
    public AttachmentBatchResult? Result { get; private set; }
    public Exception? CopyException { get; private set; }

    public AttachmentCopyProgressDialog(
        string dialogTitle,
        Func<IProgress<AttachmentCopyProgressInfo>, CancellationToken, Task<AttachmentBatchResult>> copyOperation)
        : this(dialogTitle, copyOperation, testResources: null)
    {
    }

    internal AttachmentCopyProgressDialog(
        string dialogTitle,
        Func<IProgress<AttachmentCopyProgressInfo>, CancellationToken, Task<AttachmentBatchResult>> copyOperation,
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

        _copyOperation = copyOperation ?? throw new ArgumentNullException(nameof(copyOperation));

        if (!string.IsNullOrWhiteSpace(dialogTitle))
        {
            Title = dialogTitle;
            TitleTextBlock.Text = dialogTitle;
        }

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += AttachmentCopyProgressDialog_Loaded;
        Closing += AttachmentCopyProgressDialog_Closing;
    }

    internal void PrepareForTestClose()
    {
        _canClose = true;
        if (!_isRunning)
        {
            _cts.Dispose();
        }
    }

    private async void AttachmentCopyProgressDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        if (_isRunning)
        {
            return;
        }

        _isRunning = true;

        var progress = new Progress<AttachmentCopyProgressInfo>(UpdateProgressUi);
        try
        {
            Result = await _copyOperation(progress, _cts.Token);
            WasCancelled = Result.WasCancelled;
            IsCompleted = !WasCancelled;
        }
        catch (OperationCanceledException)
        {
            WasCancelled = true;
        }
        catch (Exception ex)
        {
            CopyException = ex;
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

    private void UpdateProgressUi(AttachmentCopyProgressInfo info)
    {
        if (!IsLoaded || _canClose || _cts.IsCancellationRequested)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(info.StageMessage))
        {
            StageTextBlock.Text = info.StageMessage;
        }

        CopyProgressBar.IsIndeterminate = info.IsIndeterminate;
        if (!info.IsIndeterminate)
        {
            var clamped = Math.Clamp(info.Percentage, 0, 100);
            CopyProgressBar.Value = clamped;
            PercentTextBlock.Text = string.Create(CultureInfo.InvariantCulture, $"{clamped:F0}%");
        }
        else
        {
            PercentTextBlock.Text = "...";
        }

        if (info.TotalFiles > 0)
        {
            var copiedSize = FileManagerService.FormatFileSizeBytes(info.TotalBytesCopied);
            var totalSize = FileManagerService.FormatFileSizeBytes(info.TotalBytes);
            DetailsTextBlock.Text = $"ملف {info.CurrentFileIndex:N0} من {info.TotalFiles:N0}  |  {copiedSize} من {totalSize}";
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

        CancelCopyButton.IsEnabled = false;
        CancelCopyButton.Content = "جاري الإلغاء...";
        StageTextBlock.Text = "جاري إيقاف النسخ وتنظيف الملفات المؤقتة...";
        CopyProgressBar.IsIndeterminate = true;
        PercentTextBlock.Text = "...";
    }

    private void CancelCopyButton_Click(object sender, RoutedEventArgs e)
    {
        RequestCancellation();
    }

    private void AttachmentCopyProgressDialog_Closing(object? sender, CancelEventArgs e)
    {
        // Guardrail: never allow closing while background copy is still writing/cleaning up temp files
        if (!_canClose)
        {
            e.Cancel = true;
            RequestCancellation();
        }
    }
}
