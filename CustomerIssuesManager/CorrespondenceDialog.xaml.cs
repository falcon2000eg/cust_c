using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class CorrespondenceDialog : Window
    {
        public string? ManualReferenceNumber { get; private set; }
        public int SelectedAuthorEmployeeId { get; private set; }
        public string Sender { get; private set; } = string.Empty;
        public string? Receiver { get; private set; }
        public string? Subject { get; private set; }
        public string MessageContent { get; private set; } = string.Empty;
        public DateTime? DateReceived { get; private set; }
        public string? ResponseContent { get; private set; }
        public DateTime? ResponseDate { get; private set; }

        private readonly ICaseService _caseService;
        private readonly IEmployeeService _employeeService;
        private bool _isEditMode;
        private string _existingYearlyNumber = string.Empty;
        private int? _existingAuthorId;
        private Employee? _existingAuthor;

        public CorrespondenceDialog(ICaseService caseService, IEmployeeService employeeService)
        {
            InitializeComponent();
            _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
            _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));

            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += CorrespondenceDialog_Loaded;
        }

        public void LoadForEdit(Correspondence correspondence)
        {
            if (correspondence == null)
                throw new ArgumentNullException(nameof(correspondence));

            _isEditMode = true;
            _existingYearlyNumber = correspondence.YearlySequenceNumber ?? string.Empty;
            _existingAuthorId = correspondence.CreatedById;
            _existingAuthor = correspondence.CreatedBy;

            Title = "تعديل مراسلة";
            HeaderTextBlock.Text = "تعديل مراسلة";
            YearlyNumberLabel.Content = "الرقم السنوي (ثابت لا يتغير):";
            NextYearlyNumberTextBlock.Text = string.IsNullOrWhiteSpace(_existingYearlyNumber)
                ? "غير محدد"
                : _existingYearlyNumber;

            ManualReferenceNumberTextBox.Text = correspondence.ManualReferenceNumber ?? string.Empty;
            SenderTextBox.Text = correspondence.Sender ?? string.Empty;
            ReceiverTextBox.Text = correspondence.Receiver ?? string.Empty;
            SubjectTextBox.Text = correspondence.Subject ?? string.Empty;
            MessageContentTextBox.Text = correspondence.MessageContent ?? string.Empty;
            DateReceivedPicker.SelectedDate = NormalizeOptionalDate(correspondence.DateReceived);
            ResponseContentTextBox.Text = correspondence.ResponseContent ?? string.Empty;
            ResponseDatePicker.SelectedDate = NormalizeOptionalDate(correspondence.ResponseDate);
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
                    await LoadNextYearlyNumberAsync();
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

        private async Task LoadNextYearlyNumberAsync()
        {
            try
            {
                var nextNumber = await _caseService.GetNextYearlySequenceNumberAsync(DateTime.Now.Year);
                NextYearlyNumberTextBlock.Text = nextNumber;
            }
            catch
            {
                NextYearlyNumberTextBlock.Text = "خطأ في التحميل";
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (AuthorEmployeeComboBox.SelectedItem is not EmployeePickerOption selectedAuthor ||
                !selectedAuthor.Id.HasValue ||
                selectedAuthor.Id.Value <= 0)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار كاتب المراسلة.",
                    "بيانات ناقصة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                AuthorEmployeeComboBox.Focus();
                return;
            }

            if (!_isEditMode && !selectedAuthor.IsActive)
            {
                WpfMessageBox.Show(
                    "لا يمكن اختيار موظف غير نشط ككاتب لمراسلة جديدة. يرجى اختيار موظف نشط.",
                    "اختيار غير صالح",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                AuthorEmployeeComboBox.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(SenderTextBox.Text))
            {
                WpfMessageBox.Show(
                    "يرجى إدخال اسم المرسل.",
                    "بيانات ناقصة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                SenderTextBox.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(MessageContentTextBox.Text))
            {
                WpfMessageBox.Show(
                    "يرجى إدخال محتوى المراسلة.",
                    "بيانات ناقصة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                MessageContentTextBox.Focus();
                return;
            }

            ManualReferenceNumber = NormalizeOptionalText(ManualReferenceNumberTextBox.Text);
            SelectedAuthorEmployeeId = selectedAuthor.Id.Value;
            Sender = SenderTextBox.Text.Trim();
            Receiver = NormalizeOptionalText(ReceiverTextBox.Text);
            Subject = NormalizeOptionalText(SubjectTextBox.Text);
            MessageContent = MessageContentTextBox.Text.Trim();
            DateReceived = NormalizeOptionalDate(DateReceivedPicker.SelectedDate);
            ResponseContent = NormalizeOptionalText(ResponseContentTextBox.Text);
            ResponseDate = NormalizeOptionalDate(ResponseDatePicker.SelectedDate);
            DialogResult = true;
            Close();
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
