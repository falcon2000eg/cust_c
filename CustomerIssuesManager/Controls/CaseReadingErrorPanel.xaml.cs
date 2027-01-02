using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using WpfBrush = System.Windows.Media.Brush;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager.Controls;

public partial class CaseReadingErrorPanel : System.Windows.Controls.UserControl
{
    private ICaseTechnicalDetailsService? _technicalDetailsService;
    private ICurrentUserSession? _currentUserSession;
    private TimeProvider _timeProvider = TimeProvider.System;

    private int? _currentCaseId;
    private CaseMeterReadingErrorDto? _loadedRecord;
    private int _loadVersion;
    private bool _isUiReady;
    private bool _isLoading;
    private bool _isBusy;
    private bool _isDirty;

    public event EventHandler? ReadingErrorChanged;

    public CaseReadingErrorPanel()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
        _isUiReady = true;
    }

    internal CaseReadingErrorPanel(ResourceDictionary resources)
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
            var record = await _technicalDetailsService.GetReadingErrorForCaseAsync(selectedCase.Id);
            if (version != _loadVersion || _currentCaseId != selectedCase.Id)
            {
                return;
            }

            _loadedRecord = record;
            BindRecordToForm(record);
            UpdateButtonStates();
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                WpfMessageBox.Show(
                    $"تعذر تحميل بيانات خطأ القراءة:\n{ex.Message}",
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

    private void BindRecordToForm(CaseMeterReadingErrorDto? dto)
    {
        _isLoading = true;
        try
        {
            ClearValidationErrors();

            if (dto == null)
            {
                WrongReadingTextBox.Text = string.Empty;
                CorrectReadingTextBox.Text = string.Empty;
                ErrorStartDatePicker.SelectedDate = null;
                CorrectReadingDatePicker.SelectedDate = null;
                CausedByTextBox.Text = string.Empty;
                ConsumptionHandlingTextBox.Text = string.Empty;
                RecordStatusTextBlock.Text = "لا يوجد سجل خطأ قراءة مسجّل لهذه الشكوى بعد";
            }
            else
            {
                WrongReadingTextBox.Text = dto.WrongReading.ToString("0.####", CultureInfo.InvariantCulture);
                CorrectReadingTextBox.Text = dto.CorrectReading.ToString("0.####", CultureInfo.InvariantCulture);
                ErrorStartDatePicker.SelectedDate = dto.ErrorStartDate.Date;
                CorrectReadingDatePicker.SelectedDate = dto.CorrectReadingDate.Date;
                CausedByTextBox.Text = dto.CausedBy ?? string.Empty;
                ConsumptionHandlingTextBox.Text = dto.ConsumptionDifferenceHandling ?? string.Empty;
                RecordStatusTextBlock.Text = "يوجد سجل محفوظ لخطأ القراءة لهذه الشكوى";
            }

            _isDirty = false;
            UpdateLiveComputedSummary();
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

        SaveReadingErrorButton.IsEnabled = canAct;
        DeleteReadingErrorButton.IsEnabled = canAct && _loadedRecord != null;
    }

    private void ClearValidationErrors()
    {
        ValidationHelper.ClearValidationError(WrongReadingTextBox);
        ValidationHelper.ClearValidationError(CorrectReadingTextBox);
        ValidationHelper.ClearValidationError(ErrorStartDatePicker);
        ValidationHelper.ClearValidationError(CorrectReadingDatePicker);
        FormErrorTextBlock.Text = string.Empty;
        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private void UpdateLiveComputedSummary()
    {
        if (ArabicTextNormalizer.TryParseNonNegativeDecimal(WrongReadingTextBox.Text, out var wrong) &&
            ArabicTextNormalizer.TryParseNonNegativeDecimal(CorrectReadingTextBox.Text, out var correct))
        {
            var absDiff = Math.Abs(wrong - correct);
            var direction = MeterReadingErrorCalculator.DetermineDirection(wrong, correct);
            ComputedDifferenceTextBlock.Text = absDiff.ToString("0.####", CultureInfo.InvariantCulture);
            ComputedDirectionTextBlock.Text = MeterReadingErrorCalculator.GetDirectionArabicLabel(direction);

            var fgKey = direction switch
            {
                MeterReadingErrorDirection.InFavorOfSubscriber => "SuccessBrush",
                MeterReadingErrorDirection.AgainstSubscriber => "WarningBrush",
                _ => "TextSecondaryBrush"
            };
            if (TryFindResource(fgKey) is WpfBrush fgBrush)
            {
                ComputedDirectionTextBlock.Foreground = fgBrush;
            }
        }
        else
        {
            ComputedDifferenceTextBlock.Text = "—";
            ComputedDirectionTextBlock.Text = "—";
            if (TryFindResource("TextPrimaryBrush") is WpfBrush defaultBrush)
            {
                ComputedDirectionTextBlock.Foreground = defaultBrush;
            }
        }

        if (ErrorStartDatePicker.SelectedDate.HasValue &&
            CorrectReadingDatePicker.SelectedDate.HasValue &&
            CorrectReadingDatePicker.SelectedDate.Value.Date >= ErrorStartDatePicker.SelectedDate.Value.Date)
        {
            var start = ErrorStartDatePicker.SelectedDate.Value.Date;
            var end = CorrectReadingDatePicker.SelectedDate.Value.Date;
            var totalDays = (end - start).Days;
            var (months, remaining) = MeterReadingErrorCalculator.ComputeCalendarMonthsAndDays(start, end);
            ComputedDurationTextBlock.Text = MeterReadingErrorCalculator.FormatDurationArabic(months, remaining, totalDays);
        }
        else
        {
            ComputedDurationTextBlock.Text = "—";
        }
    }

    private void ReadingInput_TextChanged(object sender, TextChangedEventArgs e)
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
        UpdateLiveComputedSummary();
    }

    private void ReadingDatePicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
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
        UpdateLiveComputedSummary();
    }

    private void OptionalText_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        _isDirty = true;
        FormErrorBanner.Visibility = Visibility.Collapsed;
    }

    private async void SaveReadingErrorButton_Click(object sender, RoutedEventArgs e)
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

        if (!ArabicTextNormalizer.TryParseNonNegativeDecimal(WrongReadingTextBox.Text, out var wrongReading))
        {
            ValidationHelper.SetFieldError(WrongReadingTextBox, "يرجى إدخال قيمة رقمية غير سالبة للقراءة الخاطئة.");
            WrongReadingTextBox.Focus();
            return false;
        }

        if (!ArabicTextNormalizer.TryParseNonNegativeDecimal(CorrectReadingTextBox.Text, out var correctReading))
        {
            ValidationHelper.SetFieldError(CorrectReadingTextBox, "يرجى إدخال قيمة رقمية غير سالبة للقراءة الصحيحة.");
            CorrectReadingTextBox.Focus();
            return false;
        }

        if (!ErrorStartDatePicker.SelectedDate.HasValue)
        {
            ValidationHelper.SetFieldError(ErrorStartDatePicker, "يرجى تحديد تاريخ بداية الخطأ.");
            ErrorStartDatePicker.Focus();
            return false;
        }

        if (!CorrectReadingDatePicker.SelectedDate.HasValue)
        {
            ValidationHelper.SetFieldError(CorrectReadingDatePicker, "يرجى تحديد تاريخ ظهور القراءة الصحيحة.");
            CorrectReadingDatePicker.Focus();
            return false;
        }

        var today = _timeProvider.GetLocalNow().Date;
        var startDate = ErrorStartDatePicker.SelectedDate.Value.Date;
        var correctDate = CorrectReadingDatePicker.SelectedDate.Value.Date;

        var startCheck = CaseDateValidator.ValidateNotFutureDate(
            startDate,
            "تاريخ بداية الخطأ",
            originalStoredValue: _loadedRecord?.ErrorStartDate,
            today: today);
        if (!startCheck.IsValid)
        {
            ValidationHelper.SetFieldError(ErrorStartDatePicker, startCheck.ErrorMessage ?? "تاريخ بداية الخطأ غير صالح.");
            ErrorStartDatePicker.Focus();
            return false;
        }

        var correctCheck = CaseDateValidator.ValidateNotFutureDate(
            correctDate,
            "تاريخ ظهور القراءة الصحيحة",
            originalStoredValue: _loadedRecord?.CorrectReadingDate,
            today: today);
        if (!correctCheck.IsValid)
        {
            ValidationHelper.SetFieldError(CorrectReadingDatePicker, correctCheck.ErrorMessage ?? "تاريخ ظهور القراءة الصحيحة غير صالح.");
            CorrectReadingDatePicker.Focus();
            return false;
        }

        if (correctDate < startDate)
        {
            ValidationHelper.SetFieldError(CorrectReadingDatePicker, "تاريخ ظهور القراءة الصحيحة لا يمكن أن يكون قبل تاريخ بداية الخطأ.");
            CorrectReadingDatePicker.Focus();
            return false;
        }

        var request = new SaveMeterReadingErrorRequest
        {
            WrongReading = wrongReading,
            CorrectReading = correctReading,
            CausedBy = CausedByTextBox.Text?.Trim(),
            ErrorStartDate = startDate,
            CorrectReadingDate = correctDate,
            ConsumptionDifferenceHandling = ConsumptionHandlingTextBox.Text?.Trim()
        };

        int targetCaseId = _currentCaseId.Value;
        int? actorId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;

        _isBusy = true;
        UpdateButtonStates();
        try
        {
            var saved = await _technicalDetailsService.SaveReadingErrorAsync(targetCaseId, request, actorId);
            _loadedRecord = saved;
            BindRecordToForm(saved);
            RecordStatusTextBlock.Text = "تم حفظ سجل خطأ القراءة بنجاح";
            ReadingErrorChanged?.Invoke(this, EventArgs.Empty);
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
                $"حدث خطأ أثناء حفظ بيانات خطأ القراءة:\n{ex.Message}",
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

    private async void DeleteReadingErrorButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _technicalDetailsService == null || !_currentCaseId.HasValue || _loadedRecord == null)
        {
            return;
        }

        var owner = Window.GetWindow(this);
        var confirmed = ArabicConfirmDialog.Confirm(
            owner,
            "تأكيد حذف سجل خطأ القراءة",
            "هل أنت متأكد من حذف سجل خطأ القراءة المسجّل لهذه الشكوى؟",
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
            await _technicalDetailsService.DeleteReadingErrorAsync(targetCaseId, actorId);
            _loadedRecord = null;
            BindRecordToForm(null);
            ReadingErrorChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر حذف سجل خطأ القراءة", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ أثناء حذف سجل خطأ القراءة:\n{ex.Message}", "خطأ في الحذف", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateButtonStates();
        }
    }
}
