using CustomerIssuesManager.Core.Models;
using System;
using System.ComponentModel;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

namespace CustomerIssuesManager;

public partial class ExportProgressDialog : Window
{
    private readonly Func<IProgress<ExportProgressInfo>, CancellationToken, Task<string>> _exportOperation;
    private readonly CancellationTokenSource _cts = new();
    private bool _isRunning;
    private bool _canClose;

    public bool IsCompleted { get; private set; }
    public bool WasCancelled { get; private set; }
    public string? ResultFilePath { get; private set; }
    public Exception? ExportException { get; private set; }

    public ExportProgressDialog(
        string dialogTitle,
        Func<IProgress<ExportProgressInfo>, CancellationToken, Task<string>> exportOperation)
        : this(dialogTitle, exportOperation, testResources: null)
    {
    }

    internal ExportProgressDialog(
        string dialogTitle,
        Func<IProgress<ExportProgressInfo>, CancellationToken, Task<string>> exportOperation,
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

        _exportOperation = exportOperation ?? throw new ArgumentNullException(nameof(exportOperation));

        if (!string.IsNullOrWhiteSpace(dialogTitle))
        {
            Title = dialogTitle;
            TitleTextBlock.Text = dialogTitle;
        }

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += ExportProgressDialog_Loaded;
        Closing += ExportProgressDialog_Closing;
    }

    internal void PrepareForTestClose()
    {
        _canClose = true;
        if (!_isRunning)
        {
            _cts.Dispose();
        }
    }

    private async void ExportProgressDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        if (_isRunning)
        {
            return;
        }

        _isRunning = true;

        var progress = new Progress<ExportProgressInfo>(UpdateProgressUi);
        try
        {
            ResultFilePath = await _exportOperation(progress, _cts.Token);
            IsCompleted = true;
        }
        catch (OperationCanceledException)
        {
            WasCancelled = true;
        }
        catch (Exception ex)
        {
            ExportException = ex;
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

    private void UpdateProgressUi(ExportProgressInfo info)
    {
        if (!IsLoaded || _canClose)
        {
            return;
        }

        if (_cts.IsCancellationRequested)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(info.StageMessage))
        {
            StageTextBlock.Text = info.StageMessage;
        }

        ExportProgressBar.IsIndeterminate = info.IsIndeterminate;
        if (!info.IsIndeterminate)
        {
            ExportProgressBar.Value = info.Percentage;
            PercentTextBlock.Text = string.Create(CultureInfo.InvariantCulture, $"{info.Percentage:F0}%");
        }
        else
        {
            PercentTextBlock.Text = "...";
        }

        if (info.TotalRows <= 0)
        {
            RowsCountTextBlock.Text = "لا توجد صفوف بيانات (جاري إنشاء ترويسة الملف)...";
        }
        else
        {
            RowsCountTextBlock.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"تمت معالجة {info.ProcessedRows:N0} من {info.TotalRows:N0} صف");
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

        CancelExportButton.IsEnabled = false;
        CancelExportButton.Content = "جاري الإلغاء...";
        StageTextBlock.Text = "جاري إلغاء التصدير وتنظيف الملف المؤقت...";
        ExportProgressBar.IsIndeterminate = true;
        PercentTextBlock.Text = "...";
    }

    private void CancelExportButton_Click(object sender, RoutedEventArgs e)
    {
        RequestCancellation();
    }

    private void ExportProgressDialog_Closing(object? sender, CancelEventArgs e)
    {
        // Never allow closing while background Task.Run is still writing/cleaning up temp file
        if (!_canClose)
        {
            e.Cancel = true;
            RequestCancellation();
        }
    }
}
