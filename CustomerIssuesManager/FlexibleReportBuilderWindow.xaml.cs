using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using WpfBinding = System.Windows.Data.Binding;
using WpfCheckBox = System.Windows.Controls.CheckBox;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace CustomerIssuesManager;

public partial class FlexibleReportBuilderWindow : Window
{
    public sealed record FilterOption<T>(T Value, string DisplayName);

    private readonly IFlexibleExcelReportService _reportService;
    private readonly ICaseService _caseService;
    private readonly IEmployeeService _employeeService;
    private readonly ILookupManagementService _lookupManagementService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;
    private readonly ILoggingService? _loggingService;
    private readonly NotificationService _notificationService;

    private readonly ObservableCollection<FlexibleReportFieldDefinition> _selectedColumns = new();
    private readonly Dictionary<string, WpfCheckBox> _fieldCheckBoxes = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<FlexibleReportFieldDefinition> _availableFields = Array.Empty<FlexibleReportFieldDefinition>();

    private bool _isUiReady;
    private bool _isSyncingFieldCheckBoxes;
    private bool _isExporting;
    private bool _isClosed;
    private CancellationTokenSource? _previewCts;

    /// <summary>
    /// Single unambiguous public constructor for DI.
    /// </summary>
    public FlexibleReportBuilderWindow(
        IFlexibleExcelReportService reportService,
        ICaseService caseService,
        IEmployeeService employeeService,
        ILookupManagementService lookupManagementService,
        ICurrentUserSession currentUserSession,
        TimeProvider? timeProvider = null,
        ILoggingService? loggingService = null)
        : this(
            reportService,
            caseService,
            employeeService,
            lookupManagementService,
            currentUserSession,
            preloadedResources: null,
            timeProvider: timeProvider,
            loggingService: loggingService)
    {
    }

    internal FlexibleReportBuilderWindow(
        IFlexibleExcelReportService reportService,
        ICaseService caseService,
        IEmployeeService employeeService,
        ILookupManagementService lookupManagementService,
        ICurrentUserSession currentUserSession,
        ResourceDictionary? preloadedResources,
        TimeProvider? timeProvider = null,
        ILoggingService? loggingService = null)
    {
        if (preloadedResources != null)
        {
            Resources.MergedDictionaries.Add(preloadedResources);
        }

        _reportService = reportService ?? throw new ArgumentNullException(nameof(reportService));
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
        _lookupManagementService = lookupManagementService ?? throw new ArgumentNullException(nameof(lookupManagementService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _loggingService = loggingService;

        using (StaTestResourceContext.Push(preloadedResources))
        {
            InitializeComponent();
        }

        _notificationService = new NotificationService(this);
        SelectedColumnsListBox.ItemsSource = _selectedColumns;

        InitializeStaticFilterControls();
        RefreshFieldCatalogForCurrentSession(resetToDefaultsIfEmpty: true);

        _isUiReady = true;

        _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += FlexibleReportBuilderWindow_Loaded;
        Closing += FlexibleReportBuilderWindow_Closing;
        Closed += FlexibleReportBuilderWindow_Closed;
        PreviewKeyDown += FlexibleReportBuilderWindow_PreviewKeyDown;
    }

    internal bool HasActiveDatabaseOperation => _isExporting;

    internal void PrepareForDatabaseRestoreClose()
    {
        CancelActivePreview();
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
            if (_isClosed)
            {
                return;
            }

            CancelActivePreview();
            RefreshFieldCatalogForCurrentSession(resetToDefaultsIfEmpty: true);
            await LoadDynamicFilterOptionsAsync();
            if (_selectedColumns.Count > 0 && _currentUserSession.IsAuthenticated)
            {
                await RunPreviewAsync();
            }
        }).Task.Unwrap();
    }

    internal IReadOnlyList<string> GetSelectedFieldKeysSnapshot() =>
        _selectedColumns.Select(c => c.Key).ToList();

    internal void SetFieldSelected(string fieldKey, bool isSelected)
    {
        if (string.IsNullOrWhiteSpace(fieldKey))
        {
            return;
        }

        var trimmed = fieldKey.Trim();
        var def = _availableFields.FirstOrDefault(f => string.Equals(f.Key, trimmed, StringComparison.OrdinalIgnoreCase));
        if (def == null)
        {
            return;
        }

        int existingIndex = FindSelectedColumnIndex(def.Key);
        if (isSelected && existingIndex < 0)
        {
            _selectedColumns.Add(def);
        }
        else if (!isSelected && existingIndex >= 0)
        {
            _selectedColumns.RemoveAt(existingIndex);
        }

        SyncCheckBoxesFromSelectedColumns();
        UpdateSelectedColumnsUiState();
    }

