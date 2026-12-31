using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfCursors = System.Windows.Input.Cursors;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class AllCasesWindow : System.Windows.Window
    {
        private static readonly string[] DefaultStatuses = { CaseStatuses.New, CaseStatuses.InProgress, CaseStatuses.Solved, CaseStatuses.Closed };

        private readonly ICaseService _caseService;
        private readonly ICaseExportService _caseExportService;
        private readonly IEmployeeService _employeeService;
        private readonly IFileManagerService _fileManagerService;
        private readonly IPrintService _printService;
        private readonly IWordExportService? _wordExportService;
        private readonly NotificationService _notificationService;

        private List<Case> _allCases = new();
        private List<Case> _filteredCases = new();
        private bool _isUpdatingFilters;
        private bool _isOpeningCase;

        public bool HasChanges { get; private set; }

        public AllCasesWindow(
            ICaseService caseService,
            ICaseExportService caseExportService,
            IEmployeeService employeeService,
            IFileManagerService fileManagerService,
            IPrintService printService,
            IWordExportService? wordExportService = null)
        {
            InitializeComponent();
            _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
            _caseExportService = caseExportService ?? throw new ArgumentNullException(nameof(caseExportService));
            _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
            _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
            _printService = printService ?? throw new ArgumentNullException(nameof(printService));
            _wordExportService = wordExportService ?? (System.Windows.Application.Current as App)?.Services.GetService(typeof(IWordExportService)) as IWordExportService;
            _notificationService = new NotificationService(this);

            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += AllCasesWindow_Loaded;
            PreviewKeyDown += AllCasesWindow_PreviewKeyDown;
        }

        private async void AllCasesWindow_Loaded(object sender, RoutedEventArgs e)
        {
            WindowBoundsHelper.ClampToWorkArea(this);
            await ReloadAfterDatabaseRestoreAsync();
        }

        private void AllCasesWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                // Let Esc close an open ComboBox dropdown first instead of closing the window
                if (IsAnyFilterDropDownOpen())
                {
                    return;
                }

                e.Handled = true;
                Close();
            }
        }

        private bool IsAnyFilterDropDownOpen()
        {
            return (StatusFilterComboBox?.IsDropDownOpen ?? false)
                || (YearFilterComboBox?.IsDropDownOpen ?? false)
                || (MonthFilterComboBox?.IsDropDownOpen ?? false)
                || (PriorityFilterComboBox?.IsDropDownOpen ?? false)
                || (AgingFilterComboBox?.IsDropDownOpen ?? false);
        }

        public async Task ReloadAfterDatabaseRestoreAsync()
        {
            try
            {
                List<Case> cases;
                using (BusyScope.Enter(ExportButton, PrintButton))
                {
                    cases = (await _caseService.GetAllCasesAsync()).ToList();
                }
                _allCases = cases;

                await Dispatcher.InvokeAsync(() =>
                {
                    PopulateFilterOptions();
                    ApplyFilters();
                });
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"خطأ في تحميل الشكاوى:\n{ex.Message}",
                    "خطأ في التحميل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void PopulateFilterOptions()
        {
            var previousStatus = StatusFilterComboBox.SelectedItem as string;
            var previousYear = YearFilterComboBox.SelectedItem as string;
            var previousMonth = MonthFilterComboBox.SelectedItem as string;
            var previousPriority = PriorityFilterComboBox.SelectedItem as string;
            var previousAging = AgingFilterComboBox.SelectedItem as string;

            var statuses = new List<string> { CaseFilterHelper.AllSentinel };
            statuses.AddRange(DefaultStatuses);
            foreach (var status in _allCases
                .Select(c => c.Status?.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(s => s, StringComparer.Ordinal))
            {
                if (!statuses.Contains(status!, StringComparer.Ordinal))
                {
                    statuses.Add(status!);
                }
            }

            var years = new List<string> { CaseFilterHelper.AllSentinel };
            years.AddRange(_allCases
                .Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value != DateTime.MinValue && c.CreatedDate.Value.Year > 1)
                .Select(c => c.CreatedDate!.Value.Year)
                .Distinct()
                .OrderByDescending(y => y)
                .Select(y => y.ToString()));

            var months = CaseNumberHelper.GetMonthFilterOptions().ToList();

            var priorities = new List<string> { CaseFilterHelper.AllSentinel };
            priorities.AddRange(CasePriorities.All);
            var agingOptions = CaseAgingHelper.FilterOptions.ToList();

            _isUpdatingFilters = true;
            try
            {
                StatusFilterComboBox.ItemsSource = statuses;
                StatusFilterComboBox.SelectedItem =
                    !string.IsNullOrWhiteSpace(previousStatus) && statuses.Contains(previousStatus)
                        ? previousStatus
                        : CaseFilterHelper.AllSentinel;

                YearFilterComboBox.ItemsSource = years;
                YearFilterComboBox.SelectedItem =
                    !string.IsNullOrWhiteSpace(previousYear) && years.Contains(previousYear)
                        ? previousYear
                        : CaseFilterHelper.AllSentinel;

                MonthFilterComboBox.ItemsSource = months;
                MonthFilterComboBox.SelectedItem =
                    !string.IsNullOrWhiteSpace(previousMonth) && months.Contains(previousMonth)
                        ? previousMonth
                        : CaseFilterHelper.AllSentinel;

                PriorityFilterComboBox.ItemsSource = priorities;
                PriorityFilterComboBox.SelectedItem =
                    !string.IsNullOrWhiteSpace(previousPriority) && priorities.Contains(previousPriority)
                        ? previousPriority
                        : CaseFilterHelper.AllSentinel;

                AgingFilterComboBox.ItemsSource = agingOptions;
                AgingFilterComboBox.SelectedItem =
                    !string.IsNullOrWhiteSpace(previousAging) && agingOptions.Contains(previousAging)
                        ? previousAging
                        : CaseFilterHelper.AllSentinel;
            }
            finally
            {
                _isUpdatingFilters = false;
            }
        }

        private void ApplyFilters()
        {
            if (_isUpdatingFilters)
            {
                return;
            }

            var searchTerm = SearchTextBox?.Text?.Trim() ?? string.Empty;
            var statusFilter = StatusFilterComboBox?.SelectedItem as string;
            var yearFilter = YearFilterComboBox?.SelectedItem as string;
            var monthFilter = MonthFilterComboBox?.SelectedItem as string;
            var priorityFilter = PriorityFilterComboBox?.SelectedItem as string;
            var agingFilter = AgingFilterComboBox?.SelectedItem as string;

            _filteredCases = _allCases
                .Where(c => MatchesAllCasesFilter(c, searchTerm, statusFilter, yearFilter, monthFilter, priorityFilter, agingFilter))
                .ToList();

            CasesDataGrid.ItemsSource = null;
            CasesDataGrid.ItemsSource = _filteredCases;

            UpdateCountAndEmptyState();
            UpdateSubscriberProfileButtonState();
        }

        private static bool MatchesAllCasesFilter(
            Case caseItem,
            string searchTerm,
            string? statusFilter,
            string? yearFilter,
            string? monthFilter,
            string? priorityFilter,
            string? agingFilter)
        {
            if (!string.IsNullOrWhiteSpace(searchTerm))
            {
                var normalizedSearch = ArabicTextNormalizer.Normalize(searchTerm);
                bool matchesCaseNumber = CaseNumberHelper.MatchesSearch(caseItem.CaseNumber, searchTerm);
                bool matchesCustomer = ArabicTextNormalizer.ContainsPreNormalized(caseItem.CustomerName, normalizedSearch);
                bool matchesTitle = ArabicTextNormalizer.ContainsPreNormalized(caseItem.Title, normalizedSearch);
                bool matchesSubscriber = SubscriberNumberFormatter.MatchesSearch(caseItem.SubscriberNumber, searchTerm);
                bool matchesPhone = CaseFilterHelper.MatchesPhone(caseItem.Phone, searchTerm);
                bool matchesAddress = ArabicTextNormalizer.ContainsPreNormalized(caseItem.Address, normalizedSearch);
                bool matchesDescription = ArabicTextNormalizer.ContainsPreNormalized(caseItem.ProblemDescription, normalizedSearch);
                bool matchesActions = ArabicTextNormalizer.ContainsPreNormalized(caseItem.ActionsTaken, normalizedSearch);
                bool matchesCategory = ArabicTextNormalizer.ContainsPreNormalized(caseItem.Category?.CategoryName, normalizedSearch);
                bool matchesResponsible = ArabicTextNormalizer.ContainsPreNormalized(caseItem.ResponsibleEmployee?.Name, normalizedSearch);

                if (!matchesCaseNumber && !matchesCustomer && !matchesTitle && !matchesSubscriber &&
                    !matchesPhone && !matchesAddress && !matchesDescription && !matchesActions &&
                    !matchesCategory && !matchesResponsible)
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(statusFilter) &&
                !string.Equals(statusFilter, CaseFilterHelper.AllSentinel, StringComparison.Ordinal) &&
                !string.Equals(caseItem.Status, statusFilter, StringComparison.Ordinal))
            {
                return false;
            }

            var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(caseItem);
            if (!string.IsNullOrWhiteSpace(yearFilter) &&
                !string.Equals(yearFilter, CaseFilterHelper.AllSentinel, StringComparison.Ordinal))
            {
                if (!effectiveDate.HasValue || effectiveDate.Value.Year.ToString() != yearFilter)
                {
                    return false;
                }
            }

            if (CaseNumberHelper.TryParseMonthFilter(monthFilter, out int targetMonth))
            {
                if (!effectiveDate.HasValue || effectiveDate.Value.Month != targetMonth)
                {
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(priorityFilter) &&
                !string.Equals(priorityFilter, CaseFilterHelper.AllSentinel, StringComparison.Ordinal))
            {
                var normalizedPriority = CasePriorities.Normalize(caseItem.Priority);
                if (!string.Equals(normalizedPriority, priorityFilter, StringComparison.Ordinal))
                {
                    return false;
                }
            }

            if (!CaseAgingHelper.MatchesAgingFilter(caseItem, agingFilter))
            {
                return false;
            }

            return true;
        }

        private void UpdateSubscriberProfileButtonState()
        {
            if (OpenSubscriberProfileButton == null)
            {
                return;
            }

            bool hasSubscriber = CasesDataGrid?.SelectedItem is Case selected &&
                                 !string.IsNullOrWhiteSpace(selected.SubscriberNumber);
            OpenSubscriberProfileButton.IsEnabled = hasSubscriber;
            OpenSubscriberProfileButton.ToolTip = hasSubscriber
                ? "عرض ملف المشترك وتاريخ جميع شكاواه"
                : "اختر شكوى تحتوي على رقم مشترك لعرض ملف المشترك وتاريخ شكاواه";
        }

        private void CasesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateSubscriberProfileButtonState();
        }

        private async void OpenSubscriberProfileButton_Click(object sender, RoutedEventArgs e)
        {
            if (CasesDataGrid.SelectedItem is not Case selected ||
                string.IsNullOrWhiteSpace(selected.SubscriberNumber))
            {
                return;
            }

            var profileWindow = new SubscriberProfileWindow(_caseService, _employeeService, _fileManagerService)
            {
                Owner = this
            };
            if (selected.CustomerId.HasValue && selected.CustomerId.Value > 0)
            {
                profileWindow.InitializeForCustomerId(selected.CustomerId.Value, selected.SubscriberNumber);
            }
            else
            {
                profileWindow.InitializeForSubscriberNumber(selected.SubscriberNumber);
            }

            profileWindow.ShowDialog();
            if (profileWindow.HasChanges)
            {
                HasChanges = true;
                await ReloadAfterDatabaseRestoreAsync();
            }
        }

        private void UpdateCountAndEmptyState()
        {
            int filteredCount = _filteredCases.Count;
            int totalCount = _allCases.Count;

            CountTextBlock.Text = $"عرض {filteredCount} من إجمالي {totalCount} شكوى";

            if (filteredCount == 0)
            {
                if (totalCount == 0)
                {
                    EmptyStateTitleTextBlock.Text = "لا توجد شكاوى مسجلة في النظام حالياً";
                    EmptyStateHintTextBlock.Text = "ابدأ بإضافة شكوى جديدة من الشاشة الرئيسية.";
                }
                else
                {
                    EmptyStateTitleTextBlock.Text = "لا توجد شكاوى مطابقة للبحث أو الفلاتر الحالية";
                    EmptyStateHintTextBlock.Text = "جرّب تعديل نص البحث أو اضغط على «مسح الفلاتر» لعرض جميع الشكاوى.";
                }

                EmptyStatePanel.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyStatePanel.Visibility = Visibility.Collapsed;
            }
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilters();
        }

        private void FilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyFilters();
        }

        private void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
        {
            _isUpdatingFilters = true;
            try
            {
                SearchTextBox.Text = string.Empty;
                if (StatusFilterComboBox.Items.Count > 0) StatusFilterComboBox.SelectedIndex = 0;
                if (YearFilterComboBox.Items.Count > 0) YearFilterComboBox.SelectedIndex = 0;
                if (MonthFilterComboBox.Items.Count > 0) MonthFilterComboBox.SelectedIndex = 0;
                if (PriorityFilterComboBox.Items.Count > 0) PriorityFilterComboBox.SelectedIndex = 0;
                if (AgingFilterComboBox.Items.Count > 0) AgingFilterComboBox.SelectedIndex = 0;
            }
            finally
            {
                _isUpdatingFilters = false;
            }

            ApplyFilters();
        }

        private async void CasesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_isOpeningCase)
            {
                return;
            }

            if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
            {
                return;
            }

            if (CasesDataGrid.SelectedItem is not Case selectedCase)
            {
                return;
            }

            _isOpeningCase = true;
            try
            {
                Case? fullCase;
                using (BusyScope.Enter())
                {
                    fullCase = await _caseService.GetCaseByIdAsync(selectedCase.Id);
                }

                if (fullCase == null)
                {
                    WpfMessageBox.Show(
                        "هذه الشكوى غير موجودة حالياً في قاعدة البيانات، قد تكون حُذفت.",
                        "الشكوى غير موجودة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    await ReloadAfterDatabaseRestoreAsync();
                    return;
                }

                var detailWindow = new CaseDetailWindow(_caseService, _employeeService, _fileManagerService, fullCase)
                {
                    Owner = this
                };

                if (detailWindow.ShowDialog() == true)
                {
                    HasChanges = true;
                    await ReloadAfterDatabaseRestoreAsync();
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"حدث خطأ أثناء فتح تفاصيل الشكوى:\n{ex.Message}",
                    "خطأ في فتح الشكوى",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _isOpeningCase = false;
            }
        }

        private void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            var rowsToExport = _filteredCases.ToList();
            if (rowsToExport.Count == 0)
            {
                WpfMessageBox.Show(
                    "لا توجد شكاوى معروضة حالياً للتصدير. عدّل الفلاتر أو امسحها وحاول مرة أخرى.",
                    "لا توجد بيانات للتصدير",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var saveFileDialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "تصدير الشكاوى المعروضة",
                Filter = "ملف Excel (*.xlsx)|*.xlsx|ملف CSV (*.csv)|*.csv",
                FilterIndex = 1,
                DefaultExt = ".xlsx",
                AddExtension = true,
                FileName = $"all_cases_export_{DateTime.Now:yyyyMMdd_HHmmss}"
            };

            if (saveFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var filePath = saveFileDialog.FileName;
            var extension = Path.GetExtension(filePath);
            bool exportAsCsv;

            if (string.Equals(extension, ".csv", StringComparison.OrdinalIgnoreCase))
            {
                exportAsCsv = true;
            }
            else if (string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase))
            {
                exportAsCsv = false;
            }
            else
            {
                exportAsCsv = saveFileDialog.FilterIndex == 2;
                filePath += exportAsCsv ? ".csv" : ".xlsx";
            }

            try
            {
                var filterSummary = BuildActiveFilterSummary();
                var progressDialog = new ExportProgressDialog(
                    exportAsCsv ? "تصدير الشكاوى إلى CSV" : "تصدير الشكاوى إلى Excel (مؤشرات وتفاصيل)",
                    (progress, token) => exportAsCsv
                        ? _caseExportService.ExportCasesToCsvAsync(rowsToExport, filePath, progress, token)
                        : _caseExportService.ExportCasesWorkbookWithKpiAsync(
                            rowsToExport,
                            filePath,
                            reportTitle: "ملخص مؤشرات الشكاوى المعروضة",
                            filterSummary: filterSummary,
                            progress: progress,
                            cancellationToken: token))
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService.ShowWarning("تم إلغاء عملية التصدير ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService.ShowError(
                            "تعذر حفظ الملف",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Excel). يرجى إغلاقه أو اختيار اسم مختلف والمحاولة مرة أخرى.",
                            "أغلق الملف ثم أعد المحاولة");
                        return;
                    }

                    _notificationService.ShowFileError("تصدير البيانات", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    _notificationService.ShowSuccess(
                        "تم التصدير بنجاح",
                        $"تم تصدير {rowsToExport.Count} شكوى بنجاح إلى:\n{filePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowFileError("تصدير البيانات", ex);
            }
        }

        private void ExportWordSummaryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_wordExportService == null)
            {
                _notificationService.ShowWarning("خدمة تصدير Word غير متاحة حالياً.");
                return;
            }

            var rowsToExport = _filteredCases.ToList();
            if (rowsToExport.Count == 0)
            {
                _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً لتصدير الملخص الإداري.");
                return;
            }

            var saveFileDialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "حفظ الملخص الإداري للشكاوى بصيغة Word",
                Filter = "مستند Word (*.docx)|*.docx",
                DefaultExt = ".docx",
                AddExtension = true,
                FileName = $"ملخص_إداري_للشكاوى_{DateTime.Now:yyyyMMdd_HHmmss}.docx"
            };

            if (saveFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var filePath = saveFileDialog.FileName;
            if (!string.Equals(Path.GetExtension(filePath), ".docx", StringComparison.OrdinalIgnoreCase))
            {
                filePath += ".docx";
            }

            try
            {
                var filterSummary = BuildActiveFilterSummary();
                var progressDialog = new ExportProgressDialog(
                    "تصدير الملخص الإداري بصيغة Word",
                    (progress, token) => _wordExportService.ExportManagementSummaryToWordAsync(
                        rowsToExport,
                        filePath,
                        reportTitle: "الملخص الإداري للشكاوى المعروضة",
                        filterSummary: filterSummary,
                        statistics: null,
                        progress: progress,
                        cancellationToken: token))
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService.ShowWarning("تم إلغاء تصدير الملخص الإداري ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService.ShowError(
                            "تعذر حفظ ملف Word",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Microsoft Word). يرجى إغلاقه والمحاولة مرة أخرى.",
                            "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
                        return;
                    }

                    _notificationService.ShowFileError("تصدير الملخص الإداري بصيغة Word", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    _notificationService.ShowSuccess(
                        "تم تصدير الملخص الإداري Word بنجاح",
                        $"تم تصدير {rowsToExport.Count} شكوى إلى:\n{filePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowFileError("تصدير الملخص الإداري بصيغة Word", ex);
            }
        }

        private string BuildActiveFilterSummary()
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(SearchTextBox?.Text))
            {
                parts.Add($"بحث: {SearchTextBox.Text.Trim()}");
            }
            if (StatusFilterComboBox?.SelectedItem is string st && st != CaseFilterHelper.AllSentinel)
            {
                parts.Add($"الحالة: {st}");
            }
            if (YearFilterComboBox?.SelectedItem is string yr && yr != CaseFilterHelper.AllSentinel)
            {
                parts.Add($"السنة: {yr}");
            }
            if (MonthFilterComboBox?.SelectedItem is string mo && mo != CaseFilterHelper.AllSentinel)
            {
                parts.Add($"الشهر: {mo}");
            }
            if (PriorityFilterComboBox?.SelectedItem is string pr && pr != CaseFilterHelper.AllSentinel)
            {
                parts.Add($"الأولوية: {pr}");
            }
            if (AgingFilterComboBox?.SelectedItem is string ag && ag != CaseFilterHelper.AllSentinel)
            {
                parts.Add($"عمر النشطة: {ag}");
            }

            return parts.Count == 0 ? "جميع الشكاوى" : string.Join(" | ", parts);
        }

        private void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            var rowsToPrint = _filteredCases.ToList();
            if (rowsToPrint.Count == 0)
            {
                WpfMessageBox.Show(
                    "لا توجد شكاوى معروضة حالياً للطباعة. عدّل الفلاتر أو امسحها وحاول مرة أخرى.",
                    "لا توجد بيانات للطباعة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            try
            {
                var previewWindow = new PrintPreviewWindow(_printService, rowsToPrint, "تقرير قائمة الشكاوى المعروضة")
                {
                    Owner = this
                };
                previewWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر فتح معاينة الطباعة:\n{ex.Message}",
                    "خطأ في الطباعة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
        {
            var current = child;
            while (current != null)
            {
                if (current is T target)
                {
                    return target;
                }

                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }

            return null;
        }
    }
}
