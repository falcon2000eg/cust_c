using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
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

    private static readonly string[] DefaultStatuses = { CaseStatuses.New, CaseStatuses.InProgress, CaseStatuses.Solved, CaseStatuses.Closed };

    private readonly ICaseService _caseService;
    private readonly IEmployeeService _employeeService;
    private readonly IFileManagerService _fileManagerService;
    private readonly ISettingsService? _settingsService;
    private readonly IWordExportService? _wordExportService;
    private readonly IWordTemplateService? _wordTemplateService;
    private readonly ICaseDossierExportService? _caseDossierExportService;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly ICaseActionService? _caseActionService;
    private readonly ILookupManagementService? _lookupManagementService;
    private readonly ICaseMeterFaultService? _meterFaultService;
    private readonly ICaseTechnicalDetailsService? _technicalDetailsService;
    private readonly TimeProvider _timeProvider;
    private readonly NotificationService _notificationService;
    private readonly List<DraftAttachmentItem> _draftAttachments = new();
    private readonly List<string> _draftTempStagingFiles = new();
    private List<IssueCategory> _allCategories = new();
    private List<IssueCategory> _activeCategories = new();
    private List<LookupItemSummary> _allBusinessActivities = new();
    private List<LookupItemSummary> _activeBusinessActivities = new();
    private List<LookupItemSummary> _allMeterCodes = new();
    private List<LookupItemSummary> _activeMeterCodes = new();
    private Case? _currentCase; // Null for new cases, existing for editing
    private List<Employee> _activeEmployees = new();
    private List<Employee> _allEmployees = new();
    private string? _originalSubscriberNumber;
    private string? _originalPhone;
    private DateTime? _originalReceivedDate;
    private DateTime? _originalLastReadingDate;
    private int? _pendingFocusCorrespondenceId;
    private string? _prefillCustomerName;
    private string? _prefillSubscriberNumber;
    private string? _prefillPhone;
    private string? _prefillAddress;
    private string? _lastAutoFilledSubscriberKey;
    private bool _isUiReady;
    private bool _isLoading;
    private bool _isSaving;
    private bool _isProcessingChildAction;
    private bool _hasUnsavedChanges;
    private bool _bypassCloseGuard;

    public bool HasChildChanges { get; private set; }
    public List<Case> CreatedCases { get; } = new();
    public Case? SavedCase => _currentCase ?? CreatedCases.LastOrDefault();

    public CaseDetailWindow(
        ICaseService caseService,
        IEmployeeService employeeService,
        IFileManagerService fileManagerService,
        Case? caseToEdit = null,
        ISettingsService? settingsService = null,
        IWordExportService? wordExportService = null,
        IWordTemplateService? wordTemplateService = null,
        ICaseDossierExportService? caseDossierExportService = null,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null,
        ICaseActionService? caseActionService = null,
        ILookupManagementService? lookupManagementService = null,
        ICaseMeterFaultService? meterFaultService = null,
        ICaseTechnicalDetailsService? technicalDetailsService = null)
        : this(
            caseService,
            employeeService,
            fileManagerService,
            preloadedResources: null,
            caseToEdit: caseToEdit,
            settingsService: settingsService,
            wordExportService: wordExportService,
            wordTemplateService: wordTemplateService,
            caseDossierExportService: caseDossierExportService,
            currentUserSession: currentUserSession,
            timeProvider: timeProvider,
            caseActionService: caseActionService,
            lookupManagementService: lookupManagementService,
            meterFaultService: meterFaultService,
            technicalDetailsService: technicalDetailsService)
    {
    }

    internal CaseDetailWindow(
        ICaseService caseService,
        IEmployeeService employeeService,
        IFileManagerService fileManagerService,
        ResourceDictionary? preloadedResources,
        Case? caseToEdit = null,
        ISettingsService? settingsService = null,
        IWordExportService? wordExportService = null,
        IWordTemplateService? wordTemplateService = null,
        ICaseDossierExportService? caseDossierExportService = null,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null,
        ICaseActionService? caseActionService = null,
        ILookupManagementService? lookupManagementService = null,
        ICaseMeterFaultService? meterFaultService = null,
        ICaseTechnicalDetailsService? technicalDetailsService = null)
    {
        if (preloadedResources != null)
        {
            Resources.MergedDictionaries.Add(preloadedResources);
        }

        using (StaTestResourceContext.Push(preloadedResources))
        {
            InitializeComponent();
        }
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        _currentCase = caseToEdit;
        var appServices = System.Windows.Application.Current is App currentApp ? currentApp.Services : null;
        _settingsService = settingsService ?? appServices?.GetService<ISettingsService>();
        _wordExportService = wordExportService ?? appServices?.GetService<IWordExportService>();
        _wordTemplateService = wordTemplateService ?? appServices?.GetService<IWordTemplateService>();
        _caseDossierExportService = caseDossierExportService ?? appServices?.GetService<ICaseDossierExportService>();
        _currentUserSession = currentUserSession ?? appServices?.GetService<ICurrentUserSession>();
        _caseActionService = caseActionService ?? appServices?.GetService<ICaseActionService>();
        _lookupManagementService = lookupManagementService ?? appServices?.GetService<ILookupManagementService>();
        _meterFaultService = meterFaultService ?? appServices?.GetService<ICaseMeterFaultService>();
        _technicalDetailsService = technicalDetailsService ?? appServices?.GetService<ICaseTechnicalDetailsService>();
        _timeProvider = timeProvider ?? appServices?.GetService<TimeProvider>() ?? TimeProvider.System;
        _notificationService = new NotificationService(this);

        if (SubscriberTypeComboBox != null)
        {
            SubscriberTypeComboBox.ItemsSource = SubscriberTypePickerOption.AllOptions;
            SubscriberTypeComboBox.SelectedIndex = 0;
        }

        SubscriberNumberInputHelper.Attach(
            SubscriberNumberTextBox,
            tb =>
            {
                if (_isUiReady && !_isLoading)
                {
                    ValidationHelper.ValidateSubscriberNumber(tb, isRequired: false);
                    MarkDirty();
                    UpdateSubscriberProfileButtonState();
                    _ = TryAutoFillCustomerBySubscriberAsync(tb.Text);
                }
            });

        SetupLiveValidation();
        _isUiReady = true;

        this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        this.Loaded += CaseDetailWindow_Loaded;
        this.Closing += CaseDetailWindow_Closing;
        this.Closed += CaseDetailWindow_Closed;
        this.PreviewKeyDown += CaseDetailWindow_PreviewKeyDown;
        AuditLogDataGrid.MouseDoubleClick += AuditLogDataGrid_MouseDoubleClick;
        RelatedCasesPanel.RelatedCaseActivated += RelatedCasesPanel_RelatedCaseActivated;

        if (_caseActionService != null)
        {
            CaseActionsPanel.Initialize(_caseActionService, _employeeService, _currentUserSession, _timeProvider);
            CaseActionsPanel.ActionsChanged += async (_, _) =>
            {
                try
                {
                    HasChildChanges = true;
                    await ReloadSavedChildCollectionsAsync();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"CaseDetailWindow.ActionsChanged error: {ex.Message}");
                    WpfMessageBox.Show(
                        $"تعذر تحديث بيانات السجل الزمني:\n{ex.Message}",
                        "خطأ في التحديث",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            };
        }

        TechnicalDetailsPanel.Initialize(
            _meterFaultService,
            _technicalDetailsService,
            _lookupManagementService,
            _currentUserSession,
            _timeProvider);
        TechnicalDetailsPanel.TechnicalDetailsChanged += async (_, _) =>
        {
            try
            {
                HasChildChanges = true;
                await ReloadSavedChildCollectionsAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CaseDetailWindow.TechnicalDetailsChanged error: {ex.Message}");
                WpfMessageBox.Show(
                    $"تعذر تحديث البيانات الفنية:\n{ex.Message}",
                    "خطأ في التحديث",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        };
    }

    private void CaseDetailWindow_Closed(object? sender, EventArgs e)
    {
        AttachmentQuickActionHelper.CleanupTempStagingFiles(_draftTempStagingFiles);
        _draftTempStagingFiles.Clear();
    }

    private void MarkDirty()
    {
        if (!_isLoading)
        {
            _hasUnsavedChanges = true;
        }
    }

    private void CloseSafely(bool? dialogResult)
    {
        if (!IsLoaded)
        {
            return;
        }

        if (dialogResult.HasValue && System.Windows.Interop.ComponentDispatcher.IsThreadModal)
        {
            try
            {
                DialogResult = dialogResult;
                return;
            }
            catch (InvalidOperationException)
            {
                // Fall back to Close() if window is not modal
            }
        }

        Close();
    }

    private void CaseDetailWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (CategoryComboBox.IsDropDownOpen ||
                StatusComboBox.IsDropDownOpen ||
                PriorityComboBox.IsDropDownOpen ||
                ResponsibleEmployeeComboBox.IsDropDownOpen ||
                SubscriberTypeComboBox.IsDropDownOpen ||
                BusinessActivityComboBox.IsDropDownOpen ||
                MeterCodeComboBox.IsDropDownOpen ||
                ReceivedDatePicker.IsDropDownOpen ||
                LastReadingDatePicker.IsDropDownOpen)
            {
                return;
            }

            e.Handled = true;
            Close();
            return;
        }

        if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control)
        {
            if (!_isLoading && !_isSaving && !_isProcessingChildAction && !IsTextInputFocused())
            {
                if (TryHandleClipboardImagePasteShortcut())
                {
                    e.Handled = true;
                }
            }
        }
    }

    private static bool IsTextInputFocused()
    {
        if (Keyboard.FocusedElement is not DependencyObject focused)
        {
            return false;
        }

        var current = focused;
        while (current != null)
        {
            if (current is System.Windows.Controls.Primitives.TextBoxBase
                or PasswordBox
                or System.Windows.Controls.ComboBox
                or DatePicker)
            {
                return true;
            }

            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    internal void PrepareForTestCloseWithoutPrompt()
    {
        _bypassCloseGuard = true;
    }

    internal bool HasUnsavedChangesForRestore() => HasAnyUnsavedChanges();

    internal void PrepareForForceCloseForRestore()
    {
        _hasUnsavedChanges = false;
        TechnicalDetailsPanel?.DiscardUnsavedChanges();
        CaseActionsPanel?.DiscardUnsavedChanges();
        _bypassCloseGuard = true;
    }

    private bool HasAnyUnsavedChanges() =>
        _hasUnsavedChanges ||
        (TechnicalDetailsPanel?.HasUnsavedChanges == true) ||
        (CaseActionsPanel?.HasUnsavedChanges == true);

    private void CaseDetailWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isSaving)
        {
            e.Cancel = true;
            return;
        }

        if (_bypassCloseGuard || !HasAnyUnsavedChanges())
        {
            return;
        }

        // Guardrail: ALWAYS cancel synchronously before showing dialog or running async save
        e.Cancel = true;

        var choice = ArabicConfirmDialog.ShowThreeChoice(
            this,
            "تعديلات غير محفوظة",
            "توجد تعديلات غير محفوظة على الشكوى الحالية.\nهل ترغب في حفظ التعديلات قبل إغلاق النافذة؟",
            primaryButtonText: "حفظ التعديلات",
            secondaryButtonText: "تجاهل والإغلاق",
            cancelButtonText: "رجوع",
            tone: ArabicConfirmTone.Warning,
            isPrimaryDestructive: false,
            isSecondaryDestructive: true);

        if (choice == ArabicConfirmResult.Primary)
        {
            _ = SaveAndCloseFromClosingGuardAsync();
        }
        else if (choice == ArabicConfirmResult.Secondary)
        {
            _hasUnsavedChanges = false;
            TechnicalDetailsPanel?.DiscardUnsavedChanges();
        CaseActionsPanel?.DiscardUnsavedChanges();
            _bypassCloseGuard = true;
            CloseSafely(CreatedCases.Count > 0 || HasChildChanges ? true : false);
        }
    }

    private async Task SaveAndCloseFromClosingGuardAsync()
    {
        if (_hasUnsavedChanges)
        {
            bool saved = await SaveCaseAsync(openNewAfterSave: false);
            if (!saved)
            {
                return;
            }
        }

        if (TechnicalDetailsPanel?.HasUnsavedChanges == true)
        {
            bool savedTech = await TechnicalDetailsPanel.TrySavePendingChangesAsync();
            if (!savedTech)
            {
                if (DetailTabControl != null && TechnicalDetailsTabItem != null)
                {
                    DetailTabControl.SelectedItem = TechnicalDetailsTabItem;
                }
                return;
            }
        }

        if (CaseActionsPanel?.HasUnsavedChanges == true)
        {
            WpfMessageBox.Show(
                "توجد بيانات غير محفوظة في نموذج الإجراء داخل السجل الزمني. يرجى حفظ الإجراء أو إلغاؤه أولاً.",
                "إجراء غير محفوظ",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (IsLoaded)
        {
            _hasUnsavedChanges = false;
            _bypassCloseGuard = true;
            CloseSafely(true);
        }
    }


    private void SetupLiveValidation()
    {
        CustomerNameTextBox.TextChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                ValidationHelper.ValidateRequiredField(CustomerNameTextBox, "اسم العميل");
                MarkDirty();
            }
        };

        TitleTextBox.TextChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                ValidationHelper.ClearValidationError(TitleTextBox);
                MarkDirty();
            }
        };

        AddressTextBox.TextChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                MarkDirty();
            }
        };

        if (MeterNumberTextBox != null)
        {
            MeterNumberTextBox.TextChanged += (_, _) =>
            {
                if (_isUiReady && !_isLoading)
                {
                    ValidationHelper.ClearValidationError(MeterNumberTextBox);
                    MarkDirty();
                }
            };
        }

        ProblemDescriptionTextBox.TextChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                ValidationHelper.ValidateRequiredField(ProblemDescriptionTextBox, "وصف الشكوى");
                MarkDirty();
            }
        };

        ActionsTakenTextBox.TextChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                MarkDirty();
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
            MarkDirty();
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
            MarkDirty();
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
            MarkDirty();
        };

        CategoryComboBox.SelectionChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "التصنيف");
                MarkDirty();
            }
        };

        PriorityComboBox.SelectionChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                ValidationHelper.ValidateRequiredComboBox(PriorityComboBox, "الأولوية");
                MarkDirty();
            }
        };

        ResponsibleEmployeeComboBox.SelectionChanged += (_, _) =>
        {
            if (!_isLoading)
            {
                MarkDirty();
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
                ValidationHelper.ValidateRequiredNotFutureDatePicker(
                    ReceivedDatePicker,
                    "تاريخ الاستلام",
                    _originalReceivedDate,
                    out _);
            }
            MarkDirty();
        };

        LastReadingDatePicker.SelectedDateChanged += (_, _) =>
        {
            if (_isLoading)
            {
                return;
            }

            ValidationHelper.ValidateDateNotInFuture(
                LastReadingDatePicker,
                "تاريخ آخر قراءة",
                _originalLastReadingDate,
                out _);
            MarkDirty();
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
        if (SubscriberTypeComboBox != null) ValidationHelper.ClearValidationError(SubscriberTypeComboBox);
        if (BusinessActivityComboBox != null) ValidationHelper.ClearValidationError(BusinessActivityComboBox);
        if (MeterNumberTextBox != null) ValidationHelper.ClearValidationError(MeterNumberTextBox);
        ValidationHelper.ClearValidationError(CategoryComboBox);
        ValidationHelper.ClearValidationError(StatusComboBox);
        ValidationHelper.ClearValidationError(PriorityComboBox);
        ValidationHelper.ClearValidationError(ReceivedDatePicker);
        ValidationHelper.ClearValidationError(LastReadingDatePicker);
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
                _activeEmployees = activeEmployees;
                _allEmployees = allEmployees;

                // Load v2.0 Admin-managed lookup items (BusinessActivities & MeterCodes)
                if (_lookupManagementService != null)
                {
                    _allBusinessActivities = await _lookupManagementService.GetLookupItemsAsync(
                        LookupEntityKind.BusinessActivity,
                        includeInactive: true);
                    _activeBusinessActivities = _allBusinessActivities.Where(x => x.IsActive).ToList();

                    _allMeterCodes = await _lookupManagementService.GetLookupItemsAsync(
                        LookupEntityKind.MeterCode,
                        includeInactive: true);
                    _activeMeterCodes = _allMeterCodes.Where(x => x.IsActive).ToList();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CaseDetailWindow: Error loading categories or employees: {ex.Message}");
                WpfMessageBox.Show(
                    $"حدث خطأ أثناء تحميل القوائم الأساسية:\n{ex.Message}",
                    "خطأ في التحميل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            if (_currentCase != null) // Edit mode
            {
                var initialDisplayNum = CaseNumberHelper.GetDisplayNumber(_currentCase);
                Title = $"تفاصيل الشكوى — {initialDisplayNum}";

                // Load full case details including logs & up-to-date RowVersion
                var fullCase = await _caseService.GetCaseByIdAsync(_currentCase.Id);
                if (fullCase == null)
                {
                    WpfMessageBox.Show("لم يتم العثور على تفاصيل هذه الشكوى في قاعدة البيانات.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                    _bypassCloseGuard = true;
                    Close();
                    return;
                }
                PopulateFormForEdit(fullCase, statusList);

                if (_pendingFocusCorrespondenceId.HasValue)
                {
                    int targetCorrId = _pendingFocusCorrespondenceId.Value;
                    _pendingFocusCorrespondenceId = null;
                    SelectCorrespondenceRow(targetCorrId);
                }
            }
            else // Add mode
            {
                ResetFormForNewCaseInternal();

                if (!string.IsNullOrWhiteSpace(_prefillCustomerName))
                    CustomerNameTextBox.Text = _prefillCustomerName;
                if (!string.IsNullOrWhiteSpace(_prefillSubscriberNumber))
                    SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, _prefillSubscriberNumber);
                if (!string.IsNullOrWhiteSpace(_prefillPhone))
                    PhoneTextBox.Text = _prefillPhone;
                if (!string.IsNullOrWhiteSpace(_prefillAddress))
                    AddressTextBox.Text = _prefillAddress;
            }

            ClearAllValidationErrors();
            UpdateActionButtonsForMode();
            UpdateSubscriberProfileButtonState();
            _hasUnsavedChanges = false;
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء تحميل بيانات الشكوى:\n{ex.Message}",
                "خطأ في التحميل",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isLoading = false;
        }
    }

    private void PopulateFormForEdit(Case fullCase, List<string> statusList)
    {
        _currentCase = fullCase;
        _lastAutoFilledSubscriberKey = null;
        ClearTransferAutofillInfoBanner();

        var fullDisplayNum = CaseNumberHelper.GetDisplayNumber(_currentCase);
        Title = $"تفاصيل الشكوى — {fullDisplayNum}";
        if (CaseNumberBadgeTextBlock != null && CaseNumberHeaderBanner != null)
        {
            CaseNumberBadgeTextBlock.Text = fullDisplayNum;
            CaseNumberHeaderBanner.Visibility = Visibility.Visible;
            UpdateSlaHeaderBadge(_currentCase);
        }

        // Preserve original values for legacy-safe editing
        _originalSubscriberNumber = _currentCase.SubscriberNumber;
        _originalPhone = _currentCase.Phone;
        _originalReceivedDate = _currentCase.ReceivedDate;
        _originalLastReadingDate = _currentCase.LastReadingDate;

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
        if (SubscriberTypeComboBox != null)
        {
            SubscriberTypeComboBox.ItemsSource = SubscriberTypePickerOption.AllOptions;
            SubscriberTypeComboBox.SelectedItem =
                SubscriberTypePickerOption.AllOptions.FirstOrDefault(o => o.Value == _currentCase.SubscriberType)
                ?? SubscriberTypePickerOption.AllOptions[0];
        }
        BindBusinessActivityPicker(_currentCase.SubscriberType, _currentCase.BusinessActivityId, _currentCase.BusinessActivity?.Name);
        UpdateBusinessActivityControlState(clearIfNotCommercial: false);
        if (MeterNumberTextBox != null)
        {
            MeterNumberTextBox.Text = _currentCase.MeterNumber ?? string.Empty;
        }
        BindMeterCodePicker(_currentCase.MeterCodeId, _currentCase.MeterCode?.Name);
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
            _activeEmployees,
            _currentCase.ResponsibleEmployeeId,
            _currentCase.ResponsibleEmployee,
            _allEmployees);
        ResponsibleEmployeeComboBox.ItemsSource = responsibleOptions;
        ResponsibleEmployeeComboBox.SelectedItem =
            responsibleOptions.FirstOrDefault(o => o.Id == _currentCase.ResponsibleEmployeeId) ?? responsibleOptions[0];

        ProblemDescriptionTextBox.Text = _currentCase.ProblemDescription ?? string.Empty;
        ActionsTakenTextBox.Text = _currentCase.ActionsTaken ?? string.Empty;
        LastMeterReadingTextBox.Text = _currentCase.LastMeterReading?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        LastReadingDatePicker.SelectedDate = _currentCase.LastReadingDate;
        DebtAmountTextBox.Text = _currentCase.DebtAmount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

        BindSavedChildCollections(_currentCase);
        _ = LoadRelatedCasesForCurrentAsync(_currentCase);
        _ = CaseActionsPanel.LoadForCaseAsync(_currentCase);
        _ = TechnicalDetailsPanel.LoadForCaseAsync(_currentCase);
    }

    private void UpdateSlaHeaderBadge(Case? caseEntity)
    {
        if (SlaHeaderBadgeBorder == null || SlaHeaderBadgeTextBlock == null)
        {
            return;
        }

        var eval = CaseSlaHelper.Evaluate(caseEntity, _timeProvider);
        if (eval.Status is not (CaseSlaStatus.Overdue or CaseSlaStatus.DueSoon or CaseSlaStatus.OnTrack))
        {
            SlaHeaderBadgeBorder.Visibility = Visibility.Collapsed;
            SlaHeaderBadgeTextBlock.Text = string.Empty;
            return;
        }

        var (bgKey, borderKey, fgKey) = eval.Status switch
        {
            CaseSlaStatus.Overdue => ("SlaOverdueBgBrush", "SlaOverdueBorderBrush", "SlaOverdueTextBrush"),
            CaseSlaStatus.DueSoon => ("SlaDueSoonBgBrush", "SlaDueSoonBorderBrush", "SlaDueSoonTextBrush"),
            _ => ("SlaOnTrackBgBrush", "SlaOnTrackBorderBrush", "SlaOnTrackTextBrush")
        };

        if (TryFindResource(bgKey) is System.Windows.Media.Brush bg) SlaHeaderBadgeBorder.Background = bg;
        if (TryFindResource(borderKey) is System.Windows.Media.Brush border) SlaHeaderBadgeBorder.BorderBrush = border;
        if (TryFindResource(fgKey) is System.Windows.Media.Brush fg) SlaHeaderBadgeTextBlock.Foreground = fg;

        SlaHeaderBadgeTextBlock.Text = eval.BadgeText;
        SlaHeaderBadgeBorder.ToolTip = eval.DetailText;
        SlaHeaderBadgeBorder.Visibility = Visibility.Visible;
    }

    private async Task LoadRelatedCasesForCurrentAsync(Case caseEntity)
    {
        if (RelatedCasesPanel == null)
        {
            return;
        }

        int targetId = caseEntity.Id;
        try
        {
            var related = await _caseService.GetRelatedCasesAsync(
                caseEntity.Id,
                caseEntity.SubscriberNumber,
                caseEntity.Phone);

            if (!IsLoaded || _currentCase?.Id != targetId)
            {
                return;
            }

            RelatedCasesPanel.Visibility = Visibility.Visible;
            RelatedCasesPanel.BindRelatedCases(related);
        }
        catch
        {
            // Non-fatal helper panel
        }
    }

    private void ResetFormForNewCaseInternal()
    {
        _currentCase = null;
        Title = CreatedCases.Count > 0
            ? $"إضافة شكوى جديدة (تم حفظ {CreatedCases.Count})"
            : "إضافة شكوى جديدة";
        if (CaseNumberHeaderBanner != null)
        {
            CaseNumberHeaderBanner.Visibility = Visibility.Collapsed;
        }
        if (SlaHeaderBadgeBorder != null)
        {
            SlaHeaderBadgeBorder.Visibility = Visibility.Collapsed;
        }
        CaseActionsPanel?.ClearState(
            "احفظ الشكوى أولاً لإضافة إجراءات زمنية",
            "يمكنك تسجيل الإجراءات الزمنية للشكوى فور حفظها.");
        TechnicalDetailsPanel?.ClearState(
            "احفظ الشكوى أولاً لإضافة بيانات العداد أو النقل",
            "يمكنك تسجيل أعطال العداد وأخطاء القراءة والعبث ونقل رقم المشترك فور حفظ الشكوى.");
        _lastAutoFilledSubscriberKey = null;
        ClearTransferAutofillInfoBanner();
        _originalSubscriberNumber = null;
        _originalPhone = null;
        _originalReceivedDate = null;
        _originalLastReadingDate = null;

        CustomerNameTextBox.Text = string.Empty;
        TitleTextBox.Text = string.Empty;
        SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, string.Empty);
        PhoneTextBox.Text = string.Empty;
        AddressTextBox.Text = string.Empty;
        if (SubscriberTypeComboBox != null)
        {
            SubscriberTypeComboBox.ItemsSource = SubscriberTypePickerOption.AllOptions;
            SubscriberTypeComboBox.SelectedItem = SubscriberTypePickerOption.AllOptions[0];
        }
        BindBusinessActivityPicker(null, null, null);
        UpdateBusinessActivityControlState(clearIfNotCommercial: true);
        if (MeterNumberTextBox != null)
        {
            MeterNumberTextBox.Text = string.Empty;
        }
        BindMeterCodePicker(null, null);
        ProblemDescriptionTextBox.Text = string.Empty;
        ActionsTakenTextBox.Text = string.Empty;
        LastMeterReadingTextBox.Text = string.Empty;
        LastReadingDatePicker.SelectedDate = null;
        DebtAmountTextBox.Text = string.Empty;

        CategoryComboBox.ItemsSource = CategoryPickerOption.BuildOptions(_activeCategories);
        CategoryComboBox.SelectedItem = null;
        StatusComboBox.SelectedItem = CaseStatuses.Default;
        PriorityComboBox.SelectedItem = CasePriorities.Default;
        ReceivedDatePicker.SelectedDate = DateTime.Today;

        var responsibleOptions = EmployeePickerOption.BuildOptions(_activeEmployees);
        ResponsibleEmployeeComboBox.ItemsSource = responsibleOptions;
        ResponsibleEmployeeComboBox.SelectedItem = responsibleOptions[0];

        _draftAttachments.Clear();
        AttachmentQuickActionHelper.CleanupTempStagingFiles(_draftTempStagingFiles);
        _draftTempStagingFiles.Clear();
        RefreshDraftAttachmentsGrid();
        if (RelatedCasesPanel != null)
        {
            RelatedCasesPanel.Clear();
            RelatedCasesPanel.Visibility = Visibility.Collapsed;
        }
        CorrespondencesDataGrid.ItemsSource = null;
        CorrespondencesTabItem.Header = "المراسلات";
        UpdateCorrespondencesEmptyState(isNewCase: true, 0);
        AuditLogDataGrid.ItemsSource = null;
        UpdateAuditLogEmptyState(isNewCase: true, 0);

        if (DetailTabControl != null && DetailsTabItem != null)
        {
            DetailTabControl.SelectedItem = DetailsTabItem;
        }

        ClearAllValidationErrors();
        UpdateActionButtonsForMode();
        _hasUnsavedChanges = false;
    }

    private async Task ReloadFullCaseAfterConflictAsync(int caseId)
    {
        var fresh = await _caseService.GetCaseByIdAsync(caseId);
        if (fresh == null)
        {
            WpfMessageBox.Show("تم حذف هذه الشكوى من قاعدة البيانات.", "غير موجودة", MessageBoxButton.OK, MessageBoxImage.Warning);
            _hasUnsavedChanges = false;
            _bypassCloseGuard = true;
            CloseSafely(false);
            return;
        }

        _isLoading = true;
        try
        {
            var statusList = new List<string>(DefaultStatuses);
            StatusComboBox.ItemsSource = statusList;
            PopulateFormForEdit(fresh, statusList);
            ClearAllValidationErrors();
            UpdateActionButtonsForMode();
            _hasUnsavedChanges = false;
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

    private void AttachmentsDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtonsForMode();
    }

    private void CorrespondencesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtonsForMode();
    }

    private void AuditLogDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtonsForMode();
    }

    private void UpdateActionButtonsForMode()
    {
        bool hasSavedCase = IsEditMode;
        bool hasAttachmentSelection = AttachmentsDataGrid?.SelectedItem != null;
        bool hasSavedAttachmentSelection = hasSavedCase && AttachmentsDataGrid?.SelectedItem is Attachment;
        bool hasCorrespondenceSelection = hasSavedCase && CorrespondencesDataGrid?.SelectedItem is Correspondence;
        bool hasAuditSelection = hasSavedCase && AuditLogDataGrid?.SelectedItem is AuditLog;

        if (SaveAndAddNewButton != null)
        {
            SaveAndAddNewButton.Visibility = hasSavedCase ? Visibility.Collapsed : Visibility.Visible;
        }
        if (OpenCaseFolderButton != null)
        {
            OpenCaseFolderButton.IsEnabled = hasSavedCase;
            OpenCaseFolderButton.ToolTip = hasSavedCase
                ? "فتح مجلد مرفقات هذه الشكوى على الجهاز"
                : "احفظ الشكوى أولاً لفتح مجلد مرفقاتها";
        }
        if (CaseDetailExportMenuItem != null)
        {
            CaseDetailExportMenuItem.IsEnabled = hasSavedCase;
            CaseDetailExportMenuItem.ToolTip = hasSavedCase
                ? "نسخ ملخص الشكوى وتصديرها بصيغ Word وZIP"
                : "احفظ الشكوى أولاً لإتاحة نسخ الملخص والتصدير";
        }
        if (CopyCaseSummaryMenuItem != null)
        {
            CopyCaseSummaryMenuItem.IsEnabled = hasSavedCase;
            CopyCaseSummaryMenuItem.ToolTip = hasSavedCase
                ? "نسخ ملخص الشكوى المنسّق إلى الحافظة"
                : "احفظ الشكوى أولاً لنسخ ملخصها إلى الحافظة";
        }
        if (ExportCaseWordMenuItem != null)
        {
            ExportCaseWordMenuItem.IsEnabled = hasSavedCase;
            ExportCaseWordMenuItem.ToolTip = hasSavedCase
                ? "تصدير بطاقة الشكوى بصيغة Word (.docx) قابلة للتعديل"
                : "احفظ الشكوى أولاً لتصدير بطاقتها بصيغة Word";
        }
        if (GenerateCaseLetterMenuItem != null)
        {
            GenerateCaseLetterMenuItem.IsEnabled = hasSavedCase;
            GenerateCaseLetterMenuItem.ToolTip = hasSavedCase
                ? "إنشاء خطاب Word من قالب مع خيار التسجيل التلقائي في المراسلات"
                : "احفظ الشكوى أولاً لإنشاء خطاب من قالب";
        }
        if (ExportCaseDossierMenuItem != null)
        {
            ExportCaseDossierMenuItem.IsEnabled = hasSavedCase;
            ExportCaseDossierMenuItem.ToolTip = hasSavedCase
                ? "تصدير ملف الشكوى الشامل (بطاقة Word + المراسلات + المرفقات) في حزمة ZIP"
                : "احفظ الشكوى أولاً لتصدير ملفها الشامل";
        }
        if (BackupAttachmentsZipButton != null)
        {
            BackupAttachmentsZipButton.IsEnabled = hasSavedCase;
            BackupAttachmentsZipButton.ToolTip = hasSavedCase
                ? "حفظ جميع مرفقات هذه الشكوى في ملف مضغوط ZIP"
                : "احفظ الشكوى أولاً لعمل نسخة مضغوطة من المرفقات";
        }
        if (OpenAttachmentFileButton != null)
        {
            OpenAttachmentFileButton.IsEnabled = hasAttachmentSelection;
            OpenAttachmentFileButton.ToolTip = hasAttachmentSelection
                ? "فتح الملف المحدد مباشرة (Enter)"
                : "اختر مرفقاً من الجدول لفتحه";
        }
        if (OpenAttachmentLocationButton != null)
        {
            OpenAttachmentLocationButton.IsEnabled = hasAttachmentSelection;
            OpenAttachmentLocationButton.ToolTip = hasAttachmentSelection
                ? "فتح المجلد المحتوي على الملف وتحديده في المستكشف"
                : "اختر مرفقاً من الجدول لفتح موقعه";
        }
        if (AttachmentDetailsButton != null)
        {
            AttachmentDetailsButton.IsEnabled = hasSavedAttachmentSelection;
            AttachmentDetailsButton.ToolTip = !hasSavedCase
                ? "تفاصيل المرفق متاحة بعد حفظ الشكوى"
                : hasSavedAttachmentSelection
                    ? "عرض بيانات ومسار المرفق المحدد"
                    : "اختر مرفقاً من الجدول لعرض تفاصيله";
        }
        if (AttachmentDetailsContextMenuItem != null)
        {
            AttachmentDetailsContextMenuItem.IsEnabled = hasSavedAttachmentSelection;
        }
        if (EditAttachmentDescriptionContextMenuItem != null)
        {
            EditAttachmentDescriptionContextMenuItem.IsEnabled = hasSavedAttachmentSelection;
        }
        if (RemoveAttachmentButton != null)
        {
            RemoveAttachmentButton.IsEnabled = hasAttachmentSelection;
            if (RemoveAttachmentButtonTextBlock != null)
            {
                RemoveAttachmentButtonTextBlock.Text = hasSavedCase ? "حذف مرفق" : "إزالة";
            }
            RemoveAttachmentButton.ToolTip = !hasAttachmentSelection
                ? "اختر مرفقاً من الجدول لحذفه أو إزالته"
                : hasSavedCase
                    ? "حذف المرفق المحدد من الشكوى"
                    : "إزالة الملف المحدد من قائمة المرفقات المجهزة قبل الحفظ";
        }
        if (RemoveAttachmentContextMenuItem != null)
        {
            RemoveAttachmentContextMenuItem.IsEnabled = hasAttachmentSelection;
            RemoveAttachmentContextMenuItem.Header = hasSavedCase ? "حذف مرفق" : "إزالة";
        }
        if (AddCorrespondenceButton != null)
        {
            AddCorrespondenceButton.IsEnabled = hasSavedCase;
            AddCorrespondenceButton.ToolTip = hasSavedCase
                ? "إضافة مراسلة جديدة برقم سنوي تلقائي"
                : "احفظ الشكوى أولاً لإضافة مراسلات";
        }
        if (EditCorrespondenceButton != null)
        {
            EditCorrespondenceButton.IsEnabled = hasCorrespondenceSelection;
            EditCorrespondenceButton.ToolTip = !hasSavedCase
                ? "احفظ الشكوى أولاً لإدارة المراسلات"
                : hasCorrespondenceSelection
                    ? "تعديل المراسلة المحددة أو تسجيل الرد"
                    : "اختر مراسلة من الجدول لتعديلها";
        }
        if (OpenPaperOriginalButton != null)
        {
            var selectedCorr = CorrespondencesDataGrid?.SelectedItem as Correspondence;
            bool hasPaper = hasSavedCase && selectedCorr?.HasAttachments == true;
            OpenPaperOriginalButton.IsEnabled = hasPaper;
            OpenPaperOriginalButton.ToolTip = hasPaper
                ? $"فتح الأصل الورقي المرتبط بهذه المراسلة ({selectedCorr!.AttachmentsCount})"
                : "اختر مراسلة تحتوي على أصل ورقي مرتبط لفتحه";
        }
        if (ViewAuditLogDetailsButton != null)
        {
            ViewAuditLogDetailsButton.IsEnabled = hasAuditSelection;
            ViewAuditLogDetailsButton.ToolTip = hasAuditSelection
                ? "عرض فروق القيم القديمة والجديدة باللغة العربية (أو انقر مرتين على الصف)"
                : "اختر حركة من سجل التدقيق لعرض تفاصيلها";
        }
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
            AuditLogEmptyStateHintTextBlock.Text = "سيتم تسجيل حركات التدقيق تلقائياً بمجرد حفظ الشكوى.";
        }
        else
        {
            AuditLogEmptyStateTitleTextBlock.Text = "لا توجد حركات مسجلة في سجل التدقيق لهذه الشكوى";
            AuditLogEmptyStateHintTextBlock.Text = "سيظهر أي تعديل جديد على الشكوى هنا تلقائياً.";
        }

        AuditLogEmptyStatePanel.Visibility = Visibility.Visible;
    }


    private static string NormalizeStatus(string? status)
    {
        return CaseStatuses.NormalizeOrDefault(status);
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
                bool prevLoading = _isLoading;
                _isLoading = true;
                try
                {
                    var options = _currentCase != null
                        ? CategoryPickerOption.BuildOptions(_activeCategories, previousSelectedId, _currentCase.Category, _allCategories)
                        : CategoryPickerOption.BuildOptions(_activeCategories);

                    CategoryComboBox.ItemsSource = options;
                    if (previousSelectedId.HasValue && options.Any(o => o.Id == previousSelectedId.Value))
                    {
                        CategoryComboBox.SelectedValue = previousSelectedId.Value;
                    }
                }
                finally
                {
                    _isLoading = prevLoading;
                }
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CaseDetailWindow.RefreshCategoriesAsync error: {ex.Message}");
        }
    }

    public async Task RefreshEmployeesAsync()
    {
        try
        {
            var previousSelectedId = (ResponsibleEmployeeComboBox?.SelectedItem as EmployeePickerOption)?.Id
                ?? _currentCase?.ResponsibleEmployeeId;

            _activeEmployees = (await _employeeService.GetActiveEmployeesAsync()).ToList();
            _allEmployees = (await _employeeService.GetAllEmployeesAsync()).ToList();

            await Dispatcher.InvokeAsync(() =>
            {
                if (ResponsibleEmployeeComboBox == null) return;
                bool prevLoading = _isLoading;
                _isLoading = true;
                try
                {
                    var options = EmployeePickerOption.BuildOptions(
                        _activeEmployees,
                        previousSelectedId,
                        _currentCase?.ResponsibleEmployee,
                        _allEmployees);
                    ResponsibleEmployeeComboBox.ItemsSource = options;
                    ResponsibleEmployeeComboBox.SelectedItem =
                        options.FirstOrDefault(o => o.Id == previousSelectedId) ?? options[0];
                }
                finally
                {
                    _isLoading = prevLoading;
                }
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CaseDetailWindow.RefreshEmployeesAsync error: {ex.Message}");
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
            var previousSubType = (SubscriberTypeComboBox?.SelectedItem as SubscriberTypePickerOption)?.Value
                ?? _currentCase?.SubscriberType;
            var previousActivityId = (BusinessActivityComboBox?.SelectedItem as LookupPickerOption)?.Id
                ?? _currentCase?.BusinessActivityId;
            var previousMeterCodeId = (MeterCodeComboBox?.SelectedItem as LookupPickerOption)?.Id
                ?? _currentCase?.MeterCodeId;

            _allBusinessActivities = await _lookupManagementService.GetLookupItemsAsync(
                LookupEntityKind.BusinessActivity,
                includeInactive: true);
            _activeBusinessActivities = _allBusinessActivities.Where(x => x.IsActive).ToList();

            _allMeterCodes = await _lookupManagementService.GetLookupItemsAsync(
                LookupEntityKind.MeterCode,
                includeInactive: true);
            _activeMeterCodes = _allMeterCodes.Where(x => x.IsActive).ToList();

            await Dispatcher.InvokeAsync(() =>
            {
                bool prevLoading = _isLoading;
                _isLoading = true;
                try
                {
                    BindBusinessActivityPicker(previousSubType, previousActivityId, _currentCase?.BusinessActivity?.Name);
                    BindMeterCodePicker(previousMeterCodeId, _currentCase?.MeterCode?.Name);
                    UpdateBusinessActivityControlState(clearIfNotCommercial: false);
                }
                finally
                {
                    _isLoading = prevLoading;
                }
            });

            if (TechnicalDetailsPanel != null)
            {
                await TechnicalDetailsPanel.RefreshLookupsAsync();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CaseDetailWindow.RefreshLookupsAsync error: {ex.Message}");
        }
    }

    private void BindBusinessActivityPicker(int? subscriberType, int? assignedActivityId, string? assignedActivityName)
    {
        if (BusinessActivityComboBox == null)
        {
            return;
        }

        var options = LookupPickerOption.BuildOptions(
            _activeBusinessActivities,
            assignedActivityId,
            assignedActivityName,
            _allBusinessActivities,
            includeUnspecifiedOption: true,
            fallbackPrefix: "نشاط تجاري");

        BusinessActivityComboBox.DisplayMemberPath = "DisplayName";
        BusinessActivityComboBox.SelectedValuePath = "Id";
        BusinessActivityComboBox.ItemsSource = options;

        if (SubscriberTypes.IsCommercial(subscriberType) && assignedActivityId.HasValue)
        {
            BusinessActivityComboBox.SelectedItem =
                options.FirstOrDefault(o => o.Id == assignedActivityId.Value) ?? options[0];
        }
        else
        {
            BusinessActivityComboBox.SelectedItem = options[0];
        }
    }

    private void BindMeterCodePicker(int? assignedMeterCodeId, string? assignedMeterCodeName)
    {
        if (MeterCodeComboBox == null)
        {
            return;
        }

        var options = LookupPickerOption.BuildOptions(
            _activeMeterCodes,
            assignedMeterCodeId,
            assignedMeterCodeName,
            _allMeterCodes,
            includeUnspecifiedOption: true,
            fallbackPrefix: "كود عداد");

        MeterCodeComboBox.DisplayMemberPath = "DisplayName";
        MeterCodeComboBox.SelectedValuePath = "Id";
        MeterCodeComboBox.ItemsSource = options;
        MeterCodeComboBox.SelectedItem = assignedMeterCodeId.HasValue
            ? options.FirstOrDefault(o => o.Id == assignedMeterCodeId.Value) ?? options[0]
            : options[0];
    }

    private void UpdateBusinessActivityControlState(bool clearIfNotCommercial)
    {
        if (BusinessActivityComboBox == null)
        {
            return;
        }

        var selectedSubType = (SubscriberTypeComboBox?.SelectedItem as SubscriberTypePickerOption)?.Value;
        bool isCommercial = SubscriberTypes.IsCommercial(selectedSubType);

        if (BusinessActivityFieldLabel != null)
        {
            BusinessActivityFieldLabel.Content = isCommercial ? "النشاط التجاري: *" : "النشاط التجاري:";
        }

        if (!isCommercial)
        {
            if (clearIfNotCommercial && BusinessActivityComboBox.ItemsSource is IEnumerable<LookupPickerOption> currentOptions)
            {
                var unspecified = currentOptions.FirstOrDefault(o => o.Id == null);
                BusinessActivityComboBox.SelectedItem = unspecified;
            }

            BusinessActivityComboBox.IsEnabled = false;
            ValidationHelper.ClearValidationError(BusinessActivityComboBox);
            if (BusinessActivityEmptyHintText != null)
            {
                BusinessActivityEmptyHintText.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            BusinessActivityComboBox.IsEnabled = true;
            var selectedActivityId = (BusinessActivityComboBox.SelectedItem as LookupPickerOption)?.Id;
            if (BusinessActivityEmptyHintText != null)
            {
                BusinessActivityEmptyHintText.Visibility =
                    _activeBusinessActivities.Count == 0 && !selectedActivityId.HasValue
                        ? Visibility.Visible
                        : Visibility.Collapsed;
            }
        }
    }

    private void SubscriberTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        bool prevLoading = _isLoading;
        _isLoading = true;
        try
        {
            ValidationHelper.ClearValidationError(SubscriberTypeComboBox);
            UpdateBusinessActivityControlState(clearIfNotCommercial: true);
        }
        finally
        {
            _isLoading = prevLoading;
        }

        MarkDirty();
    }

    private void BusinessActivityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        var selectedSubType = (SubscriberTypeComboBox?.SelectedItem as SubscriberTypePickerOption)?.Value;
        if (SubscriberTypes.IsCommercial(selectedSubType))
        {
            var selectedId = (BusinessActivityComboBox.SelectedItem as LookupPickerOption)?.Id;
            if (selectedId.HasValue && selectedId.Value > 0)
            {
                ValidationHelper.ClearValidationError(BusinessActivityComboBox);
            }
            else
            {
                ValidationHelper.SetFieldError(BusinessActivityComboBox, "النشاط التجاري مطلوب عند اختيار نوع المشترك «تجاري»");
            }
        }
        else
        {
            ValidationHelper.ClearValidationError(BusinessActivityComboBox);
        }

        MarkDirty();
    }

    private void MeterCodeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        MarkDirty();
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
        if (WpfVisualTreeHelper.FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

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
            MarkDirty();
        }
    }

    private async Task<List<(string FileName, string Reason)>> SaveDraftAttachmentsForNewCaseAsync(int newCaseId, int uploaderId)
    {
        var failures = new List<(string FileName, string Reason)>();
        foreach (var draft in _draftAttachments)
        {
            if (string.IsNullOrWhiteSpace(draft.SourceFilePath) || !File.Exists(draft.SourceFilePath))
            {
                failures.Add((draft.FileName, "الملف الأصلي غير موجود أو تم نقله قبل حفظ الشكوى."));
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

        // Clean up any temp staging files created for draft clipboard pastes or compressed images
        AttachmentQuickActionHelper.CleanupTempStagingFiles(_draftTempStagingFiles);
        _draftTempStagingFiles.Clear();

        return failures;
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            bool saved = await SaveCaseAsync(openNewAfterSave: false);
            if (!saved)
            {
                return;
            }

            if (TechnicalDetailsPanel?.HasUnsavedChanges == true)
            {
                bool savedTech = await TechnicalDetailsPanel.TrySavePendingChangesAsync();
                if (!savedTech)
                {
                    if (DetailTabControl != null && TechnicalDetailsTabItem != null)
                    {
                        DetailTabControl.SelectedItem = TechnicalDetailsTabItem;
                    }
                    return;
                }
            }

            if (IsLoaded)
            {
                _hasUnsavedChanges = false;
                _bypassCloseGuard = true;
                CloseSafely(true);
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء حفظ الشكوى:\n{ex.Message}",
                "خطأ في الحفظ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void SaveAndAddNewButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveCaseAsync(openNewAfterSave: true);
    }

    private async Task<bool> SaveCaseAsync(bool openNewAfterSave)
    {
        if (_isSaving || _isProcessingChildAction)
        {
            return false;
        }

        _isSaving = true;
        SaveButton.IsEnabled = false;
        if (SaveAndAddNewButton != null)
        {
            SaveAndAddNewButton.IsEnabled = false;
        }

        try
        {
            if (App.CurrentUser?.Id == null)
            {
                WpfMessageBox.Show(
                    "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                    "خطأ في المستخدم",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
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
                var titleErr = $"موضوع الشكوى لا يمكن أن يزيد عن {CaseService.MaxCaseTitleLength} حرفاً";
                ValidationHelper.SetFieldError(TitleTextBox, titleErr);
                RecordInvalid(TitleTextBox, $"• {titleErr}");
            }
            else
            {
                ValidationHelper.ClearValidationError(TitleTextBox);
            }

            // 2. Category (required)
            var selectedCategory = CategoryComboBox.SelectedItem as CategoryPickerOption;
            if (!ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "تصنيف الشكوى") || selectedCategory == null)
            {
                RecordInvalid(CategoryComboBox, "• تصنيف الشكوى مطلوب");
            }

            // 3. Problem Description (required)
            if (!ValidationHelper.ValidateRequiredField(ProblemDescriptionTextBox, "وصف الشكوى"))
            {
                RecordInvalid(ProblemDescriptionTextBox, "• وصف الشكوى مطلوب");
            }

            // 4. Status (required & normalized)
            var rawStatus = StatusComboBox.SelectedItem as string;
            if (!ValidationHelper.ValidateRequiredComboBox(StatusComboBox, "حالة الشكوى") || string.IsNullOrWhiteSpace(rawStatus))
            {
                RecordInvalid(StatusComboBox, "• حالة الشكوى مطلوبة");
            }

            // 5. Priority (required & normalized)
            var rawPriority = PriorityComboBox.SelectedItem as string;
            if (!ValidationHelper.ValidateRequiredComboBox(PriorityComboBox, "الأولوية") || string.IsNullOrWhiteSpace(rawPriority))
            {
                RecordInvalid(PriorityComboBox, "• أولوية الشكوى مطلوبة");
            }

            // 6. Received Date (required & not future; preserve untouched legacy null/date on edit)
            if (IsUnchangedNullLegacyReceivedDate())
            {
                ValidationHelper.ClearValidationError(ReceivedDatePicker);
            }
            else if (!ValidationHelper.ValidateRequiredNotFutureDatePicker(
                ReceivedDatePicker,
                "تاريخ الاستلام",
                isNewCase ? null : _originalReceivedDate,
                out var receivedDateError))
            {
                RecordInvalid(ReceivedDatePicker, $"• {receivedDateError ?? "تاريخ الاستلام غير صالح"}");
            }

            // 6b. Last Reading Date (optional & not future; preserve untouched legacy date on edit)
            if (!ValidationHelper.ValidateDateNotInFuture(
                LastReadingDatePicker,
                "تاريخ آخر قراءة",
                isNewCase ? null : _originalLastReadingDate,
                out var lastReadingDateError))
            {
                RecordInvalid(LastReadingDatePicker, $"• {lastReadingDateError ?? "تاريخ آخر قراءة غير صالح"}");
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
                    $"• رقم المشترك غير مكتمل أو غير صحيح (يجب أن يتكون من 14 رقماً بالصيغة: {SubscriberNumberFormatter.ExampleFormat})");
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
                RecordInvalid(PhoneTextBox, "• رقم الهاتف غير صحيح (يجب أن يتكون من 7 إلى 15 رقماً دون حروف)");
            }

            // 8b. Subscriber Type & Business Activity (Commercial requires BusinessActivityId; Residential/Unspecified clears it)
            int? selectedSubscriberType = (SubscriberTypeComboBox.SelectedItem as SubscriberTypePickerOption)?.Value;
            int? selectedBusinessActivityId = null;
            if (!SubscriberTypes.IsValid(selectedSubscriberType))
            {
                ValidationHelper.SetFieldError(SubscriberTypeComboBox, "نوع المشترك غير صالح");
                RecordInvalid(SubscriberTypeComboBox, "• نوع المشترك غير صالح");
            }
            else
            {
                ValidationHelper.ClearValidationError(SubscriberTypeComboBox);
                if (SubscriberTypes.IsCommercial(selectedSubscriberType))
                {
                    var pickedActivityId = (BusinessActivityComboBox.SelectedItem as LookupPickerOption)?.Id;
                    if (!pickedActivityId.HasValue || pickedActivityId.Value <= 0)
                    {
                        ValidationHelper.SetFieldError(BusinessActivityComboBox, "النشاط التجاري مطلوب عند اختيار نوع المشترك «تجاري»");
                        RecordInvalid(BusinessActivityComboBox, "• النشاط التجاري مطلوب عند اختيار نوع المشترك «تجاري»");
                    }
                    else
                    {
                        selectedBusinessActivityId = pickedActivityId.Value;
                        ValidationHelper.ClearValidationError(BusinessActivityComboBox);
                    }
                }
                else
                {
                    ValidationHelper.ClearValidationError(BusinessActivityComboBox);
                }
            }

            // 8c. Meter Number (optional, max 64 chars) & Meter Code (optional)
            var rawMeterNumber = MeterNumberTextBox.Text?.Trim();
            string? meterNumberToSave = string.IsNullOrEmpty(rawMeterNumber) ? null : rawMeterNumber;
            if (meterNumberToSave != null && meterNumberToSave.Length > CaseService.MaxMeterNumberLength)
            {
                var meterErr = $"رقم العداد لا يمكن أن يزيد عن {CaseService.MaxMeterNumberLength} حرفاً";
                ValidationHelper.SetFieldError(MeterNumberTextBox, meterErr);
                RecordInvalid(MeterNumberTextBox, $"• {meterErr}");
            }
            else
            {
                ValidationHelper.ClearValidationError(MeterNumberTextBox);
            }

            int? selectedMeterCodeId = (MeterCodeComboBox?.SelectedItem as LookupPickerOption)?.Id is int mcId && mcId > 0
                ? mcId
                : null;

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

                if (FormValidationSummaryBanner != null && FormValidationSummaryTextBlock != null)
                {
                    FormValidationSummaryTextBlock.Text = $"يرجى تصحيح الحقول المحددة بالأسفل ({errors.Count} خطأ) ثم إعادة المحاولة.";
                    FormValidationSummaryBanner.Visibility = Visibility.Visible;
                }

                ValidationHelper.FocusFirstInvalidControl(firstInvalidControl);
                return false;
            }

            if (FormValidationSummaryBanner != null)
            {
                FormValidationSummaryBanner.Visibility = Visibility.Collapsed;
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
                    return false;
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
                // Build a detached payload carrying loaded RowVersion so _currentCase is never mutated if save fails/conflicts
                caseToSave = new Case
                {
                    Id = _currentCase!.Id,
                    CaseNumber = _currentCase.CaseNumber,
                    RowVersion = _currentCase.RowVersion,
                    CreatedDate = _currentCase.CreatedDate,
                    CreatedById = _currentCase.CreatedById,
                    CreatedBy = null!,
                    SolvedDate = _currentCase.SolvedDate,
                    SolvedById = _currentCase.SolvedById,
                    CustomerName = trimmedCustomerName,
                    CategoryId = selectedCategory!.Id,
                    Category = null!,
                    Status = normalizedStatusToSave,
                    Priority = normalizedPriorityToSave
                };
            }

            // Populate the case object from the form
            caseToSave.CustomerName = trimmedCustomerName;
            caseToSave.Title = string.IsNullOrEmpty(trimmedTitle) ? null : trimmedTitle;
            caseToSave.SubscriberNumber = subscriberNumberToSave;
            caseToSave.Phone = phoneToSave;
            caseToSave.Address = string.IsNullOrEmpty(trimmedAddress) ? null : trimmedAddress;
            caseToSave.SubscriberType = selectedSubscriberType;
            caseToSave.BusinessActivityId = selectedBusinessActivityId;
            caseToSave.BusinessActivity = null;
            caseToSave.MeterNumber = meterNumberToSave;
            caseToSave.MeterCodeId = selectedMeterCodeId;
            caseToSave.MeterCode = null;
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
                    var created = await _caseService.CreateCaseAsync(caseToSave, App.CurrentUser.Id);
                    _currentCase = created;
                    CreatedCases.Add(created);
                    if (_draftAttachments.Count > 0 && _currentCase != null && _currentCase.Id > 0)
                    {
                        draftAttachmentFailures = await SaveDraftAttachmentsForNewCaseAsync(_currentCase.Id, App.CurrentUser.Id);
                    }
                }
                else
                {
                    await _caseService.UpdateCaseAsync(caseToSave, App.CurrentUser.Id);
                    // Sync incremented RowVersion & saved metadata back onto _currentCase to prevent false self-conflicts
                    _currentCase!.CustomerName = caseToSave.CustomerName;
                    _currentCase.Title = caseToSave.Title;
                    _currentCase.SubscriberNumber = caseToSave.SubscriberNumber;
                    _currentCase.Phone = caseToSave.Phone;
                    _currentCase.Address = caseToSave.Address;
                    _currentCase.SubscriberType = caseToSave.SubscriberType;
                    _currentCase.BusinessActivityId = caseToSave.BusinessActivityId;
                    _currentCase.BusinessActivity = caseToSave.BusinessActivity;
                    _currentCase.MeterNumber = caseToSave.MeterNumber;
                    _currentCase.MeterCodeId = caseToSave.MeterCodeId;
                    _currentCase.MeterCode = caseToSave.MeterCode;
                    _currentCase.ReceivedDate = caseToSave.ReceivedDate;
                    _currentCase.CategoryId = caseToSave.CategoryId;
                    _currentCase.Status = caseToSave.Status;
                    _currentCase.Priority = caseToSave.Priority;
                    _currentCase.ResponsibleEmployeeId = caseToSave.ResponsibleEmployeeId;
                    _currentCase.ResponsibleEmployee = caseToSave.ResponsibleEmployee;
                    _currentCase.ProblemDescription = caseToSave.ProblemDescription;
                    _currentCase.ActionsTaken = caseToSave.ActionsTaken;
                    _currentCase.LastMeterReading = caseToSave.LastMeterReading;
                    _currentCase.DebtAmount = caseToSave.DebtAmount;
                    _currentCase.LastReadingDate = caseToSave.LastReadingDate;
                    _currentCase.ModifiedDate = caseToSave.ModifiedDate;
                    _currentCase.ModifiedById = caseToSave.ModifiedById;
                    _currentCase.SolvedDate = caseToSave.SolvedDate;
                    _currentCase.SolvedById = caseToSave.SolvedById;
                    _currentCase.RowVersion = caseToSave.RowVersion;
                    _originalSubscriberNumber = _currentCase.SubscriberNumber;
                    _originalPhone = _currentCase.Phone;
                    _originalReceivedDate = _currentCase.ReceivedDate;
                    _originalLastReadingDate = _currentCase.LastReadingDate;
                }
            }

            if (draftAttachmentFailures != null && draftAttachmentFailures.Count > 0)
            {
                var displayNum = CaseNumberHelper.GetDisplayNumber(_currentCase);
                int succeededCount = Math.Max(0, _draftAttachments.Count - draftAttachmentFailures.Count);
                WpfMessageBox.Show(
                    $"تم حفظ الشكوى بنجاح ({displayNum}).\n" +
                    $"تم إرفاق {succeededCount} من {_draftAttachments.Count} ملف، ولكن تعذر إرفاق {draftAttachmentFailures.Count} ملف:\n\n" +
                    $"{AttachmentQuickActionHelper.BuildFailureDetailsMessage(draftAttachmentFailures)}",
                    "تنبيه بخصوص المرفقات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }

            _hasUnsavedChanges = false;

            if (isNewCase && openNewAfterSave)
            {
                // Guardrail #1: wrap form reset in _isLoading = true so _hasUnsavedChanges stays cleanly false
                _isLoading = true;
                try
                {
                    ResetFormForNewCaseInternal();
                }
                finally
                {
                    _isLoading = false;
                }

                CustomerNameTextBox.Focus();
            }
            else if (_currentCase != null && _currentCase.Id > 0)
            {
                UpdateActionButtonsForMode();
                if (isNewCase)
                {
                    await CaseActionsPanel.LoadForCaseAsync(_currentCase);
                    await TechnicalDetailsPanel.LoadForCaseAsync(_currentCase);
                }
                else
                {
                    CaseActionsPanel.SetLegacyActionsTaken(_currentCase.ActionsTaken);
                }
            }

            return true;
        }
        catch (CaseConcurrencyConflictException conflictEx)
        {
            var reloadNow = ArabicConfirmDialog.Confirm(
                this,
                "تعارض في التعديل المتزامن",
                $"{conflictEx.Message}\n\nهل تريد تحديث البيانات الآن لتحميل أحدث نسخة من قاعدة البيانات؟\n(ملاحظة: الضغط على «إلغاء» يبقي النافذة مفتوحة للاحتفاظ بنص تعديلاتك دون الكتابة فوق البيانات الحديثة.)",
                confirmButtonText: "تحديث البيانات الآن",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Warning,
                isDestructive: false);

            if (reloadNow && _currentCase != null && _currentCase.Id > 0)
            {
                await ReloadFullCaseAfterConflictAsync(_currentCase.Id);
            }

            return false;
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ أثناء حفظ البيانات:\n{ex.Message}", "خطأ في الحفظ", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            _isSaving = false;
            SaveButton.IsEnabled = true;
            if (SaveAndAddNewButton != null)
            {
                SaveAndAddNewButton.IsEnabled = true;
            }
        }
    }

}
