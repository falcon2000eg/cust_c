using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class ExcelImportWindow : System.Windows.Window
{
    private const string FilterAll = "عرض جميع الصفوف";
    private const string FilterValid = "صالحة للاستيراد فقط";
    private const string FilterDuplicates = "تحذيرات التكرار فقط";
    private const string FilterErrors = "الأخطاء المانعة فقط";

    private readonly IExcelCaseImportService _importService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;
    private readonly NotificationService _notificationService;

    private ExcelImportPreviewResult? _currentPreview;
    private CancellationTokenSource? _activeCts;
    private bool _isBusy;

    public bool HasImportedCases { get; private set; }
    internal bool HasActiveDatabaseOperation => _isBusy;

    internal void PrepareForDatabaseRestoreClose()
    {
        try
        {
            _activeCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed
        }

        _currentPreview = null;
        if (!_isBusy)
        {
            Close();
        }
    }

    public ExcelImportWindow(
        IExcelCaseImportService importService,
        ICurrentUserSession currentUserSession,
        TimeProvider? timeProvider = null)
        : this(importService, currentUserSession, preloadedResources: null, timeProvider: timeProvider)
    {
    }

    internal ExcelImportWindow(
        IExcelCaseImportService importService,
        ICurrentUserSession currentUserSession,
        ResourceDictionary? preloadedResources,
        TimeProvider? timeProvider = null)
    {
        if (preloadedResources != null)
        {
            Resources.MergedDictionaries.Add(preloadedResources);
        }

        InitializeComponent();
        _importService = importService ?? throw new ArgumentNullException(nameof(importService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _notificationService = new NotificationService(this);

        RowFilterComboBox.ItemsSource = new[] { FilterAll, FilterValid, FilterDuplicates, FilterErrors };
        RowFilterComboBox.SelectedIndex = 0;
        UpdateExecutionSummary();

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += ExcelImportWindow_Loaded;
        Closing += ExcelImportWindow_Closing;
        PreviewKeyDown += ExcelImportWindow_PreviewKeyDown;
    }

    private void ExcelImportWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);

        if (!_currentUserSession.IsAdmin)
        {
            WpfMessageBox.Show(
                this,
                CurrentUserSession.AdminOnlyErrorMessage,
                "صلاحيات مدير النظام مطلوبة",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Close();
        }
    }

    private void ExcelImportWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isBusy)
        {
            e.Cancel = true;
            _notificationService.ShowWarning("لا يمكن إغلاق النافذة أثناء تنفيذ الاستيراد. اضغط «إلغاء الاستيراد» أولاً.");
        }
    }

    private void ExcelImportWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_isBusy && !(RowFilterComboBox?.IsDropDownOpen ?? false))
        {
            e.Handled = true;
            Close();
        }
    }

    private async void DownloadTemplateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !EnsureAdminOrClose())
        {
            return;
        }

        var now = _timeProvider.GetLocalNow().DateTime;
        var saveDialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "حفظ قالب استيراد الشكاوى الرسمي",
            Filter = "ملف Excel (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true,
            FileName = $"قالب_استيراد_الشكاوى_{now:yyyyMMdd}.xlsx"
        };

        if (saveDialog.ShowDialog(this) != true)
        {
            return;
        }

        SetBusy(true, "جاري إنشاء قالب Excel الرسمي...");
        try
        {
            var savedPath = await _importService.GenerateImportTemplateAsync(saveDialog.FileName);
            _notificationService.ShowSuccess(
                "تم حفظ القالب الرسمي بنجاح",
                $"تم حفظ قالب استيراد الشكاوى (مع ورقة التعليمات والقيم المرجعية) في:\n{savedPath}");
        }
        catch (IOException)
        {
            _notificationService.ShowError(
                "تعذر حفظ القالب",
                "الملف مفتوح حالياً في برنامج آخر (مثل Excel). يرجى إغلاقه أو اختيار اسم آخر والمحاولة مرة أخرى.",
                "أغلق الملف ثم أعد المحاولة");
        }
        catch (Exception ex)
        {
            _notificationService.ShowFileError("إنشاء قالب الاستيراد", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void SelectFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !EnsureAdminOrClose())
        {
            return;
        }

        var openDialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "اختيار ملف Excel لاستيراد الشكاوى",
            Filter = "ملفات Excel (*.xlsx)|*.xlsx",
            CheckFileExists = true,
            Multiselect = false
        };

        if (openDialog.ShowDialog(this) != true)
        {
            return;
        }

        SelectedFilePathTextBlock.Text = openDialog.FileName;
        await RunPreviewAsync(openDialog.FileName);
    }

    private async Task RunPreviewAsync(string filePath)
    {
        SetBusy(true, "جاري قراءة الملف والتحقق من الصفوف وكشف التكرارات (دون أي كتابة على قاعدة البيانات)...");
        try
        {
            var preview = await _importService.PreviewImportAsync(filePath);
            _currentPreview = preview;
            BindPreviewToUi(preview);
        }
        catch (Exception ex)
        {
            _currentPreview = null;
            BindPreviewToUi(null);
            _notificationService.ShowFileError("معاينة ملف Excel", ex);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void BindPreviewToUi(ExcelImportPreviewResult? preview)
    {
        if (preview == null)
        {
            FileErrorBanner.Visibility = Visibility.Collapsed;
            TotalRowsKpiTextBlock.Text = "0";
            ValidRowsKpiTextBlock.Text = "0";
            DuplicateRowsKpiTextBlock.Text = "0";
            ErrorRowsKpiTextBlock.Text = "0";
            PreviewDataGrid.ItemsSource = null;
            EmptyPreviewPanel.Visibility = Visibility.Visible;
            UpdateExecutionSummary();
            return;
        }

        if (preview.HasBlockingFileError)
        {
            FileErrorBannerTextBlock.Text = string.Join(" — ", preview.FileLevelErrors);
            FileErrorBanner.Visibility = Visibility.Visible;
        }
        else
        {
            FileErrorBanner.Visibility = Visibility.Collapsed;
        }

        TotalRowsKpiTextBlock.Text = preview.TotalRows.ToString();
        ValidRowsKpiTextBlock.Text = preview.ValidCount.ToString();
        DuplicateRowsKpiTextBlock.Text = preview.DuplicateWarningCount.ToString();
        ErrorRowsKpiTextBlock.Text = preview.ErrorCount.ToString();

        ApplyRowFilter();
        UpdateExecutionSummary();
    }

    private void ApplyRowFilter()
    {
        if (PreviewDataGrid == null ||
            EmptyPreviewPanel == null ||
            EmptyPreviewTitleTextBlock == null ||
            EmptyPreviewHintTextBlock == null)
        {
            return;
        }

        if (_currentPreview == null || _currentPreview.Rows.Count == 0)
        {
            PreviewDataGrid.ItemsSource = null;
            EmptyPreviewTitleTextBlock.Text = _currentPreview?.HasBlockingFileError == true
                ? "تعذر تحليل ملف Excel المحدد"
                : "ابدأ بتنزيل القالب الرسمي أو اختيار ملف Excel للمعاينة";
            EmptyPreviewHintTextBlock.Text = _currentPreview?.HasBlockingFileError == true
                ? "راجع رسالة الخطأ أعلى الجدول وتأكد من استخدام قالب Excel الرسمي."
                : "لا يتم إجراء أي تعديل على قاعدة البيانات أثناء المعاينة والتحقق.";
            EmptyPreviewPanel.Visibility = Visibility.Visible;
            return;
        }

        var selectedFilter = RowFilterComboBox?.SelectedItem as string ?? FilterAll;
        IEnumerable<ExcelImportRowPreview> filtered = selectedFilter switch
        {
            FilterValid => _currentPreview.Rows.Where(r => r.Status == ExcelImportRowStatus.Valid),
            FilterDuplicates => _currentPreview.Rows.Where(r => r.Status == ExcelImportRowStatus.DuplicateWarning),
            FilterErrors => _currentPreview.Rows.Where(r => r.Status == ExcelImportRowStatus.Error),
            _ => _currentPreview.Rows
        };

        var list = filtered.ToList();
        PreviewDataGrid.ItemsSource = list;

        if (list.Count == 0)
        {
            EmptyPreviewTitleTextBlock.Text = "لا توجد صفوف مطابقة لخيار التصفية المحدد";
            EmptyPreviewHintTextBlock.Text = "اختر «عرض جميع الصفوف» لمشاهدة كامل نتائج المعاينة.";
            EmptyPreviewPanel.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyPreviewPanel.Visibility = Visibility.Collapsed;
        }
    }

    private int GetEligibleRowCount()
    {
        if (_currentPreview == null || _currentPreview.HasBlockingFileError)
        {
            return 0;
        }

        bool includeDuplicates = SkipDuplicatesCheckBox?.IsChecked != true;
        return _currentPreview.ValidCount + (includeDuplicates ? _currentPreview.DuplicateWarningCount : 0);
    }

    private void UpdateExecutionSummary()
    {
        if (ExecutionSummaryTextBlock == null || ExecuteImportButton == null)
        {
            return;
        }

        if (_currentPreview == null)
        {
            ExecutionSummaryTextBlock.Text = "اختر ملف Excel لعرض عدد الشكاوى الجاهزة للاستيراد.";
            ExecuteImportButton.IsEnabled = false;
            return;
        }

        if (_currentPreview.HasBlockingFileError)
        {
            ExecutionSummaryTextBlock.Text = "لا يمكن تنفيذ الاستيراد لوجود خطأ على مستوى الملف.";
            ExecuteImportButton.IsEnabled = false;
            return;
        }

        bool skipDuplicates = SkipDuplicatesCheckBox?.IsChecked == true;
        int eligible = GetEligibleRowCount();
        int skippedDuplicates = skipDuplicates ? _currentPreview.DuplicateWarningCount : 0;

        ExecutionSummaryTextBlock.Text = eligible > 0
            ? $"جاهز للاستيراد: {eligible} شكوى" +
              (skippedDuplicates > 0 ? $" • سيتم تخطي {skippedDuplicates} مكرر" : string.Empty) +
              (_currentPreview.ErrorCount > 0 ? $" • سيتم استبعاد {_currentPreview.ErrorCount} صف به خطأ" : string.Empty) +
              (_currentPreview.SkippedExampleCount > 0 ? $" • صف مثال متجاهل: {_currentPreview.SkippedExampleCount}" : string.Empty)
            : "لا توجد صفوف مؤهلة للاستيراد وفق الخيارات الحالية.";

        ExecuteImportButton.IsEnabled = !_isBusy && eligible > 0;
    }

    private void RowFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ApplyRowFilter();
    }

    private void SkipDuplicatesCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        UpdateExecutionSummary();
    }

    private async void ExecuteImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _currentPreview == null || !EnsureAdminOrClose())
        {
            return;
        }

        int eligibleCount = GetEligibleRowCount();
        if (eligibleCount <= 0)
        {
            return;
        }

        bool includeDuplicates = SkipDuplicatesCheckBox.IsChecked != true;
        int skippedDuplicates = includeDuplicates ? 0 : _currentPreview.DuplicateWarningCount;

        var confirmMessage =
            $"سيتم تنفيذ الخطوات التالية بالترتيب:\n" +
            $"1. إنشاء نسخة احتياطية إلزامية لقاعدة البيانات والتحقق من سلامتها.\n" +
            $"2. استيراد {eligibleCount} شكوى داخل معاملة واحدة آمنة مع توليد أرقام شكاوى متسلسلة.\n" +
            (skippedDuplicates > 0 ? $"• تخطي {skippedDuplicates} صف يحمل تحذير تكرار.\n" : string.Empty) +
            (_currentPreview.ErrorCount > 0 ? $"• استبعاد {_currentPreview.ErrorCount} صف يحتوي على أخطاء.\n" : string.Empty) +
            (includeDuplicates && _currentPreview.DuplicateWarningCount > 0
                ? $"• تنبيه: تم تفعيل استيراد الصفوف المتشابهة ({_currentPreview.DuplicateWarningCount} صف).\n"
                : string.Empty) +
            "\nهل ترغب في المتابعة وتنفيذ الاستيراد الآن؟";

        bool confirmed = ArabicConfirmDialog.Confirm(
            this,
            "تأكيد الاستيراد الآمن من Excel",
            confirmMessage,
            confirmButtonText: "نعم، ابدأ الاستيراد",
            cancelButtonText: "إلغاء",
            tone: includeDuplicates && _currentPreview.DuplicateWarningCount > 0
                ? ArabicConfirmTone.Warning
                : ArabicConfirmTone.Question,
            isDestructive: false);

        if (!confirmed)
        {
            return;
        }

        _activeCts?.Dispose();
        _activeCts = new CancellationTokenSource();
        SetBusy(true, "جاري بدء عملية الاستيراد الآمن...");

        var progress = new Progress<ExcelImportProgressInfo>(info =>
        {
            ProgressStageTextBlock.Text = info.StageMessage;
            ImportProgressBar.IsIndeterminate = info.IsIndeterminate;
            if (!info.IsIndeterminate)
            {
                ImportProgressBar.Value = info.Percentage;
            }
        });

        try
        {
            var result = await _importService.ExecuteImportAsync(
                _currentPreview.SourceFilePath,
                new ExcelImportExecutionOptions { IncludeDuplicates = includeDuplicates },
                progress,
                _activeCts.Token);

            if (!result.Succeeded)
            {
                WpfMessageBox.Show(
                    this,
                    result.ErrorMessage ?? "تعذر إتمام عملية الاستيراد.",
                    "تعذر تنفيذ الاستيراد",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            HasImportedCases = true;

            var completionDetails =
                $"تم استيراد {result.ImportedCount} شكوى بنجاح.\n" +
                $"• التكرارات المتخطاة: {result.SkippedDuplicateCount}\n" +
                $"• الصفوف المستبعدة لأخطاء: {result.SkippedErrorCount}\n" +
                $"• النسخة الاحتياطية قبل الاستيراد: {result.PreImportBackupFileName}\n" +
                $"• رقم الدفعة في سجل التدقيق: {result.BatchId}";

            ExecutionSummaryTextBlock.Text =
                $"اكتمل الاستيراد بنجاح: {result.ImportedCount} شكوى مستوردة • النسخة الاحتياطية: {result.PreImportBackupFileName}";

            _notificationService.ShowSuccess("اكتمل الاستيراد من Excel بنجاح", completionDetails);

            // Release CTS before refreshing preview so the Cancel button hides immediately
            _activeCts?.Dispose();
            _activeCts = null;
            CancelImportButton.IsEnabled = false;
            CancelImportButton.Visibility = Visibility.Collapsed;

            // Refresh preview against updated DB so accidental double-import is immediately flagged as duplicate
            await RunPreviewAsync(_currentPreview.SourceFilePath);
        }
        catch (OperationCanceledException)
        {
            _notificationService.ShowWarning("تم إلغاء عملية الاستيراد والتراجع الكامل عن أي تغييرات (0 صفوف مستوردة).");
        }
        catch (Exception ex)
        {
            _notificationService.ShowDatabaseError("استيراد الشكاوى من Excel", ex);
        }
        finally
        {
            _activeCts?.Dispose();
            _activeCts = null;
            SetBusy(false);
        }
    }

    private void CancelImportButton_Click(object sender, RoutedEventArgs e)
    {
        if (_activeCts != null && !_activeCts.IsCancellationRequested)
        {
            CancelImportButton.IsEnabled = false;
            ProgressStageTextBlock.Text = "جاري إلغاء العملية والتراجع الآمن...";
            _activeCts.Cancel();
        }
    }

    private void SetBusy(bool busy, string? stageMessage = null)
    {
        _isBusy = busy;
        DownloadTemplateButton.IsEnabled = !busy;
        SelectFileButton.IsEnabled = !busy;
        RowFilterComboBox.IsEnabled = !busy;
        SkipDuplicatesCheckBox.IsEnabled = !busy;
        CloseButton.IsEnabled = !busy;

        if (busy)
        {
            ExecuteImportButton.IsEnabled = false;
            ProgressStageTextBlock.Text = stageMessage ?? "جاري المعالجة...";
            ImportProgressBar.IsIndeterminate = true;
            CancelImportButton.IsEnabled = _activeCts != null;
            CancelImportButton.Visibility = _activeCts != null ? Visibility.Visible : Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Visible;
        }
        else
        {
            ProgressPanel.Visibility = Visibility.Collapsed;
            UpdateExecutionSummary();
        }
    }

    private bool EnsureAdminOrClose()
    {
        if (_currentUserSession.IsAdmin)
        {
            return true;
        }

        WpfMessageBox.Show(
            this,
            CurrentUserSession.AdminOnlyErrorMessage,
            "صلاحيات مدير النظام مطلوبة",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        Close();
        return false;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isBusy)
        {
            Close();
        }
    }
}
