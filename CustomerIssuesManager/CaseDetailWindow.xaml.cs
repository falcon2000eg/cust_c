using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WpfControl = System.Windows.Controls.Control;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class CaseDetailWindow : Window
{
    private static readonly string[] DefaultStatuses = { "جديدة", "قيد التنفيذ", "تم حلها", "مغلقة" };

    private readonly ICaseService _caseService;
    private readonly IEmployeeService _employeeService;
    private readonly IFileManagerService _fileManagerService;
    private Case? _currentCase; // Null for new cases, existing for editing
    private string? _originalSubscriberNumber;
    private string? _originalPhone;
    private DateTime? _originalReceivedDate;
    private bool _isLoading;
    private bool _isSaving;

    public CaseDetailWindow(
        ICaseService caseService,
        IEmployeeService employeeService,
        IFileManagerService fileManagerService,
        Case? caseToEdit = null)
    {
        InitializeComponent();
        _caseService = caseService;
        _employeeService = employeeService;
        _fileManagerService = fileManagerService;
        _currentCase = caseToEdit;

        SubscriberNumberInputHelper.Attach(
            SubscriberNumberTextBox,
            tb =>
            {
                if (!_isLoading)
                {
                    ValidationHelper.ValidateSubscriberNumber(tb, isRequired: false);
                }
            });

        SetupLiveValidation();

        this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        this.Loaded += CaseDetailWindow_Loaded;
        AuditLogDataGrid.MouseDoubleClick += AuditLogDataGrid_MouseDoubleClick;
    }

    private void SetupLiveValidation()
    {
        CustomerNameTextBox.TextChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                ValidationHelper.ValidateRequiredField(CustomerNameTextBox, "اسم العميل");
            }
        };

        ProblemDescriptionTextBox.TextChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                ValidationHelper.ValidateRequiredField(ProblemDescriptionTextBox, "وصف المشكلة");
            }
        };

        PhoneTextBox.TextChanged += (_, _) =>
        {
            if (_isLoading)
            {
                return;
            }

            if (IsUnchangedLegacyPhone())
            {
                ValidationHelper.ClearValidationError(PhoneTextBox);
            }
            else
            {
                ValidationHelper.ValidatePhoneNumber(PhoneTextBox, isRequired: false);
            }
        };

        LastMeterReadingTextBox.TextChanged += (_, _) =>
        {
            if (_isLoading)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(LastMeterReadingTextBox.Text))
            {
                ValidationHelper.ClearValidationError(LastMeterReadingTextBox);
            }
            else
            {
                ValidationHelper.ValidateMeterReading(LastMeterReadingTextBox);
            }
        };

        DebtAmountTextBox.TextChanged += (_, _) =>
        {
            if (_isLoading)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(DebtAmountTextBox.Text))
            {
                ValidationHelper.ClearValidationError(DebtAmountTextBox);
            }
            else
            {
                ValidationHelper.ValidateDebtAmount(DebtAmountTextBox);
            }
        };

        CategoryComboBox.SelectionChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "التصنيف");
            }
        };

        PriorityComboBox.SelectionChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                ValidationHelper.ValidateRequiredComboBox(PriorityComboBox, "الأولوية");
            }
        };

        ReceivedDatePicker.SelectedDateChanged += (_, _) =>
        {
            if (_isLoading)
            {
                return;
            }

            if (IsUnchangedNullLegacyReceivedDate())
            {
                ValidationHelper.ClearValidationError(ReceivedDatePicker);
            }
            else
            {
                ValidationHelper.ValidateRequiredDatePicker(ReceivedDatePicker, "تاريخ الاستلام");
            }
        };
    }

    private bool IsUnchangedLegacyPhone()
    {
        return _currentCase != null &&
               string.Equals(PhoneTextBox.Text ?? string.Empty, _originalPhone ?? string.Empty, StringComparison.Ordinal);
    }

    private bool IsUnchangedNullLegacyReceivedDate()
    {
        return _currentCase != null &&
               _originalReceivedDate == null &&
               ReceivedDatePicker.SelectedDate == null;
    }

    private void ClearAllValidationErrors()
    {
        ValidationHelper.ClearValidationError(CustomerNameTextBox);
        ValidationHelper.ClearValidationError(TitleTextBox);
        ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
        ValidationHelper.ClearValidationError(PhoneTextBox);
        ValidationHelper.ClearValidationError(CategoryComboBox);
        ValidationHelper.ClearValidationError(StatusComboBox);
        ValidationHelper.ClearValidationError(PriorityComboBox);
        ValidationHelper.ClearValidationError(ReceivedDatePicker);
        ValidationHelper.ClearValidationError(ProblemDescriptionTextBox);
        ValidationHelper.ClearValidationError(LastMeterReadingTextBox);
        ValidationHelper.ClearValidationError(DebtAmountTextBox);
    }

    private async void CaseDetailWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);

        var activeEmployees = new List<Employee>();
        var allEmployees = new List<Employee>();
        var statusList = new List<string>(DefaultStatuses);

        _isLoading = true;
        try
        {
            try
            {
                // Load categories
                var categories = await _caseService.GetAllCategoriesAsync();
                CategoryComboBox.ItemsSource = categories;

                // Load statuses & priorities
                StatusComboBox.ItemsSource = statusList;
                PriorityComboBox.ItemsSource = CasePriorities.All;

                // Load active & all employees for responsible employee picker
                activeEmployees = (await _employeeService.GetActiveEmployeesAsync()).ToList();
                allEmployees = (await _employeeService.GetAllEmployeesAsync()).ToList();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CaseDetailWindow: Error loading categories or employees: {ex.Message}");
                WpfMessageBox.Show(
                    $"حصل خطأ أثناء تحميل القوائم الأساسية:\n{ex.Message}",
                    "خطأ في التحميل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            if (_currentCase != null) // Edit mode
            {
                var initialDisplayNum = CaseNumberHelper.GetDisplayNumber(_currentCase);
                Title = $"تفاصيل المشكلة — {initialDisplayNum}";

                // Load full case details including logs
                var fullCase = await _caseService.GetCaseByIdAsync(_currentCase.Id);
                if (fullCase == null)
                {
                    WpfMessageBox.Show("مش لاقيين تفاصيل المشكلة دي في قاعدة البيانات.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                    Close();
                    return;
                }
                _currentCase = fullCase;

                var fullDisplayNum = CaseNumberHelper.GetDisplayNumber(_currentCase);
                Title = $"تفاصيل المشكلة — {fullDisplayNum}";
                if (CaseNumberBadgeTextBlock != null && CaseNumberHeaderBanner != null)
                {
                    CaseNumberBadgeTextBlock.Text = fullDisplayNum;
                    CaseNumberHeaderBanner.Visibility = Visibility.Visible;
                }

                // Preserve original values for legacy-safe editing
                _originalSubscriberNumber = _currentCase.SubscriberNumber;
                _originalPhone = _currentCase.Phone;
                _originalReceivedDate = _currentCase.ReceivedDate;

                // Preserve any legacy non-standard status value in the dropdown
                var normalizedStatus = NormalizeStatus(_currentCase.Status);
                if (!statusList.Contains(normalizedStatus))
                {
                    statusList.Add(normalizedStatus);
                    StatusComboBox.ItemsSource = null;
                    StatusComboBox.ItemsSource = statusList;
                }

                // Populate fields
                CustomerNameTextBox.Text = _currentCase.CustomerName;
                TitleTextBox.Text = _currentCase.Title ?? string.Empty;
                SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, _currentCase.SubscriberNumber);
                PhoneTextBox.Text = _currentCase.Phone ?? string.Empty;
                AddressTextBox.Text = _currentCase.Address ?? string.Empty;
                ReceivedDatePicker.SelectedDate = _currentCase.ReceivedDate;
                CategoryComboBox.SelectedValue = _currentCase.CategoryId;
                StatusComboBox.SelectedItem = normalizedStatus;
                PriorityComboBox.SelectedItem = CasePriorities.Normalize(_currentCase.Priority);

                var responsibleOptions = EmployeePickerOption.BuildOptions(
                    activeEmployees,
                    _currentCase.ResponsibleEmployeeId,
                    _currentCase.ResponsibleEmployee,
                    allEmployees);
                ResponsibleEmployeeComboBox.ItemsSource = responsibleOptions;
                ResponsibleEmployeeComboBox.SelectedItem =
                    responsibleOptions.FirstOrDefault(o => o.Id == _currentCase.ResponsibleEmployeeId) ?? responsibleOptions[0];

                ProblemDescriptionTextBox.Text = _currentCase.ProblemDescription ?? string.Empty;
                ActionsTakenTextBox.Text = _currentCase.ActionsTaken ?? string.Empty;
                LastMeterReadingTextBox.Text = _currentCase.LastMeterReading?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                LastReadingDatePicker.SelectedDate = _currentCase.LastReadingDate;
                DebtAmountTextBox.Text = _currentCase.DebtAmount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

                // Populate Attachments (always loaded via GetCaseByIdAsync regardless of caller window)
                var attachmentsSnapshot = _currentCase.Attachments != null
                    ? _currentCase.Attachments
                        .OrderByDescending(a => a.UploadDate)
                        .ToList()
                    : new List<Attachment>();
                AttachmentsDataGrid.ItemsSource = attachmentsSnapshot;
                UpdateAttachmentsEmptyState(isNewCase: false, attachmentsSnapshot.Count);

                // Populate Correspondences (loaded with CreatedBy via GetCaseByIdAsync)
                var correspondencesSnapshot = _currentCase.Correspondences != null
                    ? _currentCase.Correspondences
                        .OrderBy(c => c.YearlySequenceNumber, StringComparer.Ordinal)
                        .ToList()
                    : new List<Correspondence>();
                CorrespondencesDataGrid.ItemsSource = correspondencesSnapshot;
                UpdateCorrespondencesEmptyState(isNewCase: false, correspondencesSnapshot.Count);

                // Populate Audit Log (materialized snapshot list)
                var auditLogsSnapshot = _currentCase.AuditLogs
                    .OrderByDescending(log => log.Timestamp)
                    .ToList();
                AuditLogDataGrid.ItemsSource = auditLogsSnapshot;
                UpdateAuditLogEmptyState(isNewCase: false, auditLogsSnapshot.Count);
            }
            else // Add mode
            {
                Title = "إضافة مشكلة جديدة";
                if (CaseNumberHeaderBanner != null)
                {
                    CaseNumberHeaderBanner.Visibility = Visibility.Collapsed;
                }
                _originalSubscriberNumber = null;
                _originalPhone = null;
                _originalReceivedDate = null;

                StatusComboBox.SelectedItem = "جديدة";
                PriorityComboBox.SelectedItem = CasePriorities.Default;
                ReceivedDatePicker.SelectedDate = DateTime.Now;

                var responsibleOptions = EmployeePickerOption.BuildOptions(activeEmployees);
                ResponsibleEmployeeComboBox.ItemsSource = responsibleOptions;
                ResponsibleEmployeeComboBox.SelectedItem = responsibleOptions[0];
                AttachmentsDataGrid.ItemsSource = null;
                UpdateAttachmentsEmptyState(isNewCase: true, 0);
                CorrespondencesDataGrid.ItemsSource = null;
                UpdateCorrespondencesEmptyState(isNewCase: true, 0);
                AuditLogDataGrid.ItemsSource = null;
                UpdateAuditLogEmptyState(isNewCase: true, 0);
            }

            ClearAllValidationErrors();
            UpdateOpenCaseFolderButtonState();
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حصل خطأ أثناء تحميل بيانات المشكلة:\n{ex.Message}",
                "خطأ في التحميل",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void UpdateOpenCaseFolderButtonState()
    {
        bool hasSavedCase = _currentCase != null && _currentCase.Id > 0;
        if (OpenCaseFolderButton != null)
        {
            OpenCaseFolderButton.IsEnabled = hasSavedCase;
        }
        if (BackupAttachmentsZipButton != null)
        {
            BackupAttachmentsZipButton.IsEnabled = hasSavedCase;
        }
    }

    private void UpdateAttachmentsEmptyState(bool isNewCase, int attachmentCount)
    {
        if (AttachmentsEmptyStatePanel == null)
        {
            return;
        }

        if (attachmentCount > 0)
        {
            AttachmentsEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        if (isNewCase)
        {
            AttachmentsEmptyStateTitleTextBlock.Text = "لا توجد مرفقات بعد";
            AttachmentsEmptyStateHintTextBlock.Text = "احفظ المشكلة أولاً ثم أضف المرفقات من الشاشة الرئيسية.";
        }
        else
        {
            AttachmentsEmptyStateTitleTextBlock.Text = "لا توجد مرفقات مسجلة لهذه المشكلة";
            AttachmentsEmptyStateHintTextBlock.Text = "يمكنك إضافة مرفقات من تبويب «المرفقات» في الشاشة الرئيسية.";
        }

        AttachmentsEmptyStatePanel.Visibility = Visibility.Visible;
    }

    private async void BackupAttachmentsZipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0)
        {
            WpfMessageBox.Show(
                "لا يمكن عمل نسخة مضغوطة لمرفقات قضية جديدة قبل حفظها أولاً.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            await AttachmentZipBackupHelper.BackupCaseAttachmentsToZipAsync(
                this,
                _currentCase.Id,
                _caseService,
                _fileManagerService,
                setStatus: null,
                BackupAttachmentsZipButton,
                SaveButton);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حصل خطأ أثناء عمل نسخة مضغوطة للمرفقات:\n{ex.Message}",
                "خطأ في النسخ الاحتياطي للمرفقات",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void UpdateCorrespondencesEmptyState(bool isNewCase, int correspondenceCount)
    {
        if (CorrespondencesEmptyStatePanel == null)
        {
            return;
        }

        if (correspondenceCount > 0)
        {
            CorrespondencesEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        if (isNewCase)
        {
            CorrespondencesEmptyStateTitleTextBlock.Text = "لا توجد مراسلات بعد";
            CorrespondencesEmptyStateHintTextBlock.Text = "احفظ المشكلة أولاً ثم أضف المراسلات من الشاشة الرئيسية.";
        }
        else
        {
            CorrespondencesEmptyStateTitleTextBlock.Text = "لا توجد مراسلات مسجلة لهذه المشكلة";
            CorrespondencesEmptyStateHintTextBlock.Text = "يمكنك إضافة أو تعديل المراسلات من تبويب «المراسلات» في الشاشة الرئيسية.";
        }

        CorrespondencesEmptyStatePanel.Visibility = Visibility.Visible;
    }

    private void UpdateAuditLogEmptyState(bool isNewCase, int logCount)
    {
        if (AuditLogEmptyStatePanel == null)
        {
            return;
        }

        if (logCount > 0)
        {
            AuditLogEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        if (isNewCase)
        {
            AuditLogEmptyStateTitleTextBlock.Text = "لا يوجد سجل تدقيق بعد";
            AuditLogEmptyStateHintTextBlock.Text = "هيتم تسجيل حركات التدقيق تلقائياً بمجرد حفظ المشكلة.";
        }
        else
        {
            AuditLogEmptyStateTitleTextBlock.Text = "لا توجد حركات مسجلة في سجل التدقيق لهذه المشكلة";
            AuditLogEmptyStateHintTextBlock.Text = "أي تعديل جديد على المشكلة هيظهر هنا تلقائياً.";
        }

        AuditLogEmptyStatePanel.Visibility = Visibility.Visible;
    }

    private void OpenCaseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0)
        {
            WpfMessageBox.Show(
                "لا يمكن فتح مجلد لقضية جديدة قبل حفظها أولاً.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!_fileManagerService.TryOpenCaseFolder(_currentCase.Id, out var errorMessage))
        {
            WpfMessageBox.Show(
                errorMessage ?? "مجلد مرفقات القضية غير موجود حالياً على الجهاز.",
                "مجلد القضية غير موجود",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private static string NormalizeStatus(string? status)
    {
        var trimmed = status?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? "جديدة" : trimmed;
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
        if (!_isLoading)
        {
            ValidationHelper.ValidateRequiredComboBox(StatusComboBox, "الحالة");
        }
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving)
        {
            return;
        }

        _isSaving = true;
        SaveButton.IsEnabled = false;

        try
        {
            if (App.CurrentUser?.Id == null)
            {
                WpfMessageBox.Show(
                    "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                    "خطأ في المستخدم",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            bool isNewCase = _currentCase == null;
            var errors = new List<string>();
            WpfControl? firstInvalidControl = null;

            void RecordInvalid(WpfControl control, string message)
            {
                firstInvalidControl ??= control;
                errors.Add(message);
            }

            // 1. Customer Name (required)
            if (!ValidationHelper.ValidateRequiredField(CustomerNameTextBox, "اسم العميل"))
            {
                RecordInvalid(CustomerNameTextBox, "• اسم العميل مطلوب");
            }

            // 1b. Title (optional, max length)
            var candidateTitle = TitleTextBox.Text?.Trim();
            if (!string.IsNullOrEmpty(candidateTitle) && candidateTitle.Length > CaseService.MaxCaseTitleLength)
            {
                RecordInvalid(TitleTextBox, $"• عنوان القضية لا يمكن أن يزيد عن {CaseService.MaxCaseTitleLength} حرف");
            }
            else
            {
                ValidationHelper.ClearValidationError(TitleTextBox);
            }

            // 2. Category (required)
            var selectedCategory = CategoryComboBox.SelectedItem as IssueCategory;
            if (!ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "التصنيف") || selectedCategory == null)
            {
                RecordInvalid(CategoryComboBox, "• تصنيف المشكلة مطلوب");
            }

            // 3. Problem Description (required)
            if (!ValidationHelper.ValidateRequiredField(ProblemDescriptionTextBox, "وصف المشكلة"))
            {
                RecordInvalid(ProblemDescriptionTextBox, "• وصف المشكلة مطلوب");
            }

            // 4. Status (required & normalized)
            var rawStatus = StatusComboBox.SelectedItem as string;
            if (!ValidationHelper.ValidateRequiredComboBox(StatusComboBox, "الحالة") || string.IsNullOrWhiteSpace(rawStatus))
            {
                RecordInvalid(StatusComboBox, "• حالة المشكلة مطلوبة");
            }

            // 5. Priority (required & normalized)
            var rawPriority = PriorityComboBox.SelectedItem as string;
            if (!ValidationHelper.ValidateRequiredComboBox(PriorityComboBox, "الأولوية") || string.IsNullOrWhiteSpace(rawPriority))
            {
                RecordInvalid(PriorityComboBox, "• أولوية المشكلة مطلوبة");
            }

            // 6. Received Date (required on new cases / edited dates; preserve untouched legacy null on edit)
            if (IsUnchangedNullLegacyReceivedDate())
            {
                ValidationHelper.ClearValidationError(ReceivedDatePicker);
            }
            else if (!ValidationHelper.ValidateRequiredDatePicker(ReceivedDatePicker, "تاريخ الاستلام"))
            {
                RecordInvalid(ReceivedDatePicker, "• تاريخ الاستلام مطلوب");
            }

            // 7. Subscriber Number (optional; preserve untouched legacy value; otherwise strict 14-digit canonical format)
            string? subscriberNumberToSave = null;
            bool isUnchangedLegacySubscriberNumber = !isNewCase &&
                SubscriberNumberInputHelper.IsUnchangedLegacyValue(SubscriberNumberTextBox, _originalSubscriberNumber);

            if (isUnchangedLegacySubscriberNumber)
            {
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
                RecordInvalid(
                    SubscriberNumberTextBox,
                    $"• رقم المشترك مش كامل أو غير صحيح (لازم يكون 14 رقم بالصيغة: {SubscriberNumberFormatter.ExampleFormat})");
            }

            // 8. Phone (optional; preserve untouched legacy value on edit; otherwise validate via ValidationHelper)
            string? phoneToSave;
            if (IsUnchangedLegacyPhone())
            {
                ValidationHelper.ClearValidationError(PhoneTextBox);
                phoneToSave = _originalPhone;
            }
            else if (ValidationHelper.ValidatePhoneNumber(PhoneTextBox, isRequired: false))
            {
                var trimmedPhone = PhoneTextBox.Text?.Trim();
                phoneToSave = string.IsNullOrEmpty(trimmedPhone) ? null : trimmedPhone;
            }
            else
            {
                phoneToSave = null;
                RecordInvalid(PhoneTextBox, "• رقم الهاتف غير صحيح (لازم يكون من 7 إلى 15 رقم بدون حروف)");
            }

            // 9. Last Meter Reading (optional non-negative numeric via ValidationHelper)
            decimal? parsedLastMeterReading = null;
            if (string.IsNullOrWhiteSpace(LastMeterReadingTextBox.Text))
            {
                ValidationHelper.ClearValidationError(LastMeterReadingTextBox);
            }
            else if (ValidationHelper.ValidateMeterReading(LastMeterReadingTextBox) &&
                     ValidationHelper.TryParseNonNegativeDecimal(LastMeterReadingTextBox.Text, out var lastMeter))
            {
                parsedLastMeterReading = lastMeter;
            }
            else
            {
                RecordInvalid(LastMeterReadingTextBox, "• قيمة آخر قراءة للعداد غير صحيحة (يرجى إدخال رقم غير سالب)");
            }

            // 10. Debt Amount (optional non-negative numeric via ValidationHelper)
            decimal? parsedDebtAmount = null;
            if (string.IsNullOrWhiteSpace(DebtAmountTextBox.Text))
            {
                ValidationHelper.ClearValidationError(DebtAmountTextBox);
            }
            else if (ValidationHelper.ValidateDebtAmount(DebtAmountTextBox) &&
                     ValidationHelper.TryParseNonNegativeDecimal(DebtAmountTextBox.Text, out var debt))
            {
                parsedDebtAmount = debt;
            }
            else
            {
                RecordInvalid(DebtAmountTextBox, "• مبلغ المديونية غير صحيح (يرجى إدخال رقم موجب أو صفر)");
            }

            if (errors.Count > 0)
            {
                ValidationHelper.ShowValidationSummary(errors);
                firstInvalidControl?.Focus();
                return;
            }

            // Non-blocking duplicate SubscriberNumber warning before creating/saving the case
            if (!string.IsNullOrWhiteSpace(subscriberNumberToSave))
            {
                int? excludeCaseId = isNewCase ? null : _currentCase!.Id;
                List<Case> matchingCases;
                using (BusyScope.Enter())
                {
                    matchingCases = await _caseService.FindCasesBySubscriberNumberAsync(subscriberNumberToSave, excludeCaseId);
                }
                if (matchingCases.Count > 0 &&
                    !SubscriberNumberInputHelper.ConfirmDuplicateSubscriberNumber(subscriberNumberToSave, matchingCases))
                {
                    return;
                }
            }

            var selectedResponsibleEmployeeId = (ResponsibleEmployeeComboBox.SelectedItem as EmployeePickerOption)?.Id;
            var normalizedStatusToSave = NormalizeStatus(rawStatus);
            var normalizedPriorityToSave = CasePriorities.Normalize(rawPriority);
            var trimmedCustomerName = CustomerNameTextBox.Text.Trim();
            var trimmedTitle = TitleTextBox.Text?.Trim();
            var trimmedProblemDescription = ProblemDescriptionTextBox.Text.Trim();
            var trimmedAddress = AddressTextBox.Text?.Trim();
            var trimmedActionsTaken = ActionsTakenTextBox.Text?.Trim();

            Case caseToSave;
            if (isNewCase)
            {
                caseToSave = new Case
                {
                    CustomerName = trimmedCustomerName,
                    CategoryId = selectedCategory!.Id,
                    Status = normalizedStatusToSave,
                    Priority = normalizedPriorityToSave,
                    ResponsibleEmployeeId = selectedResponsibleEmployeeId,
                    CreatedById = App.CurrentUser.Id,
                    CreatedBy = null!,
                    Category = null!,
                };
            }
            else
            {
                caseToSave = _currentCase!;
            }

            // Populate the case object from the form
            caseToSave.CustomerName = trimmedCustomerName;
            caseToSave.Title = string.IsNullOrEmpty(trimmedTitle) ? null : trimmedTitle;
            caseToSave.SubscriberNumber = subscriberNumberToSave;
            caseToSave.Phone = phoneToSave;
            caseToSave.Address = string.IsNullOrEmpty(trimmedAddress) ? null : trimmedAddress;
            caseToSave.ReceivedDate = ReceivedDatePicker.SelectedDate;
            caseToSave.CategoryId = selectedCategory!.Id;
            if (!isNewCase)
            {
                caseToSave.Category = selectedCategory;
            }
            caseToSave.Status = normalizedStatusToSave;
            caseToSave.Priority = normalizedPriorityToSave;
            caseToSave.ResponsibleEmployeeId = selectedResponsibleEmployeeId;
            caseToSave.ResponsibleEmployee = null;
            caseToSave.ProblemDescription = trimmedProblemDescription;
            caseToSave.ActionsTaken = string.IsNullOrEmpty(trimmedActionsTaken) ? null : trimmedActionsTaken;
            caseToSave.LastMeterReading = parsedLastMeterReading;
            caseToSave.DebtAmount = parsedDebtAmount;
            caseToSave.LastReadingDate = LastReadingDatePicker.SelectedDate;
            caseToSave.ModifiedDate = DateTime.Now;
            caseToSave.ModifiedById = App.CurrentUser.Id;

            using (BusyScope.Enter())
            {
                if (isNewCase)
                {
                    _currentCase = await _caseService.CreateCaseAsync(caseToSave, App.CurrentUser.Id);
                }
                else
                {
                    await _caseService.UpdateCaseAsync(caseToSave, App.CurrentUser.Id);
                }
            }

            DialogResult = true; // This will close the dialog and indicate success
            Close();
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حصل خطأ أثناء حفظ البيانات:\n{ex.Message}", "خطأ في الحفظ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isSaving = false;
            SaveButton.IsEnabled = true;
        }
    }
}
