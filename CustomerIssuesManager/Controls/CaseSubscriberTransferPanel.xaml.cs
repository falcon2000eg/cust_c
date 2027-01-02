using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager.Controls;

public partial class CaseSubscriberTransferPanel : System.Windows.Controls.UserControl
{
    private ICaseTechnicalDetailsService? _technicalDetailsService;
    private ICurrentUserSession? _currentUserSession;
    private TimeProvider _timeProvider = TimeProvider.System;

    private int? _currentCaseId;
    private string? _caseSubscriberNumber;
    private CaseSubscriberTransferDto? _loadedRecord;
    private int _loadVersion;
    private bool _isUiReady;
    private bool _isLoading;
    private bool _isBusy;
    private bool _isDirty;

    public event EventHandler? TransferChanged;

    public CaseSubscriberTransferPanel()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
        _isUiReady = true;
    }

    internal CaseSubscriberTransferPanel(ResourceDictionary resources)
    {
        Resources.MergedDictionaries.Add(resources);
        InitializeComponent();
        _isUiReady = true;
    }

    public bool HasUnsavedChanges => _isDirty;

    public void Initialize(
        ICaseTechnicalDetailsService? technicalDetailsService,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null)
    {
        _technicalDetailsService = technicalDetailsService;
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
        UpdateButtonStates();
    }

    public void ClearState()
    {
        _loadVersion++;
        _currentCaseId = null;
        _caseSubscriberNumber = null;
        _loadedRecord = null;
        BindRecordToForm(null);
        BindHistory(Array.Empty<SubscriberTransferHistoryItemDto>());
        UpdateButtonStates();
    }

    public void DiscardUnsavedChanges()
    {
        BindRecordToForm(_loadedRecord);
        UpdateButtonStates();
    }

    public async Task LoadForCaseAsync(Case? selectedCase)
    {
        if (selectedCase == null || selectedCase.Id <= 0)
        {
            ClearState();
            return;
        }

        int version = ++_loadVersion;
        _currentCaseId = selectedCase.Id;
        _caseSubscriberNumber = selectedCase.SubscriberNumber?.Trim();
        _loadedRecord = null;
        BindRecordToForm(null);
        BindHistory(Array.Empty<SubscriberTransferHistoryItemDto>());
        UpdateButtonStates();

        if (_technicalDetailsService == null)
        {
            return;
        }

        try
        {
            var record = await _technicalDetailsService.GetTransferForCaseAsync(selectedCase.Id);
            if (version != _loadVersion || _currentCaseId != selectedCase.Id)
            {
                return;
            }

            _loadedRecord = record;
            BindRecordToForm(record);

            var historySubscriber = !string.IsNullOrWhiteSpace(record?.SubscriberNumber)
                ? record.SubscriberNumber
                : _caseSubscriberNumber;
            await ReloadHistoryAsync(historySubscriber, version);
            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                WpfMessageBox.Show(
                    $"تعذر تحميل بيانات نقل رقم المشترك:\n{ex.Message}",
                    "خطأ في التحميل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }

    public async Task<bool> TrySaveAsync()
    {
        return await SaveInternalAsync();
    }

    private async Task ReloadHistoryAsync(string? subscriberNumber, int expectedVersion)
    {
        if (_technicalDetailsService == null || string.IsNullOrWhiteSpace(subscriberNumber))
        {
            BindHistory(Array.Empty<SubscriberTransferHistoryItemDto>());
            return;
        }

        var history = await _technicalDetailsService.GetTransferHistoryBySubscriberNumberAsync(subscriberNumber);
        if (expectedVersion != _loadVersion)
        {
            return;
        }

        BindHistory(history);
    }

    private void BindHistory(IReadOnlyList<SubscriberTransferHistoryItemDto> items)
    {
        TransferHistoryDataGrid.ItemsSource = null;
        TransferHistoryDataGrid.ItemsSource = items;
        TransferHistoryCountTextBlock.Text = $"عدد عمليات النقل: {items.Count}";
        TransferHistoryEmptyTextBlock.Visibility = items.Count == 0
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    private void BindRecordToForm(CaseSubscriberTransferDto? dto)
    {
        _isLoading = true;
        try
        {
            ClearValidationErrors();

            if (dto == null)
            {
                // Pre-populate subscriber number from the complaint when adding a new transfer without marking dirty
                TransferSubscriberNumberTextBox.Text = _caseSubscriberNumber ?? string.Empty;
                PreviousCustomerNameTextBox.Text = string.Empty;
                PreviousContractDatePicker.SelectedDate = null;
                NewCustomerNameTextBox.Text = string.Empty;
                NewContractDatePicker.SelectedDate = null;
                TransferDatePicker.SelectedDate = null;
                ActualGasStartDatePicker.SelectedDate = null;
                TransferNotesTextBox.Text = string.Empty;
                RecordStatusTextBlock.Text = "لا يوجد سجل نقل رقم مشترك مسجّل لهذه الشكوى بعد";
            }
            else
            {
                TransferSubscriberNumberTextBox.Text = dto.SubscriberNumber;
                PreviousCustomerNameTextBox.Text = dto.PreviousCustomerName;
                PreviousContractDatePicker.SelectedDate = dto.PreviousContractDate?.Date;
                NewCustomerNameTextBox.Text = dto.NewCustomerName;
                NewContractDatePicker.SelectedDate = dto.NewContractDate?.Date;
                TransferDatePicker.SelectedDate = dto.TransferDate.Date;
                ActualGasStartDatePicker.SelectedDate = dto.ActualGasConsumptionStartDate?.Date;
                TransferNotesTextBox.Text = dto.Notes ?? string.Empty;
                RecordStatusTextBlock.Text = "يوجد سجل محفوظ لنقل رقم المشترك لهذه الشكوى";
            }

            _isDirty = false;
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void UpdateButtonStates()
    {
        bool hasCase = _currentCaseId.HasValue && _currentCaseId.Value > 0 && _technicalDetailsService != null;
        bool canAct = hasCase && !_isBusy;

        SaveTransferButton.IsEnabled = canAct;
        DeleteTransferButton.IsEnabled = canAct && _loadedRecord != null;
    }

    private void ClearValidationErrors()
    {
        ValidationHelper.ClearValidationError(TransferSubscriberNumberTextBox);
        ValidationHelper.ClearValidationError(PreviousCustomerNameTextBox);
        ValidationHelper.ClearValidationError(PreviousContractDatePicker);
        ValidationHelper.ClearValidationError(NewCustomerNameTextBox);
        ValidationHelper.ClearValidationError(NewContractDatePicker);
        ValidationHelper.ClearValidationError(TransferDatePicker);
        ValidationHelper.ClearValidationError(ActualGasStartDatePicker);
        FormErrorTextBlock.Text = string.Empty;
        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void TransferInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        _isDirty = true;
        if (sender is System.Windows.Controls.TextBox tb)
        {
            ValidationHelper.ClearValidationError(tb);
        }

        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void TransferDatePicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        _isDirty = true;
        if (sender is DatePicker dp)
        {
            ValidationHelper.ClearValidationError(dp);
        }

        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private async void SaveTransferButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveInternalAsync();
    }

    private async Task<bool> SaveInternalAsync()
    {
        if (_isBusy || _technicalDetailsService == null || !_currentCaseId.HasValue)
        {
            return false;
        }

        ClearValidationErrors();

        var subscriberNumber = TransferSubscriberNumberTextBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(subscriberNumber))
        {
            ValidationHelper.SetFieldError(TransferSubscriberNumberTextBox, "يرجى إدخال رقم المشترك المنقول.");
            TransferSubscriberNumberTextBox.Focus();
            return false;
        }

        var previousCustomerName = PreviousCustomerNameTextBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(previousCustomerName))
        {
            ValidationHelper.SetFieldError(PreviousCustomerNameTextBox, "يرجى إدخال اسم العميل السابق.");
            PreviousCustomerNameTextBox.Focus();
            return false;
        }

        var newCustomerName = NewCustomerNameTextBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(newCustomerName))
        {
            ValidationHelper.SetFieldError(NewCustomerNameTextBox, "يرجى إدخال اسم العميل الجديد.");
            NewCustomerNameTextBox.Focus();
            return false;
        }

        if (!TransferDatePicker.SelectedDate.HasValue)
        {
            ValidationHelper.SetFieldError(TransferDatePicker, "يرجى تحديد تاريخ نقل رقم المشترك.");
            TransferDatePicker.Focus();
            return false;
        }

        var today = _timeProvider.GetLocalNow().Date;

        var transferDate = TransferDatePicker.SelectedDate.Value.Date;
        if (!ValidateDatePickerNotFuture(TransferDatePicker, transferDate, "تاريخ نقل رقم المشترك", today, _loadedRecord?.TransferDate))
        {
            return false;
        }

        DateTime? previousContractDate = PreviousContractDatePicker.SelectedDate?.Date;
        if (previousContractDate.HasValue &&
            !ValidateDatePickerNotFuture(PreviousContractDatePicker, previousContractDate.Value, "تاريخ تعاقد العميل السابق", today, _loadedRecord?.PreviousContractDate))
        {
            return false;
        }

        DateTime? newContractDate = NewContractDatePicker.SelectedDate?.Date;
        if (newContractDate.HasValue &&
            !ValidateDatePickerNotFuture(NewContractDatePicker, newContractDate.Value, "تاريخ تعاقد العميل الجديد", today, _loadedRecord?.NewContractDate))
        {
            return false;
        }

        DateTime? actualGasStartDate = ActualGasStartDatePicker.SelectedDate?.Date;
        if (actualGasStartDate.HasValue &&
            !ValidateDatePickerNotFuture(ActualGasStartDatePicker, actualGasStartDate.Value, "تاريخ بدء الاستهلاك الفعلي للغاز", today, _loadedRecord?.ActualGasConsumptionStartDate))
        {
            return false;
        }

        var request = new SaveCaseSubscriberTransferRequest
        {
            CaseId = _currentCaseId.Value,
            SubscriberNumber = subscriberNumber,
            PreviousCustomerName = previousCustomerName,
            PreviousContractDate = previousContractDate,
            NewCustomerName = newCustomerName,
            NewContractDate = newContractDate,
            TransferDate = transferDate,
            ActualGasConsumptionStartDate = actualGasStartDate,
            Notes = TransferNotesTextBox.Text?.Trim()
        };

        int? actorId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;
        int currentVersion = _loadVersion;

        _isBusy = true;
        UpdateButtonStates();
        try
        {
            var saved = await _technicalDetailsService.SaveTransferAsync(request, actorId);
            _loadedRecord = saved;
            BindRecordToForm(saved);
            RecordStatusTextBlock.Text = "تم حفظ بيانات نقل رقم المشترك بنجاح";
            await ReloadHistoryAsync(saved.SubscriberNumber, currentVersion);
            TransferChanged?.Invoke(this, EventArgs.Empty);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        {
            FormErrorTextBlock.Text = ex.Message;
            FormErrorBanner.Visibility = Visibility.Visible;
            return false;
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء حفظ بيانات نقل رقم المشترك:\n{ex.Message}",
                "خطأ في الحفظ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }
        finally
        {
            _isBusy = false;
            UpdateButtonStates();
        }
    }

    private static bool ValidateDatePickerNotFuture(
        DatePicker picker,
        DateTime date,
        string fieldLabel,
        DateTime today,
        DateTime? originalStoredValue = null)
    {
        var check = CaseDateValidator.ValidateNotFutureDate(date, fieldLabel, originalStoredValue: originalStoredValue, today: today);
        if (!check.IsValid)
        {
            ValidationHelper.SetFieldError(picker, check.ErrorMessage ?? $"{fieldLabel} غير صالح.");
            picker.Focus();
            return false;
        }

        return true;
    }

    private async void DeleteTransferButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _technicalDetailsService == null || !_currentCaseId.HasValue || _loadedRecord == null)
        {
            return;
        }

        var owner = Window.GetWindow(this);
        var confirmed = ArabicConfirmDialog.Confirm(
            owner,
            "تأكيد حذف سجل نقل رقم المشترك",
            "هل أنت متأكد من حذف سجل نقل رقم المشترك المسجّل لهذه الشكوى؟",
            confirmButtonText: "نعم، حذف السجل",
            cancelButtonText: "إلغاء",
            tone: ArabicConfirmTone.Danger,
            isDestructive: true);

        if (!confirmed)
        {
            return;
        }

        int targetCaseId = _currentCaseId.Value;
        string? historySub = !string.IsNullOrWhiteSpace(_caseSubscriberNumber)
            ? _caseSubscriberNumber
            : _loadedRecord.SubscriberNumber;
        int? actorId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;
        int currentVersion = _loadVersion;

        _isBusy = true;
        UpdateButtonStates();
        try
        {
            await _technicalDetailsService.DeleteTransferAsync(targetCaseId, actorId);
            _loadedRecord = null;
            BindRecordToForm(null);
            await ReloadHistoryAsync(historySub, currentVersion);
            TransferChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر حذف سجل النقل", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ أثناء حذف سجل نقل رقم المشترك:\n{ex.Message}", "خطأ في الحذف", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateButtonStates();
        }
    }
}
