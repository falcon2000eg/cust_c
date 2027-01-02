using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager.Controls;

public partial class CaseTamperingPanel : System.Windows.Controls.UserControl
{
    private ICaseTechnicalDetailsService? _technicalDetailsService;
    private ILookupManagementService? _lookupManagementService;
    private ICurrentUserSession? _currentUserSession;
    private TimeProvider _timeProvider = TimeProvider.System;

    private List<LookupItemSummary> _allTamperingTypes = new();
    private List<LookupItemSummary> _activeTamperingTypes = new();
    private int? _currentCaseId;
    private CaseMeterTamperingDto? _loadedRecord;
    private int _loadVersion;
    private bool _isUiReady;
    private bool _isLoading;
    private bool _isBusy;
    private bool _isDirty;

    public event EventHandler? TamperingChanged;

    public CaseTamperingPanel()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
        _isUiReady = true;
    }

    internal CaseTamperingPanel(ResourceDictionary resources)
    {
        Resources.MergedDictionaries.Add(resources);
        InitializeComponent();
        _isUiReady = true;
    }

    public bool HasUnsavedChanges => _isDirty;

    public void Initialize(
        ICaseTechnicalDetailsService? technicalDetailsService,
        ILookupManagementService? lookupManagementService = null,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null)
    {
        _technicalDetailsService = technicalDetailsService;
        _lookupManagementService = lookupManagementService;
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
        UpdateButtonStates();
    }

    public void ClearState()
    {
        _loadVersion++;
        _currentCaseId = null;
        _loadedRecord = null;
        BindRecordToForm(null);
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
        _loadedRecord = null;
        BindRecordToForm(null);
        UpdateButtonStates();

        if (_technicalDetailsService == null)
        {
            return;
        }

        try
        {
            var lookupsTask = EnsureTamperingTypesLoadedAsync();
            var recordTask = _technicalDetailsService.GetTamperingForCaseAsync(selectedCase.Id);
            await Task.WhenAll(lookupsTask, recordTask);

            if (version != _loadVersion || _currentCaseId != selectedCase.Id)
            {
                return;
            }

            _loadedRecord = recordTask.Result;
            BindRecordToForm(_loadedRecord);
            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                WpfMessageBox.Show(
                    $"تعذر تحميل بيانات العبث بالعداد:\n{ex.Message}",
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
            await EnsureTamperingTypesLoadedAsync();
            await Dispatcher.InvokeAsync(() =>
            {
                var currentSelectedId = (TamperingTypeComboBox.SelectedItem as LookupPickerOption)?.Id
                    ?? _loadedRecord?.TamperingTypeId;
                BindTamperingTypePicker(currentSelectedId, _loadedRecord?.TamperingTypeName);
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CaseTamperingPanel.RefreshLookupsAsync error: {ex.Message}");
        }
    }

    public async Task<bool> TrySaveAsync()
    {
        return await SaveInternalAsync();
    }

    private async Task EnsureTamperingTypesLoadedAsync()
    {
        if (_lookupManagementService == null)
        {
            return;
        }

        _allTamperingTypes = await _lookupManagementService.GetLookupItemsAsync(
            LookupEntityKind.TamperingType,
            includeInactive: true);
        _activeTamperingTypes = _allTamperingTypes.Where(x => x.IsActive).ToList();
    }

    private void BindTamperingTypePicker(int? currentAssignedId, string? currentAssignedName)
    {
        var options = LookupPickerOption.BuildOptions(
            _activeTamperingTypes,
            currentAssignedId,
            currentAssignedName,
            _allTamperingTypes,
            includeUnspecifiedOption: false,
            fallbackPrefix: "نوع عبث");

        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            TamperingTypeComboBox.ItemsSource = options;
            if (currentAssignedId.HasValue)
            {
                TamperingTypeComboBox.SelectedItem = options.FirstOrDefault(o => o.Id == currentAssignedId.Value);
            }
            else
            {
                TamperingTypeComboBox.SelectedItem = null;
            }

            EmptyTamperingTypesHintBanner.Visibility = _activeTamperingTypes.Count == 0
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        finally
        {
            _isLoading = prevLoading;
        }
    }

    private void BindRecordToForm(CaseMeterTamperingDto? dto)
    {
        _isLoading = true;
        try
        {
            ClearValidationErrors();
            BindTamperingTypePicker(dto?.TamperingTypeId, dto?.TamperingTypeName);

            if (dto == null)
            {
                DetectedDatePicker.SelectedDate = null;
                DetailsTextBox.Text = string.Empty;
                RecordStatusTextBlock.Text = "لا يوجد سجل عبث بالعداد مسجّل لهذه الشكوى بعد";
            }
            else
            {
                DetectedDatePicker.SelectedDate = dto.DetectedDate.Date;
                DetailsTextBox.Text = dto.Details ?? string.Empty;
                RecordStatusTextBlock.Text = "يوجد سجل محفوظ للعبث بالعداد لهذه الشكوى";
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

        SaveTamperingButton.IsEnabled = canAct;
        DeleteTamperingButton.IsEnabled = canAct && _loadedRecord != null;
    }

    private void ClearValidationErrors()
    {
        ValidationHelper.ClearValidationError(TamperingTypeComboBox);
        ValidationHelper.ClearValidationError(DetectedDatePicker);
        FormErrorTextBlock.Text = string.Empty;
        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void TamperingTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        _isDirty = true;
        ValidationHelper.ClearValidationError(TamperingTypeComboBox);
        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void DetectedDatePicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        _isDirty = true;
        ValidationHelper.ClearValidationError(DetectedDatePicker);
        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void DetailsTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        _isDirty = true;
        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private async void SaveTamperingButton_Click(object sender, RoutedEventArgs e)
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

        var selectedType = TamperingTypeComboBox.SelectedItem as LookupPickerOption;
        if (selectedType?.Id is not int tamperingTypeId || tamperingTypeId <= 0)
        {
            ValidationHelper.SetFieldError(TamperingTypeComboBox, "يرجى اختيار نوع العبث بالعداد.");
            TamperingTypeComboBox.Focus();
            return false;
        }

        if (!DetectedDatePicker.SelectedDate.HasValue)
        {
            ValidationHelper.SetFieldError(DetectedDatePicker, "يرجى تحديد تاريخ ضبط العبث.");
            DetectedDatePicker.Focus();
            return false;
        }

        var today = _timeProvider.GetLocalNow().Date;
        var detectedDate = DetectedDatePicker.SelectedDate.Value.Date;
        var dateCheck = CaseDateValidator.ValidateNotFutureDate(
            detectedDate,
            "تاريخ ضبط العبث",
            originalStoredValue: _loadedRecord?.DetectedDate,
            today: today);
        if (!dateCheck.IsValid)
        {
            ValidationHelper.SetFieldError(DetectedDatePicker, dateCheck.ErrorMessage ?? "تاريخ ضبط العبث غير صالح.");
            DetectedDatePicker.Focus();
            return false;
        }

        var request = new SaveCaseMeterTamperingRequest
        {
            CaseId = _currentCaseId.Value,
            TamperingTypeId = tamperingTypeId,
            DetectedDate = detectedDate,
            Details = DetailsTextBox.Text?.Trim()
        };

        int? actorId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;

        _isBusy = true;
        UpdateButtonStates();
        try
        {
            var saved = await _technicalDetailsService.SaveTamperingAsync(request, actorId);
            _loadedRecord = saved;
            BindRecordToForm(saved);
            RecordStatusTextBlock.Text = "تم حفظ بيانات العبث بالعداد بنجاح";
            TamperingChanged?.Invoke(this, EventArgs.Empty);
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
                $"حدث خطأ أثناء حفظ بيانات العبث بالعداد:\n{ex.Message}",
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

    private async void DeleteTamperingButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _technicalDetailsService == null || !_currentCaseId.HasValue || _loadedRecord == null)
        {
            return;
        }

        var owner = Window.GetWindow(this);
        var confirmed = ArabicConfirmDialog.Confirm(
            owner,
            "تأكيد حذف سجل العبث بالعداد",
            "هل أنت متأكد من حذف سجل العبث بالعداد المسجّل لهذه الشكوى؟",
            confirmButtonText: "نعم، حذف السجل",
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
        UpdateButtonStates();
        try
        {
            await _technicalDetailsService.DeleteTamperingAsync(targetCaseId, actorId);
            _loadedRecord = null;
            BindRecordToForm(null);
            TamperingChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر حذف سجل العبث", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ أثناء حذف سجل العبث بالعداد:\n{ex.Message}", "خطأ في الحذف", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateButtonStates();
        }
    }
}
