using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace CustomerIssuesManager;

public partial class MonthlyReportDialog : Window
{
    public sealed record MonthOption(int MonthNumber, string DisplayText);

    private readonly IMonthlyManagementReportService _reportService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;
    private readonly NotificationService _notificationService;

    private bool _isUiReady;
    private bool _isExporting;
    private bool _isClosed;
    private CancellationTokenSource? _previewCts;
    private MonthlyManagementReportData? _currentReportData;
    private string? _lastExportDirectory;

    public MonthlyReportDialog(
        IMonthlyManagementReportService reportService,
        ICurrentUserSession currentUserSession,
        TimeProvider? timeProvider = null)
        : this(reportService, currentUserSession, preloadedResources: null, timeProvider: timeProvider)
    {
    }

    internal MonthlyReportDialog(
        IMonthlyManagementReportService reportService,
        ICurrentUserSession currentUserSession,
        ResourceDictionary? preloadedResources,
        TimeProvider? timeProvider = null)
    {
        if (preloadedResources != null)
        {
            Resources.MergedDictionaries.Add(preloadedResources);
        }

        _reportService = reportService ?? throw new ArgumentNullException(nameof(reportService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? TimeProvider.System;

        InitializeComponent();
        _notificationService = new NotificationService(this);

        InitializePeriodSelectors();
        _isUiReady = true;
        UpdateSelectedPeriodBadge();

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += MonthlyReportDialog_Loaded;
        Closing += MonthlyReportDialog_Closing;
        Closed += MonthlyReportDialog_Closed;
        PreviewKeyDown += MonthlyReportDialog_PreviewKeyDown;
    }

    public int SelectedYear =>
        YearComboBox?.SelectedItem is int year
            ? year
            : _timeProvider.GetLocalNow().DateTime.Year;

    public int SelectedMonth =>
        MonthComboBox?.SelectedItem is MonthOption option
            ? option.MonthNumber
            : _timeProvider.GetLocalNow().DateTime.Month;

    internal bool HasActiveDatabaseOperation => _isExporting;

    internal void PrepareForDatabaseRestoreClose()
    {
        CancelAndDisposePreviewCts();
        if (!_isExporting && !_isClosed)
        {
            Close();
        }
    }

    public async Task ReloadAfterDatabaseRestoreAsync()
    {
        if (_isClosed)
        {
            return;
        }

        await Dispatcher.InvokeAsync(async () =>
        {
            if (_isClosed || !IsLoaded)
            {
                return;
            }

            CancelAndDisposePreviewCts();
            await RefreshPreviewAsync();
        }).Task.Unwrap();
    }

    private void InitializePeriodSelectors()
    {
        var now = _timeProvider.GetLocalNow().DateTime;
        int maxYear = Math.Min(MonthlyReportRequest.MaxSupportedYear, now.Year + 1);
        int minYear = Math.Max(MonthlyReportRequest.MinSupportedYear, now.Year - 15);

        var years = new List<int>(maxYear - minYear + 1);
        for (int y = maxYear; y >= minYear; y--)
        {
            years.Add(y);
        }

        YearComboBox.ItemsSource = years;
        YearComboBox.SelectedItem = now.Year;

        var months = Enumerable.Range(1, 12)
            .Select(m => new MonthOption(m, string.Create(CultureInfo.InvariantCulture, $"{m:D2} - {ArabicMonthNames.GetMonthName(m)}")))
            .ToList();

        MonthComboBox.ItemsSource = months;
        MonthComboBox.SelectedIndex = Math.Clamp(now.Month - 1, 0, 11);
    }

    private async void MonthlyReportDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        await RefreshPreviewAsync();
    }

    private void MonthlyReportDialog_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isExporting)
        {
            e.Cancel = true;
            _notificationService.ShowWarning("لا يمكن إغلاق النافذة أثناء تصدير التقرير. يرجى الانتظار أو إلغاء التصدير أولاً.");
        }
    }

    private void MonthlyReportDialog_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        CancelAndDisposePreviewCts();
    }

    private void MonthlyReportDialog_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape &&
            !_isExporting &&
            !(YearComboBox?.IsDropDownOpen ?? false) &&
            !(MonthComboBox?.IsDropDownOpen ?? false))
        {
            e.Handled = true;
            Close();
        }
    }

    private void CancelAndDisposePreviewCts()
    {
        var previous = Interlocked.Exchange(ref _previewCts, null);
        if (previous != null)
        {
            try
            {
                previous.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed
            }
            finally
            {
                previous.Dispose();
            }
        }
    }

    private MonthlyReportRequest BuildCurrentRequest() => new()
    {
        Year = SelectedYear,
        Month = SelectedMonth,
        IncludeCaseDetails = IncludeCaseDetailsCheckBox?.IsChecked != false,
        IncludePreviousMonthComparison = IncludeMoMComparisonCheckBox?.IsChecked != false
    };

    private void UpdateSelectedPeriodBadge()
    {
        if (SelectedPeriodBadgeTextBlock == null)
        {
            return;
        }

        SelectedPeriodBadgeTextBlock.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{ArabicMonthNames.GetMonthName(SelectedMonth)} {SelectedYear}");
    }

    private async Task RefreshPreviewAsync()
    {
        if (!_isUiReady || _isClosed)
        {
            return;
        }

        UpdateSelectedPeriodBadge();
        CancelAndDisposePreviewCts();

        var cts = new CancellationTokenSource();
        _previewCts = cts;
        var token = cts.Token;

        if (PreviewStatusTextBlock != null)
        {
            PreviewStatusTextBlock.Text = "جاري تحديث المؤشرات...";
        }

        try
        {
            var request = BuildCurrentRequest();
            var data = await _reportService.BuildReportDataAsync(request, token);
            if (token.IsCancellationRequested || _isClosed)
            {
                return;
            }

            _currentReportData = data;
            ApplyPreviewToUi(data);
        }
        catch (OperationCanceledException)
        {
            // Stale preview load superseded by a newer selection
        }
        catch (Exception ex)
        {
            if (!token.IsCancellationRequested && !_isClosed)
            {
                if (PreviewStatusTextBlock != null)
                {
                    PreviewStatusTextBlock.Text = "تعذر تحميل المعاينة";
                }

                _notificationService.ShowError(
                    "تعذر تحميل مؤشرات التقرير الشهري",
                    ex.Message,
                    "تحقق من الفترة المحددة وحاول مرة أخرى");
            }
        }
    }

    private void ApplyPreviewToUi(MonthlyManagementReportData data)
    {
        if (MonthReceivedValueText != null)
        {
            MonthReceivedValueText.Text = data.ExecutiveKpis.ReceivedInMonthCount.ToString(CultureInfo.InvariantCulture);
        }

        if (MonthReceivedSubText != null)
        {
            if (data.IncludePreviousMonthComparison && data.ExecutiveKpis.ReceivedMoM != null)
            {
                var mom = data.ExecutiveKpis.ReceivedMoM;
                MonthReceivedSubText.Text = string.Create(
                    CultureInfo.InvariantCulture,
                    $"الشهر السابق: {mom.PreviousCount} ({mom.FormattedDelta} | {mom.FormattedPercentChange})");
            }
            else
            {
                MonthReceivedSubText.Text = "مقارنة الشهر السابق غير مفعّلة";
            }
        }

        if (MonthResolvedValueText != null)
        {
            MonthResolvedValueText.Text = data.ExecutiveKpis.ResolvedInMonthCount.ToString(CultureInfo.InvariantCulture);
        }

        if (MonthResolvedSubText != null)
        {
            var avgText = data.ExecutiveKpis.MonthlyAverageResolutionDays > 0
                ? string.Create(CultureInfo.InvariantCulture, $"{data.ExecutiveKpis.MonthlyAverageResolutionDays:F1} يوم")
                : "غير متوفر";
            MonthResolvedSubText.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"نسبة الإنجاز: {data.ExecutiveKpis.MonthlyResolutionRatePercent:F1}% | متوسط الحل: {avgText}");
        }

        if (OverdueSlaValueText != null)
        {
            OverdueSlaValueText.Text = data.DashboardSnapshot.OverdueSlaCasesCount.ToString(CultureInfo.InvariantCulture);
        }

        if (OverdueSlaSubText != null)
        {
            OverdueSlaSubText.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"قريبة الانتهاء: {data.DashboardSnapshot.DueSoonSlaCasesCount} | الشكاوى النشطة: {data.DashboardSnapshot.ActiveCases}");
        }

        if (PendingRepliesValueText != null)
        {
            PendingRepliesValueText.Text = data.CorrespondencesSummary.OverallPendingReplyCount.ToString(CultureInfo.InvariantCulture);
        }

        if (PendingRepliesSubText != null)
        {
            PendingRepliesSubText.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"متأخرة عن الموعد: {data.CorrespondencesSummary.OverallOverdueReplyCount} | مراسلات الشهر: {data.CorrespondencesSummary.SentInMonthCount}");
        }

        if (SummaryDetailsTextBlock != null)
        {
            SummaryDetailsTextBlock.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"إجمالي الشكاوى: {data.DashboardSnapshot.TotalCases}  |  العاجلة النشطة: {data.DashboardSnapshot.UrgentActiveCases}  |  إجراءات السجل الزمني خلال الشهر: {data.ExecutiveKpis.CaseActionsInMonthCount}  |  عدد التصنيفات: {data.CategoryBreakdown.Count}");
        }

        if (PreviewStatusTextBlock != null)
        {
            PreviewStatusTextBlock.Text = string.Create(
                CultureInfo.InvariantCulture,
                $"محدّث للفترة: {data.PeriodArabicLabel} (مطابق للوحة التحكم)");
        }
    }

    private void SelectYearMonth(int year, int month)
    {
        if (YearComboBox == null || MonthComboBox == null)
        {
            return;
        }

        var prevReady = _isUiReady;
        _isUiReady = false;
        try
        {
            if (YearComboBox.ItemsSource is List<int> years && !years.Contains(year))
            {
                var updatedYears = years.Append(year).OrderByDescending(y => y).ToList();
                YearComboBox.ItemsSource = updatedYears;
            }

            YearComboBox.SelectedItem = year;
            MonthComboBox.SelectedIndex = Math.Clamp(month - 1, 0, 11);
        }
        finally
        {
            _isUiReady = prevReady;
        }

        UpdateSelectedPeriodBadge();
        _ = RefreshPreviewAsync();
    }

    private void PeriodSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || _isClosed)
        {
            return;
        }

        _ = RefreshPreviewAsync();
    }

    private void ReportOptionCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!_isUiReady || _isClosed)
        {
            return;
        }

        _ = RefreshPreviewAsync();
    }

    private void CurrentMonthPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isUiReady || _isExporting)
        {
            return;
        }

        var now = _timeProvider.GetLocalNow().DateTime;
        SelectYearMonth(now.Year, now.Month);
    }

    private void PreviousMonthPresetButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isUiReady || _isExporting)
        {
            return;
        }

        var prev = _timeProvider.GetLocalNow().DateTime.AddMonths(-1);
        SelectYearMonth(prev.Year, prev.Month);
    }

    private void SetExportControlsEnabled(bool enabled)
    {
        if (YearComboBox != null) YearComboBox.IsEnabled = enabled;
        if (MonthComboBox != null) MonthComboBox.IsEnabled = enabled;
        if (CurrentMonthPresetButton != null) CurrentMonthPresetButton.IsEnabled = enabled;
        if (PreviousMonthPresetButton != null) PreviousMonthPresetButton.IsEnabled = enabled;
        if (IncludeMoMComparisonCheckBox != null) IncludeMoMComparisonCheckBox.IsEnabled = enabled;
        if (IncludeCaseDetailsCheckBox != null) IncludeCaseDetailsCheckBox.IsEnabled = enabled;
        if (ExportWordButton != null) ExportWordButton.IsEnabled = enabled;
        if (ExportExcelButton != null) ExportExcelButton.IsEnabled = enabled;
        if (ExportBothButton != null) ExportBothButton.IsEnabled = enabled;
        if (CloseButton != null) CloseButton.IsEnabled = enabled;
    }

    private void RememberExportDirectory(string fileOrFolderPath)
    {
        var dir = Directory.Exists(fileOrFolderPath)
            ? fileOrFolderPath
            : Path.GetDirectoryName(fileOrFolderPath);
        if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
        {
            _lastExportDirectory = dir;
            if (OpenExportFolderButton != null)
            {
                OpenExportFolderButton.IsEnabled = true;
            }
        }
    }

    private void ExportWordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isExporting)
        {
            return;
        }

        var request = BuildCurrentRequest();
        var saveDialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "حفظ التقرير الإداري الشهري بصيغة Word",
            Filter = "مستند Word (*.docx)|*.docx",
            DefaultExt = ".docx",
            AddExtension = true,
            FileName = _reportService.GetDefaultWordFileName(request.Year, request.Month)
        };

        if (saveDialog.ShowDialog(this) != true)
        {
            return;
        }

        ExecuteExportWithProgress(
            "تصدير التقرير الإداري الشهري (Word)",
            async (progress, token) =>
            {
                var data = await _reportService.BuildReportDataAsync(request, token);
                _currentReportData = data;
                return await _reportService.ExportMonthlyReportToWordAsync(data, saveDialog.FileName, progress, token);
            },
            successTitle: "تم تصدير تقرير Word الشهري بنجاح",
            formatNameForErrors: "Word");
    }

    private void ExportExcelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isExporting)
        {
            return;
        }

        var request = BuildCurrentRequest();
        // Excel always includes the 4th sheet (شكاوى الشهر) with full monthly complaint details
        request.IncludeCaseDetails = true;

        var saveDialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "حفظ التقرير الإداري الشهري بصيغة Excel",
            Filter = "ملف Excel (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            AddExtension = true,
            FileName = _reportService.GetDefaultExcelFileName(request.Year, request.Month)
        };

        if (saveDialog.ShowDialog(this) != true)
        {
            return;
        }

        ExecuteExportWithProgress(
            "تصدير التقرير الإداري الشهري (Excel)",
            async (progress, token) =>
            {
                var data = await _reportService.BuildReportDataAsync(request, token);
                _currentReportData = data;
                return await _reportService.ExportMonthlyReportToExcelAsync(data, saveDialog.FileName, progress, token);
            },
            successTitle: "تم تصدير تقرير Excel الشهري بنجاح",
            formatNameForErrors: "Excel");
    }

    private void ExportBothButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isExporting)
        {
            return;
        }

        var folderDialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "اختر مجلد حفظ التقرير الإداري الشهري (Word + Excel)",
            Multiselect = false
        };

        if (folderDialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(folderDialog.FolderName))
        {
            return;
        }

        var targetFolder = folderDialog.FolderName;
        var wordRequest = BuildCurrentRequest();
        var excelRequest = BuildCurrentRequest();
        excelRequest.IncludeCaseDetails = true;

        var wordPath = Path.Combine(targetFolder, _reportService.GetDefaultWordFileName(wordRequest.Year, wordRequest.Month));
        var excelPath = Path.Combine(targetFolder, _reportService.GetDefaultExcelFileName(excelRequest.Year, excelRequest.Month));

        ExecuteExportWithProgress(
            "تصدير التقرير الإداري الشهري (Word + Excel)",
            async (progress, token) =>
            {
                progress.Report(new ExportProgressInfo
                {
                    ProcessedRows = 0,
                    TotalRows = 2,
                    StageMessage = "جاري تجهيز بيانات التقرير الشهري...",
                    IsIndeterminate = true
                });

                var excelData = await _reportService.BuildReportDataAsync(excelRequest, token);
                _currentReportData = excelData;

                // Reuse computed dataset for Word, honoring the user's appendix checkbox without a second DB roundtrip
                var wordData = wordRequest.IncludeCaseDetails
                    ? excelData
                    : new MonthlyManagementReportData
                    {
                        Year = excelData.Year,
                        Month = excelData.Month,
                        PeriodStart = excelData.PeriodStart,
                        PeriodEndExclusive = excelData.PeriodEndExclusive,
                        GeneratedAt = excelData.GeneratedAt,
                        PreparedByName = excelData.PreparedByName,
                        IncludeCaseDetails = false,
                        IncludePreviousMonthComparison = excelData.IncludePreviousMonthComparison,
                        ExecutiveKpis = excelData.ExecutiveKpis,
                        DashboardSnapshot = excelData.DashboardSnapshot,
                        StatusBreakdown = excelData.StatusBreakdown,
                        PriorityBreakdown = excelData.PriorityBreakdown,
                        CategoryBreakdown = excelData.CategoryBreakdown,
                        EmployeePerformance = excelData.EmployeePerformance,
                        CorrespondencesSummary = excelData.CorrespondencesSummary,
                        UrgentAndOverdueFocusCases = excelData.UrgentAndOverdueFocusCases,
                        MonthlyCases = new List<MonthlyReportCaseItem>()
                    };

                token.ThrowIfCancellationRequested();
                progress.Report(new ExportProgressInfo
                {
                    ProcessedRows = 0,
                    TotalRows = 2,
                    StageMessage = "جاري إنشاء ملف Word (.docx)...",
                    IsIndeterminate = false
                });
                await _reportService.ExportMonthlyReportToWordAsync(wordData, wordPath, progress: null, token);

                token.ThrowIfCancellationRequested();
                progress.Report(new ExportProgressInfo
                {
                    ProcessedRows = 1,
                    TotalRows = 2,
                    StageMessage = "جاري إنشاء مصنف Excel (.xlsx)...",
                    IsIndeterminate = false
                });
                await _reportService.ExportMonthlyReportToExcelAsync(excelData, excelPath, progress: null, token);

                progress.Report(new ExportProgressInfo
                {
                    ProcessedRows = 2,
                    TotalRows = 2,
                    StageMessage = "اكتمل تصدير ملفي Word وExcel بنجاح",
                    IsIndeterminate = false
                });

                return targetFolder;
            },
            successTitle: "تم تصدير تقريري Word وExcel بنجاح",
            formatNameForErrors: "Word وExcel");
    }

    private void ExecuteExportWithProgress(
        string dialogTitle,
        Func<IProgress<ExportProgressInfo>, CancellationToken, Task<string>> operation,
        string successTitle,
        string formatNameForErrors)
    {
        _isExporting = true;
        SetExportControlsEnabled(false);

        try
        {
            var progressDialog = new ExportProgressDialog(dialogTitle, operation)
            {
                Owner = this
            };

            progressDialog.ShowDialog();

            if (progressDialog.WasCancelled)
            {
                _notificationService.ShowWarning("تم إلغاء عملية التصدير ولم يتم حفظ أي ملف غير مكتمل.");
                return;
            }

            if (progressDialog.ExportException != null)
            {
                if (progressDialog.ExportException is IOException)
                {
                    _notificationService.ShowError(
                        $"تعذر حفظ تقرير {formatNameForErrors}",
                        "الملف مفتوح حالياً في برنامج آخر (مثل Word أو Excel). يرجى إغلاقه أو اختيار اسم مختلف ثم المحاولة مرة أخرى.",
                        "أغلق الملف المفتوح وأعد المحاولة");
                    return;
                }

                _notificationService.ShowFileError($"تصدير التقرير الإداري الشهري ({formatNameForErrors})", progressDialog.ExportException);
                return;
            }

            if (progressDialog.IsCompleted && !string.IsNullOrWhiteSpace(progressDialog.ResultFilePath))
            {
                RememberExportDirectory(progressDialog.ResultFilePath);
                if (_currentReportData != null)
                {
                    ApplyPreviewToUi(_currentReportData);
                }

                _notificationService.ShowSuccess(
                    successTitle,
                    $"تم الحفظ في:\n{progressDialog.ResultFilePath}");
            }
        }
        catch (Exception ex)
        {
            _notificationService.ShowFileError($"تصدير التقرير الإداري الشهري ({formatNameForErrors})", ex);
        }
        finally
        {
            _isExporting = false;
            SetExportControlsEnabled(true);
        }
    }

    private void OpenExportFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastExportDirectory) || !Directory.Exists(_lastExportDirectory))
        {
            _notificationService.ShowWarning("مجلد التصدير لم يعد متاحاً على القرص.");
            if (OpenExportFolderButton != null)
            {
                OpenExportFolderButton.IsEnabled = false;
            }

            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_lastExportDirectory}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            _notificationService.ShowFileError("فتح مجلد التصدير", ex);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isExporting)
        {
            Close();
        }
    }
}
