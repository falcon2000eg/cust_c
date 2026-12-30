using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfControl = System.Windows.Controls.Control;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class CaseDetailWindow : Window
{
    private sealed class DraftAttachmentItem
    {
        public string SourceFilePath { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public string FileType { get; init; } = string.Empty;
        public long? FileSize { get; init; }
        public string FormattedFileSize => FileSize.HasValue
            ? FileManagerService.FormatFileSizeBytes(FileSize.Value)
            : "—";
        public string Description { get; init; } = string.Empty;
        public DateTime UploadDate { get; init; } = DateTime.Now;
        public Employee? UploadedBy { get; init; }
        public bool CopyToCaseFolder { get; init; }
    }

    private static readonly string[] DefaultStatuses = { "جديدة", "قيد التنفيذ", "تم حلها", "مغلقة" };

    private readonly ICaseService _caseService;
    private readonly IEmployeeService _employeeService;
    private readonly IFileManagerService _fileManagerService;
    private readonly ISettingsService? _settingsService;
    private readonly List<DraftAttachmentItem> _draftAttachments = new();
    private List<IssueCategory> _allCategories = new();
    private List<IssueCategory> _activeCategories = new();
    private Case? _currentCase; // Null for new cases, existing for editing
    private string? _originalSubscriberNumber;
    private string? _originalPhone;
    private DateTime? _originalReceivedDate;
    private int? _pendingFocusCorrespondenceId;
    private bool _isLoading;
    private bool _isSaving;
    private bool _isProcessingChildAction;

    public bool HasChildChanges { get; private set; }

    public CaseDetailWindow(
        ICaseService caseService,
        IEmployeeService employeeService,
        IFileManagerService fileManagerService,
        Case? caseToEdit = null,
        ISettingsService? settingsService = null)
    {
        InitializeComponent();
        _caseService = caseService;
        _employeeService = employeeService;
        _fileManagerService = fileManagerService;
        _currentCase = caseToEdit;
        _settingsService = settingsService ?? (System.Windows.Application.Current as App)?.Services.GetService<ISettingsService>();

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

    public void FocusCorrespondenceOnLoad(int correspondenceId)
    {
        _pendingFocusCorrespondenceId = correspondenceId;
    }

    private bool IsEditMode => _currentCase != null && _currentCase.Id > 0;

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
                // Load active & all categories (new cases show active only; edit mode preserves legacy inactive category)
                _allCategories = (await _caseService.GetAllCategoriesAsync()).ToList();
                _activeCategories = _allCategories.Where(c => c.IsActive).ToList();
                CategoryComboBox.ItemsSource = CategoryPickerOption.BuildOptions(_activeCategories);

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
                var editCategoryOptions = CategoryPickerOption.BuildOptions(
                    _activeCategories,
                    _currentCase.CategoryId,
                    _currentCase.Category,
                    _allCategories);
                CategoryComboBox.ItemsSource = editCategoryOptions;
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

                BindSavedChildCollections(_currentCase);

                if (_pendingFocusCorrespondenceId.HasValue)
                {
                    int targetCorrId = _pendingFocusCorrespondenceId.Value;
                    _pendingFocusCorrespondenceId = null;
                    SelectCorrespondenceRow(targetCorrId);
                }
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

                RefreshDraftAttachmentsGrid();
                CorrespondencesDataGrid.ItemsSource = null;
                UpdateCorrespondencesEmptyState(isNewCase: true, 0);
                AuditLogDataGrid.ItemsSource = null;
                UpdateAuditLogEmptyState(isNewCase: true, 0);
            }

            ClearAllValidationErrors();
            UpdateActionButtonsForMode();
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

    private void BindSavedChildCollections(Case caseEntity)
    {
        var attachmentsSnapshot = caseEntity.Attachments != null
            ? caseEntity.Attachments
                .OrderByDescending(a => a.UploadDate)
                .ToList()
            : new List<Attachment>();
        AttachmentsDataGrid.ItemsSource = attachmentsSnapshot;
        AttachmentsTabItem.Header = attachmentsSnapshot.Count > 0
            ? $"المرفقات ({attachmentsSnapshot.Count})"
            : "المرفقات";
        UpdateAttachmentsEmptyState(isNewCase: false, attachmentsSnapshot.Count);

        var correspondencesSnapshot = caseEntity.Correspondences != null
            ? caseEntity.Correspondences
                .OrderBy(c => c.YearlySequenceNumber, StringComparer.Ordinal)
                .ToList()
            : new List<Correspondence>();
        CorrespondencesDataGrid.ItemsSource = correspondencesSnapshot;
        CorrespondencesTabItem.Header = correspondencesSnapshot.Count > 0
            ? $"المراسلات ({correspondencesSnapshot.Count})"
            : "المراسلات";
        UpdateCorrespondencesEmptyState(isNewCase: false, correspondencesSnapshot.Count);

        var auditLogsSnapshot = caseEntity.AuditLogs != null
            ? caseEntity.AuditLogs
                .OrderByDescending(log => log.Timestamp)
                .ToList()
            : new List<AuditLog>();
        AuditLogDataGrid.ItemsSource = auditLogsSnapshot;
        UpdateAuditLogEmptyState(isNewCase: false, auditLogsSnapshot.Count);
    }

    private async Task ReloadSavedChildCollectionsAsync()
    {
        if (!IsEditMode || _currentCase == null)
        {
            return;
        }

        var refreshed = await _caseService.GetCaseByIdAsync(_currentCase.Id);
        if (refreshed == null)
        {
            return;
        }

        _currentCase.Attachments = refreshed.Attachments;
        _currentCase.Correspondences = refreshed.Correspondences;
        _currentCase.AuditLogs = refreshed.AuditLogs;
        BindSavedChildCollections(_currentCase);
        UpdateActionButtonsForMode();
    }

    private void SelectCorrespondenceRow(int correspondenceId)
    {
        if (DetailTabControl != null && CorrespondencesTabItem != null)
        {
            DetailTabControl.SelectedItem = CorrespondencesTabItem;
        }

        if (CorrespondencesDataGrid.ItemsSource is IEnumerable<Correspondence> items)
        {
            var match = items.FirstOrDefault(c => c.Id == correspondenceId);
            if (match != null)
            {
                CorrespondencesDataGrid.SelectedItem = match;
                CorrespondencesDataGrid.ScrollIntoView(match);
                CorrespondencesDataGrid.Focus();
            }
        }
    }

    private void RefreshDraftAttachmentsGrid()
    {
        AttachmentsDataGrid.ItemsSource = null;
        AttachmentsDataGrid.ItemsSource = _draftAttachments.ToList();
        AttachmentsTabItem.Header = _draftAttachments.Count > 0
            ? $"المرفقات ({_draftAttachments.Count})"
            : "المرفقات";
        UpdateAttachmentsEmptyState(isNewCase: true, _draftAttachments.Count);
    }

    private void UpdateActionButtonsForMode()
    {
        bool hasSavedCase = IsEditMode;

        if (OpenCaseFolderButton != null)
        {
            OpenCaseFolderButton.IsEnabled = hasSavedCase;
        }
        if (BackupAttachmentsZipButton != null)
        {
            BackupAttachmentsZipButton.IsEnabled = hasSavedCase;
        }
        if (AttachmentDetailsButton != null)
        {
            AttachmentDetailsButton.IsEnabled = hasSavedCase;
        }
        if (AttachmentDetailsContextMenuItem != null)
        {
            AttachmentDetailsContextMenuItem.IsEnabled = hasSavedCase;
        }
        if (RemoveAttachmentButton != null)
        {
            RemoveAttachmentButton.Content = hasSavedCase ? "🗑 حذف مرفق" : "🗑 إزالة";
            RemoveAttachmentButton.ToolTip = hasSavedCase
                ? "حذف المرفق المحدد من المشكلة"
                : "إزالة الملف المحدد من قائمة المرفقات المجهزة قبل الحفظ";
        }
        if (RemoveAttachmentContextMenuItem != null)
        {
            RemoveAttachmentContextMenuItem.Header = hasSavedCase ? "🗑 حذف مرفق" : "🗑 إزالة";
        }
        if (AddCorrespondenceButton != null)
        {
            AddCorrespondenceButton.IsEnabled = hasSavedCase;
        }
        if (EditCorrespondenceButton != null)
        {
            EditCorrespondenceButton.IsEnabled = hasSavedCase;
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
            AttachmentsEmptyStateTitleTextBlock.Text = "لا توجد مرفقات مجهزة بعد";
            AttachmentsEmptyStateHintTextBlock.Text = "اضغط «📎 إضافة مرفق» أو اسحب الملفات وأفلتها هنا لتجهيزها وإضافتها تلقائياً مع حفظ المشكلة.";
        }
        else
        {
            AttachmentsEmptyStateTitleTextBlock.Text = "لا توجد مرفقات مسجلة لهذه المشكلة";
            AttachmentsEmptyStateHintTextBlock.Text = "يمكنك إضافة ملفات من زر «📎 إضافة مرفق» بالأعلى أو سحبها وإفلاتها هنا مباشرة.";
        }

        AttachmentsEmptyStatePanel.Visibility = Visibility.Visible;
    }

    private bool GetDefaultIsCopyMode()
    {
        var configuredMode = _settingsService?.GetAttachmentManagementMode()
            ?? _fileManagerService.GetAttachmentManagementMode();
        return _fileManagerService.IsCopyMode(configuredMode);
    }

    private async void AddAttachmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        try
        {
            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "اختر ملفاً أو عدة ملفات للمرفقات",
                Filter = "جميع الملفات|*.*|مستندات|*.pdf;*.doc;*.docx|صور|*.jpg;*.jpeg;*.png;*.gif",
                Multiselect = true
            };

            if (openFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var selectedPaths = openFileDialog.FileNames
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            await HandleIncomingAttachmentsAsync(selectedPaths, skippedDirectories: 0);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حصل خطأ أثناء إضافة المرفقات:\n{ex.Message}",
                "خطأ في إضافة المرفقات",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void AttachmentsDropTarget_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        bool canAccept = !_isLoading &&
                         !_isSaving &&
                         !_isProcessingChildAction &&
                         e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop);

        e.Effects = canAccept ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private async void AttachmentsDropTarget_Drop(object sender, System.Windows.DragEventArgs e)
    {
        e.Handled = true;
        if (_isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        try
        {
            var validFiles = AttachmentQuickActionHelper.ExtractDroppedFiles(e.Data, out int skippedDirectories);
            if (validFiles.Count == 0)
            {
                if (skippedDirectories > 0)
                {
                    WpfMessageBox.Show(
                        "لا يمكن إرفاق مجلدات مباشرة. يرجى سحب ملفات فقط وإفلاتها هنا.",
                        "تم تخطي المجلدات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                return;
            }

            await HandleIncomingAttachmentsAsync(validFiles, skippedDirectories);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حصل خطأ أثناء معالجة الملفات المسحوبة:\n{ex.Message}",
                "خطأ في إضافة المرفقات",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task HandleIncomingAttachmentsAsync(IReadOnlyList<string> rawPaths, int skippedDirectories)
    {
        var existingFiles = rawPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (existingFiles.Count == 0)
        {
            WpfMessageBox.Show(
                "الملفات اللي اخترتها مش موجودة أو مش ممكن الوصول ليها حالياً.",
                "الملفات غير موجودة",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        bool defaultIsCopy = GetDefaultIsCopyMode();
        var modeDialog = new AttachmentModeDialog(existingFiles, defaultIsCopy, _fileManagerService)
        {
            Owner = this
        };

        if (modeDialog.ShowDialog() != true)
        {
            return;
        }

        bool useCopyMode = modeDialog.CopyToCaseFolder;
        string description = string.IsNullOrWhiteSpace(modeDialog.AttachmentDescription)
            ? $"مرفق تم إضافته في {DateDisplayFormatter.FormatDateTime(DateTime.Now)}"
            : modeDialog.AttachmentDescription;

        if (!IsEditMode)
        {
            // Create mode: queue files into in-memory draft list to process right after CreateCaseAsync
            var existingDraftPaths = new HashSet<string>(
                _draftAttachments.Select(d => d.SourceFilePath),
                StringComparer.OrdinalIgnoreCase);

            int addedCount = 0;
            foreach (var path in existingFiles)
            {
                var fullPath = Path.GetFullPath(path);
                if (!existingDraftPaths.Add(fullPath))
                {
                    continue;
                }

                var fileInfo = _fileManagerService.GetFileInfo(fullPath);
                _draftAttachments.Add(new DraftAttachmentItem
                {
                    SourceFilePath = fullPath,
                    FileName = Path.GetFileName(fullPath),
                    FileType = Path.GetExtension(fullPath),
                    FileSize = fileInfo?.Length,
                    Description = description,
                    UploadDate = DateTime.Now,
                    UploadedBy = App.CurrentUser,
                    CopyToCaseFolder = useCopyMode
                });
                addedCount++;
            }

            RefreshDraftAttachmentsGrid();

            if (skippedDirectories > 0)
            {
                WpfMessageBox.Show(
                    $"تم تجهيز {addedCount} ملف للإرفاق عند حفظ المشكلة، وتم تخطي {skippedDirectories} مجلد.",
                    "تم تجهيز المرفقات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            return;
        }

        // Edit mode: add directly to saved case
        if (App.CurrentUser?.Id == null)
        {
            WpfMessageBox.Show(
                "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                "خطأ في المستخدم",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            AttachmentBatchResult result;
            using (BusyScope.Enter(AddAttachmentButton, RemoveAttachmentButton, SaveButton))
            {
                result = await AttachmentQuickActionHelper.AddFilesToCaseAsync(
                    _currentCase!.Id,
                    App.CurrentUser.Id,
                    existingFiles,
                    useCopyMode,
                    description,
                    _caseService,
                    _fileManagerService);

                if (result.SucceededCount > 0)
                {
                    HasChildChanges = true;
                    await ReloadSavedChildCollectionsAsync();
                }
            }

            var summary = AttachmentQuickActionHelper.BuildBatchSummaryMessage(result, useCopyMode, skippedDirectories);
            if (result.Failures.Count > 0)
            {
                WpfMessageBox.Show(
                    $"{summary}\n\nتفاصيل الملفات التي تعذر إضافتها:\n{AttachmentQuickActionHelper.BuildFailureDetailsMessage(result.Failures)}",
                    result.SucceededCount > 0 ? "إضافة جزئية للمرفقات" : "خطأ في إضافة المرفقات",
                    MessageBoxButton.OK,
                    result.SucceededCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Error);
            }
            else if (skippedDirectories > 0)
            {
                WpfMessageBox.Show(summary, "تم إضافة المرفقات", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        finally
        {
            _isProcessingChildAction = false;
        }
    }

    private static (string? FilePath, string? FileName) ExtractAttachmentPathAndName(object? selectedItem)
    {
        return selectedItem switch
        {
            Attachment att => (att.FilePath, att.FileName),
            DraftAttachmentItem draft => (draft.SourceFilePath, draft.FileName),
            _ => (null, null)
        };
    }

    private void OpenAttachmentFileButton_Click(object sender, RoutedEventArgs e)
    {
        var (filePath, fileName) = ExtractAttachmentPathAndName(AttachmentsDataGrid.SelectedItem);
        if (filePath == null && fileName == null)
        {
            WpfMessageBox.Show(
                "يرجى اختيار مرفق من الجدول أولاً لفتحه.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        AttachmentQuickActionHelper.OpenFile(filePath, fileName, _fileManagerService);
    }

    private void OpenAttachmentLocationButton_Click(object sender, RoutedEventArgs e)
    {
        var (filePath, fileName) = ExtractAttachmentPathAndName(AttachmentsDataGrid.SelectedItem);
        if (filePath == null && fileName == null)
        {
            WpfMessageBox.Show(
                "يرجى اختيار مرفق من الجدول أولاً لفتح موقعه.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        AttachmentQuickActionHelper.OpenFileLocation(filePath, _fileManagerService);
    }

    private void AttachmentsDataGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var (filePath, fileName) = ExtractAttachmentPathAndName(AttachmentsDataGrid.SelectedItem);
            if (filePath != null || fileName != null)
            {
                e.Handled = true;
                AttachmentQuickActionHelper.OpenFile(filePath, fileName, _fileManagerService);
            }
        }
    }

    private async void AttachmentsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        if (!IsEditMode)
        {
            if (AttachmentsDataGrid.SelectedItem is DraftAttachmentItem draft)
            {
                AttachmentQuickActionHelper.OpenFile(draft.SourceFilePath, draft.FileName, _fileManagerService);
            }
            return;
        }

        await OpenSelectedAttachmentDetailsAsync(showSelectionWarning: false);
    }

    private async void AttachmentDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenSelectedAttachmentDetailsAsync(showSelectionWarning: true);
    }

    private async Task OpenSelectedAttachmentDetailsAsync(bool showSelectionWarning)
    {
        if (!IsEditMode || _isProcessingChildAction)
        {
            return;
        }

        if (AttachmentsDataGrid.SelectedItem is not Attachment attachment)
        {
            if (showSelectionWarning)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار مرفق من الجدول أولاً لعرض تفاصيله.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            var detailsWindow = new AttachmentDetailsWindow(
                attachment,
                _fileManagerService,
                _caseService,
                _currentCase?.CustomerName)
            {
                Owner = this
            };
            detailsWindow.ShowDialog();

            if (detailsWindow.AttachmentMoved)
            {
                HasChildChanges = true;
                await ReloadSavedChildCollectionsAsync();
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح تفاصيل المرفق '{attachment.FileName}':\n{ex.Message}",
                "خطأ في عرض تفاصيل المرفق",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
        }
    }

    private async void RemoveAttachmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        if (!IsEditMode)
        {
            if (AttachmentsDataGrid.SelectedItem is not DraftAttachmentItem draft)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار ملف من القائمة لإزالته.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _draftAttachments.Remove(draft);
            RefreshDraftAttachmentsGrid();
            return;
        }

        if (AttachmentsDataGrid.SelectedItem is not Attachment attachment)
        {
            WpfMessageBox.Show(
                "يرجى اختيار مرفق من الجدول لحذفه.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        bool isManagedCopy = _fileManagerService.IsManagedAttachmentPath(attachment.FilePath);
        string confirmMessage = isManagedCopy
            ? $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل وحذف النسخة المحفوظة داخل مجلد مرفقات البرنامج."
            : $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل من البرنامج فقط، والملف الأصلي هيفضل موجود في مكانه بدون حذف.";

        if (WpfMessageBox.Show(confirmMessage, "تأكيد الحذف", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            string? managedDeleteWarning = null;
            using (BusyScope.Enter(AddAttachmentButton, RemoveAttachmentButton, SaveButton))
            {
                await _caseService.DeleteAttachmentAsync(attachment.Id, App.CurrentUser?.Id);
                if (isManagedCopy)
                {
                    try
                    {
                        _fileManagerService.DeleteManagedFile(attachment.FilePath);
                    }
                    catch (Exception fileEx)
                    {
                        managedDeleteWarning = $"تم حذف المرفق من سجل المشكلة، لكن تعذر مسح نسخة الملف من المجلد.\n\nالتفاصيل: {fileEx.Message}";
                    }
                }

                HasChildChanges = true;
                await ReloadSavedChildCollectionsAsync();
            }

            if (!string.IsNullOrEmpty(managedDeleteWarning))
            {
                WpfMessageBox.Show(managedDeleteWarning, "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حصل خطأ أثناء حذف المرفق:\n{ex.Message}",
                "خطأ في حذف المرفق",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
        }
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

    private async void AddCorrespondenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditMode || _isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        if (App.CurrentUser?.Id == null)
        {
            WpfMessageBox.Show(
                "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                "خطأ في المستخدم",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            var dialog = new CorrespondenceDialog(_caseService, _employeeService)
            {
                Owner = this
            };

            if (dialog.ShowDialog() == true)
            {
                var correspondence = new Correspondence
                {
                    CaseId = _currentCase!.Id,
                    ManualReferenceNumber = dialog.ManualReferenceNumber,
                    Sender = dialog.Sender,
                    Receiver = dialog.Receiver,
                    Subject = dialog.Subject,
                    MessageContent = dialog.MessageContent,
                    SentDate = dialog.SentDate,
                    DateReceived = dialog.DateReceived,
                    ResponseContent = dialog.ResponseContent,
                    ResponseDate = dialog.ResponseDate,
                    CreatedById = dialog.SelectedAuthorEmployeeId,
                    CreatedDate = DateTime.Now
                };

                using (BusyScope.Enter(AddCorrespondenceButton, EditCorrespondenceButton, SaveButton))
                {
                    await _caseService.AddCorrespondenceAsync(
                        correspondence,
                        App.CurrentUser.Id,
                        dialog.SelectedAuthorEmployeeId);

                    HasChildChanges = true;
                    await ReloadSavedChildCollectionsAsync();
                }
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حصل خطأ أثناء إضافة المراسلة:\n{ex.Message}",
                "خطأ في إضافة المراسلة",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
        }
    }

    private async void EditCorrespondenceButton_Click(object sender, RoutedEventArgs e)
    {
        await EditSelectedCorrespondenceAsync(showSelectionWarning: true);
    }

    private async void CorrespondencesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        await EditSelectedCorrespondenceAsync(showSelectionWarning: false);
    }

    private async Task EditSelectedCorrespondenceAsync(bool showSelectionWarning)
    {
        if (!IsEditMode || _isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        if (CorrespondencesDataGrid.SelectedItem is not Correspondence selected)
        {
            if (showSelectionWarning)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار مراسلة من الجدول للتعديل.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return;
        }

        if (App.CurrentUser?.Id == null)
        {
            WpfMessageBox.Show(
                "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                "خطأ في المستخدم",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            var dialog = new CorrespondenceDialog(_caseService, _employeeService);
            dialog.LoadForEdit(selected);
            dialog.Owner = this;

            if (dialog.ShowDialog() == true)
            {
                var payload = new Correspondence
                {
                    Id = selected.Id,
                    CaseId = selected.CaseId,
                    ManualReferenceNumber = dialog.ManualReferenceNumber,
                    Sender = dialog.Sender,
                    Receiver = dialog.Receiver,
                    Subject = dialog.Subject,
                    MessageContent = dialog.MessageContent,
                    DateReceived = dialog.DateReceived,
                    ResponseContent = dialog.ResponseContent,
                    ResponseDate = dialog.ResponseDate
                };

                using (BusyScope.Enter(AddCorrespondenceButton, EditCorrespondenceButton, SaveButton))
                {
                    await _caseService.UpdateCorrespondenceAsync(
                        payload,
                        App.CurrentUser.Id,
                        dialog.SelectedAuthorEmployeeId);

                    HasChildChanges = true;
                    await ReloadSavedChildCollectionsAsync();
                }
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حصل خطأ أثناء تعديل المراسلة:\n{ex.Message}",
                "خطأ في تعديل المراسلة",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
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
            CorrespondencesEmptyStateHintTextBlock.Text = "احفظ المشكلة أولاً ثم أضف المراسلات.";
        }
        else
        {
            CorrespondencesEmptyStateTitleTextBlock.Text = "لا توجد مراسلات مسجلة لهذه المشكلة";
            CorrespondencesEmptyStateHintTextBlock.Text = "يمكنك إضافة مراسلة جديدة من زر «✉ إضافة مراسلة» بالأعلى.";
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

    public async Task RefreshCategoriesAsync()
    {
        try
        {
            var previousSelectedId = (CategoryComboBox.SelectedItem as CategoryPickerOption)?.Id
                ?? _currentCase?.CategoryId;

            _allCategories = (await _caseService.GetAllCategoriesAsync()).ToList();
            _activeCategories = _allCategories.Where(c => c.IsActive).ToList();

            await Dispatcher.InvokeAsync(() =>
            {
                var options = _currentCase != null
                    ? CategoryPickerOption.BuildOptions(_activeCategories, previousSelectedId, _currentCase.Category, _allCategories)
                    : CategoryPickerOption.BuildOptions(_activeCategories);

                CategoryComboBox.ItemsSource = options;
                if (previousSelectedId.HasValue && options.Any(o => o.Id == previousSelectedId.Value))
                {
                    CategoryComboBox.SelectedValue = previousSelectedId.Value;
                }
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CaseDetailWindow.RefreshCategoriesAsync error: {ex.Message}");
        }
    }

    private void OpenSelectedAuditLogDetails()
    {
        if (AuditLogDataGrid.SelectedItem is not AuditLog log)
        {
            WpfMessageBox.Show("يرجى اختيار حركة من سجل التدقيق لعرض تفاصيلها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var caseLabel = _currentCase != null
            ? $"شكوى {CaseNumberHelper.GetDisplayNumber(_currentCase)}"
            : null;

        var dialog = new AuditLogDetailsDialog(log, caseLabel)
        {
            Owner = this
        };
        dialog.ShowDialog();
    }

    private void ViewAuditLogDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSelectedAuditLogDetails();
    }

    private void AuditLogDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (AuditLogDataGrid.SelectedItem is AuditLog)
        {
            OpenSelectedAuditLogDetails();
        }
    }

    private void StatusComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoading)
        {
            ValidationHelper.ValidateRequiredComboBox(StatusComboBox, "الحالة");
        }
    }

    private async Task<List<(string FileName, string Reason)>> SaveDraftAttachmentsForNewCaseAsync(int newCaseId, int uploaderId)
    {
        var failures = new List<(string FileName, string Reason)>();
        foreach (var draft in _draftAttachments)
        {
            if (string.IsNullOrWhiteSpace(draft.SourceFilePath) || !File.Exists(draft.SourceFilePath))
            {
                failures.Add((draft.FileName, "الملف الأصلي غير موجود أو تم نقله قبل حفظ المشكلة."));
                continue;
            }

            var batch = await AttachmentQuickActionHelper.AddFilesToCaseAsync(
                newCaseId,
                uploaderId,
                new[] { draft.SourceFilePath },
                draft.CopyToCaseFolder,
                draft.Description,
                _caseService,
                _fileManagerService);

            if (batch.Failures.Count > 0)
            {
                failures.AddRange(batch.Failures);
            }
        }

        return failures;
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving || _isProcessingChildAction)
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
            var selectedCategory = CategoryComboBox.SelectedItem as CategoryPickerOption;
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
                if (DetailTabControl != null && DetailsTabItem != null)
                {
                    DetailTabControl.SelectedItem = DetailsTabItem;
                }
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
            caseToSave.Category = null!;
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

            List<(string FileName, string Reason)>? draftAttachmentFailures = null;
            using (BusyScope.Enter())
            {
                if (isNewCase)
                {
                    _currentCase = await _caseService.CreateCaseAsync(caseToSave, App.CurrentUser.Id);
                    if (_draftAttachments.Count > 0 && _currentCase != null && _currentCase.Id > 0)
                    {
                        draftAttachmentFailures = await SaveDraftAttachmentsForNewCaseAsync(_currentCase.Id, App.CurrentUser.Id);
                    }
                }
                else
                {
                    await _caseService.UpdateCaseAsync(caseToSave, App.CurrentUser.Id);
                }
            }

            if (draftAttachmentFailures != null && draftAttachmentFailures.Count > 0)
            {
                var displayNum = CaseNumberHelper.GetDisplayNumber(_currentCase);
                int succeededCount = Math.Max(0, _draftAttachments.Count - draftAttachmentFailures.Count);
                WpfMessageBox.Show(
                    $"تم حفظ المشكلة بنجاح ({displayNum}).\n" +
                    $"تم إرفاق {succeededCount} من {_draftAttachments.Count} ملف، ولكن تعذر إرفاق {draftAttachmentFailures.Count} ملف:\n\n" +
                    $"{AttachmentQuickActionHelper.BuildFailureDetailsMessage(draftAttachmentFailures)}",
                    "تنبيه بخصوص المرفقات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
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