    internal bool MoveSelectedColumnUp(int index)
    {
        if (index <= 0 || index >= _selectedColumns.Count)
        {
            return false;
        }

        _selectedColumns.Move(index, index - 1);
        SelectedColumnsListBox.SelectedIndex = index - 1;
        UpdateSelectedColumnsUiState();
        return true;
    }

    internal bool MoveSelectedColumnDown(int index)
    {
        if (index < 0 || index >= _selectedColumns.Count - 1)
        {
            return false;
        }

        _selectedColumns.Move(index, index + 1);
        SelectedColumnsListBox.SelectedIndex = index + 1;
        UpdateSelectedColumnsUiState();
        return true;
    }

    internal bool RemoveSelectedColumnAt(int index)
    {
        if (index < 0 || index >= _selectedColumns.Count)
        {
            return false;
        }

        _selectedColumns.RemoveAt(index);
        SyncCheckBoxesFromSelectedColumns();
        if (_selectedColumns.Count > 0)
        {
            SelectedColumnsListBox.SelectedIndex = Math.Min(index, _selectedColumns.Count - 1);
        }
        UpdateSelectedColumnsUiState();
        return true;
    }

    internal void ClearAllFilters()
    {
        DateFieldComboBox.SelectedIndex = 0;
        FromDatePicker.SelectedDate = null;
        ToDatePicker.SelectedDate = null;
        StatusFilterComboBox.SelectedIndex = 0;
        PriorityFilterComboBox.SelectedIndex = 0;
        if (CategoryFilterComboBox.Items.Count > 0) CategoryFilterComboBox.SelectedIndex = 0;
        if (ResponsibleEmployeeFilterComboBox.Items.Count > 0) ResponsibleEmployeeFilterComboBox.SelectedIndex = 0;
        SubscriberTypeFilterComboBox.SelectedIndex = 0;
        if (BusinessActivityFilterComboBox.Items.Count > 0) BusinessActivityFilterComboBox.SelectedIndex = 0;
        if (MeterCodeFilterComboBox.Items.Count > 0) MeterCodeFilterComboBox.SelectedIndex = 0;
        ReadingErrorDirectionComboBox.SelectedIndex = 0;
        SearchTextBox.Text = string.Empty;

        HasMeterFaultCheckBox.IsChecked = false;
        HasOngoingMeterFaultCheckBox.IsChecked = false;
        HasReadingErrorCheckBox.IsChecked = false;
        HasTamperingCheckBox.IsChecked = false;
        HasTransferCheckBox.IsChecked = false;

        HideFilterValidationError();
    }

    internal void ApplySessionChangeForTest() =>
        RefreshFieldCatalogForCurrentSession(resetToDefaultsIfEmpty: true);

