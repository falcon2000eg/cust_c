using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager.Controls;

public partial class CaseMeterFaultsPanel : System.Windows.Controls.UserControl
{
    private ICaseMeterFaultService? _meterFaultService;
    private ILookupManagementService? _lookupManagementService;
    private ICurrentUserSession? _currentUserSession;
    private TimeProvider _timeProvider = TimeProvider.System;

    private List<LookupItemSummary> _allFaultTypes = new();
    private List<LookupItemSummary> _activeFaultTypes = new();
    private int? _currentCaseId;
    private CaseMeterFaultDto? _editingFault;
    private int _loadVersion;
    private bool _isUiReady;
    private bool _isBusy;
    private bool _isLoadingForm;
    private bool _isFormDirty;

    public event EventHandler? FaultsChanged;

    public CaseMeterFaultsPanel()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
        _isUiReady = true;
    }

    internal CaseMeterFaultsPanel(ResourceDictionary resources)
    {
        Resources.MergedDictionaries.Add(resources);
        InitializeComponent();
        _isUiReady = true;
    }

    public CaseMeterFaultDto? SelectedFault => FaultsDataGrid.SelectedItem as CaseMeterFaultDto;
    public bool IsInlineFormOpen => FaultFormPanel.Visibility == Visibility.Visible;
    public bool HasUnsavedChanges => IsInlineFormOpen && _isFormDirty;

    public void Initialize(
        ICaseMeterFaultService? meterFaultService,
        ILookupManagementService? lookupManagementService = null,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null)
    {
        _meterFaultService = meterFaultService;
        _lookupManagementService = lookupManagementService;
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
        UpdateToolbarState();
    }

    public void ClearState(string emptyTitle, string emptyHint)
    {
        _loadVersion++;
        _currentCaseId = null;
        HideFormSilently();
        FaultsDataGrid.ItemsSource = null;
        TotalFaultDaysTextBlock.Text = MeterReadingErrorCalculator.FormatArabicDays(0);
        FaultsCountTextBlock.Text = "عدد الفترات: 0";
        OngoingFaultBadgeBorder.Visibility = Visibility.Collapsed;
        UpdateEmptyState(0, emptyTitle, emptyHint);
        UpdateToolbarState();
    }

    public void DiscardUnsavedChanges()
    {
        HideFormSilently();
    }

    public async Task LoadForCaseAsync(Case? selectedCase)
    {
        if (selectedCase == null || selectedCase.Id <= 0)
        {
            ClearState(
                "احفظ الشكوى أولاً لإضافة بيانات العداد أو النقل",
                "يمكنك تسجيل فترات أعطال العداد فور حفظ الشكوى.");
            return;
        }

        int version = ++_loadVersion;
        _currentCaseId = selectedCase.Id;
        HideFormSilently();
        UpdateToolbarState();

        if (_meterFaultService == null)
        {
            return;
        }

        try
        {
            var overview = await _meterFaultService.GetFaultsForCaseAsync(selectedCase.Id);
            if (version != _loadVersion || _currentCaseId != selectedCase.Id)
            {
                return;
            }

            BindOverview(overview);
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                WpfMessageBox.Show(
                    $"تعذر تحميل أعطال العداد للشكوى:\n{ex.Message}",
                    "خطأ في التحميل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }

    public async Task RefreshLookupsAsync()
    {
        if (_lookupManagementService == null)
        {
            return;
        }

        try
        {
            _allFaultTypes = await _lookupManagementService.GetLookupItemsAsync(
                LookupEntityKind.MeterFaultType,
                includeInactive: true);
            _activeFaultTypes = _allFaultTypes.Where(x => x.IsActive).ToList();

            await Dispatcher.InvokeAsync(() =>
            {
                if (IsInlineFormOpen)
                {
                    var selectedId = (FaultTypeComboBox.SelectedItem as LookupPickerOption)?.Id
                        ?? _editingFault?.FaultTypeId;
                    BindFaultTypePicker(selectedId, _editingFault?.FaultTypeName);
                }
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CaseMeterFaultsPanel.RefreshLookupsAsync error: {ex.Message}");
        }
    }

    public async Task<bool> TrySavePendingChangesAsync()
    {
        if (!HasUnsavedChanges)
        {
            return true;
        }

        return await SaveFormInternalAsync();
    }

    private async Task EnsureFaultTypesLoadedAsync()
    {
        if (_lookupManagementService == null)
        {
            return;
        }

        _allFaultTypes = await _lookupManagementService.GetLookupItemsAsync(
            LookupEntityKind.MeterFaultType,
            includeInactive: true);
        _activeFaultTypes = _allFaultTypes.Where(x => x.IsActive).ToList();
    }

    private void BindFaultTypePicker(int? currentAssignedId, string? currentAssignedName)
    {
        var options = LookupPickerOption.BuildOptions(
            _activeFaultTypes,
            currentAssignedId,
            currentAssignedName,
            _allFaultTypes,
            includeUnspecifiedOption: false,
            fallbackPrefix: "نوع عطل");

        bool prevLoading = _isLoadingForm;
        _isLoadingForm = true;
        try
        {
            FaultTypeComboBox.ItemsSource = options;
            if (currentAssignedId.HasValue)
            {
                FaultTypeComboBox.SelectedItem = options.FirstOrDefault(o => o.Id == currentAssignedId.Value);
            }
            else
            {
                FaultTypeComboBox.SelectedItem = options.FirstOrDefault();
            }

            EmptyFaultTypesHintBanner.Visibility = _activeFaultTypes.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        finally
        {
            _isLoadingForm = prevLoading;
        }
    }

    private void BindOverview(CaseMeterFaultsOverviewDto overview)
    {
        FaultsDataGrid.ItemsSource = null;
        FaultsDataGrid.ItemsSource = overview.Faults;

        TotalFaultDaysTextBlock.Text = MeterReadingErrorCalculator.FormatArabicDays(overview.TotalFaultDays);
        FaultsCountTextBlock.Text = $"عدد الفترات: {overview.Faults.Count}";
        OngoingFaultBadgeBorder.Visibility = overview.HasOngoingFault
            ? Visibility.Visible
            : Visibility.Collapsed;

        UpdateEmptyState(
            overview.Faults.Count,
            "لا توجد أعطال عداد مسجّلة لهذه الشكوى",
            "اضغط «إضافة عطل» لتسجيل فترة عطل للعداد وحساب أيام العطل تلقائياً.");
        UpdateToolbarState();
    }

    private void UpdateEmptyState(int count, string emptyTitle, string emptyHint)
    {
        if (count > 0)
        {
            FaultsEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        FaultsEmptyStateTitleTextBlock.Text = emptyTitle;
        FaultsEmptyStateHintTextBlock.Text = emptyHint;
        FaultsEmptyStatePanel.Visibility = Visibility.Visible;
    }

    private void UpdateToolbarState()
    {
        bool hasCase = _currentCaseId.HasValue && _currentCaseId.Value > 0 && _meterFaultService != null;
        bool hasSelection = SelectedFault != null;
        bool canAct = hasCase && !_isBusy;

        AddFaultButton.IsEnabled = canAct;
        EditFaultButton.IsEnabled = canAct && hasSelection;
        DeleteFaultButton.IsEnabled = canAct && hasSelection;
        RefreshFaultsButton.IsEnabled = canAct;
    }

    private async Task ShowFormAsync(CaseMeterFaultDto? faultToEdit)
    {
        if (_meterFaultService == null || !_currentCaseId.HasValue || _currentCaseId.Value <= 0)
        {
            return;
        }

        try
        {
            await EnsureFaultTypesLoadedAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CaseMeterFaultsPanel.EnsureFaultTypesLoadedAsync error: {ex.Message}");
        }

        _isLoadingForm = true;
        try
        {
            _editingFault = faultToEdit;
            ClearFormErrors();

            if (faultToEdit == null)
            {
                FaultFormTitleTextBlock.Text = "إضافة عطل عداد جديد";
                SaveFaultButtonText.Text = "حفظ العطل";
                BindFaultTypePicker(null, null);
                FaultStartDatePicker.SelectedDate = _timeProvider.GetLocalNow().Date;
                MeterReturnDatePicker.SelectedDate = null;
                BillingPeriodFromDatePicker.SelectedDate = null;
                BillingPeriodToDatePicker.SelectedDate = null;
                FaultNotesTextBox.Text = string.Empty;
            }
            else
            {
                FaultFormTitleTextBlock.Text = "تعديل سجل عطل العداد";
                SaveFaultButtonText.Text = "حفظ التعديلات";
                BindFaultTypePicker(faultToEdit.FaultTypeId, faultToEdit.FaultTypeName);
                FaultStartDatePicker.SelectedDate = faultToEdit.FaultStartDate.Date;
                MeterReturnDatePicker.SelectedDate = faultToEdit.MeterReturnDate?.Date;
                BillingPeriodFromDatePicker.SelectedDate = faultToEdit.BillingPeriodFrom?.Date;
                BillingPeriodToDatePicker.SelectedDate = faultToEdit.BillingPeriodTo?.Date;
                FaultNotesTextBox.Text = faultToEdit.Notes ?? string.Empty;
            }

            _isFormDirty = false;
            FaultFormPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            _isLoadingForm = false;
        }

        FaultTypeComboBox.Focus();
    }

    private void ClearFormErrors()
    {
        ValidationHelper.ClearValidationError(FaultTypeComboBox);
        ValidationHelper.ClearValidationError(FaultStartDatePicker);
        ValidationHelper.ClearValidationError(MeterReturnDatePicker);
        ValidationHelper.ClearValidationError(BillingPeriodToDatePicker);
        FormErrorTextBlock.Text = string.Empty;
        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void ShowFormBannerError(string message)
    {
        FormErrorTextBlock.Text = message;
        FormErrorBanner.Visibility = Visibility.Visible;
    }

    private void HideFormSilently()
    {
        _editingFault = null;
        _isFormDirty = false;
        FaultFormPanel.Visibility = Visibility.Collapsed;
        ClearFormErrors();
    }

    private bool TryCloseFormWithGuard()
    {
        if (!IsInlineFormOpen)
        {
            return true;
        }

        if (_isFormDirty)
        {
            var owner = Window.GetWindow(this);
            var confirmed = ArabicConfirmDialog.Confirm(
                owner,
                "تجاهل بيانات عطل العداد؟",
                "توجد بيانات غير محفوظة في نموذج عطل العداد الحالي. هل تريد إغلاق النموذج وتجاهلها؟",
                confirmButtonText: "نعم، تجاهل",
                cancelButtonText: "رجوع",
                tone: ArabicConfirmTone.Warning,
                isDestructive: true);

            if (!confirmed)
            {
                return false;
            }
        }

        HideFormSilently();
        return true;
    }

    private void FaultFormPanel_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsInlineFormOpen)
        {
            if (FaultTypeComboBox.IsDropDownOpen ||
                FaultStartDatePicker.IsDropDownOpen ||
                MeterReturnDatePicker.IsDropDownOpen ||
                BillingPeriodFromDatePicker.IsDropDownOpen ||
                BillingPeriodToDatePicker.IsDropDownOpen)
            {
                return;
            }

            TryCloseFormWithGuard();
            e.Handled = true;
        }
    }

    private void FormInput_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || _isLoadingForm)
        {
            return;
        }

        _isFormDirty = true;
        ValidationHelper.ClearValidationError(FaultTypeComboBox);
        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void FormDatePicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || _isLoadingForm)
        {
            return;
        }

        _isFormDirty = true;
        if (sender is DatePicker dp)
        {
            ValidationHelper.ClearValidationError(dp);
        }

        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void FaultNotesTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUiReady || _isLoadingForm)
        {
            return;
        }

        _isFormDirty = true;
    }

    private async void AddFaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        try
        {
            await ShowFormAsync(null);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح نموذج إضافة عطل العداد:\n{ex.Message}",
                "خطأ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void EditFaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || SelectedFault == null)
        {
            return;
        }

        try
        {
            await ShowFormAsync(SelectedFault);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح نموذج تعديل عطل العداد:\n{ex.Message}",
                "خطأ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void FaultsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy || FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        if (SelectedFault != null)
        {
            try
            {
                await ShowFormAsync(SelectedFault);
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر فتح نموذج تعديل عطل العداد:\n{ex.Message}",
                    "خطأ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }

    private async void SaveFaultButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveFormInternalAsync();
    }

    private async Task<bool> SaveFormInternalAsync()
    {
        if (_isBusy || _meterFaultService == null || !_currentCaseId.HasValue)
        {
            return false;
        }

        ClearFormErrors();

        var selectedType = FaultTypeComboBox.SelectedItem as LookupPickerOption;
        if (selectedType?.Id is not int faultTypeId || faultTypeId <= 0)
        {
            ValidationHelper.SetFieldError(FaultTypeComboBox, "يرجى اختيار نوع عطل العداد.");
            FaultTypeComboBox.Focus();
            return false;
        }

        if (!FaultStartDatePicker.SelectedDate.HasValue)
        {
            ValidationHelper.SetFieldError(FaultStartDatePicker, "يرجى تحديد تاريخ بداية العطل.");
            FaultStartDatePicker.Focus();
            return false;
        }

        var today = _timeProvider.GetLocalNow().Date;
        var startDate = FaultStartDatePicker.SelectedDate.Value.Date;
        var startCheck = CaseDateValidator.ValidateNotFutureDate(
            startDate,
            "تاريخ بداية العطل",
            originalStoredValue: _editingFault?.FaultStartDate,
            today: today);
        if (!startCheck.IsValid)
        {
            ValidationHelper.SetFieldError(FaultStartDatePicker, startCheck.ErrorMessage ?? "تاريخ بداية العطل غير صالح.");
            FaultStartDatePicker.Focus();
            return false;
        }

        DateTime? returnDate = MeterReturnDatePicker.SelectedDate?.Date;
        if (returnDate.HasValue)
        {
            var retCheck = CaseDateValidator.ValidateNotFutureDate(
                returnDate,
                "تاريخ عودة العداد",
                originalStoredValue: _editingFault?.MeterReturnDate,
                today: today);
            if (!retCheck.IsValid)
            {
                ValidationHelper.SetFieldError(MeterReturnDatePicker, retCheck.ErrorMessage ?? "تاريخ عودة العداد غير صالح.");
                MeterReturnDatePicker.Focus();
                return false;
            }

            if (returnDate.Value < startDate)
            {
                ValidationHelper.SetFieldError(MeterReturnDatePicker, "تاريخ عودة العداد لا يمكن أن يكون قبل تاريخ بداية العطل.");
                MeterReturnDatePicker.Focus();
                return false;
            }
        }

        DateTime? billingFrom = BillingPeriodFromDatePicker.SelectedDate?.Date;
        DateTime? billingTo = BillingPeriodToDatePicker.SelectedDate?.Date;
        if (billingFrom.HasValue && billingTo.HasValue && billingTo.Value < billingFrom.Value)
        {
            ValidationHelper.SetFieldError(BillingPeriodToDatePicker, "نهاية فترة المحاسبة لا يمكن أن تكون قبل بدايتها.");
            BillingPeriodToDatePicker.Focus();
            return false;
        }

        var request = new SaveCaseMeterFaultRequest
        {
            FaultTypeId = faultTypeId,
            FaultStartDate = startDate,
            MeterReturnDate = returnDate,
            BillingPeriodFrom = billingFrom,
            BillingPeriodTo = billingTo,
            Notes = FaultNotesTextBox.Text?.Trim()
        };

        int targetCaseId = _currentCaseId.Value;
        int? actorId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;

        _isBusy = true;
        UpdateToolbarState();
        SaveFaultButton.IsEnabled = false;
        CancelFaultFormButton.IsEnabled = false;

        try
        {
            if (_editingFault == null)
            {
                await _meterFaultService.AddFaultAsync(targetCaseId, request, actorId);
            }
            else
            {
                await _meterFaultService.UpdateFaultAsync(_editingFault.Id, request, actorId);
            }

            HideFormSilently();
            await ReloadCurrentCaseFaultsAsync(targetCaseId);
            FaultsChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        {
            ShowFormBannerError(ex.Message);
            return false;
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء حفظ سجل عطل العداد:\n{ex.Message}",
                "خطأ في الحفظ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
        finally
        {
            _isBusy = false;
            SaveFaultButton.IsEnabled = true;
            CancelFaultFormButton.IsEnabled = true;
            UpdateToolbarState();
        }
    }

    private void CancelFaultFormButton_Click(object sender, RoutedEventArgs e)
    {
        TryCloseFormWithGuard();
    }

    private async void DeleteFaultButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _meterFaultService == null || !_currentCaseId.HasValue || SelectedFault == null)
        {
            return;
        }

        var faultToDelete = SelectedFault;
        var owner = Window.GetWindow(this);
        var confirmed = ArabicConfirmDialog.Confirm(
            owner,
            "تأكيد حذف عطل العداد",
            $"هل أنت متأكد من حذف عطل العداد ({faultToDelete.FaultTypeName}) الذي بدأ بتاريخ {DateDisplayFormatter.FormatDate(faultToDelete.FaultStartDate)}؟",
            confirmButtonText: "نعم، حذف العطل",
            cancelButtonText: "إلغاء",
            tone: ArabicConfirmTone.Danger,
            isDestructive: true);

        if (!confirmed)
        {
            return;
        }

        int targetCaseId = _currentCaseId.Value;
        int? actorId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;

        _isBusy = true;
        UpdateToolbarState();
        try
        {
            await _meterFaultService.SoftDeleteFaultAsync(faultToDelete.Id, actorId);
            if (_editingFault?.Id == faultToDelete.Id)
            {
                HideFormSilently();
            }

            await ReloadCurrentCaseFaultsAsync(targetCaseId);
            FaultsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر حذف عطل العداد", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ أثناء حذف عطل العداد:\n{ex.Message}", "خطأ في الحذف", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateToolbarState();
        }
    }

    private async void RefreshFaultsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_currentCaseId.HasValue)
        {
            return;
        }

        try
        {
            await ReloadCurrentCaseFaultsAsync(_currentCaseId.Value);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر تحديث سجل أعطال العداد:\n{ex.Message}",
                "خطأ في التحديث",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task ReloadCurrentCaseFaultsAsync(int caseId)
    {
        if (_meterFaultService == null)
        {
            return;
        }

        int version = ++_loadVersion;
        var overview = await _meterFaultService.GetFaultsForCaseAsync(caseId);
        if (version != _loadVersion || _currentCaseId != caseId)
        {
            return;
        }

        BindOverview(overview);
    }

    private void FaultsDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady)
        {
            return;
        }

        UpdateToolbarState();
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
