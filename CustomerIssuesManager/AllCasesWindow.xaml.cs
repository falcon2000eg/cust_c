using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class AllCasesWindow : System.Windows.Window
    {
        private static readonly string[] DefaultStatuses = { CaseStatuses.New, CaseStatuses.InProgress, CaseStatuses.Solved, CaseStatuses.Closed };

        private const string BulkActionStatus = "تغيير الحالة";
        private const string BulkActionAssignEmployee = "تعيين الموظف المسؤول";
        private const string BulkActionCategory = "تغيير التصنيف";
        private const string BulkActionPriority = "تغيير الأولوية";

        private sealed class BulkTargetOption
        {
            public required string Label { get; init; }
            public object? Value { get; init; }
        }

        private sealed class SelectableCaseListRow : INotifyPropertyChanged
        {
            private bool _isSelected;

            public CaseListItem Item { get; }

            public SelectableCaseListRow(CaseListItem item, bool isSelected)
            {
                Item = item;
                _isSelected = isSelected;
            }

            public bool IsSelected
            {
                get => _isSelected;
                set
                {
                    if (_isSelected != value)
                    {
                        _isSelected = value;
                        OnPropertyChanged();
                    }
                }
            }

            public int Id => Item.Id;
            public string? CaseNumber => Item.CaseNumber;
            public string CustomerName => Item.CustomerName;
            public string? Title => Item.Title;
            public string? SubscriberNumber => Item.SubscriberNumber;
            public int? CustomerId => Item.CustomerId;
            public string CategoryName => Item.CategoryName;
            public string Status => Item.Status;
            public string Priority => Item.Priority;
            public string? ResponsibleEmployeeName => Item.ResponsibleEmployeeName;
            public DateTime? CreatedDate => Item.CreatedDate;
            public string? Address => Item.Address;
            public string? ProblemDescription => Item.ProblemDescription;

            public event PropertyChangedEventHandler? PropertyChanged;

            private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        private readonly ICaseService _caseService;
        private readonly ICaseExportService _caseExportService;
        private readonly IEmployeeService _employeeService;
        private readonly IFileManagerService _fileManagerService;
        private readonly IPrintService _printService;
        private readonly ICurrentUserSession _currentUserSession;
        private readonly IBulkCaseOperationsService _bulkCaseOperationsService;
        private readonly IServiceProvider _serviceProvider;
        private readonly IWordExportService? _wordExportService;
        private readonly NotificationService _notificationService;
        private readonly DispatcherTimer _searchDebounceTimer;

        private List<CaseListItem> _allCases = new();
        private List<CaseListItem> _filteredCases = new();
        private List<SelectableCaseListRow> _visibleRows = new();
        private readonly HashSet<int> _selectedCaseIds = new();
        private List<IssueCategory> _activeCategories = new();
        private List<Employee> _activeEmployees = new();

        private bool _isUpdatingFilters;
        private bool _isOpeningCase;
        private bool _isRunningBulkOperation;

        public bool HasChanges { get; private set; }

        public AllCasesWindow(
            ICaseService caseService,
            ICaseExportService caseExportService,
            IEmployeeService employeeService,
            IFileManagerService fileManagerService,
            IPrintService printService,
            ICurrentUserSession currentUserSession,
            IBulkCaseOperationsService bulkCaseOperationsService,
            IServiceProvider serviceProvider,
            IWordExportService? wordExportService = null)
            : this(
                caseService,
                caseExportService,
                employeeService,
                fileManagerService,
                printService,
                currentUserSession,
                bulkCaseOperationsService,
                serviceProvider,
                preloadedResources: null,
                wordExportService: wordExportService)
        {
        }

        internal AllCasesWindow(
            ICaseService caseService,
            ICaseExportService caseExportService,
            IEmployeeService employeeService,
            IFileManagerService fileManagerService,
            IPrintService printService,
            ICurrentUserSession currentUserSession,
            IBulkCaseOperationsService bulkCaseOperationsService,
            IServiceProvider serviceProvider,
            ResourceDictionary? preloadedResources,
            IWordExportService? wordExportService = null)
        {
            if (preloadedResources != null)
            {
                Resources.MergedDictionaries.Add(preloadedResources);
            }

            InitializeComponent();
            _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
            _caseExportService = caseExportService ?? throw new ArgumentNullException(nameof(caseExportService));
            _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
            _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
            _printService = printService ?? throw new ArgumentNullException(nameof(printService));
            _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
            _bulkCaseOperationsService = bulkCaseOperationsService ?? throw new ArgumentNullException(nameof(bulkCaseOperationsService));
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _wordExportService = wordExportService ?? _serviceProvider.GetService<IWordExportService>();
            _notificationService = new NotificationService(this);
            _searchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _searchDebounceTimer.Tick += (_, _) =>
            {
                _searchDebounceTimer.Stop();
                ApplyFilters();
            };

            InitializeAdminBulkUi();
            _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;

            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += AllCasesWindow_Loaded;
            Closed += (_, _) =>
            {
                _isWindowClosed = true;
                _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
                _searchDebounceTimer.Stop();
            };
            PreviewKeyDown += AllCasesWindow_PreviewKeyDown;
        }

        private bool _isWindowClosed;

        private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
        {
            if (_isWindowClosed)
            {
                return;
            }

            _ = Dispatcher.InvokeAsync(() =>
            {
                if (_isWindowClosed)
                {
                    return;
                }

                InitializeAdminBulkUi();
            });
        }

        private void InitializeAdminBulkUi()
        {
            bool isAdmin = _currentUserSession.IsAdmin;
            var adminVisibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;

            AdminBulkActionsBar.Visibility = adminVisibility;
            SelectionCheckBoxColumn.Visibility = adminVisibility;
            ImportExcelButton.Visibility = adminVisibility;
            ImportExcelButton.IsEnabled = isAdmin;

            if (isAdmin)
            {
                BulkActionTypeComboBox.ItemsSource = new[]
                {
                    BulkActionStatus,
                    BulkActionAssignEmployee,
                    BulkActionCategory,
                    BulkActionPriority
                };
                BulkActionTypeComboBox.SelectedIndex = 0;
            }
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

                if (_isRunningBulkOperation)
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
                || (AgingFilterComboBox?.IsDropDownOpen ?? false)
                || (BulkActionTypeComboBox?.IsDropDownOpen ?? false)
                || (BulkActionValueComboBox?.IsDropDownOpen ?? false);
        }

        public async Task RefreshCategoriesAsync()
        {
            try
            {
                var activeCategories = await _caseService.GetActiveCategoriesAsync();
                _activeCategories = activeCategories;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isWindowClosed) return;
                    PopulateFilterOptions();
                    if (_currentUserSession.IsAdmin)
                    {
                        PopulateBulkTargetValues();
                    }
                    ApplyFilters();
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AllCasesWindow.RefreshCategoriesAsync error: {ex.Message}");
            }
        }

        public async Task RefreshEmployeesAsync()
        {
            try
            {
                var allEmployees = await _employeeService.GetAllEmployeesAsync();
                _activeEmployees = allEmployees
                    .Where(emp => emp.IsActive)
                    .OrderBy(emp => emp.Name)
                    .ToList();
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isWindowClosed) return;
                    PopulateFilterOptions();
                    if (_currentUserSession.IsAdmin)
                    {
                        PopulateBulkTargetValues();
                    }
                    ApplyFilters();
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"AllCasesWindow.RefreshEmployeesAsync error: {ex.Message}");
            }
        }

        public async Task ReloadAfterDatabaseRestoreAsync()
        {
            try
            {
                List<CaseListItem> cases;
                List<IssueCategory> activeCategories = _activeCategories;
                List<Employee> activeEmployees = _activeEmployees;

                using (BusyScope.Enter(ExportButton, PrintButton, ImportExcelButton))
                {
                    cases = await _caseService.GetCaseListItemsAsync(includeSummaryDetails: true);
                    if (_currentUserSession.IsAdmin)
                    {
                        activeCategories = await _caseService.GetActiveCategoriesAsync();
                        var allEmployees = await _employeeService.GetAllEmployeesAsync();
                        activeEmployees = allEmployees
                            .Where(emp => emp.IsActive)
                            .OrderBy(emp => emp.Name)
                            .ToList();
                    }
                }

                _allCases = cases;
                _activeCategories = activeCategories;
                _activeEmployees = activeEmployees;

                await Dispatcher.InvokeAsync(() =>
                {
                    InitializeAdminBulkUi();
                    PopulateFilterOptions();
                    if (_currentUserSession.IsAdmin)
                    {
                        PopulateBulkTargetValues();
                    }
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
                .Select(c => CaseAgingHelper.GetEffectiveCaseDate(c.ReceivedDate, c.CreatedDate))
                .Where(d => d.HasValue)
                .Select(d => d!.Value.Year)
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

            var compiled = CaseFilterHelper.CompileFilter(
                searchTerm,
                searchType: CaseFilterHelper.AllSentinel,
                yearFilter: yearFilter,
                statusFilter: statusFilter,
                categoryFilter: CaseFilterHelper.AllSentinel,
                priorityFilter: priorityFilter,
                responsibleEmployeeFilter: CaseFilterHelper.AllSentinel,
                monthFilter: monthFilter,
                agingFilter: agingFilter,
                includeFullText: true);

            _filteredCases = CaseFilterHelper.FilterCaseListItems(_allCases, compiled);

            // Guardrail: Prune selection strictly to currently visible filtered rows so hidden rows are NEVER mutated
            var visibleIdSet = new HashSet<int>(_filteredCases.Select(c => c.Id));
            _selectedCaseIds.IntersectWith(visibleIdSet);

            _visibleRows = _filteredCases
                .Select(c => new SelectableCaseListRow(c, _selectedCaseIds.Contains(c.Id)))
                .ToList();

            CasesDataGrid.ItemsSource = null;
            CasesDataGrid.ItemsSource = _visibleRows;

            UpdateCountAndEmptyState();
            UpdateSubscriberProfileButtonState();
            UpdateBulkSelectionUiState();
        }

        private void PopulateBulkTargetValues()
        {
            if (!_currentUserSession.IsAdmin || BulkActionTypeComboBox == null || BulkActionValueComboBox == null)
            {
                return;
            }

            var action = BulkActionTypeComboBox.SelectedItem as string ?? BulkActionStatus;
            var options = new List<BulkTargetOption>();

            switch (action)
            {
                case BulkActionStatus:
                    options.AddRange(CaseStatuses.All.Select(s => new BulkTargetOption { Label = s, Value = s }));
                    break;
                case BulkActionAssignEmployee:
                    options.Add(new BulkTargetOption { Label = "غير محدد (إلغاء التعيين)", Value = null });
                    options.AddRange(_activeEmployees.Select(emp => new BulkTargetOption { Label = emp.Name, Value = emp.Id }));
                    break;
                case BulkActionCategory:
                    options.AddRange(_activeCategories.Select(cat => new BulkTargetOption { Label = cat.CategoryName, Value = cat.Id }));
                    break;
                case BulkActionPriority:
                    options.AddRange(CasePriorities.All.Select(p => new BulkTargetOption { Label = p, Value = p }));
                    break;
            }

            BulkActionValueComboBox.ItemsSource = options;
            BulkActionValueComboBox.SelectedIndex = options.Count > 0 ? 0 : -1;
            UpdateBulkSelectionUiState();
        }

        private List<int> GetVisibleSelectedCaseIds() =>
            _visibleRows.Where(r => r.IsSelected).Select(r => r.Id).ToList();

        private void UpdateBulkSelectionUiState()
        {
            if (!_currentUserSession.IsAdmin)
            {
                return;
            }

            int selectedCount = _visibleRows.Count(r => r.IsSelected);
            SelectedCountBadgeTextBlock.Text = $"المحدد: {selectedCount} شكوى";

            bool hasSelection = selectedCount > 0 && !_isRunningBulkOperation;
            bool hasTargetValue = BulkActionValueComboBox?.SelectedItem is BulkTargetOption;

            SelectAllVisibleButton.IsEnabled = !_isRunningBulkOperation && _visibleRows.Count > 0;
            ClearSelectionButton.IsEnabled = hasSelection;
            ExecuteBulkActionButton.IsEnabled = hasSelection && hasTargetValue;
            BulkSoftDeleteButton.IsEnabled = hasSelection;
        }

        private void RowSelectionCheckBox_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.CheckBox cb && cb.DataContext is SelectableCaseListRow row)
            {
                if (row.IsSelected)
                {
                    _selectedCaseIds.Add(row.Id);
                }
                else
                {
                    _selectedCaseIds.Remove(row.Id);
                }

                UpdateBulkSelectionUiState();
            }
        }

        private void SelectAllVisibleButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin || _isRunningBulkOperation)
            {
                return;
            }

            _selectedCaseIds.Clear();
            foreach (var row in _visibleRows)
            {
                row.IsSelected = true;
                _selectedCaseIds.Add(row.Id);
            }

            UpdateBulkSelectionUiState();
        }

        private void ClearSelectionButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin || _isRunningBulkOperation)
            {
                return;
            }

            _selectedCaseIds.Clear();
            foreach (var row in _visibleRows)
            {
                row.IsSelected = false;
            }

            UpdateBulkSelectionUiState();
        }

        private void BulkActionTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            PopulateBulkTargetValues();
        }

        private void BulkActionValueComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateBulkSelectionUiState();
        }

        private async void ExecuteBulkActionButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin || _isRunningBulkOperation)
            {
                return;
            }

            var selectedIds = GetVisibleSelectedCaseIds();
            if (selectedIds.Count == 0 || BulkActionValueComboBox.SelectedItem is not BulkTargetOption targetOption)
            {
                return;
            }

            var action = BulkActionTypeComboBox.SelectedItem as string ?? BulkActionStatus;

            var confirmMessage =
                $"هل تريد تنفيذ العملية الجماعية التالية على {selectedIds.Count} شكوى محددة؟\n\n" +
                $"• الإجراء: {action}\n" +
                $"• القيمة الجديدة: {targetOption.Label}\n\n" +
                "سيتم تنفيذ العملية داخل معاملة واحدة وتسجيل كافة التفاصيل في سجل التدقيق.";

            bool confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد العملية الجماعية",
                confirmMessage,
                confirmButtonText: "نعم، تنفيذ الإجراء",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Warning,
                isDestructive: false);

            if (!confirmed)
            {
                return;
            }

            await RunBulkOperationAsync(async () => action switch
            {
                BulkActionStatus => await _bulkCaseOperationsService.BulkUpdateStatusAsync(selectedIds, (string)targetOption.Value!),
                BulkActionAssignEmployee => await _bulkCaseOperationsService.BulkAssignEmployeeAsync(selectedIds, (int?)targetOption.Value),
                BulkActionCategory => await _bulkCaseOperationsService.BulkUpdateCategoryAsync(selectedIds, (int)targetOption.Value!),
                BulkActionPriority => await _bulkCaseOperationsService.BulkUpdatePriorityAsync(selectedIds, (string)targetOption.Value!),
                _ => throw new InvalidOperationException("نوع العملية الجماعية غير مدعوم.")
            });
        }

        private async void BulkSoftDeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin || _isRunningBulkOperation)
            {
                return;
            }

            var selectedIds = GetVisibleSelectedCaseIds();
            if (selectedIds.Count == 0)
            {
                return;
            }

            var confirmMessage =
                $"هل تريد نقل {selectedIds.Count} شكوى محددة إلى سلة المحذوفات؟\n\n" +
                "ملاحظة: هذا حذف مؤقت آمن (تبقى أرقام الشكاوى والمرفقات محفوظة ويمكن استرجاعها من سلة المحذوفات، وسيتم توثيق العملية بالكامل في سجل التدقيق).";

            bool confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد النقل الجماعي لسلة المحذوفات",
                confirmMessage,
                confirmButtonText: "نعم، نقل لسلة المحذوفات",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Danger,
                isDestructive: true);

            if (!confirmed)
            {
                return;
            }

            await RunBulkOperationAsync(() => _bulkCaseOperationsService.BulkSoftDeleteAsync(selectedIds));
        }

        private async Task RunBulkOperationAsync(Func<Task<BulkCaseOperationResult>> operation)
        {
            _isRunningBulkOperation = true;
            UpdateBulkSelectionUiState();
            try
            {
                BulkCaseOperationResult result;
                using (BusyScope.Enter(
                    SelectAllVisibleButton,
                    ClearSelectionButton,
                    ExecuteBulkActionButton,
                    BulkSoftDeleteButton,
                    ExportButton,
                    PrintButton,
                    ImportExcelButton))
                {
                    result = await operation();
                }

                if (result.UpdatedCount > 0)
                {
                    HasChanges = true;
                }

                _selectedCaseIds.Clear();
                await ReloadAfterDatabaseRestoreAsync();

                if (result.UpdatedCount > 0)
                {
                    _notificationService.ShowSuccess("تم تنفيذ العملية الجماعية", result.SummaryMessage);
                }
                else
                {
                    _notificationService.ShowWarning(result.SummaryMessage);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                _notificationService.ShowWarning(ex.Message);
            }
            catch (Exception ex)
            {
                _notificationService.ShowDatabaseError("تنفيذ العملية الجماعية", ex);
            }
            finally
            {
                _isRunningBulkOperation = false;
                UpdateBulkSelectionUiState();
            }
        }

        private async void ImportExcelButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin || _isRunningBulkOperation)
            {
                return;
            }

            try
            {
                var importWindow = _serviceProvider.GetRequiredService<ExcelImportWindow>();
                importWindow.Owner = this;
                importWindow.ShowDialog();

                if (importWindow.HasImportedCases)
                {
                    HasChanges = true;
                    _selectedCaseIds.Clear();
                    await ReloadAfterDatabaseRestoreAsync();
                }
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open ExcelImportWindow from AllCasesWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService.ShowError("فشل فتح نافذة الاستيراد من Excel", detail, "حاول مرة أخرى.");
            }
        }

        private void FlexibleReportBuilderButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var builderWindow = _serviceProvider.GetRequiredService<FlexibleReportBuilderWindow>();
                builderWindow.Owner = this;
                builderWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open FlexibleReportBuilderWindow from AllCasesWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService.ShowError("فشل فتح منشئ تقارير Excel المرنة", detail, "حاول مرة أخرى.");
            }
        }

        private void UpdateSubscriberProfileButtonState()
        {
            if (OpenSubscriberProfileButton == null)
            {
                return;
            }

            bool hasSubscriber = CasesDataGrid?.SelectedItem is SelectableCaseListRow selected &&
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
            if (CasesDataGrid.SelectedItem is not SelectableCaseListRow selected ||
                string.IsNullOrWhiteSpace(selected.SubscriberNumber))
            {
                return;
            }

            var profileWindow = new SubscriberProfileWindow(
                _caseService,
                _employeeService,
                _fileManagerService,
                _serviceProvider.GetService<ISettingsService>(),
                _currentUserSession,
                _serviceProvider.GetService<ICaseTechnicalDetailsService>())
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
            if (_isUpdatingFilters)
            {
                return;
            }

            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Start();
        }

        private void FilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyFilters();
        }

        private void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
        {
            _searchDebounceTimer.Stop();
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
            if (_isOpeningCase || _isRunningBulkOperation)
            {
                return;
            }

            // Guardrail: Toggling the selection checkbox must NEVER accidentally open CaseDetailWindow
            if (FindParent<System.Windows.Controls.CheckBox>(e.OriginalSource as DependencyObject) != null)
            {
                return;
            }

            if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
            {
                return;
            }

            if (CasesDataGrid.SelectedItem is not SelectableCaseListRow selectedRow)
            {
                return;
            }

            var selectedCase = selectedRow.Item;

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

                if (detailWindow.ShowDialog() == true || detailWindow.HasChildChanges)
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
            var rowIdsToExport = _filteredCases.Select(c => c.Id).ToList();
            if (rowIdsToExport.Count == 0)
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
                    async (progress, token) =>
                    {
                        var rowsToExport = await _caseService.GetCasesByIdsForExportAsync(rowIdsToExport, token);
                        return exportAsCsv
                            ? await _caseExportService.ExportCasesToCsvAsync(rowsToExport, filePath, progress, token)
                            : await _caseExportService.ExportCasesWorkbookWithKpiAsync(
                                rowsToExport,
                                filePath,
                                reportTitle: "ملخص مؤشرات الشكاوى المعروضة",
                                filterSummary: filterSummary,
                                progress: progress,
                                cancellationToken: token);
                    })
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
                        $"تم تصدير {rowIdsToExport.Count} شكوى بنجاح إلى:\n{filePath}");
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

            var rowIdsToExport = _filteredCases.Select(c => c.Id).ToList();
            if (rowIdsToExport.Count == 0)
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
                    async (progress, token) =>
                    {
                        var rowsToExport = await _caseService.GetCasesByIdsForExportAsync(rowIdsToExport, token);
                        return await _wordExportService.ExportManagementSummaryToWordAsync(
                            rowsToExport,
                            filePath,
                            reportTitle: "الملخص الإداري للشكاوى المعروضة",
                            filterSummary: filterSummary,
                            statistics: null,
                            progress: progress,
                            cancellationToken: token);
                    })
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
                        $"تم تصدير {rowIdsToExport.Count} شكوى إلى:\n{filePath}");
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

        private async void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            var rowIdsToPrint = _filteredCases.Select(c => c.Id).ToList();
            if (rowIdsToPrint.Count == 0)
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
                List<Case> rowsToPrint;
                using (BusyScope.Enter(PrintButton))
                {
                    rowsToPrint = await _caseService.GetCasesByIdsForExportAsync(rowIdsToPrint);
                }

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
            if (!_isRunningBulkOperation)
            {
                Close();
            }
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