    internal FlexibleExcelReportRequest BuildCurrentRequest()
    {
        var dateField = DateFieldComboBox.SelectedItem is FilterOption<FlexibleReportDateField> df
            ? df.Value
            : FlexibleReportDateField.ReceivedDate;

        var status = StatusFilterComboBox.SelectedItem is string s &&
                     !string.Equals(s, CaseFilterHelper.AllSentinel, StringComparison.Ordinal)
            ? s
            : null;

        var priority = PriorityFilterComboBox.SelectedItem is string p &&
                       !string.Equals(p, CaseFilterHelper.AllSentinel, StringComparison.Ordinal)
            ? p
            : null;

        int? categoryId = CategoryFilterComboBox.SelectedItem is FilterOption<int?> cat ? cat.Value : null;
        int? employeeId = ResponsibleEmployeeFilterComboBox.SelectedItem is FilterOption<int?> emp ? emp.Value : null;
        int? subscriberType = SubscriberTypeFilterComboBox.SelectedItem is FilterOption<int?> st ? st.Value : null;
        int? businessActivityId = BusinessActivityFilterComboBox.SelectedItem is FilterOption<int?> ba ? ba.Value : null;
        int? meterCodeId = MeterCodeFilterComboBox.SelectedItem is FilterOption<int?> mc ? mc.Value : null;
        MeterReadingErrorDirection? direction =
            ReadingErrorDirectionComboBox.SelectedItem is FilterOption<MeterReadingErrorDirection?> dir ? dir.Value : null;

        return new FlexibleExcelReportRequest
        {
            SelectedFieldKeys = _selectedColumns.Select(c => c.Key).ToList(),
            IncludeMeterFaultsSheet = IncludeMeterFaultsSheetCheckBox.IsChecked == true,
            IncludeCaseActionsSheet = IncludeCaseActionsSheetCheckBox.IsChecked == true,
            Filters = new FlexibleReportFilterCriteria
            {
                DateField = dateField,
                FromDate = FromDatePicker.SelectedDate,
                ToDate = ToDatePicker.SelectedDate,
                Status = status,
                Priority = priority,
                CategoryId = categoryId,
                ResponsibleEmployeeId = employeeId,
                SubscriberType = subscriberType,
                BusinessActivityId = businessActivityId,
                MeterCodeId = meterCodeId,
                ReadingErrorDirection = direction,
                SearchText = string.IsNullOrWhiteSpace(SearchTextBox.Text) ? null : SearchTextBox.Text.Trim(),
                HasMeterFault = HasMeterFaultCheckBox.IsChecked == true ? true : null,
                HasOngoingMeterFault = HasOngoingMeterFaultCheckBox.IsChecked == true ? true : null,
                HasReadingError = HasReadingErrorCheckBox.IsChecked == true ? true : null,
                HasTampering = HasTamperingCheckBox.IsChecked == true ? true : null,
                HasTransfer = HasTransferCheckBox.IsChecked == true ? true : null
            }
        };
    }

    internal async Task RunPreviewAsync(CancellationToken externalToken = default)
    {
        if (!_isUiReady || _isClosed)
        {
            return;
        }

        if (!TryValidateRequestBeforeQuery(out var request, out var validationError))
        {
            ShowFilterValidationError(validationError);
            return;
        }

        HideFilterValidationError();

        CancelActivePreview();
        var cts = externalToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
            : new CancellationTokenSource();
        _previewCts = cts;

        SetPreviewLoading(true);
        try
        {
            var result = await _reportService.PreviewReportAsync(
                request,
                FlexibleExcelReportService.DefaultPreviewRowLimit,
                cts.Token);

            if (cts.IsCancellationRequested || _isClosed)
            {
                return;
            }

            BindPreviewResult(result, request);
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer preview request or window close
        }
        catch (Exception ex) when (ex is ArgumentException or UnauthorizedAccessException)
        {
            ShowFilterValidationError(ex.Message);
        }
        catch (Exception ex)
        {
            _loggingService?.LogError("Failed to preview flexible Excel report", ex);
            _notificationService.ShowError("تعذر تحميل معاينة التقرير المرن", ex.Message, "حاول مرة أخرى.");
        }
        finally
        {
            bool isCurrentPreview = ReferenceEquals(_previewCts, cts);
            if (isCurrentPreview)
            {
                _previewCts = null;
            }
            cts.Dispose();
            if (!_isClosed && isCurrentPreview)
            {
                SetPreviewLoading(false);
            }
        }
    }

