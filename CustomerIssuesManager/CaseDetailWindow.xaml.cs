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

    public void FocusCorrespondenceOnLoad(int correspondenceId)
    {
        _pendingFocusCorrespondenceId = correspondenceId;
    }

    public void PrefillSubscriberDetails(
        string? customerName,
        string? subscriberNumber,
        string? phone,
        string? address)
    {
        _prefillCustomerName = customerName?.Trim();
        _prefillSubscriberNumber = subscriberNumber?.Trim();
        _prefillPhone = phone?.Trim();
        _prefillAddress = address?.Trim();
    }

    private void UpdateSubscriberProfileButtonState()
    {
        if (ViewSubscriberProfileButton == null)
        {
            return;
        }

        bool hasSub = !string.IsNullOrWhiteSpace(SubscriberNumberTextBox?.Text);
        ViewSubscriberProfileButton.IsEnabled = hasSub;
        ViewSubscriberProfileButton.ToolTip = hasSub
            ? "عرض ملف المشترك وسجل جميع شكاواه"
            : "أدخل رقم المشترك لعرض ملف المشترك وسجل شكاواه";
    }

    private void ClearTransferAutofillInfoBanner()
    {
        if (TransferAutofillInfoBanner != null)
        {
            TransferAutofillInfoBanner.Visibility = Visibility.Collapsed;
        }

        if (TransferAutofillInfoTextBlock != null)
        {
            TransferAutofillInfoTextBlock.Text = string.Empty;
        }
    }

    private Task TryAutoFillCustomerBySubscriberAsync(string? rawInput)
        => TryAutoFillCustomerBySubscriberInternalAsync(rawInput, bypassIsLoadedCheck: false);

    internal async Task TryAutoFillCustomerBySubscriberInternalAsync(string? rawInput, bool bypassIsLoadedCheck = false)
    {
        if (IsEditMode || _isLoading || _isSaving)
        {
            return;
        }

        if (!SubscriberNumberFormatter.TryFormat(rawInput, out var canonical))
        {
            _lastAutoFilledSubscriberKey = null;
            ClearTransferAutofillInfoBanner();
            return;
        }

        if (string.Equals(_lastAutoFilledSubscriberKey, canonical, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            // Risk #1 mitigation: check latest Subscriber Number Transfer FIRST so post-transfer complaints
            // suggest NewCustomerName without leaking stale Phone/Address from the previous customer in Customers.
            SubscriberTransferHistoryItemDto? latestTransfer = null;
            if (_technicalDetailsService != null)
            {
                latestTransfer = await _technicalDetailsService.GetLatestTransferForSubscriberAsync(canonical);
            }

            if ((!bypassIsLoadedCheck && !IsLoaded) || IsEditMode || _isLoading)
            {
                return;
            }

            if (!string.Equals(
                SubscriberNumberFormatter.NormalizeForLookup(SubscriberNumberTextBox.Text),
                canonical,
                StringComparison.Ordinal))
            {
                return;
            }

            if (latestTransfer != null)
            {
                _lastAutoFilledSubscriberKey = canonical;

                bool prevLoading = _isLoading;
                _isLoading = true;
                try
                {
                    if (string.IsNullOrWhiteSpace(CustomerNameTextBox.Text) &&
                        !string.IsNullOrWhiteSpace(latestTransfer.NewCustomerName))
                    {
                        CustomerNameTextBox.Text = latestTransfer.NewCustomerName;
                    }
                }
                finally
                {
                    _isLoading = prevLoading;
                }

                if (TransferAutofillInfoTextBlock != null && TransferAutofillInfoBanner != null)
                {
                    TransferAutofillInfoTextBlock.Text =
                        $"يوجد سجل نقل لرقم المشترك — آخر مشترك مسجّل: {latestTransfer.NewCustomerName}";
                    TransferAutofillInfoBanner.Visibility = Visibility.Visible;
                }

                return;
            }

            _lastAutoFilledSubscriberKey = null;
            ClearTransferAutofillInfoBanner();

            var existing = await _caseService.GetCustomerBySubscriberNumberAsync(canonical);
            if (existing == null || (!bypassIsLoadedCheck && !IsLoaded) || IsEditMode || _isLoading)
            {
                return;
            }

            if (!string.Equals(
                SubscriberNumberFormatter.NormalizeForLookup(SubscriberNumberTextBox.Text),
                canonical,
                StringComparison.Ordinal))
            {
                return;
            }

            _lastAutoFilledSubscriberKey = canonical;

            bool previousLoading = _isLoading;
            _isLoading = true;
            try
            {
                if (string.IsNullOrWhiteSpace(CustomerNameTextBox.Text) && !string.IsNullOrWhiteSpace(existing.CustomerName))
                {
                    CustomerNameTextBox.Text = existing.CustomerName;
                }

                if (string.IsNullOrWhiteSpace(PhoneTextBox.Text) && !string.IsNullOrWhiteSpace(existing.Phone))
                {
                    PhoneTextBox.Text = existing.Phone;
                }

                if (string.IsNullOrWhiteSpace(AddressTextBox.Text) && !string.IsNullOrWhiteSpace(existing.Address))
                {
                    AddressTextBox.Text = existing.Address;
                }
            }
            finally
            {
                _isLoading = previousLoading;
            }
        }
        catch
        {
            // Non-fatal auto-fill helper
        }
    }

    private void ViewSubscriberProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var rawSub = SubscriberNumberTextBox?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(rawSub))
        {
            return;
        }

        var profileWindow = new SubscriberProfileWindow(
            _caseService,
            _employeeService,
            _fileManagerService,
            _settingsService,
            _currentUserSession,
            _technicalDetailsService)
        {
            Owner = this
        };

        if (_currentCase?.CustomerId is int cid && cid > 0 &&
            string.Equals(
                SubscriberNumberFormatter.NormalizeForLookup(rawSub),
                SubscriberNumberFormatter.NormalizeForLookup(_currentCase.SubscriberNumber),
                StringComparison.Ordinal))
        {
            profileWindow.InitializeForCustomerId(cid, rawSub);
        }
        else
        {
            profileWindow.InitializeForSubscriberNumber(rawSub);
        }

        profileWindow.ShowDialog();
        if (profileWindow.HasChanges)
        {
            HasChildChanges = true;
        }
    }

    private bool IsEditMode => _currentCase != null && _currentCase.Id > 0;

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
        if (CopyCaseSummaryButton != null)
        {
            CopyCaseSummaryButton.IsEnabled = hasSavedCase;
            CopyCaseSummaryButton.ToolTip = hasSavedCase
                ? "نسخ ملخص الشكوى المنسّق إلى الحافظة"
                : "احفظ الشكوى أولاً لنسخ ملخصها إلى الحافظة";
        }
        if (ExportCaseWordButton != null)
        {
            ExportCaseWordButton.IsEnabled = hasSavedCase;
            ExportCaseWordButton.ToolTip = hasSavedCase
                ? "تصدير بطاقة الشكوى بصيغة Word (.docx) قابلة للتعديل"
                : "احفظ الشكوى أولاً لتصدير بطاقتها بصيغة Word";
        }
        if (GenerateCaseLetterButton != null)
        {
            GenerateCaseLetterButton.IsEnabled = hasSavedCase;
            GenerateCaseLetterButton.ToolTip = hasSavedCase
                ? "إنشاء خطاب Word من قالب مع خيار التسجيل التلقائي في المراسلات"
                : "احفظ الشكوى أولاً لإنشاء خطاب من قالب";
        }
        if (ExportCaseDossierButton != null)
        {
            ExportCaseDossierButton.IsEnabled = hasSavedCase;
            ExportCaseDossierButton.ToolTip = hasSavedCase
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
        if (RemoveAttachmentButton != null)
        {
            RemoveAttachmentButton.IsEnabled = hasAttachmentSelection;
            RemoveAttachmentButton.Content = hasSavedCase ? "🗑 حذف مرفق" : "🗑 إزالة";
            RemoveAttachmentButton.ToolTip = !hasAttachmentSelection
                ? "اختر مرفقاً من الجدول لحذفه أو إزالته"
                : hasSavedCase
                    ? "حذف المرفق المحدد من الشكوى"
                    : "إزالة الملف المحدد من قائمة المرفقات المجهزة قبل الحفظ";
        }
        if (RemoveAttachmentContextMenuItem != null)
        {
            RemoveAttachmentContextMenuItem.IsEnabled = hasAttachmentSelection;
            RemoveAttachmentContextMenuItem.Header = hasSavedCase ? "🗑 حذف مرفق" : "🗑 إزالة";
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
        if (ViewAuditLogDetailsButton != null)
        {
            ViewAuditLogDetailsButton.IsEnabled = hasAuditSelection;
            ViewAuditLogDetailsButton.ToolTip = hasAuditSelection
                ? "عرض فروق القيم القديمة والجديدة باللغة العربية (أو انقر مرتين على الصف)"
                : "اختر حركة من سجل التدقيق لعرض تفاصيلها";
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
            AttachmentsEmptyStateHintTextBlock.Text = "اضغط «📎 إضافة مرفق» أو اسحب الملفات وأفلتها هنا لتجهيزها وإضافتها تلقائياً عند حفظ الشكوى.";
        }
        else
        {
            AttachmentsEmptyStateTitleTextBlock.Text = "لا توجد مرفقات مسجلة لهذه الشكوى";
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
                $"حدث خطأ أثناء إضافة المرفقات:\n{ex.Message}",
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
                $"حدث خطأ أثناء معالجة الملفات المسحوبة:\n{ex.Message}",
                "خطأ في إضافة المرفقات",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void CopyCaseSummaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditMode || _currentCase == null)
        {
            return;
        }

        try
        {
            var summary = ComplaintSummaryFormatter.Format(_currentCase);
            if (ClipboardHelper.TrySetText(summary, out var errorMessage))
            {
                _notificationService.ShowSuccess("تم نسخ ملخص الشكوى إلى الحافظة بنجاح");
            }
            else
            {
                _notificationService.ShowWarning(errorMessage ?? "تعذر النسخ إلى الحافظة حالياً");
            }
        }
        catch (Exception ex)
        {
            _notificationService.ShowError("تعذر نسخ ملخص الشكوى", ex.Message);
        }
    }

    private async void RelatedCasesPanel_RelatedCaseActivated(object? sender, RelatedCaseItem item)
    {
        if (item == null || item.CaseId <= 0 || _isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        // Honor Dirty Flag / Unsaved-Changes Guard before navigating to a related complaint
        if (HasAnyUnsavedChanges())
        {
            var choice = ArabicConfirmDialog.ShowThreeChoice(
                this,
                "تعديلات غير محفوظة",
                "توجد تعديلات غير محفوظة على الشكوى الحالية.\nهل ترغب في حفظها قبل فتح الشكوى المرتبطة؟",
                primaryButtonText: "حفظ التعديلات",
                secondaryButtonText: "تجاهل والمتابعة",
                cancelButtonText: "رجوع",
                tone: ArabicConfirmTone.Warning,
                isPrimaryDestructive: false,
                isSecondaryDestructive: true);

            if (choice == ArabicConfirmResult.Cancel)
            {
                return;
            }

            if (choice == ArabicConfirmResult.Secondary)
            {
                _hasUnsavedChanges = false;
                TechnicalDetailsPanel?.DiscardUnsavedChanges();
        CaseActionsPanel?.DiscardUnsavedChanges();
            }
            else if (choice == ArabicConfirmResult.Primary)
            {
                if (_hasUnsavedChanges)
                {
                    bool saved = await SaveCaseAsync(openNewAfterSave: false);
                    if (!saved)
                    {
                        return;
                    }
                    _hasUnsavedChanges = false;
                }

                if (TechnicalDetailsPanel?.HasUnsavedChanges == true)
                {
                    bool savedTech = await TechnicalDetailsPanel.TrySavePendingChangesAsync();
                    if (!savedTech)
                    {
                        return;
                    }
                }
            }
        }

        try
        {
            var relatedCase = await _caseService.GetCaseByIdAsync(item.CaseId);
            if (relatedCase == null)
            {
                _notificationService.ShowWarning("لم يتم العثور على الشكوى المرتبطة (قد تكون حُذفت).");
                return;
            }

            var detailWindow = new CaseDetailWindow(
                _caseService,
                _employeeService,
                _fileManagerService,
                relatedCase,
                _settingsService,
                _wordExportService,
                _wordTemplateService,
                _caseDossierExportService,
                _currentUserSession,
                _timeProvider,
                _caseActionService,
                _lookupManagementService,
                _meterFaultService,
                _technicalDetailsService)
            {
                Owner = this
            };

            if (detailWindow.ShowDialog() == true || detailWindow.HasChildChanges)
            {
                HasChildChanges = true;
                if (_currentCase != null)
                {
                    await LoadRelatedCasesForCurrentAsync(_currentCase);
                }
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"تعذر فتح الشكوى المرتبطة:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool TryHandleClipboardImagePasteShortcut()
    {
        try
        {
            if (System.Windows.Clipboard.ContainsImage())
            {
                _ = PasteClipboardImageAsync(silentIfEmpty: true);
                return true;
            }
        }
        catch
        {
            // Ignore transient clipboard lock on passive shortcut check
        }

        return false;
    }

    private async void PasteClipboardImageButton_Click(object sender, RoutedEventArgs e)
    {
        await PasteClipboardImageAsync(silentIfEmpty: false);
    }

    private async Task PasteClipboardImageAsync(bool silentIfEmpty)
    {
        if (_isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        if (!AttachmentImageHelper.TryGetClipboardImage(out var image, out var errorMessage) || image == null)
        {
            if (!string.IsNullOrWhiteSpace(errorMessage))
            {
                _notificationService.ShowWarning(errorMessage);
            }
            else if (!silentIfEmpty)
            {
                _notificationService.ShowWarning("لا توجد صورة محفوظة في الحافظة حالياً. انسخ صورة أو التقط لقطة شاشة ثم أعد المحاولة.");
            }
            return;
        }

        string? tempPngPath = null;
        try
        {
            tempPngPath = AttachmentImageHelper.SaveClipboardImageToTempPng(image, _timeProvider);
            await HandleIncomingAttachmentsAsync(
                new[] { tempPngPath },
                skippedDirectories: 0,
                extraTempFilesToCleanup: new[] { tempPngPath });
        }
        catch (Exception ex)
        {
            AttachmentImageHelper.TryDeleteStagingFile(tempPngPath);
            WpfMessageBox.Show($"تعذر لصق الصورة من الحافظة:\n{ex.Message}", "خطأ في لصق الصورة", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task HandleIncomingAttachmentsAsync(
        IReadOnlyList<string> rawPaths,
        int skippedDirectories,
        IEnumerable<string>? extraTempFilesToCleanup = null)
    {
        var tempFiles = new List<string>();
        if (extraTempFilesToCleanup != null)
        {
            tempFiles.AddRange(extraTempFilesToCleanup);
        }

        bool ownershipTransferredToDrafts = false;
        try
        {
            var existingFiles = rawPaths
                .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (existingFiles.Count == 0)
            {
                WpfMessageBox.Show(
                    "الملفات المختارة غير موجودة أو يتعذر الوصول إليها حالياً.",
                    "الملفات غير موجودة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            // > 25 MB warning & optional WPF image compression guard
            var prepared = AttachmentQuickActionHelper.PrepareFilesWithLargeFileGuard(this, existingFiles, _timeProvider);
            tempFiles.AddRange(prepared.TempStagingFilesToCleanup);

            if (prepared.FilesToAttach.Count == 0)
            {
                if (prepared.SkippedByUserCount > 0)
                {
                    _notificationService.ShowWarning("تم إلغاء إرفاق الملفات الكبيرة.");
                }
                return;
            }

            bool defaultIsCopy = GetDefaultIsCopyMode();
            var modeDialog = new AttachmentModeDialog(prepared.FilesToAttach, defaultIsCopy, _fileManagerService)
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
                foreach (var path in prepared.FilesToAttach)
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

                // Keep any temp staging files alive until the draft case is saved or the window closes
                foreach (var tmp in tempFiles)
                {
                    if (_draftAttachments.Any(d => string.Equals(d.SourceFilePath, Path.GetFullPath(tmp), StringComparison.OrdinalIgnoreCase)))
                    {
                        _draftTempStagingFiles.Add(tmp);
                    }
                    else
                    {
                        AttachmentImageHelper.TryDeleteStagingFile(tmp);
                    }
                }
                ownershipTransferredToDrafts = true;

                RefreshDraftAttachmentsGrid();
                if (addedCount > 0)
                {
                    MarkDirty();
                }
                UpdateActionButtonsForMode();

                if (skippedDirectories > 0)
                {
                    WpfMessageBox.Show(
                        $"تم تجهيز {addedCount} ملف للإرفاق عند حفظ الشكوى، وتم تخطي {skippedDirectories} مجلد.",
                        "تم تجهيز المرفقات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else if (addedCount > 0)
                {
                    _notificationService.ShowSuccess($"تم تجهيز {addedCount} مرفق للإرفاق عند حفظ الشكوى");
                }
                return;
            }

            // Edit mode: add directly to saved case with modal progress & cancellation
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
                AttachmentBatchResult? result = null;
                bool wasCancelled = false;
                Exception? copyException = null;

                string dialogTitle = prepared.FilesToAttach.Count == 1
                    ? "جاري نسخ وإرفاق الملف..."
                    : $"جاري نسخ وإرفاق {prepared.FilesToAttach.Count} ملفات...";

                using (BusyScope.Enter(AddAttachmentButton, PasteClipboardImageButton, RemoveAttachmentButton, SaveButton))
                {
                    var progressDialog = new AttachmentCopyProgressDialog(
                        dialogTitle,
                        (progress, ct) => AttachmentQuickActionHelper.AddFilesToCaseAsync(
                            _currentCase!.Id,
                            App.CurrentUser.Id,
                            prepared.FilesToAttach,
                            useCopyMode,
                            description,
                            _caseService,
                            _fileManagerService,
                            progress,
                            ct))
                    {
                        Owner = this
                    };

                    progressDialog.ShowDialog();
                    result = progressDialog.Result;
                    wasCancelled = progressDialog.WasCancelled;
                    copyException = progressDialog.CopyException;

                    if (result?.SucceededCount > 0)
                    {
                        HasChildChanges = true;
                        await ReloadSavedChildCollectionsAsync();
                    }
                }

                if (copyException != null)
                {
                    WpfMessageBox.Show($"حدث خطأ أثناء نسخ المرفقات:\n{copyException.Message}", "خطأ في إضافة المرفقات", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (wasCancelled)
                {
                    _notificationService.ShowWarning("تم إلغاء عملية نسخ المرفقات وتنظيف الملفات المؤقتة بأمان.");
                    return;
                }

                if (result == null) return;

                var summary = AttachmentQuickActionHelper.BuildBatchSummaryMessage(result, useCopyMode, skippedDirectories);
                if (prepared.CompressedCount > 0)
                {
                    summary += $" (تم ضغط {prepared.CompressedCount} صورة تلقائياً)";
                }

                if (result.Failures.Count > 0)
                {
                    WpfMessageBox.Show(
                        $"{summary}\n\nتفاصيل الملفات التي تعذر إضافتها:\n{AttachmentQuickActionHelper.BuildFailureDetailsMessage(result.Failures)}",
                        result.SucceededCount > 0 ? "إضافة جزئية للمرفقات" : "خطأ في إضافة المرفقات",
                        MessageBoxButton.OK,
                        result.SucceededCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Error);
                }
                else
                {
                    _notificationService.ShowSuccess(summary);
                }
            }
            finally
            {
                _isProcessingChildAction = false;
            }
        }
        finally
        {
            if (!ownershipTransferredToDrafts)
            {
                AttachmentQuickActionHelper.CleanupTempStagingFiles(tempFiles);
            }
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
            MarkDirty();
            UpdateActionButtonsForMode();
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

        _isProcessingChildAction = true;
        try
        {
            bool isManagedCopy = _fileManagerService.IsManagedAttachmentPath(attachment.FilePath);
            string confirmMessage = isManagedCopy
                ? $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل وحذف النسخة المحفوظة داخل مجلد مرفقات البرنامج."
                : $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل من البرنامج فقط، وسيبقى الملف الأصلي في مكانه دون حذف.";

            if (!ArabicConfirmDialog.Confirm(
                this,
                "تأكيد حذف المرفق",
                confirmMessage,
                confirmButtonText: "نعم، حذف المرفق",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Danger,
                isDestructive: true))
            {
                return;
            }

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
                        managedDeleteWarning = $"تم حذف المرفق من سجل الشكوى، لكن تعذر حذف نسخة الملف من المجلد.\n\nالتفاصيل: {fileEx.Message}";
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
                $"حدث خطأ أثناء حذف المرفق:\n{ex.Message}",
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
                "لا يمكن عمل نسخة مضغوطة لمرفقات شكوى جديدة قبل حفظها أولاً.",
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
                $"حدث خطأ أثناء عمل نسخة مضغوطة للمرفقات:\n{ex.Message}",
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
                    RequiresReply = dialog.RequiresReply,
                    ExpectedReplyDate = dialog.ExpectedReplyDate,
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
                $"حدث خطأ أثناء إضافة المراسلة:\n{ex.Message}",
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
                    ResponseDate = dialog.ResponseDate,
                    RequiresReply = dialog.RequiresReply,
                    ExpectedReplyDate = dialog.ExpectedReplyDate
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
                $"حدث خطأ أثناء تعديل المراسلة:\n{ex.Message}",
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
            CorrespondencesEmptyStateHintTextBlock.Text = "احفظ الشكوى أولاً ثم أضف المراسلات.";
        }
        else
        {
            CorrespondencesEmptyStateTitleTextBlock.Text = "لا توجد مراسلات مسجلة لهذه الشكوى";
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
            AuditLogEmptyStateHintTextBlock.Text = "سيتم تسجيل حركات التدقيق تلقائياً بمجرد حفظ الشكوى.";
        }
        else
        {
            AuditLogEmptyStateTitleTextBlock.Text = "لا توجد حركات مسجلة في سجل التدقيق لهذه الشكوى";
            AuditLogEmptyStateHintTextBlock.Text = "سيظهر أي تعديل جديد على الشكوى هنا تلقائياً.";
        }

        AuditLogEmptyStatePanel.Visibility = Visibility.Visible;
    }

    private async void ExportCaseWordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0 || _wordExportService == null)
        {
            return;
        }

        try
        {
            Case fullCase;
            using (BusyScope.Enter(ExportCaseWordButton))
            {
                fullCase = await _caseService.GetCaseByIdAsync(_currentCase.Id) ?? _currentCase;
            }

            var now = _timeProvider.GetLocalNow().DateTime;
            var safeNum = CaseDossierExportService.SanitizeFileNameSegment(CaseNumberHelper.GetDisplayNumber(fullCase, fullCase.Id.ToString()));
            var saveFileDialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "حفظ بطاقة الشكوى بصيغة Word",
                Filter = "مستند Word (*.docx)|*.docx",
                DefaultExt = ".docx",
                AddExtension = true,
                FileName = $"بطاقة_شكوى_{safeNum}_{now:yyyyMMdd_HHmmss}.docx"
            };

            if (saveFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var filePath = saveFileDialog.FileName;
            if (!string.Equals(Path.GetExtension(filePath), ".docx", StringComparison.OrdinalIgnoreCase))
            {
                filePath += ".docx";
            }

            using (BusyScope.Enter(ExportCaseWordButton))
            {
                await _wordExportService.ExportCaseCardToWordAsync(fullCase, filePath);
                await _caseService.LogSystemAuditAsync(
                    actionType: "تصدير بيانات",
                    actionDescription: $"تم تصدير بطاقة الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} بصيغة Word",
                    newValues: new { ExportType = "WordCard", FileName = Path.GetFileName(filePath) },
                    caseId: fullCase.Id,
                    actorId: _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id);
            }

            _notificationService.ShowSuccess(
                "تم تصدير بطاقة الشكوى بصيغة Word بنجاح",
                $"تم حفظ الملف في:\n{filePath}");
        }
        catch (IOException)
        {
            _notificationService.ShowError(
                "تعذر حفظ ملف Word",
                "الملف مفتوح حالياً في برنامج آخر (مثل Microsoft Word). يرجى إغلاقه والمحاولة مرة أخرى.",
                "أغلق الملف أو اختر اسماً مختلفاً");
        }
        catch (Exception ex)
        {
            _notificationService.ShowFileError("تصدير بطاقة الشكوى بصيغة Word", ex);
        }
    }

    private async void GenerateCaseLetterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0 || _wordTemplateService == null)
        {
            return;
        }

        try
        {
            Case fullCase;
            using (BusyScope.Enter(GenerateCaseLetterButton))
            {
                fullCase = await _caseService.GetCaseByIdAsync(_currentCase.Id) ?? _currentCase;
            }

            var session = _currentUserSession ?? (System.Windows.Application.Current as App)?.Services.GetService<ICurrentUserSession>() ?? new CurrentUserSession();
            var dialog = new GenerateWordLetterDialog(_wordTemplateService, _employeeService, session, _timeProvider)
            {
                Owner = this
            };
            dialog.SetComplaintContext(fullCase);

            if (dialog.ShowDialog() == true && dialog.GenerationResult != null)
            {
                var res = dialog.GenerationResult;
                if (dialog.HasDataChanges)
                {
                    HasChildChanges = true;
                    await ReloadSavedChildCollectionsAsync();
                }

                var msg = $"تم حفظ الخطاب في:\n{res.OutputFilePath}";
                if (res.LoggedCorrespondence != null)
                {
                    msg += $"\nتم تسجيل المراسلة رقم {res.LoggedCorrespondence.YearlySequenceNumber}";
                }
                if (res.AddedAttachment != null)
                {
                    msg += $"\nتم إرفاق الملف بالشكوى: {res.AddedAttachment.FileName}";
                }

                _notificationService.ShowSuccess("تم إنشاء خطاب Word بنجاح", msg);
            }
        }
        catch (Exception ex)
        {
            _notificationService.ShowFileError("إنشاء خطاب Word من قالب", ex);
        }
    }

    private async void ExportCaseDossierButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0 || _caseDossierExportService == null)
        {
            return;
        }

        try
        {
            Case fullCase;
            using (BusyScope.Enter(ExportCaseDossierButton))
            {
                fullCase = await _caseService.GetCaseByIdAsync(_currentCase.Id) ?? _currentCase;
            }

            var now = _timeProvider.GetLocalNow().DateTime;
            var safeNum = CaseDossierExportService.SanitizeFileNameSegment(CaseNumberHelper.GetDisplayNumber(fullCase, fullCase.Id.ToString()));
            var saveFileDialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "حفظ ملف الشكوى الشامل (ZIP)",
                Filter = "حزمة ملف الشكوى المضغوطة (*.zip)|*.zip",
                DefaultExt = ".zip",
                AddExtension = true,
                FileName = $"ملف_الشكوى_الشامل_{safeNum}_{now:yyyyMMdd_HHmmss}.zip"
            };

            if (saveFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var filePath = saveFileDialog.FileName;
            if (!string.Equals(Path.GetExtension(filePath), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                filePath += ".zip";
            }

            CaseDossierExportResult? dossierResult = null;
            var progressDialog = new ExportProgressDialog(
                "تصدير ملف الشكوى الشامل (ZIP)",
                async (progress, token) =>
                {
                    dossierResult = await _caseDossierExportService.ExportCaseDossierToZipAsync(fullCase, filePath, progress, token);
                    return dossierResult.ZipFilePath;
                })
            {
                Owner = this
            };

            progressDialog.ShowDialog();

            if (progressDialog.WasCancelled)
            {
                _notificationService.ShowWarning("تم إلغاء تصدير ملف الشكوى الشامل ولم يتم حفظ أي ملف.");
                return;
            }

            if (progressDialog.ExportException != null)
            {
                if (progressDialog.ExportException is IOException)
                {
                    _notificationService.ShowError(
                        "تعذر حفظ حزمة ملف الشكوى",
                        "الملف مفتوح حالياً في برنامج آخر، يرجى إغلاقه أو اختيار اسم مختلف ثم المحاولة مرة أخرى.",
                        "أغلق الملف ثم أعد المحاولة");
                    return;
                }

                _notificationService.ShowFileError("تصدير ملف الشكوى الشامل", progressDialog.ExportException);
                return;
            }

            if (progressDialog.IsCompleted && dossierResult != null)
            {
                if (dossierResult.HasWarnings)
                {
                    _notificationService.ShowWarning(
                        $"تم تصدير ملف الشكوى الشامل مع تنبيه: تعذر تضمين {dossierResult.MissingOrUnreadableAttachments.Count + dossierResult.SkippedBlockedFiles.Count} ملف (راجع ملخص_حزمة_الشكوى.txt).");
                }
                else
                {
                    _notificationService.ShowSuccess(
                        "تم تصدير ملف الشكوى الشامل بنجاح",
                        $"تم حفظ الحزمة ({dossierResult.ExportedAttachmentsCount} مرفق و{dossierResult.CorrespondencesCount} مراسلة) في:\n{dossierResult.ZipFilePath}");
                }
            }
        }
        catch (Exception ex)
        {
            _notificationService.ShowFileError("تصدير ملف الشكوى الشامل", ex);
        }
    }

    private void OpenCaseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0)
        {
            WpfMessageBox.Show(
                "لا يمكن فتح مجلد لشكوى جديدة قبل حفظها أولاً.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!_fileManagerService.TryOpenCaseFolder(_currentCase.Id, out var errorMessage))
        {
            WpfMessageBox.Show(
                errorMessage ?? "مجلد مرفقات الشكوى غير موجود حالياً على الجهاز.",
                "مجلد الشكوى غير موجود",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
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
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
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
