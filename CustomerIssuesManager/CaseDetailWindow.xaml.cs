using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class CaseDetailWindow : Window
{
    private readonly ICaseService _caseService;
    private readonly IEmployeeService _employeeService;
    private Case? _currentCase; // Null for new cases, existing for editing
    private string? _originalSubscriberNumber;

    public CaseDetailWindow(ICaseService caseService, IEmployeeService employeeService, Case? caseToEdit = null)
    {
        InitializeComponent();
        _caseService = caseService;
        _employeeService = employeeService;
        _currentCase = caseToEdit;
        SubscriberNumberInputHelper.Attach(
            SubscriberNumberTextBox,
            tb => ValidationHelper.ValidateSubscriberNumber(tb, isRequired: false));
        this.Loaded += CaseDetailWindow_Loaded;
        AuditLogDataGrid.MouseDoubleClick += AuditLogDataGrid_MouseDoubleClick;
    }

    private async void CaseDetailWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var activeEmployees = new System.Collections.Generic.List<Employee>();
        var allEmployees = new System.Collections.Generic.List<Employee>();

        try
        {
            // Load categories
            var categories = await _caseService.GetAllCategoriesAsync();
            CategoryComboBox.ItemsSource = categories;

            // Load statuses & priorities
            StatusComboBox.ItemsSource = new[] { "جديدة", "قيد التنفيذ", "تم حلها", "مغلقة" };
            PriorityComboBox.ItemsSource = CasePriorities.All;

            // Load active & all employees for responsible employee picker
            activeEmployees = (await _employeeService.GetActiveEmployeesAsync()).ToList();
            allEmployees = (await _employeeService.GetAllEmployeesAsync()).ToList();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CaseDetailWindow: Error loading categories or employees: {ex.Message}");
        }

        if (_currentCase != null) // Edit mode
        {
            Title = $"تعديل المشكلة رقم: {_currentCase.Id}";
            
            // Load full case details including logs
            var fullCase = await _caseService.GetCaseByIdAsync(_currentCase.Id);
            if(fullCase == null) {
                WpfMessageBox.Show("لا يمكن العثور على تفاصيل المشكلة.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                Close();
                return;
            }
            _currentCase = fullCase;

            // Populate fields
            _originalSubscriberNumber = _currentCase.SubscriberNumber;
            CustomerNameTextBox.Text = _currentCase.CustomerName;
            SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, _currentCase.SubscriberNumber);
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            PhoneTextBox.Text = _currentCase.Phone ?? "";
            AddressTextBox.Text = _currentCase.Address ?? "";
            ReceivedDatePicker.SelectedDate = _currentCase.ReceivedDate;
            CategoryComboBox.SelectedValue = _currentCase.CategoryId;
            StatusComboBox.SelectedItem = _currentCase.Status;
            PriorityComboBox.SelectedItem = CasePriorities.Normalize(_currentCase.Priority);

            var responsibleOptions = EmployeePickerOption.BuildOptions(
                activeEmployees,
                _currentCase.ResponsibleEmployeeId,
                _currentCase.ResponsibleEmployee,
                allEmployees);
            ResponsibleEmployeeComboBox.ItemsSource = responsibleOptions;
            ResponsibleEmployeeComboBox.SelectedItem =
                responsibleOptions.FirstOrDefault(o => o.Id == _currentCase.ResponsibleEmployeeId) ?? responsibleOptions[0];

            ProblemDescriptionTextBox.Text = _currentCase.ProblemDescription ?? "";
            ActionsTakenTextBox.Text = _currentCase.ActionsTaken ?? "";
            LastMeterReadingTextBox.Text = _currentCase.LastMeterReading?.ToString();
            LastReadingDatePicker.SelectedDate = _currentCase.LastReadingDate;
            DebtAmountTextBox.Text = _currentCase.DebtAmount?.ToString();

            // Populate Audit Log (materialized snapshot list)
            AuditLogDataGrid.ItemsSource = _currentCase.AuditLogs
                .OrderByDescending(log => log.Timestamp)
                .ToList();
        }
        else // Add mode
        {
            Title = "إضافة مشكلة جديدة";
            StatusComboBox.SelectedItem = "جديدة";
            PriorityComboBox.SelectedItem = CasePriorities.Default;
            ReceivedDatePicker.SelectedDate = DateTime.Now;

            var responsibleOptions = EmployeePickerOption.BuildOptions(activeEmployees);
            ResponsibleEmployeeComboBox.ItemsSource = responsibleOptions;
            ResponsibleEmployeeComboBox.SelectedItem = responsibleOptions[0];
        }
    }

    private void AuditLogDataGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (AuditLogDataGrid.SelectedItem is AuditLog log)
        {
            string oldVals = log.OldValues ?? "(لا يوجد)";
            string newVals = log.NewValues ?? "(لا يوجد)";
            string msg = $"القيم القديمة:\n{oldVals}\n\nالقيم الجديدة:\n{newVals}";
            WpfMessageBox.Show(msg, "تفاصيل التعديل", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void StatusComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (StatusComboBox.SelectedItem is string selectedStatus)
        {
            System.Diagnostics.Debug.WriteLine($"CaseDetailWindow - StatusComboBox selection changed to: {selectedStatus}");
            if (_currentCase != null)
            {
                _currentCase.Status = selectedStatus;
            }
        }
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        // Basic Validation
        if (string.IsNullOrWhiteSpace(CustomerNameTextBox.Text) || CategoryComboBox.SelectedItem == null)
        {
            WpfMessageBox.Show("اسم العميل والتصنيف حقول إجبارية.", "بيانات ناقصة", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var selectedCategory = CategoryComboBox.SelectedItem as IssueCategory;
        if (selectedCategory == null)
        {
            WpfMessageBox.Show("يرجى اختيار تصنيف للمشكلة.", "بيانات ناقصة", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (App.CurrentUser?.Id == null)
        {
            WpfMessageBox.Show("خطأ في تحديد المستخدم الحالي.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        bool isNewCase = _currentCase == null;
        string? subscriberNumberToSave;

        bool isUnchangedLegacySubscriberNumber = !isNewCase &&
            SubscriberNumberInputHelper.IsUnchangedLegacyValue(SubscriberNumberTextBox, _originalSubscriberNumber);

        if (isUnchangedLegacySubscriberNumber)
        {
            // الحفاظ على رقم المشترك القديم كما هو إذا لم يقم المستخدم بتعديله
            subscriberNumberToSave = _originalSubscriberNumber;
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
        }
        else if (string.IsNullOrWhiteSpace(SubscriberNumberTextBox.Text))
        {
            subscriberNumberToSave = null;
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
        }
        else if (SubscriberNumberFormatter.TryFormat(SubscriberNumberTextBox.Text, out var canonicalSubscriberNumber))
        {
            subscriberNumberToSave = canonicalSubscriberNumber;
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
        }
        else
        {
            ValidationHelper.ValidateSubscriberNumber(SubscriberNumberTextBox, isRequired: false);
            WpfMessageBox.Show(
                $"رقم المشترك مش كامل أو غير صحيح.\nلازم يكون 14 رقم بالصيغة: {SubscriberNumberFormatter.ExampleFormat}",
                "خطأ في رقم المشترك",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            SubscriberNumberTextBox.Focus();
            return;
        }

        // Validate decimal inputs before mutating state or checking duplicates
        decimal? parsedLastMeterReading = null;
        if (!string.IsNullOrWhiteSpace(LastMeterReadingTextBox.Text))
        {
            if (decimal.TryParse(LastMeterReadingTextBox.Text, out var lastMeter))
                parsedLastMeterReading = lastMeter;
            else
            {
                WpfMessageBox.Show("قيمة قراءة العداد غير صحيحة. يرجى إدخال رقم صحيح.", "خطأ في الإدخال", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        decimal? parsedDebtAmount = null;
        if (!string.IsNullOrWhiteSpace(DebtAmountTextBox.Text))
        {
            if (decimal.TryParse(DebtAmountTextBox.Text, out var debt))
                parsedDebtAmount = debt;
            else
            {
                WpfMessageBox.Show("قيمة الدين غير صحيحة. يرجى إدخال رقم صحيح.", "خطأ في الإدخال", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }

        try
        {
            // Non-blocking duplicate warning before creating/saving the case
            if (!string.IsNullOrWhiteSpace(subscriberNumberToSave))
            {
                int? excludeCaseId = isNewCase ? null : _currentCase!.Id;
                var matchingCases = await _caseService.FindCasesBySubscriberNumberAsync(subscriberNumberToSave, excludeCaseId);
                if (matchingCases.Count > 0 &&
                    !SubscriberNumberInputHelper.ConfirmDuplicateSubscriberNumber(subscriberNumberToSave, matchingCases))
                {
                    return;
                }
            }

            var selectedResponsibleEmployeeId = (ResponsibleEmployeeComboBox.SelectedItem as EmployeePickerOption)?.Id;

            Case caseToSave;
            if (isNewCase)
            {
                caseToSave = new Case
                {
                    CustomerName = CustomerNameTextBox.Text,
                    CategoryId = selectedCategory.Id,
                    Status = StatusComboBox.SelectedItem as string ?? "جديدة",
                    Priority = CasePriorities.Normalize(PriorityComboBox.SelectedItem as string),
                    ResponsibleEmployeeId = selectedResponsibleEmployeeId,
                    CreatedById = App.CurrentUser.Id,
                    CreatedBy = App.CurrentUser,
                    Category = selectedCategory,
                };
            }
            else
            {
                caseToSave = _currentCase!;
            }

            // Populate the case object from the form
            caseToSave.CustomerName = CustomerNameTextBox.Text;
            caseToSave.SubscriberNumber = subscriberNumberToSave;
            caseToSave.Phone = PhoneTextBox.Text;
            caseToSave.Address = AddressTextBox.Text;
            caseToSave.ReceivedDate = ReceivedDatePicker.SelectedDate;
            caseToSave.CategoryId = selectedCategory.Id;
            caseToSave.Status = StatusComboBox.SelectedItem as string ?? "جديدة";
            caseToSave.Priority = CasePriorities.Normalize(PriorityComboBox.SelectedItem as string);
            caseToSave.ResponsibleEmployeeId = selectedResponsibleEmployeeId;
            caseToSave.ResponsibleEmployee = null;
            caseToSave.ProblemDescription = ProblemDescriptionTextBox.Text;
            caseToSave.ActionsTaken = ActionsTakenTextBox.Text;
            caseToSave.LastMeterReading = parsedLastMeterReading;
            caseToSave.DebtAmount = parsedDebtAmount;
            caseToSave.LastReadingDate = LastReadingDatePicker.SelectedDate;
            caseToSave.ModifiedDate = DateTime.Now;
            caseToSave.ModifiedById = App.CurrentUser.Id;

            if (isNewCase)
            {
                _currentCase = await _caseService.CreateCaseAsync(caseToSave, App.CurrentUser.Id);
            }
            else
            {
                await _caseService.UpdateCaseAsync(caseToSave, App.CurrentUser.Id);
            }

            DialogResult = true; // This will close the dialog and indicate success
            Close();
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ أثناء حفظ البيانات: {ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