    private void InitializeStaticFilterControls()
    {
        DateFieldComboBox.DisplayMemberPath = nameof(FilterOption<FlexibleReportDateField>.DisplayName);
        DateFieldComboBox.ItemsSource = new[]
        {
            new FilterOption<FlexibleReportDateField>(FlexibleReportDateField.ReceivedDate, "تاريخ الاستلام"),
            new FilterOption<FlexibleReportDateField>(FlexibleReportDateField.CreatedDate, "تاريخ التسجيل")
        };
        DateFieldComboBox.SelectedIndex = 0;

        var statuses = new List<string> { CaseFilterHelper.AllSentinel };
        statuses.AddRange(CaseStatuses.All);
        StatusFilterComboBox.ItemsSource = statuses;
        StatusFilterComboBox.SelectedIndex = 0;

        var priorities = new List<string> { CaseFilterHelper.AllSentinel };
        priorities.AddRange(CasePriorities.All);
        PriorityFilterComboBox.ItemsSource = priorities;
        PriorityFilterComboBox.SelectedIndex = 0;

        SubscriberTypeFilterComboBox.ItemsSource = new[]
        {
            new FilterOption<int?>(null, CaseFilterHelper.AllSentinel),
            new FilterOption<int?>(SubscriberTypes.Residential, SubscriberTypes.ResidentialDisplay),
            new FilterOption<int?>(SubscriberTypes.Commercial, SubscriberTypes.CommercialDisplay)
        };
        SubscriberTypeFilterComboBox.SelectedIndex = 0;

        ReadingErrorDirectionComboBox.ItemsSource = new[]
        {
            new FilterOption<MeterReadingErrorDirection?>(null, CaseFilterHelper.AllSentinel),
            new FilterOption<MeterReadingErrorDirection?>(MeterReadingErrorDirection.InFavorOfSubscriber, MeterReadingErrorCalculator.InFavorOfSubscriberLabel),
            new FilterOption<MeterReadingErrorDirection?>(MeterReadingErrorDirection.AgainstSubscriber, MeterReadingErrorCalculator.AgainstSubscriberLabel),
            new FilterOption<MeterReadingErrorDirection?>(MeterReadingErrorDirection.NoDifference, MeterReadingErrorCalculator.NoDifferenceLabel)
        };
        ReadingErrorDirectionComboBox.SelectedIndex = 0;

        CategoryFilterComboBox.ItemsSource = new[] { new FilterOption<int?>(null, CaseFilterHelper.AllSentinel) };
        CategoryFilterComboBox.SelectedIndex = 0;

        ResponsibleEmployeeFilterComboBox.ItemsSource = new[] { new FilterOption<int?>(null, CaseFilterHelper.AllSentinel) };
        ResponsibleEmployeeFilterComboBox.SelectedIndex = 0;

        BusinessActivityFilterComboBox.ItemsSource = new[] { new FilterOption<int?>(null, CaseFilterHelper.AllSentinel) };
        BusinessActivityFilterComboBox.SelectedIndex = 0;

        MeterCodeFilterComboBox.ItemsSource = new[] { new FilterOption<int?>(null, CaseFilterHelper.AllSentinel) };
        MeterCodeFilterComboBox.SelectedIndex = 0;
    }

    public Task RefreshCategoriesAsync() => _isClosed ? Task.CompletedTask : LoadDynamicFilterOptionsAsync();

    public Task RefreshLookupsAsync() => _isClosed ? Task.CompletedTask : LoadDynamicFilterOptionsAsync();

    public Task RefreshEmployeesAsync() => _isClosed ? Task.CompletedTask : LoadDynamicFilterOptionsAsync();

