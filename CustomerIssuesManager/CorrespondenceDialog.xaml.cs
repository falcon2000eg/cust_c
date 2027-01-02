using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class CorrespondenceDialog : Window
    {
        private const int MinAllowedSentYear = 1990;

        public string? ManualReferenceNumber { get; private set; }
        public int SelectedAuthorEmployeeId { get; private set; }
        public string Sender { get; private set; } = string.Empty;
        public string? Receiver { get; private set; }
        public string? Subject { get; private set; }
        public string MessageContent { get; private set; } = string.Empty;
        public DateTime SentDate { get; private set; } = DateTime.Today;
        public DateTime? DateReceived { get; private set; }
        public string? ResponseContent { get; private set; }
        public DateTime? ResponseDate { get; private set; }
        public bool RequiresReply { get; private set; } = true;
        public DateTime? ExpectedReplyDate { get; private set; }

        private readonly Func<int, Task<string>> _previewNextYearlyNumberAsync;
        private readonly IEmployeeService _employeeService;
        private bool _isEditMode;
        private bool _isInitializing;
        private string _existingYearlyNumber = string.Empty;
        private DateTime _existingSentDate = DateTime.Today;
        private DateTime? _existingDateReceived;
        private DateTime? _existingResponseDate;
        private DateTime? _existingExpectedReplyDate;
        private int? _existingAuthorId;
        private Employee? _existingAuthor;
        private int _yearlyNumberRequestVersion;
        private int? _lastPreviewYear;

        public CorrespondenceDialog(ICorrespondenceService correspondenceService, IEmployeeService employeeService)
            : this(
                correspondenceService != null
                    ? correspondenceService.GetNextYearlySequenceNumberAsync
                    : throw new ArgumentNullException(nameof(correspondenceService)),
                employeeService,
                testResources: null)
        {
        }

        internal CorrespondenceDialog(ICaseService caseService, IEmployeeService employeeService)
            : this(
                caseService != null
                    ? caseService.GetNextYearlySequenceNumberAsync
                    : throw new ArgumentNullException(nameof(caseService)),
                employeeService,
                testResources: null)
        {
        }

        internal CorrespondenceDialog(
            ICorrespondenceService correspondenceService,
            IEmployeeService employeeService,
            ResourceDictionary? testResources)
            : this(
                correspondenceService != null
                    ? correspondenceService.GetNextYearlySequenceNumberAsync
                    : throw new ArgumentNullException(nameof(correspondenceService)),
                employeeService,
                testResources)
        {
        }

        private CorrespondenceDialog(
            Func<int, Task<string>> previewNextYearlyNumberAsync,
            IEmployeeService employeeService,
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

            _previewNextYearlyNumberAsync = previewNextYearlyNumberAsync ?? throw new ArgumentNullException(nameof(previewNextYearlyNumberAsync));
            _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));

            _isInitializing = true;
            try
            {
                SentDatePicker.SelectedDate = DateTime.Today;
            }
            finally
            {
                _isInitializing = false;
            }

            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += CorrespondenceDialog_Loaded;
        }

        public void LoadForEdit(Correspondence correspondence)
        {
            if (correspondence == null)
                throw new ArgumentNullException(nameof(correspondence));

            _isEditMode = true;
            _existingYearlyNumber = correspondence.YearlySequenceNumber ?? string.Empty;
            _existingSentDate = correspondence.SentDate != default && correspondence.SentDate.Year > 1
                ? correspondence.SentDate
                : DateTime.Today;
            _existingAuthorId = correspondence.CreatedById;
            _existingAuthor = correspondence.CreatedBy;

            Title = "تعديل مراسلة";
            HeaderTextBlock.Text = "تعديل مراسلة";
            YearlyNumberLabel.Content = "الرقم السنوي (ثابت لا يتغير):";
            NextYearlyNumberTextBlock.Text = string.IsNullOrWhiteSpace(_existingYearlyNumber)
                ? "غير محدد"
                : _existingYearlyNumber;

            _isInitializing = true;
            try
            {
                SentDatePicker.SelectedDate = _existingSentDate.Date;
                SentDatePicker.IsEnabled = false;
                SentDatePicker.ToolTip = "تاريخ الإرسال مقفول في وضع التعديل للحفاظ على سلامة الترقيم السنوي للمراسلة.";
            }
            finally
            {
                _isInitializing = false;
            }

            ManualReferenceNumberTextBox.Text = correspondence.ManualReferenceNumber ?? string.Empty;
            SenderTextBox.Text = correspondence.Sender ?? string.Empty;
            ReceiverTextBox.Text = correspondence.Receiver ?? string.Empty;
            SubjectTextBox.Text = correspondence.Subject ?? string.Empty;
            MessageContentTextBox.Text = correspondence.MessageContent ?? string.Empty;
            _existingDateReceived = NormalizeOptionalDate(correspondence.DateReceived);
            _existingResponseDate = NormalizeOptionalDate(correspondence.ResponseDate);
            _existingExpectedReplyDate = NormalizeOptionalDate(correspondence.ExpectedReplyDate);
            DateReceivedPicker.SelectedDate = _existingDateReceived;
            ResponseContentTextBox.Text = correspondence.ResponseContent ?? string.Empty;
            ResponseDatePicker.SelectedDate = _existingResponseDate;
            RequiresReplyCheckBox.IsChecked = correspondence.RequiresReply;
            ExpectedReplyDatePicker.SelectedDate = correspondence.RequiresReply ? _existingExpectedReplyDate : null;
            UpdateExpectedReplyControlsState();
            SaveButton.Content = "حفظ التعديلات";
        }

        private async void CorrespondenceDialog_Loaded(object sender, RoutedEventArgs e)
        {
            WindowBoundsHelper.ClampToWorkArea(this);

            SaveButton.IsEnabled = false;
            try
            {
                await LoadAuthorEmployeesAsync();

                if (!_isEditMode)
                {
                    int targetYear = GetSelectedSentYearOrCurrent();
                    int requestVersion = Interlocked.Increment(ref _yearlyNumberRequestVersion);
                    _lastPreviewYear = targetYear;
                    await LoadNextYearlyNumberAsync(targetYear, requestVersion);
                }
            }
            finally
            {
                SaveButton.IsEnabled = true;
            }

            if (_isEditMode)
            {
                MessageContentTextBox.Focus();
                MessageContentTextBox.CaretIndex = MessageContentTextBox.Text.Length;
            }
            else
            {
                SenderTextBox.Focus();
            }
        }

        private async void SentDatePicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || _isEditMode || !IsLoaded)
            {
                return;
            }

            var selectedDate = SentDatePicker.SelectedDate;
            if (!selectedDate.HasValue || !IsSentYearWithinBounds(selectedDate.Value.Year))
            {
                return;
            }

            int targetYear = selectedDate.Value.Year;
            if (_lastPreviewYear == targetYear)
            {
                return;
            }

            _lastPreviewYear = targetYear;
            int requestVersion = Interlocked.Increment(ref _yearlyNumberRequestVersion);
            await LoadNextYearlyNumberAsync(targetYear, requestVersion);
        }

        private int GetSelectedSentYearOrCurrent()
        {
            var selected = SentDatePicker.SelectedDate;
            if (selected.HasValue && IsSentYearWithinBounds(selected.Value.Year))
            {
                return selected.Value.Year;
            }

            return DateTime.Today.Year;
        }

        private static int MaxAllowedSentYear => DateTime.Today.Year;

        private static bool IsSentYearWithinBounds(int year)
        {
            return year >= MinAllowedSentYear && year <= MaxAllowedSentYear;
        }

        private async Task LoadAuthorEmployeesAsync()
        {
            try
            {
                var activeEmployees = (await _employeeService.GetActiveEmployeesAsync()).ToList();
                List<Employee>? allEmployees = null;

                if (_isEditMode && _existingAuthorId.HasValue &&
                    activeEmployees.All(emp => emp.Id != _existingAuthorId.Value))
                {
                    allEmployees = (await _employeeService.GetAllEmployeesAsync()).ToList();
                }

                var options = EmployeePickerOption.BuildAuthorOptions(
                    activeEmployees,
                    _isEditMode ? _existingAuthorId : null,
                    _isEditMode ? _existingAuthor : null,
                    allEmployees);

                AuthorEmployeeComboBox.ItemsSource = options;

                if (_isEditMode && _existingAuthorId.HasValue)
                {
                    AuthorEmployeeComboBox.SelectedItem =
                        options.FirstOrDefault(o => o.Id == _existingAuthorId.Value) ?? options.FirstOrDefault();
                }
                else
                {
                    int? currentUserId = App.CurrentUser?.Id;
                    AuthorEmployeeComboBox.SelectedItem =
                        (currentUserId.HasValue ? options.FirstOrDefault(o => o.Id == currentUserId.Value) : null)
                        ?? options.FirstOrDefault();
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر تحميل قائمة الموظفين لاختيار كاتب المراسلة:\n{ex.Message}",
                    "خطأ في التحميل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private async Task LoadNextYearlyNumberAsync(int year, int requestVersion)
        {
            NextYearlyNumberTextBlock.Text = "جاري التحميل...";
            try
            {
                var nextNumber = await _previewNextYearlyNumberAsync(year);
                if (requestVersion != _yearlyNumberRequestVersion || _isEditMode)
                {
                    return;
                }

                NextYearlyNumberTextBlock.Text = nextNumber;
            }
            catch
            {
                if (requestVersion != _yearlyNumberRequestVersion || _isEditMode)
                {
                    return;
                }

                NextYearlyNumberTextBlock.Text = "خطأ في التحميل";
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            System.Windows.Controls.Control? firstInvalid = null;

            if (!_isEditMode)
            {
                if (!SentDatePicker.SelectedDate.HasValue)
                {
                    ValidationHelper.SetFieldError(SentDatePicker, "يرجى اختيار تاريخ الإرسال.");
                    firstInvalid ??= SentDatePicker;
                }
                else
                {
                    var pickedDate = SentDatePicker.SelectedDate.Value.Date;
                    var sentFutureCheck = CaseDateValidator.ValidateNotFutureDate(pickedDate, "تاريخ الإرسال");
                    if (!sentFutureCheck.IsValid)
                    {
                        ValidationHelper.SetFieldError(SentDatePicker, sentFutureCheck.ErrorMessage ?? "تاريخ الإرسال لا يمكن أن يكون في المستقبل.");
                        firstInvalid ??= SentDatePicker;
                    }
                    else if (!IsSentYearWithinBounds(pickedDate.Year))
                    {
                        ValidationHelper.SetFieldError(SentDatePicker, $"يرجى اختيار تاريخ بين سنة {MinAllowedSentYear} وسنة {MaxAllowedSentYear}.");
                        firstInvalid ??= SentDatePicker;
                    }
                    else
                    {
                        ValidationHelper.ClearValidationError(SentDatePicker);
                        SentDate = pickedDate;
                    }
                }
            }
            else
            {
                ValidationHelper.ClearValidationError(SentDatePicker);
                SentDate = _existingSentDate;
            }

            var selectedAuthor = AuthorEmployeeComboBox.SelectedItem as EmployeePickerOption;
            if (selectedAuthor == null ||
                !selectedAuthor.Id.HasValue ||
                selectedAuthor.Id.Value <= 0)
            {
                ValidationHelper.SetFieldError(AuthorEmployeeComboBox, "يرجى اختيار كاتب المراسلة.");
                firstInvalid ??= AuthorEmployeeComboBox;
            }
            else if (!_isEditMode && !selectedAuthor.IsActive)
            {
                ValidationHelper.SetFieldError(AuthorEmployeeComboBox, "لا يمكن اختيار موظف غير نشط ككاتب لمراسلة جديدة.");
                firstInvalid ??= AuthorEmployeeComboBox;
            }
            else
            {
                ValidationHelper.ClearValidationError(AuthorEmployeeComboBox);
            }

            if (!ValidationHelper.ValidateRequiredField(SenderTextBox, "المرسل"))
            {
                firstInvalid ??= SenderTextBox;
            }

            if (!ValidationHelper.ValidateRequiredField(MessageContentTextBox, "محتوى المراسلة"))
            {
                firstInvalid ??= MessageContentTextBox;
            }

            var candidateDateReceived = NormalizeOptionalDate(DateReceivedPicker.SelectedDate);
            var receivedDateCheck = CaseDateValidator.ValidateNotFutureDate(
                candidateDateReceived,
                "تاريخ الاستلام",
                _isEditMode ? _existingDateReceived : null);
            if (!receivedDateCheck.IsValid)
            {
                ValidationHelper.SetFieldError(DateReceivedPicker, receivedDateCheck.ErrorMessage ?? "تاريخ الاستلام لا يمكن أن يكون في المستقبل.");
                firstInvalid ??= DateReceivedPicker;
            }
            else
            {
                ValidationHelper.ClearValidationError(DateReceivedPicker);
            }

            var candidateResponseDate = NormalizeOptionalDate(ResponseDatePicker.SelectedDate);
            var responseDateCheck = CaseDateValidator.ValidateNotFutureDate(
                candidateResponseDate,
                "تاريخ الرد",
                _isEditMode ? _existingResponseDate : null);
            if (!responseDateCheck.IsValid)
            {
                ValidationHelper.SetFieldError(ResponseDatePicker, responseDateCheck.ErrorMessage ?? "تاريخ الرد لا يمكن أن يكون في المستقبل.");
                firstInvalid ??= ResponseDatePicker;
            }
            else
            {
                ValidationHelper.ClearValidationError(ResponseDatePicker);
            }

            if (firstInvalid != null)
            {
                ValidationHelper.FocusFirstInvalidControl(firstInvalid);
                return;
            }

            bool requiresReply = RequiresReplyCheckBox.IsChecked == true;
            DateTime? candidateExpectedReplyDate = requiresReply
                ? NormalizeOptionalDate(ExpectedReplyDatePicker.SelectedDate)
                : null;

            // ExpectedReplyDate explicitly ALLOWS future dates; block only if earlier than SentDate
            if (requiresReply &&
                candidateExpectedReplyDate.HasValue &&
                SentDate != default &&
                SentDate.Year > 1900 &&
                !(_isEditMode && Nullable.Equals(_existingExpectedReplyDate, candidateExpectedReplyDate)) &&
                candidateExpectedReplyDate.Value.Date < SentDate.Date)
            {
                WpfMessageBox.Show(
                    "موعد الرد المتوقع لا يمكن أن يكون أقدم من تاريخ الإرسال.",
                    "تاريخ غير صالح",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                ExpectedReplyDatePicker.Focus();
                return;
            }

            ManualReferenceNumber = NormalizeOptionalText(ManualReferenceNumberTextBox.Text);
            SelectedAuthorEmployeeId = selectedAuthor!.Id!.Value;
            Sender = SenderTextBox.Text.Trim();
            Receiver = NormalizeOptionalText(ReceiverTextBox.Text);
            Subject = NormalizeOptionalText(SubjectTextBox.Text);
            MessageContent = MessageContentTextBox.Text.Trim();
            DateReceived = candidateDateReceived;
            ResponseContent = NormalizeOptionalText(ResponseContentTextBox.Text);
            ResponseDate = candidateResponseDate;
            RequiresReply = requiresReply;
            ExpectedReplyDate = candidateExpectedReplyDate;
            DialogResult = true;
            Close();
        }

        private void RequiresReplyCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            UpdateExpectedReplyControlsState();
        }

        private void UpdateExpectedReplyControlsState()
        {
            if (ExpectedReplyDatePicker == null)
            {
                return;
            }

            bool requiresReply = RequiresReplyCheckBox?.IsChecked == true;
            ExpectedReplyDatePicker.IsEnabled = requiresReply;
            ExpectedReplyDatePicker.ToolTip = requiresReply
                ? "حدد موعد الرد المتوقع (اختياري، ويمكن أن يكون تاريخاً مستقبلياً)"
                : "فعّل خيار «تحتاج رد» أولاً لتحديد موعد الرد المتوقع";

            string presetTip = requiresReply
                ? "تحديد موعد الرد المتوقع تلقائياً من تاريخ الإرسال"
                : "فعّل خيار «تحتاج رد» أولاً";

            if (Preset3DaysButton != null) { Preset3DaysButton.IsEnabled = requiresReply; Preset3DaysButton.ToolTip = presetTip; }
            if (Preset7DaysButton != null) { Preset7DaysButton.IsEnabled = requiresReply; Preset7DaysButton.ToolTip = presetTip; }
            if (Preset14DaysButton != null) { Preset14DaysButton.IsEnabled = requiresReply; Preset14DaysButton.ToolTip = presetTip; }
            if (Preset30DaysButton != null) { Preset30DaysButton.IsEnabled = requiresReply; Preset30DaysButton.ToolTip = presetTip; }
            if (ClearExpectedReplyButton != null)
            {
                ClearExpectedReplyButton.IsEnabled = requiresReply;
                ClearExpectedReplyButton.ToolTip = requiresReply ? "مسح موعد الرد المتوقع" : presetTip;
            }
        }

        private void ExpectedReplyPreset_Click(object sender, RoutedEventArgs e)
        {
            if (RequiresReplyCheckBox?.IsChecked != true)
            {
                return;
            }

            if (sender is System.Windows.Controls.Button btn &&
                int.TryParse(btn.Tag?.ToString(), out int daysToAdd) &&
                daysToAdd > 0)
            {
                var baseDate = SentDatePicker.SelectedDate?.Date ?? DateTime.Today;
                ExpectedReplyDatePicker.SelectedDate = baseDate.AddDays(daysToAdd);
            }
        }

        private void ClearExpectedReplyButton_Click(object sender, RoutedEventArgs e)
        {
            ExpectedReplyDatePicker.SelectedDate = null;
        }

        private static string? NormalizeOptionalText(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static DateTime? NormalizeOptionalDate(DateTime? value)
        {
            return value.HasValue && value.Value != DateTime.MinValue && value.Value.Year > 1
                ? value.Value.Date
                : null;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