    private async Task LoadDynamicFilterOptionsAsync()
    {
        try
        {
            var categoriesTask = _caseService.GetAllCategoriesAsync();
            var employeesTask = _employeeService.GetAllEmployeesAsync();
            var activitiesTask = _lookupManagementService.GetLookupItemsAsync(LookupEntityKind.BusinessActivity, includeInactive: true);
            var meterCodesTask = _lookupManagementService.GetLookupItemsAsync(LookupEntityKind.MeterCode, includeInactive: true);

            await Task.WhenAll(categoriesTask, employeesTask, activitiesTask, meterCodesTask);
            if (_isClosed)
            {
                return;
            }

            var prevCategory = (CategoryFilterComboBox.SelectedItem as FilterOption<int?>)?.Value;
            var categoryOptions = new List<FilterOption<int?>> { new(null, CaseFilterHelper.AllSentinel) };
            foreach (var cat in (await categoriesTask).OrderBy(c => c.CategoryName, StringComparer.CurrentCulture))
            {
                string label = cat.IsActive ? cat.CategoryName : $"{cat.CategoryName} (غير نشط)";
                categoryOptions.Add(new FilterOption<int?>(cat.Id, label));
            }
            CategoryFilterComboBox.ItemsSource = categoryOptions;
            CategoryFilterComboBox.SelectedIndex = FindOptionIndex(categoryOptions, prevCategory);

            var prevEmployee = (ResponsibleEmployeeFilterComboBox.SelectedItem as FilterOption<int?>)?.Value;
            var employeeOptions = new List<FilterOption<int?>>
            {
                new(null, CaseFilterHelper.AllSentinel),
                new(0, "غير محدد")
            };
            foreach (var emp in (await employeesTask).OrderBy(e => e.Name, StringComparer.CurrentCulture))
            {
                string label = emp.IsActive ? emp.Name : $"{emp.Name} (غير نشط)";
                employeeOptions.Add(new FilterOption<int?>(emp.Id, label));
            }
            ResponsibleEmployeeFilterComboBox.ItemsSource = employeeOptions;
            ResponsibleEmployeeFilterComboBox.SelectedIndex = FindOptionIndex(employeeOptions, prevEmployee);

            var prevActivity = (BusinessActivityFilterComboBox.SelectedItem as FilterOption<int?>)?.Value;
            var activityOptions = new List<FilterOption<int?>> { new(null, CaseFilterHelper.AllSentinel) };
            foreach (var act in (await activitiesTask).OrderBy(a => a.Name, StringComparer.CurrentCulture))
            {
                string label = act.IsActive ? act.Name : $"{act.Name} (غير نشط)";
                activityOptions.Add(new FilterOption<int?>(act.Id, label));
            }
            BusinessActivityFilterComboBox.ItemsSource = activityOptions;
            BusinessActivityFilterComboBox.SelectedIndex = FindOptionIndex(activityOptions, prevActivity);

            var prevMeterCode = (MeterCodeFilterComboBox.SelectedItem as FilterOption<int?>)?.Value;
            var meterCodeOptions = new List<FilterOption<int?>> { new(null, CaseFilterHelper.AllSentinel) };
            foreach (var mc in (await meterCodesTask).OrderBy(m => m.Name, StringComparer.CurrentCulture))
            {
                string label = mc.IsActive ? mc.Name : $"{mc.Name} (غير نشط)";
                meterCodeOptions.Add(new FilterOption<int?>(mc.Id, label));
            }
            MeterCodeFilterComboBox.ItemsSource = meterCodeOptions;
            MeterCodeFilterComboBox.SelectedIndex = FindOptionIndex(meterCodeOptions, prevMeterCode);
        }
        catch (Exception ex)
        {
            _loggingService?.LogError("Failed to load filter dropdown options in FlexibleReportBuilderWindow", ex);
        }
    }

    private void RefreshFieldCatalogForCurrentSession(bool resetToDefaultsIfEmpty)
    {
        var previousSelectedKeys = _selectedColumns.Select(c => c.Key).ToList();
        _availableFields = _reportService.GetAvailableFields();
        var allowedByKey = _availableFields.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);

        _selectedColumns.Clear();
        foreach (var key in previousSelectedKeys)
        {
            if (allowedByKey.TryGetValue(key, out var def))
            {
                _selectedColumns.Add(def);
            }
        }

        if (_selectedColumns.Count == 0 && resetToDefaultsIfEmpty)
        {
            foreach (var defaultKey in FlexibleReportFieldCatalog.GetDefaultFieldKeys())
            {
                if (allowedByKey.TryGetValue(defaultKey, out var def))
                {
                    _selectedColumns.Add(def);
                }
            }
        }

        RebuildFieldGroupsUi();
        SyncCheckBoxesFromSelectedColumns();
        UpdateSelectedColumnsUiState();
    }

    private void RebuildFieldGroupsUi()
    {
        FieldGroupsPanel.Children.Clear();
        _fieldCheckBoxes.Clear();

        var captionSizeObj = TryFindResource("FontSizeCaption");
        double captionFontSize = captionSizeObj is double d ? d : 12D;
        var primaryTextBrush = TryFindResource("TextPrimaryBrush") as System.Windows.Media.Brush;
        var borderBrush = TryFindResource("BorderGridBrush") as System.Windows.Media.Brush;

        var grouped = _availableFields.GroupBy(f => f.Group);
        foreach (var group in grouped)
        {
            var groupList = group.ToList();
            var itemsPanel = new StackPanel { Margin = new Thickness(6, 4, 6, 6) };

            foreach (var field in groupList)
            {
                var cb = new WpfCheckBox
                {
                    Content = field.ArabicHeader,
                    Tag = field.Key,
                    Margin = new Thickness(0, 2, 0, 2),
                    FontSize = captionFontSize
                };
                if (primaryTextBrush != null)
                {
                    cb.Foreground = primaryTextBrush;
                }

                cb.Checked += FieldCheckBox_Toggled;
                cb.Unchecked += FieldCheckBox_Toggled;
                itemsPanel.Children.Add(cb);
                _fieldCheckBoxes[field.Key] = cb;
            }

            bool expandByDefault = group.Key is FlexibleReportFieldGroup.BasicCaseInfo
                or FlexibleReportFieldGroup.SubscriberAndMeter;

            var expander = new Expander
            {
                Header = $"{FlexibleReportFieldCatalog.GetGroupArabicTitle(group.Key)} ({groupList.Count})",
                IsExpanded = expandByDefault,
                Margin = new Thickness(0, 0, 0, 6),
                FontSize = captionFontSize,
                FontWeight = FontWeights.SemiBold,
                Content = itemsPanel
            };
            if (primaryTextBrush != null)
            {
                expander.Foreground = primaryTextBrush;
            }

            var wrapper = new Border
            {
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 2, 0, 4),
                Child = expander
            };
            if (borderBrush != null)
            {
                wrapper.BorderBrush = borderBrush;
            }

            FieldGroupsPanel.Children.Add(wrapper);
        }
    }

    private void SyncCheckBoxesFromSelectedColumns()
    {
        _isSyncingFieldCheckBoxes = true;
        try
        {
            var selectedSet = new HashSet<string>(_selectedColumns.Select(c => c.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _fieldCheckBoxes)
            {
                kv.Value.IsChecked = selectedSet.Contains(kv.Key);
            }
        }
        finally
        {
            _isSyncingFieldCheckBoxes = false;
        }
    }

    private void UpdateSelectedColumnsUiState()
    {
        SelectedColumnsCountTextBlock.Text = string.Create(
            CultureInfo.InvariantCulture,
            $"{_selectedColumns.Count} عمود");

        int selectedIndex = SelectedColumnsListBox.SelectedIndex;
        MoveColumnUpButton.IsEnabled = selectedIndex > 0;
        MoveColumnDownButton.IsEnabled = selectedIndex >= 0 && selectedIndex < _selectedColumns.Count - 1;
        RemoveSelectedColumnButton.IsEnabled = selectedIndex >= 0 && selectedIndex < _selectedColumns.Count;
    }

    private int FindSelectedColumnIndex(string fieldKey)
    {
        for (int i = 0; i < _selectedColumns.Count; i++)
        {
            if (string.Equals(_selectedColumns[i].Key, fieldKey, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    private bool TryValidateRequestBeforeQuery(out FlexibleExcelReportRequest request, out string errorMessage)
    {
        request = BuildCurrentRequest();
        if (request.SelectedFieldKeys.Count == 0)
        {
            errorMessage = "يرجى اختيار عمود واحد على الأقل للتقرير قبل المعاينة أو التصدير.";
            return false;
        }

        if (request.Filters.FromDate.HasValue &&
            request.Filters.ToDate.HasValue &&
            request.Filters.FromDate.Value.Date > request.Filters.ToDate.Value.Date)
        {
            errorMessage = "تاريخ البداية لا يمكن أن يكون بعد تاريخ النهاية في نطاق التصفية.";
            return false;
        }

        errorMessage = string.Empty;
        return true;
    }

    private void BindPreviewResult(FlexibleReportPreviewResult result, FlexibleExcelReportRequest request)
    {
        PreviewDataGrid.ItemsSource = null;
        PreviewDataGrid.Columns.Clear();

        for (int i = 0; i < result.Columns.Count; i++)
        {
            var colInfo = result.Columns[i];
            var textCol = new DataGridTextColumn
            {
                Header = colInfo.ArabicHeader,
                Binding = new WpfBinding($"[{i.ToString(CultureInfo.InvariantCulture)}]")
                {
                    Mode = BindingMode.OneWay
                },
                MinWidth = 100
            };

            PreviewDataGrid.Columns.Add(textCol);
        }

        PreviewDataGrid.ItemsSource = result.Rows;

        var summaryParts = new List<string>(3)
        {
            result.TotalMatchingCases <= result.PreviewRowLimit
                ? string.Create(CultureInfo.InvariantCulture, $"المطابق: {result.TotalMatchingCases:N0} شكوى")
                : string.Create(CultureInfo.InvariantCulture, $"المطابق: {result.TotalMatchingCases:N0} شكوى — معاينة أول {result.PreviewRowLimit:N0} صف")
        };

        if (request.IncludeMeterFaultsSheet)
        {
            summaryParts.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"ورقة أعطال العدادات: {result.MatchingMeterFaultRowsCount:N0} سجل"));
        }

        if (request.IncludeCaseActionsSheet)
        {
            summaryParts.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"ورقة السجل الزمني: {result.MatchingCaseActionRowsCount:N0} إجراء"));
        }

        PreviewSummaryTextBlock.Text = string.Join("  |  ", summaryParts);

        if (result.Rows.Count == 0)
        {
            EmptyStateTitleTextBlock.Text = "لا توجد شكاوى مطابقة لمعايير التصفية";
            EmptyStateHintTextBlock.Text = "جرّب توسيع نطاق التواريخ أو مسح بعض الفلاتر، أو يمكنك تصدير مصنف فارغ بالترويسة المحددة.";
            EmptyStateOverlay.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyStateOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private void SetPreviewLoading(bool isLoading)
    {
        LoadingOverlay.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
        PreviewButton.IsEnabled = !isLoading && !_isExporting;
        ExportExcelButton.IsEnabled = !isLoading && !_isExporting;
    }

    private void ShowFilterValidationError(string message)
    {
        FilterValidationTextBlock.Text = message;
        FilterValidationTextBlock.Visibility = Visibility.Visible;
    }

    private void HideFilterValidationError()
    {
        FilterValidationTextBlock.Text = string.Empty;
        FilterValidationTextBlock.Visibility = Visibility.Collapsed;
    }

    private void CancelActivePreview()
    {
        try
        {
            _previewCts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Already disposed
        }
    }

    private static int FindOptionIndex<T>(IReadOnlyList<FilterOption<T>> options, T targetValue)
    {
        for (int i = 0; i < options.Count; i++)
        {
            if (EqualityComparer<T>.Default.Equals(options[i].Value, targetValue))
            {
                return i;
            }
        }

        return 0;
    }

    private async void FlexibleReportBuilderWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        await LoadDynamicFilterOptionsAsync();
        if (_currentUserSession.IsAuthenticated && _selectedColumns.Count > 0)
        {
            await RunPreviewAsync();
        }
    }

    private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
    {
        if (_isClosed)
        {
            return;
        }

        _ = Dispatcher.InvokeAsync(async () =>
        {
            try
            {
                if (_isClosed)
                {
                    return;
                }

                CancelActivePreview();
                RefreshFieldCatalogForCurrentSession(resetToDefaultsIfEmpty: true);

                if (IsLoaded && _currentUserSession.IsAuthenticated && _selectedColumns.Count > 0)
                {
                    await RunPreviewAsync();
                }
                else if (!_currentUserSession.IsAuthenticated)
                {
                    PreviewDataGrid.ItemsSource = null;
                    EmptyStateOverlay.Visibility = Visibility.Visible;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"FlexibleReportBuilderWindow.SessionChanged error: {ex.Message}");
            }
        });
    }

    private void FlexibleReportBuilderWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (_isExporting)
        {
            e.Cancel = true;
            _notificationService.ShowWarning("لا يمكن إغلاق النافذة أثناء تصدير ملف Excel. يرجى الانتظار أو إلغاء التصدير أولاً.");
        }
    }

    private void FlexibleReportBuilderWindow_Closed(object? sender, EventArgs e)
    {
        _isClosed = true;
        _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
        CancelActivePreview();
    }

    private void FlexibleReportBuilderWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_isExporting)
        {
            e.Handled = true;
            Close();
        }
    }

    private void FieldCheckBox_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_isUiReady || _isSyncingFieldCheckBoxes || sender is not WpfCheckBox cb || cb.Tag is not string fieldKey)
        {
            return;
        }

        bool isChecked = cb.IsChecked == true;
        int existingIndex = FindSelectedColumnIndex(fieldKey);
        if (isChecked && existingIndex < 0)
        {
            var def = _availableFields.FirstOrDefault(f => string.Equals(f.Key, fieldKey, StringComparison.OrdinalIgnoreCase));
            if (def != null)
            {
                _selectedColumns.Add(def);
            }
        }
        else if (!isChecked && existingIndex >= 0)
        {
            _selectedColumns.RemoveAt(existingIndex);
        }

        UpdateSelectedColumnsUiState();
    }

    private void SelectDefaultFieldsButton_Click(object sender, RoutedEventArgs e)
    {
        var allowedByKey = _availableFields.ToDictionary(f => f.Key, StringComparer.OrdinalIgnoreCase);
        _selectedColumns.Clear();
        foreach (var key in FlexibleReportFieldCatalog.GetDefaultFieldKeys())
        {
            if (allowedByKey.TryGetValue(key, out var def))
            {
                _selectedColumns.Add(def);
            }
        }

        SyncCheckBoxesFromSelectedColumns();
        UpdateSelectedColumnsUiState();
        HideFilterValidationError();
    }

    private void ClearSelectedFieldsButton_Click(object sender, RoutedEventArgs e)
    {
        _selectedColumns.Clear();
        SyncCheckBoxesFromSelectedColumns();
        UpdateSelectedColumnsUiState();
    }

    private void SelectedColumnsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady)
        {
            return;
        }

        UpdateSelectedColumnsUiState();
    }

    private void MoveColumnUpButton_Click(object sender, RoutedEventArgs e)
    {
        MoveSelectedColumnUp(SelectedColumnsListBox.SelectedIndex);
    }

    private void MoveColumnDownButton_Click(object sender, RoutedEventArgs e)
    {
        MoveSelectedColumnDown(SelectedColumnsListBox.SelectedIndex);
    }

    private void RemoveSelectedColumnButton_Click(object sender, RoutedEventArgs e)
    {
        RemoveSelectedColumnAt(SelectedColumnsListBox.SelectedIndex);
    }

    private async void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
    {
        ClearAllFilters();
        if (_selectedColumns.Count > 0 && _currentUserSession.IsAuthenticated)
        {
            await RunPreviewAsync();
        }
    }

    private async void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        await RunPreviewAsync();
    }

    private void ExportExcelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isExporting)
        {
            return;
        }

        if (!TryValidateRequestBeforeQuery(out var request, out var validationError))
        {
            ShowFilterValidationError(validationError);
            _notificationService.ShowWarning(validationError);
            return;
        }

        HideFilterValidationError();

        var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyyMMdd_HHmm", CultureInfo.InvariantCulture);
        var saveDialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "حفظ تقرير Excel المرن",
            Filter = "ملفات Excel (*.xlsx)|*.xlsx",
            DefaultExt = ".xlsx",
            FileName = $"تقرير_الشكاوى_المرن_{timestamp}.xlsx"
        };

        if (saveDialog.ShowDialog(this) != true || string.IsNullOrWhiteSpace(saveDialog.FileName))
        {
            return;
        }

        _isExporting = true;
        PreviewButton.IsEnabled = false;
        ExportExcelButton.IsEnabled = false;

        try
        {
            FlexibleReportExportResult? exportResult = null;
            var progressDialog = new ExportProgressDialog(
                "تصدير تقرير Excel المرن",
                async (progress, ct) =>
                {
                    exportResult = await _reportService.ExportReportToExcelAsync(
                        request,
                        saveDialog.FileName,
                        progress,
                        ct);
                    return exportResult.FilePath;
                })
            {
                Owner = this
            };

            progressDialog.ShowDialog();

            if (progressDialog.WasCancelled)
            {
                _notificationService.ShowInfo("تم إلغاء عملية التصدير وحذف الملف المؤقت بأمان.");
            }
            else if (progressDialog.ExportException != null)
            {
                var ex = progressDialog.ExportException;
                _loggingService?.LogError("Failed to export flexible Excel report", ex);
                if (ex is IOException)
                {
                    _notificationService.ShowError(
                        "تعذر الكتابة إلى ملف Excel",
                        "قد يكون الملف مفتوحاً حالياً في برنامج Excel أو غير قابل للكتابة.",
                        "أغلق الملف أو اختر اسماً جديداً ثم حاول مرة أخرى.");
                }
                else
                {
                    _notificationService.ShowError("فشل تصدير تقرير Excel المرن", ex.Message, "حاول مرة أخرى.");
                }
            }
            else if (progressDialog.IsCompleted && exportResult != null)
            {
                var modeLabel = exportResult.UsedStreamingExport ? " (وضع التدفق السريع)" : string.Empty;
                _notificationService.ShowSuccess(
                    $"تم تصدير التقرير المرن بنجاح{modeLabel}: {exportResult.ExportedCasesCount:N0} شكوى × {exportResult.ExportedColumnsCount} عمود.");
            }
        }
        finally
        {
            _isExporting = false;
            if (!_isClosed)
            {
                PreviewButton.IsEnabled = true;
                ExportExcelButton.IsEnabled = true;
            }
        }
    }

    private void CloseWindowButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_isExporting)
        {
            Close();
        }
    }
}
