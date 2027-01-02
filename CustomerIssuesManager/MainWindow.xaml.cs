using CustomerIssuesManager.Converters;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public sealed class MainWindowInitialFilter
    {
        public string? StatusFilter { get; init; }
        public bool ActiveOnly { get; init; }
        public string? AgingBucketFilter { get; init; }
        public int? YearFilter { get; init; }
        public int? MonthFilter { get; init; }
        public string? SearchText { get; init; }
        public string? SearchType { get; init; }
    }

    public partial class MainWindow : Window
    {
        private const string StatusReady = "جاهز";
        private const string StatusLoading = "جاري التحميل...";
        private const string StatusSaving = "جاري الحفظ...";
        private const string StatusSaved = "تم الحفظ";
        private const string StatusAdded = "تمت الإضافة";
        private const string StatusDeleting = "جاري الحذف...";
        private const string StatusDeleted = "تم الحذف";
        private const string YearlySearchPlaceholder = "مثال: 2024-0001";

        private static readonly CaseMonthGroupConverter MonthGroupConverter = new();

        private readonly ICaseService _caseService;
        private readonly IServiceProvider _serviceProvider;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly ILookupManagementService? _lookupManagementService;
        private readonly CaseListFilterViewModel _listFilterViewModel;
        private readonly CaseEditorViewModel _editorViewModel;
        private readonly CaseAttachmentsViewModel _attachmentsViewModel;
        private readonly CaseCorrespondencesViewModel _correspondencesViewModel;
        private readonly CaseExportPrintCoordinator _exportPrintCoordinator;
        private readonly NotificationService _notificationService;
        private readonly LoadingService _loadingService;
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _quickSearchDebounceTimer;
        private readonly SemaphoreSlim _caseDataLoadLock = new(1, 1);

        private List<LookupItemSummary> _allBusinessActivities = new();
        private List<LookupItemSummary> _activeBusinessActivities = new();
        private List<LookupItemSummary> _allMeterCodes = new();
        private List<LookupItemSummary> _activeMeterCodes = new();
        private bool _isUiReady;
        private volatile bool _isRestoringDatabase;
        private int _selectCaseVersion;
        private bool _initialDataLoaded;
        private bool _suppressSelectionChanged;
        private bool _isHandlingSelectionChange;
        private bool _isUpdatingFilters;
        private bool _isDeletingAttachment;
        private bool _isDeletingCorrespondence;
        private bool _isClosingInProgress;
        private bool _allowClose;
        private bool _shutdownAfterClose;
        private bool _isNavigatingToDashboard;
        private bool _isSwitchingUser;
        private bool _yearlySearchPlaceholderInitialized;
        private bool _isOpeningAttachmentDetails;

        private List<Case>? _pendingInitialSearchResults;
        private int? _pendingInitialSelectedCaseId;
        private MainWindowInitialFilter? _pendingInitialFilter;

        public MainWindow(
            ICaseService caseService,
            IServiceProvider serviceProvider,
            CaseListFilterViewModel listFilterViewModel,
            CaseEditorViewModel editorViewModel,
            CaseAttachmentsViewModel attachmentsViewModel,
            CaseCorrespondencesViewModel correspondencesViewModel,
            CaseExportPrintCoordinator exportPrintCoordinator)
            : this(
                caseService,
                serviceProvider,
                listFilterViewModel,
                editorViewModel,
                attachmentsViewModel,
                correspondencesViewModel,
                exportPrintCoordinator,
                preloadedResources: null)
        {
        }

        internal MainWindow(
            ICaseService caseService,
            IServiceProvider serviceProvider,
            CaseListFilterViewModel listFilterViewModel,
            CaseEditorViewModel editorViewModel,
            CaseAttachmentsViewModel attachmentsViewModel,
            CaseCorrespondencesViewModel correspondencesViewModel,
            CaseExportPrintCoordinator exportPrintCoordinator,
            ResourceDictionary? preloadedResources)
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
            _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
            _listFilterViewModel = listFilterViewModel ?? throw new ArgumentNullException(nameof(listFilterViewModel));
            _editorViewModel = editorViewModel ?? throw new ArgumentNullException(nameof(editorViewModel));
            _attachmentsViewModel = attachmentsViewModel ?? throw new ArgumentNullException(nameof(attachmentsViewModel));
            _correspondencesViewModel = correspondencesViewModel ?? throw new ArgumentNullException(nameof(correspondencesViewModel));
            _exportPrintCoordinator = exportPrintCoordinator ?? throw new ArgumentNullException(nameof(exportPrintCoordinator));
            _currentUserSession = serviceProvider.GetService<ICurrentUserSession>();
            _lookupManagementService = serviceProvider.GetService<ILookupManagementService>();
            _notificationService = new NotificationService(this);
            _loadingService = new LoadingService(this);

            if (SubscriberTypeComboBox != null)
            {
                SubscriberTypeComboBox.ItemsSource = SubscriberTypePickerOption.AllOptions;
                SubscriberTypeComboBox.SelectedIndex = 0;
            }

            if (_currentUserSession != null)
            {
                _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
            }

            WireChildPanels();
            ApplyCurrentUserAndPermissions();

            // Clamp non-maximized size to screen work area
            this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);

            // Clock timer
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += Timer_Tick;
            _timer.Start();
            Timer_Tick(this, EventArgs.Empty);

            // 200ms debounce timer for instant sidebar search
            _quickSearchDebounceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _quickSearchDebounceTimer.Tick += QuickSearchDebounceTimer_Tick;

            // Initialize empty states & disabled editor controls before a case is selected
            ClearCaseChildGrids();
            UpdateCaseActionControlsState();

            SetupKeyboardShortcuts();
            SetupFormValidation();
            _isUiReady = true;
            this.Loaded += MainWindow_Loaded;
        }

        private void WireChildPanels()
        {
            AttachmentsPanel.CanAcceptFileDrop = () =>
                _editorViewModel.SelectedCase != null &&
                !_loadingService.IsLoading &&
                !_editorViewModel.IsSaving &&
                !_isRestoringDatabase;
            AttachmentsPanel.AttachRequested += AttachButton_Click;
            AttachmentsPanel.PasteClipboardImageRequested += PasteClipboardImageButton_Click;
            AttachmentsPanel.OpenFileRequested += OpenAttachmentFileButton_Click;
            AttachmentsPanel.OpenLocationRequested += OpenAttachmentLocationButton_Click;
            AttachmentsPanel.DetailsRequested += AttachmentDetailsButton_Click;
            AttachmentsPanel.MoveRequested += MoveAttachmentButton_Click;
            AttachmentsPanel.OpenCaseFolderRequested += OpenCaseFolderButton_Click;
            AttachmentsPanel.BackupZipRequested += BackupAttachmentsZipButton_Click;
            AttachmentsPanel.DeleteRequested += DeleteAttachmentButton_Click;
            AttachmentsPanel.AttachmentSelectionChanged += (_, _) =>
            {
                _attachmentsViewModel.SelectedAttachment = AttachmentsPanel.SelectedAttachment;
                UpdateCaseActionControlsState();
            };
            AttachmentsPanel.AttachmentDoubleClicked += (_, _) => _ = OpenSelectedAttachmentDetailsAsync(showSelectionWarning: false);
            AttachmentsPanel.EnterKeyOpenRequested += (_, attachment) =>
                AttachmentQuickActionHelper.OpenFile(attachment.FilePath, attachment.FileName, _attachmentsViewModel.FileManager);
            AttachmentsPanel.FilesDropped += AttachmentsPanel_FilesDropped;

            CorrespondencesPanel.AddRequested += CorrespondenceButton_Click;
            CorrespondencesPanel.EditRequested += EditCorrespondenceButton_Click;
            CorrespondencesPanel.DeleteRequested += DeleteCorrespondenceButton_Click;
            CorrespondencesPanel.ExportPdfRequested += ExportCaseCorrespondencesPdf_Click;
            CorrespondencesPanel.CorrespondenceSelectionChanged += (_, _) =>
            {
                _correspondencesViewModel.SelectedCorrespondence = CorrespondencesPanel.SelectedCorrespondence;
                UpdateCaseActionControlsState();
            };
            CorrespondencesPanel.CorrespondenceDoubleClicked += async (_, _) =>
            {
                try
                {
                    await EditSelectedCorrespondenceAsync(showSelectionWarning: false);
                }
                catch (Exception ex)
                {
                    _notificationService?.ShowError("خطأ في فتح المراسلة", ex.Message);
                }
            };

            AuditLogPanel.ViewDetailsRequested += (_, _) => OpenSelectedCaseAuditDetails();
            AuditLogPanel.AuditLogSelectionChanged += (_, _) =>
            {
                _correspondencesViewModel.SelectedAuditLog = AuditLogPanel.SelectedAuditLog;
                UpdateCaseActionControlsState();
            };
            AuditLogPanel.AuditLogDoubleClicked += (_, _) =>
            {
                if (AuditLogPanel.SelectedAuditLog != null)
                {
                    OpenSelectedCaseAuditDetails();
                }
            };

            RelatedCasesPanel.RelatedCaseActivated += RelatedCasesPanel_RelatedCaseActivated;

            var caseActionService = _serviceProvider.GetRequiredService<ICaseActionService>();
            var employeeService = _serviceProvider.GetRequiredService<IEmployeeService>();
            var timeProvider = _serviceProvider.GetService<TimeProvider>();
            CaseActionsPanel.Initialize(caseActionService, employeeService, _currentUserSession, timeProvider);
            CaseActionsPanel.ActionsChanged += async (_, _) =>
            {
                try
                {
                    if (_editorViewModel.SelectedCase is { Id: > 0 } currentCase && !_isRestoringDatabase)
                    {
                        await LoadCaseRelatedCollectionsAsync(currentCase.Id);
                    }
                }
                catch (Exception ex)
                {
                    _notificationService?.ShowError("خطأ في تحديث إجراءات الشكوى", ex.Message);
                }
            };

            var meterFaultService = _serviceProvider.GetService<ICaseMeterFaultService>();
            var technicalDetailsService = _serviceProvider.GetService<ICaseTechnicalDetailsService>();
            TechnicalDetailsPanel.Initialize(
                meterFaultService,
                technicalDetailsService,
                _lookupManagementService,
                _currentUserSession,
                timeProvider);
            TechnicalDetailsPanel.TechnicalDetailsChanged += async (_, _) =>
            {
                try
                {
                    if (_editorViewModel.SelectedCase is { Id: > 0 } currentCase && !_isRestoringDatabase)
                    {
                        await LoadCaseRelatedCollectionsAsync(currentCase.Id);
                    }
                }
                catch (Exception ex)
                {
                    _notificationService?.ShowError("خطأ في تحديث البيانات الفنية", ex.Message);
                }
            };
        }

        public void SetInitialSearchResults(List<Case> results, int? selectedCaseId = null)
        {
            _pendingInitialSearchResults = results?.ToList() ?? new List<Case>();
            _pendingInitialSelectedCaseId = selectedCaseId;
        }

        public void SetInitialFilter(MainWindowInitialFilter filter)
        {
            _pendingInitialFilter = filter;
        }

        private void ApplyPendingInitialFilter(MainWindowInitialFilter filter)
        {
            _listFilterViewModel.ApplyInitialFilter(filter);
            SyncSidebarControlsFromViewModel(expandAdvancedIfAging: !string.IsNullOrWhiteSpace(filter.AgingBucketFilter));
            UpdateQuickFilterChipStyles();
            ApplyCurrentFilters();
        }

        private void SyncSidebarControlsFromViewModel(bool expandAdvancedIfAging = false)
        {
            _isUpdatingFilters = true;
            try
            {
                if (QuickSearchBox != null)
                {
                    QuickSearchBox.Text = _listFilterViewModel.SearchText;
                }

                if (FullTextSearchCheckBox != null)
                {
                    FullTextSearchCheckBox.IsChecked = _listFilterViewModel.IncludeFullText;
                }

                if (StatusFilterComboBox?.Items.Count > 0)
                {
                    SelectComboBoxItemByText(StatusFilterComboBox, _listFilterViewModel.StatusFilter);
                }

                if (CategoryFilterComboBox?.Items.Count > 0)
                {
                    SelectComboBoxItemByText(CategoryFilterComboBox, _listFilterViewModel.CategoryFilter);
                }

                if (PriorityFilterComboBox?.Items.Count > 0)
                {
                    SelectComboBoxItemByText(PriorityFilterComboBox, _listFilterViewModel.PriorityFilter);
                }

                if (ResponsibleEmployeeFilterComboBox?.Items.Count > 0)
                {
                    SelectComboBoxItemByText(ResponsibleEmployeeFilterComboBox, _listFilterViewModel.ResponsibleEmployeeFilter);
                }

                if (YearComboBox?.Items.Count > 0)
                {
                    if (!string.Equals(_listFilterViewModel.YearFilter, CaseFilterHelper.AllSentinel, StringComparison.Ordinal) &&
                        !YearComboBox.Items.Contains(_listFilterViewModel.YearFilter))
                    {
                        YearComboBox.Items.Insert(1, _listFilterViewModel.YearFilter);
                    }
                    SelectComboBoxItemByText(YearComboBox, _listFilterViewModel.YearFilter);
                }

                if (MonthComboBox?.Items.Count > 0)
                {
                    SelectComboBoxItemByText(MonthComboBox, _listFilterViewModel.MonthFilter);
                }

                if (AgingFilterComboBox?.Items.Count > 0)
                {
                    SelectComboBoxItemByText(AgingFilterComboBox, _listFilterViewModel.AgingFilter);
                    if (expandAdvancedIfAging && AdvancedFiltersExpander != null)
                    {
                        AdvancedFiltersExpander.IsExpanded = true;
                    }
                }

                if (SearchTypeComboBox?.Items.Count > 0)
                {
                    SelectComboBoxItemByText(SearchTypeComboBox, _listFilterViewModel.SearchType);
                }
            }
            finally
            {
                _isUpdatingFilters = false;
            }

            UpdateQuickSearchPlaceholder();
        }

        private void SyncViewModelFromSidebarControls()
        {
            _listFilterViewModel.SearchText = QuickSearchBox?.Text ?? string.Empty;
            _listFilterViewModel.IncludeFullText = FullTextSearchCheckBox?.IsChecked == true;
            _listFilterViewModel.StatusFilter = GetComboBoxSelectedText(StatusFilterComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.CategoryFilter = GetComboBoxSelectedText(CategoryFilterComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.PriorityFilter = GetComboBoxSelectedText(PriorityFilterComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.ResponsibleEmployeeFilter = GetComboBoxSelectedText(ResponsibleEmployeeFilterComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.YearFilter = GetComboBoxSelectedText(YearComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.MonthFilter = GetComboBoxSelectedText(MonthComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.AgingFilter = GetComboBoxSelectedText(AgingFilterComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.SearchType = GetComboBoxSelectedText(SearchTypeComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.SortBy = GetComboBoxSelectedText(SortComboBox) ?? CaseListFilterViewModel.DefaultSortOption;
            _listFilterViewModel.IsMonthlyGroupingEnabled = MonthlyGroupingCheckBox?.IsChecked == true;
        }

        private static void SelectComboBoxItemByText(System.Windows.Controls.ComboBox comboBox, string targetText)
        {
            foreach (var item in comboBox.Items)
            {
                string? text = item is ComboBoxItem cbi ? cbi.Content?.ToString() : item?.ToString();
                if (string.Equals(text?.Trim(), targetText.Trim(), StringComparison.Ordinal))
                {
                    comboBox.SelectedItem = item;
                    return;
                }
            }

            if (comboBox.Items.Count > 0)
            {
                comboBox.SelectedIndex = 0;
            }
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (_initialDataLoaded)
            {
                return;
            }

            _initialDataLoaded = true;
            try
            {
                await LoadInitialDataAsync();

                if (_pendingInitialSearchResults != null)
                {
                    var initialResults = _pendingInitialSearchResults;
                    var initialSelectedCaseId = _pendingInitialSelectedCaseId;
                    _pendingInitialSearchResults = null;
                    _pendingInitialSelectedCaseId = null;

                    SyncViewModelFromSidebarControls();
                    _listFilterViewModel.AdvancedSearchResults = CaseListFilterViewModel.SortCaseList(initialResults, _listFilterViewModel.SortBy);
                    UpdateCasesList();

                    if (initialSelectedCaseId.HasValue)
                    {
                        await SelectCaseAsync(initialSelectedCaseId.Value);
                    }
                }
                else if (_pendingInitialFilter != null)
                {
                    var initialFilter = _pendingInitialFilter;
                    _pendingInitialFilter = null;
                    ApplyPendingInitialFilter(initialFilter);
                }

                RefreshExternalBackupReminder();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في تحميل البيانات الأولية", ex.Message);
                SetStatus(StatusReady);
            }
        }

        private bool TryGetCurrentUserId(out int userId)
        {
            if (_editorViewModel.TryGetCurrentUserId(out userId))
            {
                return true;
            }

            WpfMessageBox.Show(
                "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                "خطأ في الجلسة",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return false;
        }

        private void SetCasesListSelectionSilently(object? item)
        {
            _suppressSelectionChanged = true;
            try
            {
                if (item is Case fullCase)
                {
                    CasesListBox.SelectedItem = CasesListBox.Items.OfType<CaseListItem>().FirstOrDefault(c => c.Id == fullCase.Id);
                }
                else
                {
                    CasesListBox.SelectedItem = item;
                }
            }
            finally
            {
                _suppressSelectionChanged = false;
            }
        }

        internal bool HasUnsavedChangesForRestore() => HasAnyUnsavedChanges();

        private bool HasAnyUnsavedChanges()
        {
            return (_editorViewModel.SelectedCase != null && _editorViewModel.HasUnsavedChanges) ||
                   (TechnicalDetailsPanel?.HasUnsavedChanges == true) ||
                   (CaseActionsPanel?.HasUnsavedChanges == true);
        }

        private async Task<bool> SaveAllPendingChangesAsync(bool refreshAfterSave)
        {
            if (_editorViewModel.SelectedCase != null && _editorViewModel.HasUnsavedChanges)
            {
                bool savedMain = await SaveChangesAsync(refreshAfterSave: refreshAfterSave);
                if (!savedMain)
                {
                    return false;
                }
            }

            if (TechnicalDetailsPanel?.HasUnsavedChanges == true)
            {
                bool savedTech = await TechnicalDetailsPanel.TrySavePendingChangesAsync();
                if (!savedTech)
                {
                    if (CaseDetailsTabControl != null && TechnicalDetailsTabItem != null)
                    {
                        CaseDetailsTabControl.SelectedItem = TechnicalDetailsTabItem;
                    }
                    return false;
                }
            }

            if (CaseActionsPanel?.HasUnsavedChanges == true)
            {
                _notificationService?.ShowWarning("توجد ملاحظات إجراء غير محفوظة", "يرجى حفظ أو إلغاء نموذج الإجراء داخل السجل الزمني أولاً.");
                return false;
            }

            return true;
        }

        private async Task<bool> ConfirmUnsavedChangesBeforeNavigationAsync()
        {
            if (!HasAnyUnsavedChanges())
            {
                return true;
            }

            var choice = ArabicConfirmDialog.ShowThreeChoice(
                this,
                "تغييرات غير محفوظة",
                "توجد تعديلات غير محفوظة على الشكوى الحالية.\nهل ترغب في حفظ التغييرات قبل الانتقال؟",
                primaryButtonText: "حفظ التغييرات",
                secondaryButtonText: "تجاهل والانتقال",
                cancelButtonText: "رجوع",
                tone: ArabicConfirmTone.Warning,
                isPrimaryDestructive: false,
                isSecondaryDestructive: true);

            if (choice == ArabicConfirmResult.Cancel)
            {
                SetCasesListSelectionSilently(_editorViewModel.SelectedCase);
                return false;
            }

            if (choice == ArabicConfirmResult.Secondary)
            {
                _editorViewModel.HasUnsavedChanges = false;
                TechnicalDetailsPanel?.DiscardUnsavedChanges();
                CaseActionsPanel?.DiscardUnsavedChanges();
                return true;
            }

            bool saved = await SaveAllPendingChangesAsync(refreshAfterSave: false);
            if (!saved)
            {
                SetCasesListSelectionSilently(_editorViewModel.SelectedCase);
                return false;
            }

            _editorViewModel.HasUnsavedChanges = false;
            return true;
        }

        private async Task SwitchToCaseAsync(int caseId)
        {
            if (_isRestoringDatabase)
            {
                return;
            }

            if (_editorViewModel.SelectedCase?.Id == caseId)
            {
                SetCasesListSelectionSilently(_editorViewModel.SelectedCase);
                return;
            }

            if (_isHandlingSelectionChange)
            {
                return;
            }

            _isHandlingSelectionChange = true;
            try
            {
                if (!await ConfirmUnsavedChangesBeforeNavigationAsync())
                {
                    return;
                }

                await SelectCaseAsync(caseId);
            }
            finally
            {
                _isHandlingSelectionChange = false;
            }
        }

        private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
        {
            if (Dispatcher.CheckAccess())
            {
                ApplyCurrentUserAndPermissions();
            }
            else
            {
                Dispatcher.InvokeAsync(ApplyCurrentUserAndPermissions);
            }
        }

        private bool IsCurrentUserAdmin()
        {
            return _currentUserSession?.IsAdmin ?? EmployeeRoles.IsAdmin(App.CurrentUser?.Role);
        }

        private bool EnsureAdminOrShowDenied()
        {
            if (IsCurrentUserAdmin())
            {
                return true;
            }

            WpfMessageBox.Show(
                CurrentUserSession.AdminOnlyErrorMessage,
                "صلاحيات غير كافية",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }

        private void ApplyCurrentUserAndPermissions()
        {
            var user = _currentUserSession?.CurrentUser ?? App.CurrentUser;
            var isAdmin = IsCurrentUserAdmin();

            if (CurrentUserNameLabel != null)
            {
                CurrentUserNameLabel.Text = user != null ? user.Name : "غير مسجل";
            }

            if (CurrentUserRoleBadgeTextBlock != null)
            {
                CurrentUserRoleBadgeTextBlock.Text = EmployeeRoles.GetArabicDisplayName(user?.Role);
            }

            if (CurrentUserRoleBadgeBorder != null)
            {
                var brushKey = isAdmin ? "AccentBrush" : "SecondaryBrush";
                if (TryFindResource(brushKey) is System.Windows.Media.Brush brush)
                {
                    CurrentUserRoleBadgeBorder.Background = brush;
                }
            }

            var adminVisibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
            foreach (var menuItem in new[]
            {
                ManageEmployeesMenuItem,
                ManageCategoriesMenuItem,
                ManageLookupsMenuItem,
                AuditLogMenuItem,
                RecycleBinMenuItem,
                ImportExcelMenuItem,
                BackupMenuItem,
                SettingsMenuItem
            })
            {
                if (menuItem != null)
                {
                    menuItem.Visibility = adminVisibility;
                    menuItem.IsEnabled = isAdmin;
                }
            }

            if (SettingsButton != null)
            {
                SettingsButton.Visibility = adminVisibility;
                SettingsButton.IsEnabled = isAdmin;
            }
        }

        public async Task<bool> EnsureUnsavedChangesResolvedForSwitchAsync()
        {
            if (!HasAnyUnsavedChanges())
            {
                return true;
            }

            var choice = ArabicConfirmDialog.ShowThreeChoice(
                this,
                "تغييرات غير محفوظة",
                "توجد تعديلات غير محفوظة على الشكوى الحالية.\nهل ترغب في حفظ التغييرات قبل تبديل المستخدم؟",
                primaryButtonText: "حفظ التغييرات",
                secondaryButtonText: "تجاهل والتبديل",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Warning,
                isPrimaryDestructive: false,
                isSecondaryDestructive: true);

            if (choice == ArabicConfirmResult.Cancel)
            {
                return false;
            }

            if (choice == ArabicConfirmResult.Secondary)
            {
                _editorViewModel.HasUnsavedChanges = false;
                TechnicalDetailsPanel?.DiscardUnsavedChanges();
                CaseActionsPanel?.DiscardUnsavedChanges();
                return true;
            }

            bool saved = await SaveAllPendingChangesAsync(refreshAfterSave: false);
            if (!saved)
            {
                WpfMessageBox.Show(
                    "تعذر حفظ التغييرات، لذلك تم إلغاء تبديل المستخدم.",
                    "لم يتم حفظ التغييرات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return false;
            }

            _editorViewModel.HasUnsavedChanges = false;
            return true;
        }

        public void PrepareForForceCloseWithoutShutdown()
        {
            _allowClose = true;
            _isSwitchingUser = true;
            _shutdownAfterClose = false;
            _isNavigatingToDashboard = false;
            _isClosingInProgress = false;
        }

        private bool IsWindowBusyForShortcuts()
        {
            return _loadingService.IsLoading || _isRestoringDatabase || _editorViewModel.IsSaving || _editorViewModel.IsDeleting;
        }

        private void SetupKeyboardShortcuts()
        {
            this.KeyDown += MainWindow_KeyDown;

            this.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.D && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                {
                    e.Handled = true;
                    if (IsWindowBusyForShortcuts())
                    {
                        return;
                    }

                    if (IsCurrentUserAdmin())
                    {
                        Diagnostic_Click(this, new RoutedEventArgs());
                    }
                    else
                    {
                        EnsureAdminOrShowDenied();
                    }
                    return;
                }

                if (e.Key == Key.M && Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift))
                {
                    e.Handled = true;
                    if (!IsWindowBusyForShortcuts())
                    {
                        MyWorkButton_Click(this, new RoutedEventArgs());
                    }
                    return;
                }

                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                {
                    e.Handled = true;
                    if (!IsWindowBusyForShortcuts())
                    {
                        QuickSearchBox.Focus();
                    }
                }
            };
        }

        private void MainWindow_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (IsWindowBusyForShortcuts())
            {
                e.Handled = true;
                return;
            }

            switch (e.Key)
            {
                case Key.N when Keyboard.Modifiers == ModifierKeys.Control:
                    AddButton_Click(sender, e);
                    e.Handled = true;
                    break;

                case Key.S when Keyboard.Modifiers == ModifierKeys.Control:
                    _ = SaveFromButtonOrShortcutAsync();
                    e.Handled = true;
                    break;

                case Key.Delete when Keyboard.Modifiers == ModifierKeys.Control:
                    if (!IsTextInputFocused() && !_editorViewModel.IsDeleting)
                    {
                        DeleteButton_Click(sender, e);
                        e.Handled = true;
                    }
                    break;

                case Key.F5:
                    RefreshData();
                    e.Handled = true;
                    break;

                case Key.Up when Keyboard.Modifiers == ModifierKeys.Control:
                    _ = NavigateToPreviousCaseAsync();
                    e.Handled = true;
                    break;

                case Key.Down when Keyboard.Modifiers == ModifierKeys.Control:
                    _ = NavigateToNextCaseAsync();
                    e.Handled = true;
                    break;

                case Key.Escape:
                    _ = ClearSelectionAsync();
                    e.Handled = true;
                    break;

                case Key.V when Keyboard.Modifiers == ModifierKeys.Control:
                    if (!IsTextInputFocused() && _editorViewModel.SelectedCase != null)
                    {
                        if (TryHandleClipboardPasteShortcut())
                        {
                            e.Handled = true;
                        }
                    }
                    break;
            }
        }

        private static bool IsTextInputFocused()
        {
            if (Keyboard.FocusedElement is not DependencyObject focused)
            {
                return false;
            }

            return focused is System.Windows.Controls.Primitives.TextBoxBase
                || focused is PasswordBox
                || focused is System.Windows.Controls.ComboBox
                || focused is DatePicker
                || FindParent<System.Windows.Controls.Primitives.TextBoxBase>(focused) != null
                || FindParent<PasswordBox>(focused) != null
                || FindParent<System.Windows.Controls.ComboBox>(focused) != null
                || FindParent<DatePicker>(focused) != null;
        }

        private void MarkUnsavedChanges()
        {
            if (!_isRestoringDatabase)
            {
                _editorViewModel.MarkUnsavedChanges();
            }
        }

        private async Task SaveFromButtonOrShortcutAsync()
        {
            try
            {
                if (_editorViewModel.SelectedCase != null &&
                    !_editorViewModel.HasUnsavedChanges &&
                    TechnicalDetailsPanel?.HasUnsavedChanges == true)
                {
                    await SaveAllPendingChangesAsync(refreshAfterSave: true);
                    return;
                }

                bool savedMain = await SaveChangesAsync(refreshAfterSave: true);
                if (savedMain && TechnicalDetailsPanel?.HasUnsavedChanges == true)
                {
                    bool savedTech = await TechnicalDetailsPanel.TrySavePendingChangesAsync();
                    if (!savedTech && CaseDetailsTabControl != null && TechnicalDetailsTabItem != null)
                    {
                        CaseDetailsTabControl.SelectedItem = TechnicalDetailsTabItem;
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowError("خطأ في حفظ التغييرات", ex.Message);
            }
        }

        private async Task NavigateToPreviousCaseAsync()
        {
            try
            {
                var displayed = GetCurrentlyDisplayedCaseItems();
                if (displayed.Count == 0)
                {
                    return;
                }

                int currentId = _editorViewModel.SelectedCase?.Id ?? -1;
                int idx = displayed.FindIndex(c => c.Id == currentId);
                if (idx > 0)
                {
                    await SwitchToCaseAsync(displayed[idx - 1].Id);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في التنقل بين الشكاوى", ex.Message);
            }
        }

        private async Task NavigateToNextCaseAsync()
        {
            try
            {
                var displayed = GetCurrentlyDisplayedCaseItems();
                if (displayed.Count == 0)
                {
                    return;
                }

                int currentId = _editorViewModel.SelectedCase?.Id ?? -1;
                int idx = displayed.FindIndex(c => c.Id == currentId);
                if (idx >= 0 && idx < displayed.Count - 1)
                {
                    await SwitchToCaseAsync(displayed[idx + 1].Id);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في التنقل بين الشكاوى", ex.Message);
            }
        }

        private async Task ClearSelectionAsync()
        {
            try
            {
                if (!await ConfirmUnsavedChangesBeforeNavigationAsync())
                {
                    return;
                }

                Interlocked.Increment(ref _selectCaseVersion);
                _editorViewModel.ClearSelection();
                SetCasesListSelectionSilently(null);
                ClearCaseDisplay();
                _notificationService.ShowInfo("تم مسح التحديد");
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في مسح التحديد", ex.Message);
            }
        }

        private void Timer_Tick(object? sender, EventArgs e)
        {
            TimeLabel.Text = DateDisplayFormatter.FormatDateTimeWithSeconds(DateTime.Now);
        }

        private void SetStatus(string statusText)
        {
            if (StatusLabel == null)
            {
                return;
            }

            if (Dispatcher.CheckAccess())
            {
                StatusLabel.Text = statusText;
            }
            else
            {
                Dispatcher.Invoke(() =>
                {
                    if (StatusLabel != null)
                    {
                        StatusLabel.Text = statusText;
                    }
                });
            }
        }

        private void UpdateCasesCount(int count)
        {
            if (CasesCountLabel == null)
            {
                return;
            }

            var countText = $"الشكاوى: {count}";
            if (Dispatcher.CheckAccess())
            {
                CasesCountLabel.Text = countText;
            }
            else
            {
                Dispatcher.Invoke(() =>
                {
                    if (CasesCountLabel != null)
                    {
                        CasesCountLabel.Text = countText;
                    }
                });
            }
        }

        private async Task LoadInitialDataAsync(string completionStatus = StatusReady)
        {
            SetStatus(StatusLoading);
            using var _ = BusyScope.Enter(RefreshButton);
            try
            {
                _listFilterViewModel.AdvancedSearchResults = null;
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    await LoadCategoriesAsync();
                    await LoadLookupsAsync();
                    await LoadStatusOptionsAsync();
                    await LoadPriorityOptionsAsync();
                    await LoadYearsAsync();
                    await LoadMonthsAsync();
                    await LoadSortOptionsAsync();
                    await LoadSearchTypeOptionsAsync();
                    await LoadEmployeesAsync();
                    await LoadAllCasesAsync();
                    await LoadPendingCorrespondencesCountAsync();

                    if (!_yearlySearchPlaceholderInitialized)
                    {
                        _yearlySearchPlaceholderInitialized = true;
                        YearlyNumberSearchBox.Text = YearlySearchPlaceholder;
                        YearlyNumberSearchBox.Foreground = System.Windows.Media.Brushes.Gray;

                        YearlyNumberSearchBox.GotFocus += (_, _) =>
                        {
                            if (YearlyNumberSearchBox.Text == YearlySearchPlaceholder)
                            {
                                YearlyNumberSearchBox.Text = string.Empty;
                                YearlyNumberSearchBox.Foreground = System.Windows.Media.Brushes.Black;
                            }
                        };

                        YearlyNumberSearchBox.LostFocus += (_, _) =>
                        {
                            if (string.IsNullOrWhiteSpace(YearlyNumberSearchBox.Text))
                            {
                                YearlyNumberSearchBox.Text = YearlySearchPlaceholder;
                                YearlyNumberSearchBox.Foreground = System.Windows.Media.Brushes.Gray;
                            }
                        };
                    }
                }, "جاري تحميل البيانات...");

                SetStatus(completionStatus);
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() =>
                    _notificationService.ShowError("خطأ في تحميل البيانات الأولية", ex.Message));
                SetStatus(StatusReady);
            }
        }

        public async Task PrepareForDatabaseRestoreAsync()
        {
            _isRestoringDatabase = true;

            await _caseDataLoadLock.WaitAsync();
            _caseDataLoadLock.Release();

            await Dispatcher.InvokeAsync(() =>
            {
                _quickSearchDebounceTimer.Stop();
                TechnicalDetailsPanel?.DiscardUnsavedChanges();
                CaseActionsPanel?.DiscardUnsavedChanges();
                _editorViewModel.ClearSelection();
                _listFilterViewModel.ResetForDatabaseRestore();

                CasesListBox.SelectionChanged -= CasesListBox_SelectionChanged;
                CasesListBox.SelectedItem = null;
                CasesListBox.ItemsSource = null;
                CasesListBox.SelectionChanged += CasesListBox_SelectionChanged;

                ClearCaseDisplay();
                ClearCaseChildGrids();
                UpdateQuickFilterChipCounts();
                UpdateCasesCount(0);
                SetStatus(StatusLoading);
            });
        }

        public void CancelDatabaseRestore()
        {
            _isRestoringDatabase = false;
            SetStatus(StatusReady);
        }

        public async Task ReloadAfterDatabaseRestoreAsync()
        {
            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _quickSearchDebounceTimer.Stop();
                    _editorViewModel.ClearSelection();
                    _listFilterViewModel.ResetForDatabaseRestore();

                    _isUpdatingFilters = true;
                    try
                    {
                        QuickSearchBox.Text = string.Empty;
                    }
                    finally
                    {
                        _isUpdatingFilters = false;
                    }

                    ClearCaseDisplay();
                    ClearCaseChildGrids();
                    UpdateQuickFilterChipCounts();
                    UpdateSearchResultsSummary(0);
                    UpdateCasesCount(0);
                    SetStatus(StatusLoading);
                });

                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    await LoadCategoriesAsync();
                    await LoadLookupsAsync();
                    await LoadStatusOptionsAsync();
                    await LoadPriorityOptionsAsync();
                    await LoadYearsAsync();
                    await LoadMonthsAsync();
                    await LoadSortOptionsAsync();
                    await LoadSearchTypeOptionsAsync();
                    await LoadEmployeesAsync();
                    await LoadAllCasesAsync();
                    await LoadPendingCorrespondencesCountAsync();
                }, "جاري تحديث البيانات بعد الاستعادة...");

                _isRestoringDatabase = false;
                await Dispatcher.InvokeAsync(() =>
                {
                    UpdateQuickFilterChipCounts();
                    UpdateCasesList();
                    UpdateFilterIndicators();
                });
            }
            finally
            {
                _isRestoringDatabase = false;
                SetStatus(StatusReady);
            }
        }

        private async Task LoadCategoriesAsync()
        {
            try
            {
                var snapshot = await _listFilterViewModel.LoadCategoriesAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        var selectedCase = _editorViewModel.SelectedCase;
                        var previousCategorySelectionId = (CategoryComboBox.SelectedItem as CategoryPickerOption)?.Id
                            ?? selectedCase?.CategoryId;
                        var previousFilterSelection = CategoryFilterComboBox.SelectedItem as string;

                        var categoryOptions = selectedCase != null
                            ? CategoryPickerOption.BuildOptions(snapshot.ActiveCategories, selectedCase.CategoryId, selectedCase.Category, snapshot.AllCategories)
                            : CategoryPickerOption.BuildOptions(snapshot.ActiveCategories);

                        CategoryComboBox.DisplayMemberPath = "DisplayName";
                        CategoryComboBox.SelectedValuePath = "Id";
                        CategoryComboBox.ItemsSource = categoryOptions;
                        if (previousCategorySelectionId.HasValue && categoryOptions.Any(o => o.Id == previousCategorySelectionId.Value))
                        {
                            CategoryComboBox.SelectedValue = previousCategorySelectionId.Value;
                        }

                        _isUpdatingFilters = true;
                        try
                        {
                            CategoryFilterComboBox.ItemsSource = snapshot.CategoryFilterOptions;
                            if (!string.IsNullOrWhiteSpace(previousFilterSelection) && snapshot.CategoryFilterOptions.Contains(previousFilterSelection))
                            {
                                CategoryFilterComboBox.SelectedItem = previousFilterSelection;
                            }
                            else
                            {
                                CategoryFilterComboBox.SelectedIndex = 0;
                            }
                        }
                        finally
                        {
                            _isUpdatingFilters = false;
                        }
                    }
                    catch (Exception ex)
                    {
                        _notificationService.ShowError("خطأ في تحميل التصنيفات", ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() => _notificationService.ShowDatabaseError("تحميل التصنيفات", ex));
            }
        }

        public async Task RefreshCategoriesAfterManagementAsync()
        {
            await LoadCategoriesAsync();
            if (_editorViewModel.SelectedCase != null)
            {
                var updatedCase = await _editorViewModel.GetFreshCaseByIdAsync(_editorViewModel.SelectedCase.Id);
                if (updatedCase != null)
                {
                    _listFilterViewModel.ReplaceOrInsertCaseItem(updatedCase);
                    _editorViewModel.SelectedCase.Category = updatedCase.Category;
                }
            }

            await Dispatcher.InvokeAsync(UpdateCasesList);
        }

        private async Task LoadLookupsAsync()
        {
            if (_lookupManagementService == null)
            {
                return;
            }

            try
            {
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
                    bool prevLoading = _editorViewModel.IsLoadingCase;
                    _editorViewModel.IsLoadingCase = true;
                    try
                    {
                        var selectedCase = _editorViewModel.SelectedCase;
                        int? currentSubType = (SubscriberTypeComboBox?.SelectedItem as SubscriberTypePickerOption)?.Value
                            ?? selectedCase?.SubscriberType;
                        int? currentActivityId = (BusinessActivityComboBox?.SelectedItem as LookupPickerOption)?.Id
                            ?? selectedCase?.BusinessActivityId;
                        int? currentMeterCodeId = (MeterCodeComboBox?.SelectedItem as LookupPickerOption)?.Id
                            ?? selectedCase?.MeterCodeId;

                        BindBusinessActivityPicker(currentSubType, currentActivityId, selectedCase?.BusinessActivity?.Name);
                        BindMeterCodePicker(currentMeterCodeId, selectedCase?.MeterCode?.Name);
                        UpdateBusinessActivityControlState(clearIfNotCommercial: false);
                    }
                    finally
                    {
                        _editorViewModel.IsLoadingCase = prevLoading;
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"MainWindow.LoadLookupsAsync error: {ex.Message}");
            }
        }

        public Task RefreshEmployeesAsync() => LoadEmployeesAsync();

        public async Task RefreshLookupsAsync()
        {
            await LoadLookupsAsync();
            if (TechnicalDetailsPanel != null)
            {
                await TechnicalDetailsPanel.RefreshLookupsAsync();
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
            bool hasSavedCase = _editorViewModel.HasSavedCase;

            if (BusinessActivityFieldLabel != null)
            {
                BusinessActivityFieldLabel.Content = isCommercial ? "النشاط التجاري: *" : "النشاط التجاري:";
            }

            if (!isCommercial)
            {
                if (clearIfNotCommercial && BusinessActivityComboBox.ItemsSource is IEnumerable<LookupPickerOption> currentOptions)
                {
                    var unspecified = currentOptions.FirstOrDefault(o => o.Id == null);
                    if (unspecified != null)
                    {
                        BusinessActivityComboBox.SelectedItem = unspecified;
                    }
                    else
                    {
                        BusinessActivityComboBox.SelectedItem = null;
                    }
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
                BusinessActivityComboBox.IsEnabled = hasSavedCase;
                var selectedActivityId = (BusinessActivityComboBox.SelectedItem as LookupPickerOption)?.Id;
                if (BusinessActivityEmptyHintText != null)
                {
                    BusinessActivityEmptyHintText.Visibility =
                        hasSavedCase && _activeBusinessActivities.Count == 0 && !selectedActivityId.HasValue
                            ? Visibility.Visible
                            : Visibility.Collapsed;
                }
            }
        }

        private void SubscriberTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isUiReady || _editorViewModel.IsLoadingCase)
            {
                return;
            }

            bool prevLoading = _editorViewModel.IsLoadingCase;
            _editorViewModel.IsLoadingCase = true;
            try
            {
                ValidationHelper.ClearValidationError(SubscriberTypeComboBox);
                UpdateBusinessActivityControlState(clearIfNotCommercial: true);
            }
            finally
            {
                _editorViewModel.IsLoadingCase = prevLoading;
            }

            MarkUnsavedChanges();
        }

        private void BusinessActivityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isUiReady || _editorViewModel.IsLoadingCase)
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

            MarkUnsavedChanges();
        }

        private void MeterCodeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isUiReady || _editorViewModel.IsLoadingCase)
            {
                return;
            }

            MarkUnsavedChanges();
        }

        public async Task RefreshAfterRecycleBinChangesAsync()
        {
            await RefreshCasesPreservingFiltersAsync(StatusReady);
            await LoadPendingCorrespondencesCountAsync();
            if (_editorViewModel.SelectedCase != null)
            {
                var stillActive = await _editorViewModel.GetFreshCaseByIdAsync(_editorViewModel.SelectedCase.Id);
                if (stillActive == null)
                {
                    Interlocked.Increment(ref _selectCaseVersion);
                    _editorViewModel.ClearSelection();
                    SetCasesListSelectionSilently(null);
                    ClearCaseDisplay();
                }
                else
                {
                    await RefreshCaseDataAsync();
                }
            }
        }

        private async Task LoadStatusOptionsAsync()
        {
            try
            {
                var statusList = (await _listFilterViewModel.LoadStatusOptionsAsync()).ToList();

                await Dispatcher.InvokeAsync(() =>
                {
                    StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                    try
                    {
                        StatusComboBox.ItemsSource = statusList;
                    }
                    finally
                    {
                        StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged;
                    }

                    var filterStatuses = new List<string> { CaseFilterHelper.AllSentinel };
                    filterStatuses.AddRange(statusList);

                    _isUpdatingFilters = true;
                    try
                    {
                        StatusFilterComboBox.ItemsSource = filterStatuses;
                        StatusFilterComboBox.SelectedIndex = 0;
                    }
                    finally
                    {
                        _isUpdatingFilters = false;
                    }
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                    try
                    {
                        StatusComboBox.ItemsSource = new[]
                        {
                            CaseStatuses.New,
                            CaseStatuses.InProgress,
                            CaseStatuses.Solved,
                            CaseStatuses.Closed
                        };
                    }
                    finally
                    {
                        StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged;
                    }

                    _notificationService.ShowWarning(
                        "تم استخدام قائمة حالات الشكوى الافتراضية",
                        ex.Message,
                        "سيتم استخدام القائمة الافتراضية حتى يتم حل مشكلة الاتصال بقاعدة البيانات");
                });
            }
        }

        private void StatusComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_editorViewModel.IsLoadingCase || _editorViewModel.SelectedCase == null)
            {
                return;
            }

            ValidationHelper.ValidateRequiredComboBox(StatusComboBox, "حالة الشكوى");
            MarkUnsavedChanges();
        }

        private async Task LoadPriorityOptionsAsync()
        {
            await Dispatcher.InvokeAsync(() =>
            {
                PriorityComboBox.SelectionChanged -= PriorityComboBox_SelectionChanged;
                try
                {
                    PriorityComboBox.ItemsSource = CasePriorities.All.ToList();
                }
                finally
                {
                    PriorityComboBox.SelectionChanged += PriorityComboBox_SelectionChanged;
                }

                var filterPriorities = new List<string> { CaseFilterHelper.AllSentinel };
                filterPriorities.AddRange(CasePriorities.All);

                _isUpdatingFilters = true;
                try
                {
                    PriorityFilterComboBox.ItemsSource = filterPriorities;
                    PriorityFilterComboBox.SelectedIndex = 0;
                }
                finally
                {
                    _isUpdatingFilters = false;
                }
            });
        }

        private void PriorityComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_editorViewModel.IsLoadingCase || _editorViewModel.SelectedCase == null)
            {
                return;
            }

            ValidationHelper.ValidateRequiredComboBox(PriorityComboBox, "الأولوية");
            MarkUnsavedChanges();
        }

        private async Task LoadYearsAsync()
        {
            try
            {
                var years = await _listFilterViewModel.LoadYearsAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    _isUpdatingFilters = true;
                    try
                    {
                        YearComboBox.Items.Clear();
                        YearComboBox.Items.Add(CaseFilterHelper.AllSentinel);
                        foreach (var year in years)
                        {
                            YearComboBox.Items.Add(year);
                        }
                        YearComboBox.SelectedIndex = 0;
                    }
                    finally
                    {
                        _isUpdatingFilters = false;
                    }
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() => _notificationService.ShowDatabaseError("تحميل السنوات", ex));
            }
        }

        private async Task LoadMonthsAsync()
        {
            await Dispatcher.InvokeAsync(() =>
            {
                if (MonthComboBox == null)
                {
                    return;
                }

                _isUpdatingFilters = true;
                try
                {
                    MonthComboBox.ItemsSource = CaseNumberHelper.GetMonthFilterOptions().ToList();
                    MonthComboBox.SelectedIndex = 0;
                }
                finally
                {
                    _isUpdatingFilters = false;
                }
            });
        }

        private async Task LoadSortOptionsAsync()
        {
            await Dispatcher.InvokeAsync(() =>
            {
                _isUpdatingFilters = true;
                try
                {
                    SortComboBox.Items.Clear();
                    foreach (var option in CaseListFilterViewModel.SortOptions)
                    {
                        SortComboBox.Items.Add(option);
                    }
                    SortComboBox.SelectedIndex = 0;
                }
                finally
                {
                    _isUpdatingFilters = false;
                }
            });
        }

        private async Task LoadSearchTypeOptionsAsync()
        {
            await Dispatcher.InvokeAsync(() =>
            {
                _isUpdatingFilters = true;
                try
                {
                    SearchTypeComboBox.ItemsSource = CaseListFilterViewModel.SearchTypeOptions.ToList();
                    SearchTypeComboBox.SelectedIndex = 0;

                    if (AgingFilterComboBox != null)
                    {
                        AgingFilterComboBox.ItemsSource = CaseAgingHelper.FilterOptions.ToList();
                        AgingFilterComboBox.SelectedIndex = 0;
                    }

                    UpdateQuickSearchPlaceholder();
                }
                finally
                {
                    _isUpdatingFilters = false;
                }
            });
        }

        private async Task LoadAllCasesAsync()
        {
            try
            {
                var items = await _listFilterViewModel.LoadCaseListItemsAsync();
                var sqlCounts = await _listFilterViewModel.LoadQuickFilterChipCountsAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    RefreshResponsibleEmployeeFilterOptions();
                    ApplyQuickFilterChipCounts(sqlCounts);
                    UpdateCasesList();
                    _notificationService.ShowSuccess("تم تحميل البيانات بنجاح", $"تم تحميل {items.Count} شكوى بنجاح");
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() => _notificationService.ShowDatabaseError("تحميل الشكاوى", ex));
            }
        }

        private async Task LoadEmployeesAsync()
        {
            try
            {
                var snapshot = await _listFilterViewModel.LoadEmployeesAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    CreatedByComboBox.ItemsSource = new List<Employee>(snapshot.AllEmployees);
                    ModifiedByComboBox.ItemsSource = new List<Employee>(snapshot.AllEmployees);
                    SolvedByComboBox.ItemsSource = new List<Employee>(snapshot.AllEmployees);

                    if (_editorViewModel.SelectedCase != null)
                    {
                        SetResponsibleEmployeePicker(
                            _editorViewModel.SelectedCase.ResponsibleEmployeeId,
                            _editorViewModel.SelectedCase.ResponsibleEmployee);
                    }
                    else
                    {
                        ResponsibleEmployeeComboBox.SelectionChanged -= ResponsibleEmployeeComboBox_SelectionChanged;
                        try
                        {
                            ResponsibleEmployeeComboBox.ItemsSource = EmployeePickerOption.BuildOptions(snapshot.ActiveEmployees);
                            ResponsibleEmployeeComboBox.SelectedItem = null;
                        }
                        finally
                        {
                            ResponsibleEmployeeComboBox.SelectionChanged += ResponsibleEmployeeComboBox_SelectionChanged;
                        }
                    }

                    RefreshResponsibleEmployeeFilterOptions();
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() => _notificationService.ShowDatabaseError("تحميل بيانات الموظفين", ex));
            }
        }

        private void RefreshResponsibleEmployeeFilterOptions()
        {
            if (ResponsibleEmployeeFilterComboBox == null)
            {
                return;
            }

            var previousSelection = GetComboBoxSelectedText(ResponsibleEmployeeFilterComboBox);
            var filterOptions = _listFilterViewModel.BuildResponsibleEmployeeFilterOptionsFromItems();

            _isUpdatingFilters = true;
            try
            {
                ResponsibleEmployeeFilterComboBox.ItemsSource = filterOptions;
                if (!string.IsNullOrWhiteSpace(previousSelection) && filterOptions.Contains(previousSelection))
                {
                    ResponsibleEmployeeFilterComboBox.SelectedItem = previousSelection;
                }
                else
                {
                    ResponsibleEmployeeFilterComboBox.SelectedIndex = 0;
                }
            }
            finally
            {
                _isUpdatingFilters = false;
            }
        }

        private void SetResponsibleEmployeePicker(int? responsibleEmployeeId, Employee? responsibleEmployee)
        {
            if (ResponsibleEmployeeComboBox == null)
            {
                return;
            }

            var options = EmployeePickerOption.BuildOptions(
                _listFilterViewModel.ActiveEmployees,
                responsibleEmployeeId,
                responsibleEmployee,
                _listFilterViewModel.AllEmployees);

            ResponsibleEmployeeComboBox.SelectionChanged -= ResponsibleEmployeeComboBox_SelectionChanged;
            try
            {
                ResponsibleEmployeeComboBox.ItemsSource = options;
                ResponsibleEmployeeComboBox.SelectedItem =
                    options.FirstOrDefault(o => o.Id == responsibleEmployeeId) ?? options[0];
            }
            finally
            {
                ResponsibleEmployeeComboBox.SelectionChanged += ResponsibleEmployeeComboBox_SelectionChanged;
            }
        }

        private void ResponsibleEmployeeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_editorViewModel.IsLoadingCase || _editorViewModel.SelectedCase == null)
            {
                return;
            }

            MarkUnsavedChanges();
        }

        private void ApplyCasesGrouping(ICollectionView? view)
        {
            if (view == null)
            {
                return;
            }

            using (view.DeferRefresh())
            {
                view.GroupDescriptions.Clear();
                if (_listFilterViewModel.IsMonthlyGroupingEnabled)
                {
                    view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Case.CreatedDate), MonthGroupConverter));
                }
            }
        }

        private void UpdateQuickFilterChipCounts()
        {
            var counts = _listFilterViewModel.ComputeQuickFilterChipCounts();
            ApplyQuickFilterChipCounts(counts);
        }

        private void ApplyQuickFilterChipCounts(QuickFilterChipCounts counts)
        {
            if (ChipActiveButton == null || ChipUrgentButton == null || ChipCurrentMonthButton == null || ChipAllButton == null)
            {
                return;
            }

            ChipActiveButton.Content = $"النشطة ({counts.ActiveCount})";
            ChipUrgentButton.Content = $"عاجلة ({counts.UrgentCount})";
            ChipCurrentMonthButton.Content = $"الشهر الحالي ({counts.CurrentMonthCount})";
            ChipAllButton.Content = $"الكل ({counts.TotalCount})";

            UpdateQuickFilterChipStyles();
        }

        private void UpdateQuickFilterChipStyles()
        {
            if (ChipActiveButton == null || ChipUrgentButton == null || ChipCurrentMonthButton == null || ChipAllButton == null)
            {
                return;
            }

            var normalStyle = TryFindResource("QuickFilterChipStyle") as Style;
            var activeStyle = TryFindResource("QuickFilterChipActiveStyle") as Style;
            if (normalStyle == null || activeStyle == null)
            {
                return;
            }

            var mode = _listFilterViewModel.ActiveQuickFilterChip;
            ChipActiveButton.Style = mode == QuickFilterChipMode.Active ? activeStyle : normalStyle;
            ChipUrgentButton.Style = mode == QuickFilterChipMode.Urgent ? activeStyle : normalStyle;
            ChipCurrentMonthButton.Style = mode == QuickFilterChipMode.CurrentMonth ? activeStyle : normalStyle;
            ChipAllButton.Style = mode == QuickFilterChipMode.All ? activeStyle : normalStyle;
        }

        private void UpdateCasesList()
        {
            if (CasesListBox == null)
            {
                return;
            }

            SyncViewModelFromSidebarControls();
            int? targetSelectedId = _editorViewModel.SelectedCase?.Id
                ?? (CasesListBox.SelectedItem is CaseListItem selected ? selected.Id : null);
            var orderedSource = _listFilterViewModel.GetOrderedSourceCaseItems();

            _suppressSelectionChanged = true;
            try
            {
                CasesListBox.ItemsSource = null;
                CasesListBox.ItemsSource = orderedSource;

                ICollectionView? view = CollectionViewSource.GetDefaultView(CasesListBox.ItemsSource);
                if (_listFilterViewModel.AdvancedSearchCaseItems != null)
                {
                    ApplyCasesGrouping(view);
                    UpdateSearchResultsSummary(CasesListBox.Items.Count);
                    UpdateCasesEmptyState(CasesListBox.Items.Count);
                    UpdateFilterIndicators();
                }
                else
                {
                    ApplyCurrentFilters();
                }

                UpdateCasesCount(CasesListBox.Items.Count);

                if (targetSelectedId.HasValue)
                {
                    CasesListBox.SelectedItem = CasesListBox.Items.OfType<CaseListItem>().FirstOrDefault(c => c.Id == targetSelectedId.Value);
                }
                else
                {
                    CasesListBox.SelectedItem = null;
                }
            }
            finally
            {
                _suppressSelectionChanged = false;
            }
        }

        private void UpdateCasesEmptyState(int displayedCount)
        {
            if (CasesEmptyStatePanel == null)
            {
                return;
            }

            var emptyState = _listFilterViewModel.BuildEmptyState(displayedCount);
            if (!emptyState.IsVisible)
            {
                CasesEmptyStatePanel.Visibility = Visibility.Collapsed;
                return;
            }

            CasesEmptyStateTitleTextBlock.Text = emptyState.Title;
            CasesEmptyStateHintTextBlock.Text = emptyState.Hint;
            CasesEmptyStatePanel.Visibility = Visibility.Visible;
        }

        private async Task SelectCaseAsync(int caseId)
        {
            if (_isRestoringDatabase)
            {
                return;
            }

            int selectionVersion = Interlocked.Increment(ref _selectCaseVersion);

            try
            {
                if (CategoryComboBox.ItemsSource == null)
                {
                    await LoadCategoriesAsync();
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion) return;
                }

                if (StatusComboBox.ItemsSource == null)
                {
                    await LoadStatusOptionsAsync();
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion) return;
                }

                if (PriorityComboBox.ItemsSource == null)
                {
                    await LoadPriorityOptionsAsync();
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion) return;
                }

                if (CreatedByComboBox.ItemsSource == null || ResponsibleEmployeeComboBox.ItemsSource == null)
                {
                    await LoadEmployeesAsync();
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion) return;
                }

                Case? freshCase;
                await _caseDataLoadLock.WaitAsync();
                try
                {
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion) return;
                    freshCase = await _editorViewModel.GetFreshCaseByIdAsync(caseId);
                }
                finally
                {
                    _caseDataLoadLock.Release();
                }

                if (_isRestoringDatabase || selectionVersion != _selectCaseVersion)
                {
                    return;
                }

                if (freshCase == null)
                {
                    _notificationService.ShowWarning("الشكوى المحددة لم تعد موجودة في قاعدة البيانات.");
                    await RefreshCasesPreservingFiltersAsync(StatusReady);
                    return;
                }

                _listFilterViewModel.ReplaceOrInsertCaseItem(freshCase);
                int indexInAll = _listFilterViewModel.AllCaseItems.FindIndex(c => c.Id == freshCase.Id);
                _editorViewModel.SetSelectedCase(freshCase, indexInAll);

                LoadCaseDetails(freshCase, reloadRelatedCollections: false);
                BindCaseChildGrids(freshCase);
                _ = LoadRelatedCasesOnlyAsync(freshCase, selectionVersion);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion) return;

                    var currentCase = _editorViewModel.SelectedCase;
                    if (currentCase == null || currentCase.Id != caseId) return;

                    _editorViewModel.IsLoadingCase = true;
                    try
                    {
                        if (StatusComboBox.SelectedItem?.ToString() != currentCase.Status)
                        {
                            StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                            try { StatusComboBox.SelectedItem = currentCase.Status; }
                            finally { StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged; }
                        }

                        var normalizedPriority = CasePriorities.Normalize(currentCase.Priority);
                        if (PriorityComboBox.SelectedItem?.ToString() != normalizedPriority)
                        {
                            PriorityComboBox.SelectionChanged -= PriorityComboBox_SelectionChanged;
                            try { PriorityComboBox.SelectedItem = normalizedPriority; }
                            finally { PriorityComboBox.SelectionChanged += PriorityComboBox_SelectionChanged; }
                        }

                        var selectedResponsibleId = (ResponsibleEmployeeComboBox.SelectedItem as EmployeePickerOption)?.Id;
                        if (selectedResponsibleId != currentCase.ResponsibleEmployeeId)
                        {
                            SetResponsibleEmployeePicker(currentCase.ResponsibleEmployeeId, currentCase.ResponsibleEmployee);
                        }
                    }
                    finally
                    {
                        _editorViewModel.IsLoadingCase = false;
                    }

                    var listMatch = CasesListBox.Items.OfType<CaseListItem>().FirstOrDefault(c => c.Id == currentCase.Id);
                    SetCasesListSelectionSilently(listMatch);
                });
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في تحميل بيانات الشكوى", ex.Message);
            }
        }

        private void LoadCaseDetails(Case caseItem, bool reloadRelatedCollections = true)
        {
            _editorViewModel.IsLoadingCase = true;
            try
            {
                ClearAllValidationErrors();

                CustomerNameTextBox.Text = caseItem.CustomerName;
                TitleTextBox.Text = caseItem.Title ?? string.Empty;
                SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, caseItem.SubscriberNumber);
                ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
                PhoneTextBox.Text = caseItem.Phone ?? string.Empty;
                AddressTextBox.Text = caseItem.Address ?? string.Empty;
                if (SubscriberTypeComboBox != null)
                {
                    SubscriberTypeComboBox.ItemsSource ??= SubscriberTypePickerOption.AllOptions;
                    SubscriberTypeComboBox.SelectedItem =
                        SubscriberTypePickerOption.AllOptions.FirstOrDefault(o => o.Value == caseItem.SubscriberType)
                        ?? SubscriberTypePickerOption.AllOptions[0];
                }
                BindBusinessActivityPicker(caseItem.SubscriberType, caseItem.BusinessActivityId, caseItem.BusinessActivity?.Name);
                if (MeterNumberTextBox != null)
                {
                    MeterNumberTextBox.Text = caseItem.MeterNumber ?? string.Empty;
                }
                BindMeterCodePicker(caseItem.MeterCodeId, caseItem.MeterCode?.Name);
                ProblemDescriptionTextBox.Text = caseItem.ProblemDescription ?? string.Empty;
                ActionsTakenTextBox.Text = caseItem.ActionsTaken ?? string.Empty;
                LastMeterReadingTextBox.Text = caseItem.LastMeterReading?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
                DebtAmountTextBox.Text = caseItem.DebtAmount?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

                LastReadingDatePicker.SelectedDate = caseItem.LastReadingDate;
                ReceivedDatePicker.SelectedDate = caseItem.ReceivedDate;

                var categoryOptions = CategoryPickerOption.BuildOptions(
                    _listFilterViewModel.ActiveCategories,
                    caseItem.CategoryId,
                    caseItem.Category,
                    _listFilterViewModel.AllCategories);
                CategoryComboBox.DisplayMemberPath = "DisplayName";
                CategoryComboBox.SelectedValuePath = "Id";
                CategoryComboBox.ItemsSource = categoryOptions;
                CategoryComboBox.SelectedValue = caseItem.CategoryId;

                if (StatusComboBox.ItemsSource is IEnumerable<string> statusItems)
                {
                    StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                    try
                    {
                        var statusList = statusItems.ToList();
                        if (!statusList.Contains(caseItem.Status))
                        {
                            statusList.Add(caseItem.Status);
                            StatusComboBox.ItemsSource = statusList;
                        }
                        StatusComboBox.SelectedItem = caseItem.Status;
                    }
                    finally
                    {
                        StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged;
                    }
                }

                if (PriorityComboBox.ItemsSource != null)
                {
                    PriorityComboBox.SelectionChanged -= PriorityComboBox_SelectionChanged;
                    try { PriorityComboBox.SelectedItem = CasePriorities.Normalize(caseItem.Priority); }
                    finally { PriorityComboBox.SelectionChanged += PriorityComboBox_SelectionChanged; }
                }

                if (CreatedByComboBox.ItemsSource != null) CreatedByComboBox.SelectedValue = caseItem.CreatedById;
                if (ModifiedByComboBox.ItemsSource != null) ModifiedByComboBox.SelectedValue = caseItem.ModifiedById;
                if (SolvedByComboBox.ItemsSource != null) SolvedByComboBox.SelectedValue = caseItem.SolvedById;

                SetResponsibleEmployeePicker(caseItem.ResponsibleEmployeeId, caseItem.ResponsibleEmployee);

                var displayCaseNumber = CaseNumberHelper.GetDisplayNumber(caseItem, string.Empty);
                if (HeaderCaseNumberButton != null)
                {
                    HeaderCaseNumberButton.Content = displayCaseNumber;
                    HeaderCaseNumberButton.Visibility = string.IsNullOrWhiteSpace(displayCaseNumber)
                        ? Visibility.Collapsed
                        : Visibility.Visible;
                }
                if (CaseNumberTextBox != null) CaseNumberTextBox.Text = displayCaseNumber;

                CustomerNameLabel.Text = caseItem.CustomerName;
                SolvedByLabel.Text = caseItem.SolvedBy?.Name ?? string.Empty;
                UpdateHeaderSlaBadge(caseItem);

                if (reloadRelatedCollections)
                {
                    ClearCaseChildGrids();
                    _ = LoadCaseRelatedCollectionsAsync(caseItem.Id);
                }
                else if (RelatedCasesPanel != null)
                {
                    RelatedCasesPanel.Clear();
                    RelatedCasesPanel.Visibility = Visibility.Collapsed;
                }

                _ = CaseActionsPanel.LoadForCaseAsync(caseItem);
                _ = TechnicalDetailsPanel.LoadForCaseAsync(caseItem);

                _editorViewModel.HasUnsavedChanges = false;
                UpdateCaseActionControlsState();
            }
            finally
            {
                _editorViewModel.IsLoadingCase = false;
            }
        }

        private void UpdateCaseActionControlsState()
        {
            var state = _editorViewModel.ComputeActionControlState(
                SubscriberNumberTextBox?.Text,
                hasAttachmentSelection: AttachmentsPanel?.SelectedAttachment != null,
                hasCorrespondenceSelection: CorrespondencesPanel?.SelectedCorrespondence != null,
                hasAuditSelection: AuditLogPanel?.SelectedAuditLog != null);

            bool hasSavedCase = state.HasSavedCase;
            if (CustomerNameTextBox != null) CustomerNameTextBox.IsEnabled = hasSavedCase;
            if (TitleTextBox != null) TitleTextBox.IsEnabled = hasSavedCase;
            if (SubscriberNumberTextBox != null) SubscriberNumberTextBox.IsEnabled = hasSavedCase;
            if (ViewSubscriberProfileButton != null)
            {
                ViewSubscriberProfileButton.IsEnabled = state.HasSubscriberNumber;
                ViewSubscriberProfileButton.ToolTip = state.ViewSubscriberProfileToolTip;
            }
            if (PhoneTextBox != null) PhoneTextBox.IsEnabled = hasSavedCase;
            if (AddressTextBox != null) AddressTextBox.IsEnabled = hasSavedCase;
            if (SubscriberTypeComboBox != null) SubscriberTypeComboBox.IsEnabled = hasSavedCase;
            UpdateBusinessActivityControlState(clearIfNotCommercial: false);
            if (MeterNumberTextBox != null) MeterNumberTextBox.IsEnabled = hasSavedCase;
            if (MeterCodeComboBox != null) MeterCodeComboBox.IsEnabled = hasSavedCase;
            if (CategoryComboBox != null) CategoryComboBox.IsEnabled = hasSavedCase;
            if (StatusComboBox != null) StatusComboBox.IsEnabled = hasSavedCase;
            if (PriorityComboBox != null) PriorityComboBox.IsEnabled = hasSavedCase;
            if (ProblemDescriptionTextBox != null) ProblemDescriptionTextBox.IsEnabled = hasSavedCase;
            if (ActionsTakenTextBox != null) ActionsTakenTextBox.IsEnabled = hasSavedCase;
            if (LastMeterReadingTextBox != null) LastMeterReadingTextBox.IsEnabled = hasSavedCase;
            if (LastReadingDatePicker != null) LastReadingDatePicker.IsEnabled = hasSavedCase;
            if (DebtAmountTextBox != null) DebtAmountTextBox.IsEnabled = hasSavedCase;
            if (ReceivedDatePicker != null) ReceivedDatePicker.IsEnabled = hasSavedCase;
            if (ResponsibleEmployeeComboBox != null) ResponsibleEmployeeComboBox.IsEnabled = hasSavedCase;

            if (SaveButton != null)
            {
                SaveButton.IsEnabled = hasSavedCase;
                SaveButton.ToolTip = state.SaveButtonToolTip;
            }
            if (CopySummaryButton != null)
            {
                CopySummaryButton.IsEnabled = hasSavedCase;
                CopySummaryButton.ToolTip = hasSavedCase
                    ? "نسخ ملخص الشكوى المنسّق إلى الحافظة"
                    : "اختر شكوى من القائمة أولاً لنسخ ملخصها إلى الحافظة";
            }
            if (PrintButton != null)
            {
                PrintButton.IsEnabled = hasSavedCase;
                PrintButton.ToolTip = state.PrintButtonToolTip;
            }
            if (ExportSingleCasePdfButton != null)
            {
                ExportSingleCasePdfButton.IsEnabled = hasSavedCase;
                ExportSingleCasePdfButton.ToolTip = state.ExportPdfButtonToolTip;
            }
            if (ExportSingleCaseWordButton != null)
            {
                ExportSingleCaseWordButton.IsEnabled = hasSavedCase;
                ExportSingleCaseWordButton.ToolTip = hasSavedCase
                    ? "تصدير بطاقة الشكوى بصيغة Word (.docx) قابلة للتعديل"
                    : "اختر شكوى من القائمة أولاً لتصدير بطاقتها بصيغة Word";
            }
            if (GenerateWordLetterButton != null)
            {
                GenerateWordLetterButton.IsEnabled = hasSavedCase;
                GenerateWordLetterButton.ToolTip = hasSavedCase
                    ? "إنشاء خطاب Word من قالب قابل للتعديل مع خيار التسجيل التلقائي في المراسلات"
                    : "اختر شكوى من القائمة أولاً لإنشاء خطاب من قالب";
            }
            if (ExportCaseDossierButton != null)
            {
                ExportCaseDossierButton.IsEnabled = hasSavedCase;
                ExportCaseDossierButton.ToolTip = hasSavedCase
                    ? "تصدير ملف الشكوى الشامل بضغطة واحدة (بطاقة Word + المراسلات + المرفقات في ZIP)"
                    : "اختر شكوى من القائمة أولاً لتصدير ملفها الشامل";
            }
            if (PrintCaseMenuItem != null) PrintCaseMenuItem.IsEnabled = hasSavedCase;
            if (CopyCaseSummaryMenuItem != null) CopyCaseSummaryMenuItem.IsEnabled = hasSavedCase;
            if (ExportSingleCaseWordMenuItem != null) ExportSingleCaseWordMenuItem.IsEnabled = hasSavedCase;
            if (GenerateWordLetterMenuItem != null) GenerateWordLetterMenuItem.IsEnabled = hasSavedCase;
            if (ExportCaseDossierMenuItem != null) ExportCaseDossierMenuItem.IsEnabled = hasSavedCase;
            if (ExportSingleCasePdfMenuItem != null) ExportSingleCasePdfMenuItem.IsEnabled = hasSavedCase;
            if (DeleteCaseMenuItem != null) DeleteCaseMenuItem.IsEnabled = hasSavedCase;

            AttachmentsPanel?.ApplyActionState(state);
            CorrespondencesPanel?.ApplyActionState(state);
            AuditLogPanel?.ApplyActionState(state);
        }

        private void ClearAllValidationErrors()
        {
            ValidationHelper.ClearValidationError(CustomerNameTextBox);
            ValidationHelper.ClearValidationError(TitleTextBox);
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            ValidationHelper.ClearValidationError(PhoneTextBox);
            ValidationHelper.ClearValidationError(AddressTextBox);
            if (SubscriberTypeComboBox != null) ValidationHelper.ClearValidationError(SubscriberTypeComboBox);
            if (BusinessActivityComboBox != null) ValidationHelper.ClearValidationError(BusinessActivityComboBox);
            if (MeterNumberTextBox != null) ValidationHelper.ClearValidationError(MeterNumberTextBox);
            ValidationHelper.ClearValidationError(ProblemDescriptionTextBox);
            ValidationHelper.ClearValidationError(LastMeterReadingTextBox);
            ValidationHelper.ClearValidationError(DebtAmountTextBox);
            ValidationHelper.ClearValidationError(CategoryComboBox);
            ValidationHelper.ClearValidationError(StatusComboBox);
            ValidationHelper.ClearValidationError(PriorityComboBox);
            ValidationHelper.ClearValidationError(ReceivedDatePicker);
            ValidationHelper.ClearValidationError(LastReadingDatePicker);
            ValidationHelper.ClearValidationError(CreatedByComboBox);
        }

        private void ClearCaseChildGrids()
        {
            _attachmentsViewModel.Clear();
            _correspondencesViewModel.Clear();

            AttachmentsPanel?.ClearItems(
                _attachmentsViewModel.EmptyStateTitle,
                _attachmentsViewModel.EmptyStateHint);
            CorrespondencesPanel?.ClearItems(
                _correspondencesViewModel.CorrespondencesEmptyStateTitle,
                _correspondencesViewModel.CorrespondencesEmptyStateHint);
            AuditLogPanel?.ClearItems(
                _correspondencesViewModel.AuditLogEmptyStateTitle,
                _correspondencesViewModel.AuditLogEmptyStateHint);
            CaseActionsPanel?.ClearState(
                "اختر شكوى من القائمة لعرض السجل الزمني للإجراءات",
                "يمكنك إضافة ومتابعة الإجراءات الزمنية للشكوى المحددة.");
            TechnicalDetailsPanel?.ClearState(
                "اختر شكوى من القائمة لعرض بيانات العداد والنقل",
                "يمكنك تسجيل أعطال العداد وأخطاء القراءة للشكوى المحددة.");
        }

        private void UpdateHeaderSlaBadge(Case? caseItem)
        {
            if (HeaderSlaBadgeBorder == null || HeaderSlaBadgeTextBlock == null)
            {
                return;
            }

            var timeProvider = _serviceProvider.GetService<TimeProvider>();
            var eval = CaseSlaHelper.Evaluate(caseItem, timeProvider);
            if (eval.Status is not (CaseSlaStatus.Overdue or CaseSlaStatus.DueSoon or CaseSlaStatus.OnTrack))
            {
                HeaderSlaBadgeBorder.Visibility = Visibility.Collapsed;
                HeaderSlaBadgeTextBlock.Text = string.Empty;
                return;
            }

            var (bgKey, borderKey, fgKey) = eval.Status switch
            {
                CaseSlaStatus.Overdue => ("SlaOverdueBgBrush", "SlaOverdueBorderBrush", "SlaOverdueTextBrush"),
                CaseSlaStatus.DueSoon => ("SlaDueSoonBgBrush", "SlaDueSoonBorderBrush", "SlaDueSoonTextBrush"),
                _ => ("SlaOnTrackBgBrush", "SlaOnTrackBorderBrush", "SlaOnTrackTextBrush")
            };

            if (TryFindResource(bgKey) is System.Windows.Media.Brush bg) HeaderSlaBadgeBorder.Background = bg;
            if (TryFindResource(borderKey) is System.Windows.Media.Brush border) HeaderSlaBadgeBorder.BorderBrush = border;
            if (TryFindResource(fgKey) is System.Windows.Media.Brush fg) HeaderSlaBadgeTextBlock.Foreground = fg;

            HeaderSlaBadgeTextBlock.Text = eval.BadgeText;
            HeaderSlaBadgeBorder.ToolTip = eval.DetailText;
            HeaderSlaBadgeBorder.Visibility = Visibility.Visible;
        }

        private void BindCaseChildGrids(Case? caseData)
        {
            _attachmentsViewModel.LoadFromCase(caseData);
            _correspondencesViewModel.LoadFromCase(caseData);

            AttachmentsPanel?.BindAttachments(
                _attachmentsViewModel.Attachments,
                _attachmentsViewModel.EmptyStateTitle,
                _attachmentsViewModel.EmptyStateHint);
            CorrespondencesPanel?.BindCorrespondences(
                _correspondencesViewModel.Correspondences,
                _correspondencesViewModel.CorrespondencesEmptyStateTitle,
                _correspondencesViewModel.CorrespondencesEmptyStateHint);
            AuditLogPanel?.BindAuditLogs(
                _correspondencesViewModel.AuditLogs,
                _correspondencesViewModel.AuditLogEmptyStateTitle,
                _correspondencesViewModel.AuditLogEmptyStateHint);

            UpdateCaseActionControlsState();
        }

        private async Task LoadCaseRelatedCollectionsAsync(int caseId)
        {
            if (_isRestoringDatabase) return;

            await _caseDataLoadLock.WaitAsync();
            try
            {
                if (_isRestoringDatabase) return;
                var caseData = await _editorViewModel.GetFreshCaseByIdAsync(caseId);
                List<RelatedCaseItem> relatedCases = new();
                if (caseData != null)
                {
                    relatedCases = await _caseService.GetRelatedCasesAsync(
                        caseData.Id,
                        caseData.SubscriberNumber,
                        caseData.Phone);
                }

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isRestoringDatabase || _editorViewModel.SelectedCase?.Id != caseId) return;
                    BindCaseChildGrids(caseData);
                    if (RelatedCasesPanel != null)
                    {
                        RelatedCasesPanel.Visibility = caseData != null ? Visibility.Visible : Visibility.Collapsed;
                        RelatedCasesPanel.BindRelatedCases(relatedCases);
                    }
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() => _notificationService.ShowDatabaseError("تحميل بيانات الشكوى المرتبطة", ex));
            }
            finally
            {
                _caseDataLoadLock.Release();
            }
        }

        private async Task LoadRelatedCasesOnlyAsync(Case caseData, int expectedSelectionVersion)
        {
            if (_isRestoringDatabase || caseData.Id <= 0)
            {
                return;
            }

            try
            {
                var relatedCases = await _caseService.GetRelatedCasesAsync(
                    caseData.Id,
                    caseData.SubscriberNumber,
                    caseData.Phone);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isRestoringDatabase ||
                        expectedSelectionVersion != _selectCaseVersion ||
                        _editorViewModel.SelectedCase?.Id != caseData.Id)
                    {
                        return;
                    }

                    if (RelatedCasesPanel != null)
                    {
                        RelatedCasesPanel.Visibility = Visibility.Visible;
                        RelatedCasesPanel.BindRelatedCases(relatedCases);
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadRelatedCasesOnlyAsync error: {ex.Message}");
            }
        }

        private async Task RefreshCaseDataAsync()
        {
            if (_isRestoringDatabase) return;

            var selectedCaseId = _editorViewModel.SelectedCase?.Id;
            if (!selectedCaseId.HasValue) return;

            await _caseDataLoadLock.WaitAsync();
            try
            {
                if (_isRestoringDatabase) return;
                var updatedCase = await _editorViewModel.GetFreshCaseByIdAsync(selectedCaseId.Value);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isRestoringDatabase || _editorViewModel.SelectedCase?.Id != selectedCaseId.Value) return;

                    if (updatedCase != null)
                    {
                        _listFilterViewModel.ReplaceOrInsertCaseItem(updatedCase);
                        int idx = _listFilterViewModel.AllCaseItems.FindIndex(c => c.Id == updatedCase.Id);
                        _editorViewModel.SetSelectedCase(updatedCase, idx);
                        LoadCaseDetails(updatedCase, reloadRelatedCollections: false);
                        BindCaseChildGrids(updatedCase);
                        _ = LoadRelatedCasesOnlyAsync(updatedCase, _selectCaseVersion);
                        UpdateCasesList();
                    }
                    else
                    {
                        ClearCaseChildGrids();
                    }
                });
            }
            finally
            {
                _caseDataLoadLock.Release();
            }
        }

        private void ClearCaseDisplay()
        {
            _editorViewModel.IsLoadingCase = true;
            try
            {
                CustomerNameTextBox.Text = string.Empty;
                TitleTextBox.Text = string.Empty;
                SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, string.Empty);
                ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
                PhoneTextBox.Text = string.Empty;
                AddressTextBox.Text = string.Empty;
                if (SubscriberTypeComboBox != null)
                {
                    SubscriberTypeComboBox.ItemsSource ??= SubscriberTypePickerOption.AllOptions;
                    SubscriberTypeComboBox.SelectedItem = SubscriberTypePickerOption.AllOptions[0];
                }
                BindBusinessActivityPicker(null, null, null);
                if (MeterNumberTextBox != null) MeterNumberTextBox.Text = string.Empty;
                BindMeterCodePicker(null, null);
                ProblemDescriptionTextBox.Text = string.Empty;
                ActionsTakenTextBox.Text = string.Empty;
                LastMeterReadingTextBox.Text = string.Empty;
                DebtAmountTextBox.Text = string.Empty;

                LastReadingDatePicker.SelectedDate = null;
                ReceivedDatePicker.SelectedDate = null;
                CategoryComboBox.ItemsSource = CategoryPickerOption.BuildOptions(_listFilterViewModel.ActiveCategories);
                CategoryComboBox.SelectedItem = null;

                StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                try { StatusComboBox.SelectedItem = null; }
                finally { StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged; }

                PriorityComboBox.SelectionChanged -= PriorityComboBox_SelectionChanged;
                try { PriorityComboBox.SelectedItem = null; }
                finally { PriorityComboBox.SelectionChanged += PriorityComboBox_SelectionChanged; }

                CreatedByComboBox.SelectedItem = null;
                ModifiedByComboBox.SelectedItem = null;
                SolvedByComboBox.SelectedItem = null;

                ResponsibleEmployeeComboBox.SelectionChanged -= ResponsibleEmployeeComboBox_SelectionChanged;
                try
                {
                    ResponsibleEmployeeComboBox.ItemsSource = EmployeePickerOption.BuildOptions(_listFilterViewModel.ActiveEmployees);
                    ResponsibleEmployeeComboBox.SelectedItem = null;
                }
                finally
                {
                    ResponsibleEmployeeComboBox.SelectionChanged += ResponsibleEmployeeComboBox_SelectionChanged;
                }

                if (HeaderCaseNumberButton != null)
                {
                    HeaderCaseNumberButton.Content = string.Empty;
                    HeaderCaseNumberButton.Visibility = Visibility.Collapsed;
                }
                if (CaseNumberTextBox != null) CaseNumberTextBox.Text = string.Empty;
                if (FormValidationSummaryBanner != null) FormValidationSummaryBanner.Visibility = Visibility.Collapsed;

                CustomerNameLabel.Text = "اختر شكوى من القائمة";
                SolvedByLabel.Text = string.Empty;
                UpdateHeaderSlaBadge(null);

                ClearCaseChildGrids();
                if (RelatedCasesPanel != null)
                {
                    RelatedCasesPanel.Clear();
                    RelatedCasesPanel.Visibility = Visibility.Collapsed;
                }
                _editorViewModel.HasUnsavedChanges = false;
                UpdateCaseActionControlsState();
            }
            finally
            {
                _editorViewModel.IsLoadingCase = false;
            }
        }

        private async Task RefreshCasesPreservingFiltersAsync(
            string completionStatus = StatusReady,
            int? selectCaseId = null,
            bool clearAdvancedSearch = false)
        {
            if (_isRestoringDatabase) return;

            SetStatus(StatusLoading);
            using var _ = BusyScope.Enter(RefreshButton);
            try
            {
                int? targetSelectId = selectCaseId ?? _editorViewModel.SelectedCase?.Id;
                List<CaseListItem> freshItems = new();
                QuickFilterChipCounts? sqlCounts = null;

                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    await LoadCategoriesAsync();
                    await LoadLookupsAsync();
                    await LoadYearsAsync();
                    await LoadEmployeesAsync();
                    freshItems = await _caseService.GetCaseListItemsAsync(includeSummaryDetails: false);
                    sqlCounts = await _listFilterViewModel.LoadQuickFilterChipCountsAsync();
                    await LoadPendingCorrespondencesCountAsync();
                }, "جاري تحديث البيانات...");

                SyncViewModelFromSidebarControls();
                _listFilterViewModel.RefreshCaseItemsAfterReload(freshItems, selectCaseId, clearAdvancedSearch);

                RefreshResponsibleEmployeeFilterOptions();
                if (sqlCounts != null)
                {
                    ApplyQuickFilterChipCounts(sqlCounts);
                }
                else
                {
                    UpdateQuickFilterChipCounts();
                }
                UpdateCasesList();

                if (targetSelectId.HasValue && _listFilterViewModel.AllCaseItems.Any(c => c.Id == targetSelectId.Value))
                {
                    await SelectCaseAsync(targetSelectId.Value);
                }
                else if (_editorViewModel.SelectedCase != null && !_listFilterViewModel.AllCaseItems.Any(c => c.Id == _editorViewModel.SelectedCase.Id))
                {
                    _editorViewModel.ClearSelection();
                    ClearCaseDisplay();
                }

                SetStatus(completionStatus);
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowDatabaseError("تحديث البيانات", ex);
            }
        }

        private async void RefreshData()
        {
            try
            {
                if (!await ConfirmUnsavedChangesBeforeNavigationAsync())
                {
                    return;
                }

                await RefreshCasesPreservingFiltersAsync(StatusReady);
            }
            catch (Exception ex)
            {
                _notificationService?.ShowError("خطأ في تحديث البيانات", ex.Message);
            }
        }

        private CaseFormInput ReadFormInput(bool allowUnchangedLegacySubscriberNumber)
        {
            return new CaseFormInput(
                CustomerName: CustomerNameTextBox.Text,
                Title: TitleTextBox.Text,
                SubscriberNumber: SubscriberNumberTextBox.Text,
                AllowUnchangedLegacySubscriberNumber: allowUnchangedLegacySubscriberNumber,
                Phone: PhoneTextBox.Text,
                Address: AddressTextBox.Text,
                ProblemDescription: ProblemDescriptionTextBox.Text,
                ActionsTaken: ActionsTakenTextBox.Text,
                SelectedCategoryId: (CategoryComboBox.SelectedItem as CategoryPickerOption)?.Id,
                SelectedStatus: StatusComboBox.SelectedItem as string,
                SelectedPriority: PriorityComboBox.SelectedItem as string,
                SelectedResponsibleEmployeeId: (ResponsibleEmployeeComboBox.SelectedItem as EmployeePickerOption)?.Id,
                LastMeterReadingText: LastMeterReadingTextBox.Text,
                LastReadingDate: LastReadingDatePicker.SelectedDate,
                DebtAmountText: DebtAmountTextBox.Text,
                ReceivedDate: ReceivedDatePicker.SelectedDate,
                SelectedSubscriberType: (SubscriberTypeComboBox?.SelectedItem as SubscriberTypePickerOption)?.Value,
                SelectedBusinessActivityId: (BusinessActivityComboBox?.SelectedItem as LookupPickerOption)?.Id,
                MeterNumber: MeterNumberTextBox?.Text,
                SelectedMeterCodeId: (MeterCodeComboBox?.SelectedItem as LookupPickerOption)?.Id);
        }

        private System.Windows.Controls.Control? MapFieldKeyToControl(string fieldKey)
        {
            return fieldKey switch
            {
                CaseFormFieldKeys.CustomerName => CustomerNameTextBox,
                CaseFormFieldKeys.Title => TitleTextBox,
                CaseFormFieldKeys.SubscriberNumber => SubscriberNumberTextBox,
                CaseFormFieldKeys.Phone => PhoneTextBox,
                CaseFormFieldKeys.SubscriberType => SubscriberTypeComboBox,
                CaseFormFieldKeys.BusinessActivity => BusinessActivityComboBox,
                CaseFormFieldKeys.MeterNumber => MeterNumberTextBox,
                CaseFormFieldKeys.MeterCode => MeterCodeComboBox,
                CaseFormFieldKeys.ProblemDescription => ProblemDescriptionTextBox,
                CaseFormFieldKeys.Category => CategoryComboBox,
                CaseFormFieldKeys.Status => StatusComboBox,
                CaseFormFieldKeys.Priority => PriorityComboBox,
                CaseFormFieldKeys.LastMeterReading => LastMeterReadingTextBox,
                CaseFormFieldKeys.DebtAmount => DebtAmountTextBox,
                CaseFormFieldKeys.ReceivedDate => ReceivedDatePicker,
                CaseFormFieldKeys.LastReadingDate => LastReadingDatePicker,
                _ => null
            };
        }

        private void ApplyValidationResultToUi(CaseFormValidationResult result)
        {
            ClearAllValidationErrors();

            foreach (var (fieldKey, errorMessage) in result.FieldErrors)
            {
                var control = MapFieldKeyToControl(fieldKey);
                if (control != null)
                {
                    ValidationHelper.SetFieldError(control, errorMessage);
                }
            }

            if (!result.IsValid)
            {
                if (CaseDetailsTabControl != null && CaseDetailsTabControl.Items.Count > 0)
                {
                    CaseDetailsTabControl.SelectedIndex = 0;
                }

                if (FormValidationSummaryBanner != null && FormValidationSummaryTextBlock != null)
                {
                    FormValidationSummaryTextBlock.Text = result.BannerSummaryText;
                    FormValidationSummaryBanner.Visibility = Visibility.Visible;
                }

                if (!string.IsNullOrEmpty(result.FirstInvalidFieldKey))
                {
                    ValidationHelper.FocusFirstInvalidControl(MapFieldKeyToControl(result.FirstInvalidFieldKey));
                }
            }
            else if (FormValidationSummaryBanner != null)
            {
                FormValidationSummaryBanner.Visibility = Visibility.Collapsed;
            }
        }

        private async Task<bool> SaveChangesAsync(bool refreshAfterSave = true)
        {
            if (_editorViewModel.IsSaving)
            {
                return false;
            }

            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("لا توجد شكوى محددة للحفظ");
                return false;
            }

            if (!TryGetCurrentUserId(out int currentUserId))
            {
                return false;
            }

            _editorViewModel.IsSaving = true;
            try
            {
                var targetCase = _editorViewModel.SelectedCase;
                bool isUnchangedLegacySub = SubscriberNumberInputHelper.IsUnchangedLegacyValue(
                    SubscriberNumberTextBox,
                    targetCase.SubscriberNumber);

                var formInput = ReadFormInput(isUnchangedLegacySub);
                var validation = _editorViewModel.ValidateForm(formInput);
                ApplyValidationResultToUi(validation);
                if (!validation.IsValid)
                {
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(validation.ResolvedSubscriberNumber))
                {
                    try
                    {
                        var matchingCases = await _editorViewModel.FindDuplicateSubscriberCasesAsync(
                            validation.ResolvedSubscriberNumber,
                            excludeCaseId: targetCase.Id);

                        if (matchingCases.Count > 0 &&
                            !SubscriberNumberInputHelper.ConfirmDuplicateSubscriberNumber(validation.ResolvedSubscriberNumber, matchingCases))
                        {
                            return false;
                        }
                    }
                    catch (Exception ex)
                    {
                        _notificationService.ShowDatabaseError("التحقق من تكرار رقم المشترك", ex);
                        return false;
                    }
                }

                var selectedCategory = CategoryComboBox.SelectedItem as CategoryPickerOption;
                var casePayload = _editorViewModel.BuildDetachedUpdatePayload(targetCase, formInput, validation);
                bool savedSuccessfully = false;

                using (BusyScope.Enter(SaveButton, RefreshButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus(StatusSaving);
                    try
                    {
                        await _editorViewModel.SaveCaseAsync(casePayload, currentUserId);
                        CaseEditorViewModel.ApplySavedPayloadToCase(
                            targetCase,
                            casePayload,
                            selectedCategory,
                            _listFilterViewModel.AllCategories);

                        Case updatedCase = targetCase;
                        if (refreshAfterSave)
                        {
                            var fetchedCase = await _editorViewModel.GetFreshCaseByIdAsync(targetCase.Id);
                            if (fetchedCase != null)
                            {
                                updatedCase = fetchedCase;
                            }
                        }

                        SyncViewModelFromSidebarControls();
                        _listFilterViewModel.ReplaceOrInsertCaseItem(updatedCase, resortLists: true);

                        int idx = _listFilterViewModel.AllCaseItems.FindIndex(c => c.Id == updatedCase.Id);
                        _editorViewModel.SetSelectedCase(updatedCase, idx);
                        savedSuccessfully = true;

                        RefreshResponsibleEmployeeFilterOptions();
                        UpdateQuickFilterChipCounts();

                        if (refreshAfterSave)
                        {
                            LoadCaseDetails(updatedCase, reloadRelatedCollections: false);
                            BindCaseChildGrids(updatedCase);
                        }

                        UpdateCasesList();
                        SetStatus(StatusSaved);

                        _notificationService.ShowSuccess("تم حفظ التغييرات بنجاح", "تم حفظ جميع التغييرات في قاعدة البيانات");
                    }
                    catch (CaseConcurrencyConflictException conflictEx)
                    {
                        SetStatus(StatusReady);
                        savedSuccessfully = false;

                        var reloadNow = ArabicConfirmDialog.Confirm(
                            this,
                            "تعارض في التعديل المتزامن",
                            $"{conflictEx.Message}\n\nهل تريد تحديث البيانات الآن لتحميل أحدث نسخة من قاعدة البيانات؟\n(الضغط على «إلغاء» يبقي تعديلاتك ظاهرة في المحرر بدون الكتابة فوق البيانات الحديثة.)",
                            confirmButtonText: "تحديث البيانات الآن",
                            cancelButtonText: "إلغاء",
                            tone: ArabicConfirmTone.Warning,
                            isDestructive: false);

                        if (reloadNow)
                        {
                            await RefreshCaseDataAsync();
                            _notificationService.ShowInfo("تم تحديث بيانات الشكوى بأحدث نسخة من قاعدة البيانات.");
                        }
                    }
                    catch (Exception ex)
                    {
                        SetStatus(StatusReady);
                        savedSuccessfully = false;
                        _notificationService.ShowDatabaseError("حفظ التغييرات", ex);
                    }
                }, "جاري حفظ التغييرات...");

                return savedSuccessfully;
            }
            finally
            {
                _editorViewModel.IsSaving = false;
            }
        }

        private void SetupFormValidation()
        {
            CustomerNameTextBox.TextChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                ValidationHelper.ValidateRequiredField(CustomerNameTextBox, "اسم العميل");
                MarkUnsavedChanges();
            };

            SubscriberNumberInputHelper.Attach(SubscriberNumberTextBox, tb =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                ValidationHelper.ValidateSubscriberNumber(tb, isRequired: false);
                MarkUnsavedChanges();
            });

            TitleTextBox.TextChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                ValidationHelper.ClearValidationError(TitleTextBox);
                MarkUnsavedChanges();
            };

            PhoneTextBox.TextChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                if (_editorViewModel.IsUnchangedLegacyPhone(PhoneTextBox.Text))
                {
                    ValidationHelper.ClearValidationError(PhoneTextBox);
                }
                else
                {
                    ValidationHelper.ValidatePhoneNumber(PhoneTextBox, isRequired: false);
                }
                MarkUnsavedChanges();
            };

            AddressTextBox.TextChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                ValidationHelper.ClearValidationError(AddressTextBox);
                MarkUnsavedChanges();
            };

            if (MeterNumberTextBox != null)
            {
                MeterNumberTextBox.TextChanged += (_, _) =>
                {
                    if (!_isUiReady || _editorViewModel.IsLoadingCase) return;
                    ValidationHelper.ClearValidationError(MeterNumberTextBox);
                    MarkUnsavedChanges();
                };
            }

            ProblemDescriptionTextBox.TextChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                ValidationHelper.ValidateRequiredField(ProblemDescriptionTextBox, "وصف الشكوى");
                MarkUnsavedChanges();
            };

            ActionsTakenTextBox.TextChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                MarkUnsavedChanges();
            };

            LastMeterReadingTextBox.TextChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                if (!string.IsNullOrWhiteSpace(LastMeterReadingTextBox.Text))
                    ValidationHelper.ValidateMeterReading(LastMeterReadingTextBox);
                else
                    ValidationHelper.ClearValidationError(LastMeterReadingTextBox);
                MarkUnsavedChanges();
            };

            DebtAmountTextBox.TextChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                if (!string.IsNullOrWhiteSpace(DebtAmountTextBox.Text))
                    ValidationHelper.ValidateDebtAmount(DebtAmountTextBox);
                else
                    ValidationHelper.ClearValidationError(DebtAmountTextBox);
                MarkUnsavedChanges();
            };

            CategoryComboBox.SelectionChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "تصنيف الشكوى");
                MarkUnsavedChanges();
            };

            ReceivedDatePicker.SelectedDateChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                if (_editorViewModel.IsUnchangedNullLegacyReceivedDate(ReceivedDatePicker.SelectedDate))
                {
                    ValidationHelper.ClearValidationError(ReceivedDatePicker);
                }
                else
                {
                    ValidationHelper.ValidateRequiredNotFutureDatePicker(
                        ReceivedDatePicker,
                        "تاريخ الاستلام",
                        _editorViewModel.OriginalSelectedReceivedDate,
                        out _);
                }
                MarkUnsavedChanges();
            };

            LastReadingDatePicker.SelectedDateChanged += (_, _) =>
            {
                if (_editorViewModel.IsLoadingCase) return;
                ValidationHelper.ValidateDateNotInFuture(
                    LastReadingDatePicker,
                    "تاريخ آخر قراءة",
                    _editorViewModel.OriginalSelectedLastReadingDate,
                    out _);
                MarkUnsavedChanges();
            };
        }

        // ============================================================
        // Navigation, CRUD & Modal Dialog Handlers
        // ============================================================
        private async void AddButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!await ConfirmUnsavedChangesBeforeNavigationAsync()) return;

                var caseDetailWindow = _serviceProvider.GetRequiredService<CaseDetailWindow>();
                caseDetailWindow.Owner = this;
                var saved = caseDetailWindow.ShowDialog() == true;
                var createdCase = caseDetailWindow.SavedCase;
                if (saved || createdCase != null || caseDetailWindow.CreatedCases.Count > 0)
                {
                    await RefreshCasesPreservingFiltersAsync(StatusAdded, selectCaseId: createdCase?.Id);
                    if (createdCase != null)
                    {
                        var count = Math.Max(1, caseDetailWindow.CreatedCases.Count);
                        var msg = count > 1
                            ? $"تم إضافة {count} شكاوى جديدة وفتح آخر شكوى في المحرر."
                            : $"تم إضافة الشكوى الجديدة ({CaseNumberHelper.GetDisplayNumber(createdCase)}) وفتحها للمتابعة.";
                        _notificationService.ShowSuccess(msg);
                    }
                }
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowDatabaseError("إضافة شكوى جديدة", ex);
            }
        }

        private async void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.IsDeleting) return;

            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى تحديد شكوى للحذف");
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

            _editorViewModel.IsDeleting = true;
            try
            {
                var targetCase = _editorViewModel.SelectedCase;
                var confirmed = ArabicConfirmDialog.Confirm(
                    this,
                    "تأكيد نقل الشكوى إلى سلة المحذوفات",
                    $"هل تريد نقل الشكوى رقم '{CaseNumberHelper.GetDisplayNumber(targetCase)}' الخاصة بالعميل '{targetCase.CustomerName}' إلى سلة المحذوفات؟\n\n" +
                    "• ستختفي الشكوى من القوائم النشطة والتقارير، مع الاحتفاظ بملفات مرفقاتها سليمة على الجهاز حتى يتم حذفها نهائياً.\n" +
                    "• يمكن لمدير النظام استرجاعها لاحقاً من سلة المحذوفات، ولن يُعاد استخدام رقم الشكوى أبداً.",
                    confirmButtonText: "نعم، نقل لسلة المحذوفات",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Warning,
                    isDestructive: true);

                if (confirmed)
                {
                    using (BusyScope.Enter(DeleteCaseMenuItem, SaveButton, RefreshButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        SetStatus(StatusDeleting);
                        try
                        {
                            await _editorViewModel.DeleteCaseAsync(targetCase.Id, currentUserId);
                            Interlocked.Increment(ref _selectCaseVersion);
                            _editorViewModel.ClearSelection();
                            SetCasesListSelectionSilently(null);
                            ClearCaseDisplay();
                            await RefreshCasesPreservingFiltersAsync(StatusDeleted);
                            await LoadPendingCorrespondencesCountAsync();
                            _notificationService.ShowSuccess("تم نقل الشكوى إلى سلة المحذوفات بنجاح");
                        }
                        catch (Exception ex)
                        {
                            SetStatus(StatusReady);
                            _notificationService.ShowDatabaseError("حذف الشكوى", ex);
                        }
                    }, "جاري نقل الشكوى إلى سلة المحذوفات...");
                }
            }
            finally
            {
                _editorViewModel.IsDeleting = false;
            }
        }

        private async void ManageEmployeesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<ManageEmployeesWindow>();
                window.Owner = this;
                window.ShowDialog();
                if (window.HasChanges && System.Windows.Application.Current is App currentApp)
                {
                    await currentApp.RefreshEmployeesAcrossOpenWindowsAsync();
                }
                else
                {
                    await LoadEmployeesAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة إدارة الموظفين", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private async void ManageCategoriesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<ManageCategoriesWindow>();
                window.Owner = this;
                window.ShowDialog();

                if (window.HasChanges)
                {
                    if (System.Windows.Application.Current is App currentApp)
                    {
                        await currentApp.RefreshCategoriesAcrossOpenWindowsAsync();
                    }
                    else
                    {
                        await RefreshCategoriesAfterManagementAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة إدارة التصنيفات", ex.Message, "حاول مرة أخرى");
            }
        }

        private async void ManageLookupsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<ManageLookupsWindow>();
                window.Owner = this;
                window.ShowDialog();

                if (window.HasChanges)
                {
                    if (System.Windows.Application.Current is App currentApp)
                    {
                        await currentApp.RefreshLookupsAcrossOpenWindowsAsync();
                    }
                    else
                    {
                        await RefreshLookupsAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة إدارة القوائم المرجعية", ex.Message, "حاول مرة أخرى");
            }
        }

        private void AuditLogMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<AuditLogWindow>();
                window.Owner = this;
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة سجل التدقيق العام", ex.Message, "حاول مرة أخرى");
            }
        }

        private async void RecycleBinMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<RecycleBinWindow>();
                window.Owner = this;
                window.ShowDialog();

                if (window.HasChanges)
                {
                    await RefreshAfterRecycleBinChangesAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح سلة المحذوفات", ex.Message, "حاول مرة أخرى");
            }
        }

        private void OpenSelectedCaseAuditDetails()
        {
            var selectedLog = AuditLogPanel.SelectedAuditLog;
            if (selectedLog == null)
            {
                _notificationService.ShowWarning("يرجى اختيار حركة من سجل التدقيق أولاً لعرض تفاصيلها");
                return;
            }

            var caseLabel = _editorViewModel.SelectedCase != null
                ? $"شكوى {CaseNumberHelper.GetDisplayNumber(_editorViewModel.SelectedCase)}"
                : null;

            var dialog = new AuditLogDetailsDialog(selectedLog, caseLabel) { Owner = this };
            dialog.ShowDialog();
        }

        private void ChangePassword_Click(object sender, RoutedEventArgs e)
        {
            var currentUser = _currentUserSession?.CurrentUser ?? App.CurrentUser;
            if (currentUser == null) return;

            try
            {
                var dialog = new ChangePasswordDialog(
                    _serviceProvider.GetRequiredService<IAuthService>(),
                    _serviceProvider.GetRequiredService<IPasswordHasher>(),
                    currentUser.Id,
                    currentUser.Name,
                    ChangePasswordMode.SelfChange)
                {
                    Owner = this
                };

                if (dialog.ShowDialog() == true)
                {
                    if (dialog.UpdatedEmployee != null)
                    {
                        App.SetCurrentUser(dialog.UpdatedEmployee);
                    }
                    _notificationService.ShowSuccess("تم تغيير كلمة المرور بنجاح");
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر تغيير كلمة المرور:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void SwitchUser_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (System.Windows.Application.Current is App currentApp)
                {
                    await currentApp.SwitchUserAsync();
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر تبديل المستخدم:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void BackToDashboard_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosingInProgress) return;
            _isNavigatingToDashboard = true;
            _shutdownAfterClose = false;
            this.Close();
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosingInProgress) return;
            _shutdownAfterClose = true;
            _isNavigatingToDashboard = false;
            this.Close();
        }

        private void ShortcutsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                new ShortcutsWindow { Owner = this }.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة الاختصارات", ex.Message);
            }
        }

        private void HelpGuide_Click(object sender, RoutedEventArgs e)
        {
            const string helpText = @"دليل استخدام النظام

الوظائف الأساسية:
• إضافة شكوى جديدة: Ctrl+N
• حفظ التغييرات: Ctrl+S
• حذف الشكوى: Ctrl+Delete (خارج حقول الكتابة)
• تحديث البيانات: F5
• التركيز على البحث السريع: Ctrl+F
• التنقل بين الشكاوى: Ctrl+↑ / Ctrl+↓
• مسح التحديد: Esc

البحث والفلترة:
• استخدم حقل البحث السريع للبحث برقم الشكوى أو اسم العميل أو رقم المشترك (بشرطات أو بدون)
• افتح «فلاتر متقدمة» لتصفية القائمة حسب الحالة والتصنيف والأولوية والسنة والموظف المسؤول
• يمكنك فتح «المزيد ← اختصارات لوحة المفاتيح» في أي وقت لعرض كل الاختصارات الفعّالة.

هل تريد فتح نافذة اختصارات لوحة المفاتيح الآن؟";

            if (ArabicConfirmDialog.Confirm(
                this,
                "دليل الاستخدام",
                helpText,
                confirmButtonText: "فتح الاختصارات",
                cancelButtonText: "إغلاق",
                tone: ArabicConfirmTone.Info,
                isDestructive: false))
            {
                ShortcutsButton_Click(sender, e);
            }
        }

        private void Diagnostic_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<DiagnosticWindow>();
                window.Owner = this;
                window.Show();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة التشخيص", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            var version = AppVersionHelper.GetDisplayVersion();
            var aboutText = $@"نظام إدارة شكاوى العملاء

الإصدار: {version}
المطور: مصطفى اسماعيل

المميزات:
• إدارة ومتابعة شكاوى العملاء والمرفقات والمراسلات
• ترقيم سنوي تلقائي للمراسلات وسجل تدقيق شامل
• تصدير إلى Excel و CSV وتقارير PDF وطباعة مباشرة
• نسخ احتياطي واستعادة آمنة لقاعدة البيانات

تم التطوير باستخدام:
• .NET 10.0 / WPF
• Entity Framework Core & SQLite";

            WpfMessageBox.Show(aboutText, "حول النظام", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private static string? GetComboBoxSelectedText(System.Windows.Controls.ComboBox? comboBox)
        {
            if (comboBox?.SelectedItem == null) return null;
            if (comboBox.SelectedItem is string str) return str;
            if (comboBox.SelectedItem is ComboBoxItem item) return item.Content?.ToString();
            return comboBox.SelectedItem.ToString();
        }

        private void HeaderCaseNumberButton_Click(object sender, RoutedEventArgs e)
        {
            var caseNumber = _editorViewModel.SelectedCase?.CaseNumber?.Trim();
            if (string.IsNullOrWhiteSpace(caseNumber)) return;

            try
            {
                System.Windows.Clipboard.SetText(caseNumber);
                _notificationService.ShowSuccess("تم النسخ", $"تم نسخ رقم الشكوى: {caseNumber}");
            }
            catch (Exception ex)
            {
                _notificationService.ShowWarning("تعذر النسخ إلى الحافظة", ex.Message);
            }
        }

        // ============================================================
        // Sidebar Filtering, Search & Sorting Handlers
        // ============================================================
        private void MonthlyGroupingCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _isUpdatingFilters || _isRestoringDatabase || CasesListBox?.ItemsSource == null)
            {
                return;
            }

            UpdateCasesList();
        }

        private void ApplyQuickFilterChip(QuickFilterChipMode targetMode)
        {
            if (_isRestoringDatabase || _loadingService.IsLoading) return;

            _quickSearchDebounceTimer.Stop();
            SyncViewModelFromSidebarControls();
            _listFilterViewModel.ApplyQuickFilterChip(targetMode);
            SyncSidebarControlsFromViewModel();
            UpdateQuickFilterChipStyles();
            UpdateCasesList();
        }

        private void ChipActiveButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.Active);
        private void ChipUrgentButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.Urgent);
        private void ChipCurrentMonthButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.CurrentMonth);
        private void ChipAllButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.All);

        private void OnSidebarFilterChanged()
        {
            if (_isUpdatingFilters || _isRestoringDatabase) return;

            SyncViewModelFromSidebarControls();
            _listFilterViewModel.SyncQuickFilterChipFromDropdowns();
            UpdateQuickFilterChipStyles();

            if (_listFilterViewModel.AdvancedSearchResults != null)
            {
                _listFilterViewModel.AdvancedSearchResults = null;
                UpdateCasesList();
                return;
            }

            ApplyCurrentFilters();
        }

        private void UpdateQuickSearchPlaceholder()
        {
            if (QuickSearchPlaceholderTextBlock == null || QuickSearchBox == null) return;

            var hasText = !string.IsNullOrEmpty(QuickSearchBox.Text);
            QuickSearchPlaceholderTextBlock.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;

            _listFilterViewModel.SearchType = GetComboBoxSelectedText(SearchTypeComboBox) ?? CaseFilterHelper.AllSentinel;
            _listFilterViewModel.IncludeFullText = FullTextSearchCheckBox?.IsChecked == true;
            QuickSearchPlaceholderTextBlock.Text = _listFilterViewModel.GetQuickSearchPlaceholder();
        }

        private void QuickSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateQuickSearchPlaceholder();

            if (_isUpdatingFilters || _isRestoringDatabase || _loadingService.IsLoading)
            {
                _quickSearchDebounceTimer.Stop();
                return;
            }

            _quickSearchDebounceTimer.Stop();
            _quickSearchDebounceTimer.Start();
        }

        private void QuickSearchDebounceTimer_Tick(object? sender, EventArgs e)
        {
            _quickSearchDebounceTimer.Stop();
            if (_isUpdatingFilters || _isRestoringDatabase || _loadingService.IsLoading) return;
            OnSidebarFilterChanged();
        }

        private async void QuickSearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;

            e.Handled = true;
            _quickSearchDebounceTimer.Stop();
            if (_isUpdatingFilters || _isRestoringDatabase || _loadingService.IsLoading || _editorViewModel.IsSaving || _editorViewModel.IsDeleting)
            {
                return;
            }

            OnSidebarFilterChanged();

            var displayed = GetCurrentlyDisplayedCaseItems();
            if (displayed.Count == 1)
            {
                try
                {
                    await SwitchToCaseAsync(displayed[0].Id);
                }
                catch (Exception ex)
                {
                    _notificationService.ShowError("خطأ في فتح الشكوى", ex.Message);
                }
            }
            else if (displayed.Count > 1)
            {
                var firstMatch = displayed[0];
                CasesListBox.ScrollIntoView(firstMatch);
                CasesListBox.Focus();
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (CasesListBox.ItemContainerGenerator.ContainerFromItem(firstMatch) is ListBoxItem container)
                    {
                        container.Focus();
                    }
                }, DispatcherPriority.Background);
            }
        }

        private void QuickSearchButton_Click(object sender, RoutedEventArgs e)
        {
            _quickSearchDebounceTimer.Stop();
            OnSidebarFilterChanged();
        }

        private void StatusFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void CategoryFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void PriorityFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void ResponsibleEmployeeFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void MonthComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void AgingFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();
        private void YearComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e) => OnSidebarFilterChanged();

        private void SearchTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateQuickSearchPlaceholder();
            OnSidebarFilterChanged();
        }

        private void FullTextSearchCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            UpdateQuickSearchPlaceholder();
            OnSidebarFilterChanged();
        }

        private async void CustomersRegistryButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var customersWindow = _serviceProvider.GetRequiredService<CustomersWindow>();
                customersWindow.Owner = this;
                customersWindow.ShowDialog();
                if (customersWindow.HasChanges)
                {
                    await RefreshCasesPreservingFiltersAsync(StatusReady, selectCaseId: _editorViewModel.SelectedCase?.Id);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في فتح سجل المشتركين", ex.Message);
            }
        }

        private async void ViewSubscriberProfileButton_Click(object sender, RoutedEventArgs e)
        {
            var rawSub = SubscriberNumberTextBox?.Text?.Trim();
            if (string.IsNullOrWhiteSpace(rawSub)) return;

            try
            {
                var profileWindow = _serviceProvider.GetRequiredService<SubscriberProfileWindow>();
                profileWindow.Owner = this;
                var selectedCase = _editorViewModel.SelectedCase;
                if (selectedCase?.CustomerId is int cid && cid > 0 &&
                    string.Equals(
                        SubscriberNumberFormatter.NormalizeForLookup(rawSub),
                        SubscriberNumberFormatter.NormalizeForLookup(selectedCase.SubscriberNumber),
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
                    await RefreshCasesPreservingFiltersAsync(StatusReady, selectCaseId: selectedCase?.Id);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في فتح ملف المشترك", ex.Message);
            }
        }

        private void ApplyCurrentFilters()
        {
            if (_isUpdatingFilters || _isRestoringDatabase || CasesListBox?.ItemsSource == null) return;

            ICollectionView? view = CollectionViewSource.GetDefaultView(CasesListBox.ItemsSource);
            if (view == null) return;

            SyncViewModelFromSidebarControls();

            using (view.DeferRefresh())
            {
                view.GroupDescriptions.Clear();
                if (_listFilterViewModel.IsMonthlyGroupingEnabled)
                {
                    view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Case.CreatedDate), MonthGroupConverter));
                }

                view.Filter = _listFilterViewModel.HasCollectionFilterPredicate()
                    ? _listFilterViewModel.BuildCompiledCollectionFilterPredicate()
                    : null;
            }

            var displayedCount = CasesListBox.Items.Count;
            UpdateSearchResultsSummary(displayedCount);
            UpdateCasesCount(displayedCount);
            UpdateCasesEmptyState(displayedCount);
            UpdateFilterIndicators();
        }

        private void UpdateFilterIndicators()
        {
            SyncViewModelFromSidebarControls();

            if (AdvancedFiltersExpander != null)
            {
                AdvancedFiltersExpander.Header = _listFilterViewModel.GetAdvancedFiltersHeader();
            }

            if (ClearFiltersButton != null)
            {
                ClearFiltersButton.IsEnabled = _listFilterViewModel.HasAnyActiveFilter();
            }
        }

        private void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isRestoringDatabase) return;

            _quickSearchDebounceTimer.Stop();
            _listFilterViewModel.ClearAllFilters();
            SyncSidebarControlsFromViewModel();
            UpdateQuickFilterChipStyles();
            UpdateCasesList();
            UpdateFilterIndicators();
        }

        private void UpdateSearchResultsSummary(int resultCount)
        {
            if (SearchResultsSummary != null)
            {
                SearchResultsSummary.Text = _listFilterViewModel.BuildSearchResultsSummary(resultCount);
            }
        }

        private async void YearlyNumberSearch_Click(object sender, RoutedEventArgs e)
        {
            var yearlyNumber = YearlyNumberSearchBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(yearlyNumber) ||
                string.Equals(yearlyNumber, YearlySearchPlaceholder, StringComparison.Ordinal))
            {
                _notificationService.ShowWarning("يرجى إدخال رقم سنوي للبحث (مثال: 2024-0001)");
                return;
            }

            try
            {
                List<Correspondence> correspondences = new();
                using (BusyScope.Enter(YearlyNumberSearchButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    correspondences = await _listFilterViewModel.SearchCorrespondencesByYearlyNumberAsync(yearlyNumber);
                }, "جاري البحث...");

                if (correspondences.Count > 0)
                {
                    var resultMessage = $"تم العثور على {correspondences.Count} مراسلة بالرقم السنوي: {yearlyNumber}\n\n";
                    foreach (var correspondence in correspondences.Take(10))
                    {
                        var subjectSuffix = string.IsNullOrWhiteSpace(correspondence.Subject)
                            ? string.Empty
                            : $" - {correspondence.Subject.Trim()}";
                        var formattedSentDate = DateDisplayFormatter.FormatDate(correspondence.SentDate);
                        resultMessage += $"• {correspondence.YearlySequenceNumber} - {correspondence.Case?.CustomerName}{subjectSuffix} - {formattedSentDate}\n";
                    }

                    if (correspondences.Count > 10)
                    {
                        resultMessage += $"\n... و {correspondences.Count - 10} مراسلة أخرى";
                    }

                    WpfMessageBox.Show(resultMessage, "نتائج البحث بالرقم السنوي", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    _notificationService.ShowWarning($"لم يتم العثور على مراسلات بالرقم السنوي: {yearlyNumber}");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowDatabaseError("البحث بالرقم السنوي", ex);
            }
        }

        private async void CasesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressSelectionChanged || _isRestoringDatabase) return;

            if (CasesListBox.SelectedItem is CaseListItem selectedCase)
            {
                try
                {
                    await SwitchToCaseAsync(selectedCase.Id);
                }
                catch (Exception ex)
                {
                    _notificationService.ShowError("خطأ في تحميل بيانات الشكوى", ex.Message);
                }
            }
        }

        private void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingFilters || _isRestoringDatabase) return;

            var sortBy = GetComboBoxSelectedText(SortComboBox);
            if (!string.IsNullOrEmpty(sortBy))
            {
                _listFilterViewModel.SortBy = sortBy;
                _listFilterViewModel.ApplyCurrentSort();
                UpdateCasesList();
            }
        }

        private async void SaveButton_Click(object sender, RoutedEventArgs e) => await SaveFromButtonOrShortcutAsync();

        private async void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى للطباعة");
                return;
            }

            try
            {
                var fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase);
                var previewWindow = new PrintPreviewWindow(_exportPrintCoordinator.PrintService, fullCase) { Owner = this };
                previewWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في طباعة التقرير", ex.Message, "تأكد من إعدادات الطباعة وحاول مرة أخرى");
            }
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshData();

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var settingsWindow = _serviceProvider.GetRequiredService<SettingsWindow>();
                settingsWindow.Owner = this;
                settingsWindow.ShowDialog();
                RefreshExternalBackupReminder();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة الإعدادات", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        // ============================================================
        // Attachments Panel Handlers
        // ============================================================
        private async void AttachButton_Click(object? sender, EventArgs e)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase) return;

            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى لإضافة مرفق");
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

                if (openFileDialog.ShowDialog(this) != true) return;

                var selectedPaths = openFileDialog.FileNames
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                await AttachFilesToSelectedCaseAsync(selectedPaths, skippedDirectories: 0);
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"حدث خطأ أثناء إضافة المرفقات:\n{ex.Message}", "خطأ في إضافة المرفقات", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void AttachmentsPanel_FilesDropped(object? sender, System.Windows.DragEventArgs e)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase) return;

            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى من القائمة أولاً قبل إفلات المرفقات");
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

                if (skippedDirectories > 0)
                {
                    _notificationService.ShowWarning(
                        $"تم تخطي {skippedDirectories} مجلد وسيتم إرفاق الملفات الصالحة فقط ({validFiles.Count} ملف).");
                }

                await AttachFilesToSelectedCaseAsync(validFiles, skippedDirectories);
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"حدث خطأ أثناء معالجة الملفات المسحوبة:\n{ex.Message}", "خطأ في إضافة المرفقات", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CopySummaryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لنسخ ملخصها");
                return;
            }

            try
            {
                var summaryText = ComplaintSummaryFormatter.Format(_editorViewModel.SelectedCase);
                if (ClipboardHelper.TrySetText(summaryText, out var errorMessage))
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
            if (item == null || item.CaseId <= 0 || _isRestoringDatabase || _loadingService.IsLoading)
            {
                return;
            }

            try
            {
                await SwitchToCaseAsync(item.CaseId);
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("تعذر فتح الشكوى المرتبطة", ex.Message);
            }
        }

        private bool TryHandleClipboardPasteShortcut()
        {
            try
            {
                if (System.Windows.Clipboard.ContainsImage())
                {
                    _ = PasteClipboardImageToSelectedCaseAsync(silentIfEmpty: true);
                    return true;
                }

                if (System.Windows.Clipboard.ContainsFileDropList())
                {
                    var dropList = System.Windows.Clipboard.GetFileDropList();
                    var paths = dropList.Cast<string>()
                        .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (paths.Count > 0)
                    {
                        _ = AttachFilesToSelectedCaseAsync(paths, skippedDirectories: 0);
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore transient clipboard access errors during passive shortcut checks
            }

            return false;
        }

        private async void PasteClipboardImageButton_Click(object? sender, EventArgs e)
        {
            await PasteClipboardImageToSelectedCaseAsync(silentIfEmpty: false);
        }

        private async Task PasteClipboardImageToSelectedCaseAsync(bool silentIfEmpty)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase)
            {
                return;
            }

            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً للصق صورة من الحافظة");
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
                    _notificationService.ShowWarning("لا توجد صورة محفوظة في الحافظة حالياً. التقط لقطة شاشة أو انسخ صورة ثم أعد المحاولة.");
                }
                return;
            }

            string? tempPngPath = null;
            try
            {
                var timeProvider = _serviceProvider.GetService<TimeProvider>();
                tempPngPath = AttachmentImageHelper.SaveClipboardImageToTempPng(image, timeProvider);
                await AttachFilesToSelectedCaseAsync(
                    new[] { tempPngPath },
                    skippedDirectories: 0,
                    extraTempFilesToCleanup: new[] { tempPngPath });
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"حدث خطأ أثناء لصق الصورة من الحافظة:\n{ex.Message}", "خطأ في لصق الصورة", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                AttachmentImageHelper.TryDeleteStagingFile(tempPngPath);
            }
        }

        private async Task AttachFilesToSelectedCaseAsync(
            IReadOnlyList<string> rawPaths,
            int skippedDirectories,
            IEnumerable<string>? extraTempFilesToCleanup = null)
        {
            if (_editorViewModel.SelectedCase == null || _loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase)
            {
                AttachmentQuickActionHelper.CleanupTempStagingFiles(extraTempFilesToCleanup);
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId))
            {
                AttachmentQuickActionHelper.CleanupTempStagingFiles(extraTempFilesToCleanup);
                return;
            }

            var tempFilesToCleanup = new List<string>();
            if (extraTempFilesToCleanup != null)
            {
                tempFilesToCleanup.AddRange(extraTempFilesToCleanup);
            }

            try
            {
                var existingFiles = rawPaths
                    .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (existingFiles.Count == 0)
                {
                    WpfMessageBox.Show(
                        "الملفات المختارة غير موجودة أو تعذر الوصول إليها حالياً.",
                        "الملفات غير موجودة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                // > 25 MB warning & optional WPF image compression guard
                var timeProvider = _serviceProvider.GetService<TimeProvider>();
                var prepared = AttachmentQuickActionHelper.PrepareFilesWithLargeFileGuard(this, existingFiles, timeProvider);
                tempFilesToCleanup.AddRange(prepared.TempStagingFilesToCleanup);

                if (prepared.FilesToAttach.Count == 0)
                {
                    if (prepared.SkippedByUserCount > 0)
                    {
                        _notificationService.ShowWarning("تم إلغاء إرفاق الملفات الكبيرة.");
                    }
                    return;
                }

                var fileManager = _attachmentsViewModel.FileManager;
                var modeDialog = new AttachmentModeDialog(prepared.FilesToAttach, _attachmentsViewModel.GetDefaultCopyMode(), fileManager)
                {
                    Owner = this
                };
                if (modeDialog.ShowDialog() != true)
                {
                    return;
                }

                bool useCopyMode = modeDialog.CopyToCaseFolder;
                string description = modeDialog.AttachmentDescription;
                int selectedCaseId = _editorViewModel.SelectedCase.Id;
                AttachmentBatchResult? batchResult = null;
                bool wasCancelled = false;
                Exception? copyException = null;

                string dialogTitle = prepared.FilesToAttach.Count == 1
                    ? "جاري نسخ وإرفاق الملف..."
                    : $"جاري نسخ وإرفاق {prepared.FilesToAttach.Count} ملفات...";

                using (BusyScope.Enter(AttachmentsPanel.AttachActionButton, AttachmentsPanel.PasteImageActionButton, AttachmentsPanel.DeleteActionButton))
                {
                    SetStatus(StatusSaving);
                    try
                    {
                        var progressDialog = new AttachmentCopyProgressDialog(
                            dialogTitle,
                            (progress, ct) => AttachmentQuickActionHelper.AddFilesToCaseAsync(
                                selectedCaseId,
                                currentUserId,
                                prepared.FilesToAttach,
                                useCopyMode,
                                description,
                                _caseService,
                                fileManager,
                                progress,
                                ct))
                        {
                            Owner = this
                        };

                        progressDialog.ShowDialog();
                        batchResult = progressDialog.Result;
                        wasCancelled = progressDialog.WasCancelled;
                        copyException = progressDialog.CopyException;

                        if (batchResult?.SucceededCount > 0)
                        {
                            await RefreshCaseDataAsync();
                        }
                    }
                    finally
                    {
                        SetStatus(batchResult?.SucceededCount > 0 ? StatusAdded : StatusReady);
                    }
                }

                UpdateCaseActionControlsState();

                if (copyException != null)
                {
                    WpfMessageBox.Show(
                        $"حدث خطأ أثناء نسخ المرفقات:\n{copyException.Message}",
                        "خطأ في إضافة المرفقات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                if (wasCancelled)
                {
                    var cancelMsg = batchResult?.SucceededCount > 0
                        ? $"تم إيقاف نسخ باقي الملفات وتنظيف الملفات المؤقتة (تم إرفاق {batchResult.SucceededCount} ملف قبل الإلغاء)."
                        : "تم إلغاء عملية نسخ المرفقات وتنظيف الملفات المؤقتة بأمان.";
                    _notificationService.ShowWarning(cancelMsg);
                    return;
                }

                if (batchResult == null) return;

                var summary = AttachmentQuickActionHelper.BuildBatchSummaryMessage(batchResult, useCopyMode, skippedDirectories);
                if (prepared.CompressedCount > 0)
                {
                    summary += $" (تم ضغط {prepared.CompressedCount} صورة تلقائياً)";
                }

                if (batchResult.Failures.Count == 0)
                {
                    _notificationService.ShowSuccess(summary);
                }
                else if (batchResult.SucceededCount > 0)
                {
                    _notificationService.ShowWarning(summary);
                    WpfMessageBox.Show(
                        $"{summary}\n\nتفاصيل الملفات التي تعذر إضافتها:\n{AttachmentQuickActionHelper.BuildFailureDetailsMessage(batchResult.Failures)}",
                        "إضافة جزئية للمرفقات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else
                {
                    WpfMessageBox.Show(
                        $"تعذر إضافة المرفقات المحددة:\n\n{AttachmentQuickActionHelper.BuildFailureDetailsMessage(batchResult.Failures)}",
                        "خطأ في إضافة المرفقات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            finally
            {
                AttachmentQuickActionHelper.CleanupTempStagingFiles(tempFilesToCleanup);
            }
        }

        private void OpenAttachmentFileButton_Click(object? sender, EventArgs e)
        {
            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                WpfMessageBox.Show("يرجى اختيار مرفق من الجدول أولاً لفتحه.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AttachmentQuickActionHelper.OpenFile(attachment.FilePath, attachment.FileName, _attachmentsViewModel.FileManager);
        }

        private void OpenAttachmentLocationButton_Click(object? sender, EventArgs e)
        {
            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                WpfMessageBox.Show("يرجى اختيار مرفق من الجدول أولاً لفتح موقعه.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AttachmentQuickActionHelper.OpenFileLocation(attachment.FilePath, _attachmentsViewModel.FileManager);
        }

        private async void DeleteAttachmentButton_Click(object? sender, EventArgs e)
        {
            if (_isDeletingAttachment) return;

            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                _notificationService.ShowWarning("يرجى اختيار مرفق للحذف");
                return;
            }

            _isDeletingAttachment = true;
            try
            {
                if (ArabicConfirmDialog.Confirm(
                    this,
                    "تأكيد حذف المرفق",
                    _attachmentsViewModel.BuildDeleteConfirmationMessage(attachment),
                    confirmButtonText: "نعم، حذف المرفق",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Danger,
                    isDestructive: true))
                {
                    AttachmentDeleteOutcome? outcome = null;

                    using (BusyScope.Enter(AttachmentsPanel.AttachActionButton, AttachmentsPanel.DeleteActionButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        SetStatus(StatusDeleting);
                        try
                        {
                            outcome = await _attachmentsViewModel.DeleteAttachmentAsync(attachment, App.CurrentUser?.Id);
                            await RefreshCaseDataAsync();
                        }
                        finally
                        {
                            SetStatus(outcome?.Deleted == true ? StatusDeleted : StatusReady);
                        }
                    }, "جاري حذف المرفق...");

                    UpdateCaseActionControlsState();

                    if (!string.IsNullOrEmpty(outcome?.ManagedFileDeleteWarning))
                    {
                        WpfMessageBox.Show(outcome.ManagedFileDeleteWarning, "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }

                    if (outcome?.Deleted == true)
                    {
                        _notificationService.ShowSuccess("تم حذف المرفق بنجاح");
                    }
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"حدث خطأ أثناء حذف المرفق:\n{ex.Message}", "خطأ في حذف المرفق", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isDeletingAttachment = false;
            }
        }

        private void OpenCaseFolderButton_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null || _editorViewModel.SelectedCase.Id <= 0)
            {
                WpfMessageBox.Show("يرجى اختيار شكوى محفوظة أولاً لفتح مجلد المرفقات الخاص بها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                if (!_attachmentsViewModel.TryOpenCaseFolder(_editorViewModel.SelectedCase.Id, out var errorMessage))
                {
                    WpfMessageBox.Show(
                        errorMessage ?? "مجلد مرفقات الشكوى غير موجود حالياً على الجهاز.",
                        "مجلد الشكوى غير موجود",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر فتح مجلد الشكوى:\n{ex.Message}", "خطأ في فتح المجلد", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void MoveAttachmentButton_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null || _editorViewModel.SelectedCase.Id <= 0)
            {
                WpfMessageBox.Show("يرجى اختيار شكوى محفوظة أولاً لنقل أحد مرفقاتها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                WpfMessageBox.Show("يرجى اختيار مرفق من الجدول أولاً لنقله إلى شكوى أخرى.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

            try
            {
                var moveDialog = new MoveAttachmentDialog(
                    attachment,
                    _editorViewModel.SelectedCase.Id,
                    _editorViewModel.SelectedCase.CustomerName,
                    _caseService,
                    _attachmentsViewModel.FileManager,
                    currentUserId)
                {
                    Owner = this
                };

                if (moveDialog.ShowDialog() == true && moveDialog.SelectedTargetCase != null)
                {
                    var targetCase = moveDialog.SelectedTargetCase;
                    await RefreshCaseDataAsync();
                    UpdateCaseActionControlsState();
                    SetStatus($"تم نقل المرفق إلى الشكوى رقم {targetCase.Id}");
                    _notificationService.ShowSuccess(
                        "تم نقل المرفق بنجاح",
                        $"تم نقل المرفق '{attachment.FileName}' إلى الشكوى رقم {targetCase.Id} ({targetCase.CustomerName}).");
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر نقل المرفق '{attachment.FileName}':\n{ex.Message}", "خطأ في نقل المرفق", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BackupAttachmentsZipButton_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null || _editorViewModel.SelectedCase.Id <= 0)
            {
                WpfMessageBox.Show("يرجى اختيار شكوى محفوظة أولاً لعمل نسخة مضغوطة لمرفقاتها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var result = await AttachmentZipBackupHelper.BackupCaseAttachmentsToZipAsync(
                    this,
                    _editorViewModel.SelectedCase.Id,
                    _caseService,
                    _attachmentsViewModel.FileManager,
                    SetStatus,
                    AttachmentsPanel.AttachActionButton,
                    AttachmentsPanel.MoveActionButton,
                    AttachmentsPanel.BackupZipActionButton,
                    AttachmentsPanel.DeleteActionButton);

                if (result?.Success == true)
                {
                    _notificationService.ShowSuccess(
                        "تم نسخ المرفقات بنجاح",
                        $"تم ضغط {result.ArchivedCount} مرفق في ملف ZIP بنجاح.");
                }
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                WpfMessageBox.Show($"حدث خطأ أثناء عمل نسخة مضغوطة للمرفقات:\n{ex.Message}", "خطأ في النسخ الاحتياطي للمرفقات", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void AttachmentDetailsButton_Click(object? sender, EventArgs e)
        {
            _ = OpenSelectedAttachmentDetailsAsync(showSelectionWarning: true);
        }

        private async Task OpenSelectedAttachmentDetailsAsync(bool showSelectionWarning)
        {
            if (_isOpeningAttachmentDetails) return;

            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                if (showSelectionWarning)
                {
                    WpfMessageBox.Show("يرجى اختيار مرفق من الجدول أولاً لعرض تفاصيله.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }

            _isOpeningAttachmentDetails = true;
            try
            {
                var detailsWindow = new AttachmentDetailsWindow(
                    attachment,
                    _attachmentsViewModel.FileManager,
                    _caseService,
                    _editorViewModel.SelectedCase?.CustomerName)
                {
                    Owner = this
                };
                detailsWindow.ShowDialog();

                if (detailsWindow.AttachmentMoved && detailsWindow.MovedToCase != null)
                {
                    var targetCase = detailsWindow.MovedToCase;
                    await RefreshCaseDataAsync();
                    UpdateCaseActionControlsState();
                    SetStatus($"تم نقل المرفق إلى الشكوى رقم {targetCase.Id}");
                    _notificationService.ShowSuccess(
                        "تم نقل المرفق بنجاح",
                        $"تم نقل المرفق '{attachment.FileName}' إلى الشكوى رقم {targetCase.Id} ({targetCase.CustomerName}).");
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر فتح تفاصيل المرفق '{attachment.FileName}'.\n\nالتفاصيل: {ex.Message}", "خطأ في عرض تفاصيل المرفق", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isOpeningAttachmentDetails = false;
            }
        }

        // ============================================================
        // Correspondences Panel & Pending Correspondences Handlers
        // ============================================================
        private async void CorrespondenceButton_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى لإضافة مراسلة");
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

            try
            {
                var correspondenceDialog = _serviceProvider.GetRequiredService<CorrespondenceDialog>();
                correspondenceDialog.Owner = this;
                if (correspondenceDialog.ShowDialog() == true)
                {
                    using (BusyScope.Enter(
                        CorrespondencesPanel.AddActionButton,
                        CorrespondencesPanel.EditActionButton,
                        CorrespondencesPanel.DeleteActionButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        var correspondenceAdded = false;
                        SetStatus(StatusSaving);
                        try
                        {
                            var correspondence = new Correspondence
                            {
                                CaseId = _editorViewModel.SelectedCase.Id,
                                ManualReferenceNumber = correspondenceDialog.ManualReferenceNumber,
                                Sender = correspondenceDialog.Sender,
                                Receiver = correspondenceDialog.Receiver,
                                Subject = correspondenceDialog.Subject,
                                MessageContent = correspondenceDialog.MessageContent,
                                SentDate = correspondenceDialog.SentDate,
                                DateReceived = correspondenceDialog.DateReceived,
                                ResponseContent = correspondenceDialog.ResponseContent,
                                ResponseDate = correspondenceDialog.ResponseDate,
                                RequiresReply = correspondenceDialog.RequiresReply,
                                ExpectedReplyDate = correspondenceDialog.ExpectedReplyDate,
                                CreatedById = correspondenceDialog.SelectedAuthorEmployeeId
                            };

                            await _correspondencesViewModel.AddCorrespondenceAsync(
                                correspondence,
                                currentUserId,
                                correspondenceDialog.SelectedAuthorEmployeeId);

                            await RefreshCaseDataAsync();
                            await LoadPendingCorrespondencesCountAsync();
                            correspondenceAdded = true;
                            _notificationService.ShowSuccess("تم إضافة المراسلة بنجاح");
                        }
                        finally
                        {
                            SetStatus(correspondenceAdded ? StatusAdded : StatusReady);
                        }
                    }, "جاري إضافة المراسلة...");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowDatabaseError("إضافة المراسلة", ex);
            }
        }

        private async void EditCorrespondenceButton_Click(object? sender, EventArgs e)
        {
            await EditSelectedCorrespondenceAsync(showSelectionWarning: true);
        }

        private async Task EditSelectedCorrespondenceAsync(bool showSelectionWarning)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                if (showSelectionWarning)
                {
                    WpfMessageBox.Show("يرجى اختيار شكوى أولاً قبل تعديل المراسلة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }

            if (CorrespondencesPanel.SelectedCorrespondence is not Correspondence selectedCorrespondence)
            {
                if (showSelectionWarning)
                {
                    WpfMessageBox.Show("يرجى اختيار مراسلة من الجدول للتعديل.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

            try
            {
                var correspondenceDialog = _serviceProvider.GetRequiredService<CorrespondenceDialog>();
                correspondenceDialog.LoadForEdit(selectedCorrespondence);
                correspondenceDialog.Owner = this;

                if (correspondenceDialog.ShowDialog() == true)
                {
                    var updatedPayload = new Correspondence
                    {
                        Id = selectedCorrespondence.Id,
                        CaseId = selectedCorrespondence.CaseId,
                        ManualReferenceNumber = correspondenceDialog.ManualReferenceNumber,
                        Sender = correspondenceDialog.Sender,
                        Receiver = correspondenceDialog.Receiver,
                        Subject = correspondenceDialog.Subject,
                        MessageContent = correspondenceDialog.MessageContent,
                        DateReceived = correspondenceDialog.DateReceived,
                        ResponseContent = correspondenceDialog.ResponseContent,
                        ResponseDate = correspondenceDialog.ResponseDate,
                        RequiresReply = correspondenceDialog.RequiresReply,
                        ExpectedReplyDate = correspondenceDialog.ExpectedReplyDate
                    };

                    using (BusyScope.Enter(
                        CorrespondencesPanel.AddActionButton,
                        CorrespondencesPanel.EditActionButton,
                        CorrespondencesPanel.DeleteActionButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        var correspondenceSaved = false;
                        SetStatus(StatusSaving);
                        try
                        {
                            await _correspondencesViewModel.UpdateCorrespondenceAsync(
                                updatedPayload,
                                currentUserId,
                                correspondenceDialog.SelectedAuthorEmployeeId);

                            await RefreshCaseDataAsync();
                            await LoadPendingCorrespondencesCountAsync();
                            correspondenceSaved = true;
                            _notificationService.ShowSuccess("تم تعديل المراسلة بنجاح");
                        }
                        finally
                        {
                            SetStatus(correspondenceSaved ? StatusSaved : StatusReady);
                        }
                    }, "جاري حفظ تعديلات المراسلة...");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowDatabaseError("تعديل المراسلة", ex);
            }
        }

        private async void DeleteCorrespondenceButton_Click(object? sender, EventArgs e)
        {
            if (_isDeletingCorrespondence) return;

            if (CorrespondencesPanel.SelectedCorrespondence is not Correspondence correspondence)
            {
                _notificationService.ShowWarning("يرجى اختيار مراسلة للحذف");
                return;
            }

            _isDeletingCorrespondence = true;
            try
            {
                if (ArabicConfirmDialog.Confirm(
                    this,
                    "تأكيد نقل المراسلة إلى سلة المحذوفات",
                    $"هل أنت متأكد من نقل المراسلة رقم '{correspondence.YearlySequenceNumber}' إلى سلة المحذوفات؟\n\nيمكن لمدير النظام استرجاعها لاحقاً، ولن يُعاد استخدام الرقم السنوي للمراسلة.",
                    confirmButtonText: "نعم، نقل لسلة المحذوفات",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Warning,
                    isDestructive: true))
                {
                    using (BusyScope.Enter(
                        CorrespondencesPanel.AddActionButton,
                        CorrespondencesPanel.EditActionButton,
                        CorrespondencesPanel.DeleteActionButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        var correspondenceDeleted = false;
                        SetStatus(StatusDeleting);
                        try
                        {
                            await _correspondencesViewModel.DeleteCorrespondenceAsync(correspondence.Id, App.CurrentUser?.Id);
                            await RefreshCaseDataAsync();
                            await LoadPendingCorrespondencesCountAsync();
                            correspondenceDeleted = true;
                            _notificationService.ShowSuccess("تم نقل المراسلة إلى سلة المحذوفات بنجاح");
                        }
                        finally
                        {
                            SetStatus(correspondenceDeleted ? StatusDeleted : StatusReady);
                        }
                    }, "جاري نقل المراسلة إلى سلة المحذوفات...");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowDatabaseError("حذف المراسلة", ex);
            }
            finally
            {
                _isDeletingCorrespondence = false;
            }
        }

        private async void ShowAllCases_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var allCasesWindow = _serviceProvider.GetRequiredService<AllCasesWindow>();
                allCasesWindow.Owner = this;
                allCasesWindow.ShowDialog();
                if (allCasesWindow.HasChanges)
                {
                    await LoadInitialDataAsync(StatusSaved);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة جميع الشكاوى", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private void MonthlyReportMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var reportDialog = _serviceProvider.GetRequiredService<MonthlyReportDialog>();
                reportDialog.Owner = this;
                reportDialog.ShowDialog();
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open MonthlyReportDialog from MainWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService.ShowError(
                    "فشل في فتح نافذة التقرير الإداري الشهري",
                    detail,
                    "حاول مرة أخرى أو راجع سجل النظام");
            }
        }

        private void FlexibleReportBuilderMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var builderWindow = _serviceProvider.GetRequiredService<FlexibleReportBuilderWindow>();
                builderWindow.Owner = this;
                builderWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open FlexibleReportBuilderWindow from MainWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService.ShowError(
                    "فشل في فتح منشئ تقارير Excel المرنة",
                    detail,
                    "حاول مرة أخرى أو راجع سجل النظام");
            }
        }

        private async void ImportExcelMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var importWindow = _serviceProvider.GetRequiredService<ExcelImportWindow>();
                importWindow.Owner = this;
                importWindow.ShowDialog();
                if (importWindow.HasImportedCases)
                {
                    await LoadInitialDataAsync(StatusSaved);
                }
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open ExcelImportWindow from MainWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService.ShowError("فشل في فتح نافذة الاستيراد من Excel", detail, "تأكد من صلاحيات المدير وحاول مرة أخرى");
            }
        }

        private async Task LoadPendingCorrespondencesCountAsync()
        {
            try
            {
                await _correspondencesViewModel.RefreshPendingCountAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    if (PendingCorrespondencesTextBlock != null)
                    {
                        PendingCorrespondencesTextBlock.Text = _correspondencesViewModel.PendingButtonLabel;
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadPendingCorrespondencesCountAsync error: {ex.Message}");
            }
        }

        private async void MyWorkButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase) return;

            try
            {
                var myWorkWindow = _serviceProvider.GetRequiredService<MyWorkWindow>();
                myWorkWindow.Owner = this;
                var dialogResult = myWorkWindow.ShowDialog();

                if (dialogResult == true && myWorkWindow.SelectedCaseIdToOpen is int targetCaseId && targetCaseId > 0)
                {
                    if (myWorkWindow.SelectedCorrespondenceIdToOpen is int corrId && corrId > 0)
                    {
                        await NavigateToCaseCorrespondenceAsync(targetCaseId, corrId);
                    }
                    else
                    {
                        await SwitchToCaseAsync(targetCaseId);
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("تعذر فتح قائمة «المطلوب مني»", ex.Message);
            }
        }

        private async void PendingCorrespondencesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase) return;

            try
            {
                var pendingWindow = _serviceProvider.GetRequiredService<PendingCorrespondencesWindow>();
                pendingWindow.Owner = this;
                var dialogResult = pendingWindow.ShowDialog();

                if (pendingWindow.HasChanges && _editorViewModel.SelectedCase != null)
                {
                    await RefreshCaseDataAsync();
                }

                await LoadPendingCorrespondencesCountAsync();

                if (dialogResult == true && pendingWindow.SelectedCorrespondenceToOpen != null)
                {
                    await NavigateToCaseCorrespondenceAsync(
                        pendingWindow.SelectedCorrespondenceToOpen.CaseId,
                        pendingWindow.SelectedCorrespondenceToOpen.CorrespondenceId);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة المراسلات بانتظار الرد", ex.Message);
            }
        }

        private async Task NavigateToCaseCorrespondenceAsync(int caseId, int correspondenceId)
        {
            if (_isRestoringDatabase) return;

            if (_editorViewModel.SelectedCase?.Id != caseId && !await ConfirmUnsavedChangesBeforeNavigationAsync())
            {
                return;
            }

            if (_listFilterViewModel.AllCaseItems.All(c => c.Id != caseId))
            {
                var freshItems = await _caseService.GetCaseListItemsAsync(includeSummaryDetails: false);
                var sqlCounts = await _listFilterViewModel.LoadQuickFilterChipCountsAsync();
                SyncViewModelFromSidebarControls();
                _listFilterViewModel.AllCaseItems = _listFilterViewModel.IsMonthlyGroupingEnabled
                    ? CaseListFilterViewModel.SortCaseListItemsForMonthlyGrouping(freshItems, _listFilterViewModel.SortBy)
                    : CaseListFilterViewModel.SortCaseListItems(freshItems, _listFilterViewModel.SortBy);
                RefreshResponsibleEmployeeFilterOptions();
                ApplyQuickFilterChipCounts(sqlCounts);
                UpdateCasesList();
            }

            if (_listFilterViewModel.AllCaseItems.All(c => c.Id != caseId))
            {
                WpfMessageBox.Show(
                    "الشكوى المرتبطة بهذه المراسلة غير موجودة حالياً في قاعدة البيانات.",
                    "الشكوى غير موجودة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            bool isVisibleInSidebar = CasesListBox.Items.OfType<CaseListItem>().Any(c => c.Id == caseId);
            if (!isVisibleInSidebar)
            {
                _quickSearchDebounceTimer.Stop();
                _listFilterViewModel.ClearAllFilters();
                SyncSidebarControlsFromViewModel();
                UpdateQuickFilterChipStyles();
                UpdateCasesList();
                UpdateFilterIndicators();
            }

            await SwitchToCaseAsync(caseId);
            if (_editorViewModel.SelectedCase?.Id != caseId) return;

            if (CasesListBox.Items.OfType<CaseListItem>().FirstOrDefault(c => c.Id == caseId) is CaseListItem visibleCase)
            {
                CasesListBox.ScrollIntoView(visibleCase);
            }

            if (CaseDetailsTabControl != null && CorrespondencesTabItem != null)
            {
                CaseDetailsTabControl.SelectedItem = CorrespondencesTabItem;
            }

            CorrespondencesPanel.SelectAndScrollTo(correspondenceId);
        }

        private async void AdvancedSearchButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var advancedSearchWindow = _serviceProvider.GetRequiredService<AdvancedSearchWindow>();
                advancedSearchWindow.Owner = this;
                if (advancedSearchWindow.ShowDialog() == true)
                {
                    var results = advancedSearchWindow.SearchResults ?? new List<Case>();
                    SyncViewModelFromSidebarControls();
                    _listFilterViewModel.AdvancedSearchResults = CaseListFilterViewModel.SortCaseList(results, _listFilterViewModel.SortBy);
                    UpdateCasesList();

                    if (advancedSearchWindow.SelectedCase != null)
                    {
                        await SwitchToCaseAsync(advancedSearchWindow.SelectedCase.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة البحث المتقدم", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private async void BackupButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;

            await _loadingService.ExecuteWithLoadingAsync(async () =>
            {
                try
                {
                    var backupService = _serviceProvider.GetRequiredService<IBackupService>();
                    await backupService.CreateBackupAsync();
                    RefreshExternalBackupReminder();
                    _notificationService.ShowSuccess("تم إنشاء نسخة قاعدة البيانات الاحتياطية بنجاح");
                }
                catch (UnauthorizedAccessException ex)
                {
                    WpfMessageBox.Show(ex.Message, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                catch (Exception ex)
                {
                    _notificationService.ShowFileError("إنشاء النسخة الاحتياطية", ex);
                }
            }, "جاري إنشاء النسخة الاحتياطية...");
        }

        // ============================================================
        // Export, PDF & Printing Handlers (via CaseExportPrintCoordinator)
        // ============================================================
        private List<CaseListItem> GetCurrentlyDisplayedCaseItems()
        {
            return CasesListBox == null
                ? new List<CaseListItem>()
                : CasesListBox.Items.OfType<CaseListItem>().ToList();
        }

        private async Task<List<Case>> LoadCurrentlyDisplayedFullCasesAsync(CancellationToken cancellationToken = default)
        {
            var ids = GetCurrentlyDisplayedCaseItems().Select(c => c.Id).ToList();
            return ids.Count == 0
                ? new List<Case>()
                : await _caseService.GetCasesByIdsForExportAsync(ids, cancellationToken);
        }

        private void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var displayedIds = GetCurrentlyDisplayedCaseItems().Select(c => c.Id).ToList();
                if (displayedIds.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً للتصدير");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "تصدير البيانات",
                    Filter = "ملف Excel (*.xlsx)|*.xlsx|ملف CSV (*.csv)|*.csv",
                    FilterIndex = 1,
                    DefaultExt = ".xlsx",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultTabularExportFileName()
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var target = CaseExportPrintCoordinator.ResolveTabularExportTarget(
                    saveFileDialog.FileName,
                    saveFileDialog.FilterIndex);

                SyncViewModelFromSidebarControls();
                var filterSummary = _listFilterViewModel.BuildActiveFilterSummaryForPdf();

                var progressDialog = new ExportProgressDialog(
                    target.ExportAsCsv ? "تصدير البيانات إلى CSV" : "تصدير البيانات إلى Excel (مؤشرات وتفاصيل)",
                    async (progress, token) =>
                    {
                        progress.Report(new ExportProgressInfo
                        {
                            ProcessedRows = 0,
                            TotalRows = displayedIds.Count,
                            StageMessage = "جاري قراءة تفاصيل الشكاوى للتصدير...",
                            IsIndeterminate = true
                        });
                        var fullCases = await _caseService.GetCasesByIdsForExportAsync(displayedIds, token);
                        return await _exportPrintCoordinator.ExportCasesTabularAsync(
                            fullCases,
                            target.ResolvedFilePath,
                            target.ExportAsCsv,
                            progress,
                            token,
                            reportTitle: "ملخص مؤشرات الشكاوى المعروضة",
                            filterSummary: filterSummary);
                    })
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService.ShowWarning("تم إلغاء عملية التصدير ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService.ShowError(
                            "تعذر حفظ ملف التصدير",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Excel)، برجاء إغلاقه والمحاولة مرة أخرى.",
                            "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
                        return;
                    }

                    _notificationService.ShowFileError("تصدير البيانات", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    _notificationService.ShowSuccess($"تم تصدير {displayedIds.Count} شكوى بنجاح إلى {target.ResolvedFilePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowFileError("تصدير البيانات", ex);
            }
        }

        private async void ExportSingleCaseWord_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصدير بطاقتها بصيغة Word");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(ExportSingleCaseWordButton))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ بطاقة الشكوى بصيغة Word",
                    Filter = "مستند Word (*.docx)|*.docx",
                    DefaultExt = ".docx",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultCaseCardWordFileName(fullCase)
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsureDocxExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportSingleCaseWordButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء بطاقة الشكوى بصيغة Word...");
                    try
                    {
                        await _exportPrintCoordinator.ExportSingleCaseWordAsync(fullCase, filePath, actorId: App.CurrentUser?.Id);
                        _notificationService.ShowSuccess(
                            "تم تصدير بطاقة الشكوى بصيغة Word بنجاح",
                            $"تم حفظ بطاقة الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} في:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء بطاقة الشكوى بصيغة Word...");
            }
            catch (IOException)
            {
                SetStatus(StatusReady);
                _notificationService.ShowError(
                    "تعذر حفظ ملف Word",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Microsoft Word)، يرجى إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير بطاقة الشكوى بصيغة Word", ex);
            }
        }

        private void ExportManagementSummaryWord_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var displayedIds = GetCurrentlyDisplayedCaseItems().Select(c => c.Id).ToList();
                if (displayedIds.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً لتصدير الملخص الإداري");
                    return;
                }

                SyncViewModelFromSidebarControls();
                var filterSummary = _listFilterViewModel.BuildActiveFilterSummaryForPdf();

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ الملخص الإداري للشكاوى بصيغة Word",
                    Filter = "مستند Word (*.docx)|*.docx",
                    DefaultExt = ".docx",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultManagementSummaryWordFileName()
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsureDocxExtension(saveFileDialog.FileName);

                var progressDialog = new ExportProgressDialog(
                    "تصدير الملخص الإداري بصيغة Word",
                    async (progress, token) =>
                    {
                        var filteredCases = await _caseService.GetCasesByIdsForExportAsync(displayedIds, token);
                        return await _exportPrintCoordinator.ExportManagementSummaryWordAsync(
                            filteredCases,
                            filePath,
                            reportTitle: "الملخص الإداري للشكاوى المعروضة",
                            filterSummary: filterSummary,
                            statistics: null,
                            progress: progress,
                            cancellationToken: token,
                            actorId: App.CurrentUser?.Id);
                    })
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService.ShowWarning("تم إلغاء تصدير الملخص الإداري ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService.ShowError(
                            "تعذر حفظ ملف Word",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Microsoft Word)، يرجى إغلاقه والمحاولة مرة أخرى.",
                            "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
                        return;
                    }

                    _notificationService.ShowFileError("تصدير الملخص الإداري بصيغة Word", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    _notificationService.ShowSuccess(
                        "تم تصدير الملخص الإداري Word بنجاح",
                        $"تم تصدير {displayedIds.Count} شكوى إلى:\n{filePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowFileError("تصدير الملخص الإداري بصيغة Word", ex);
            }
        }

        private async void GenerateWordLetter_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لإنشاء خطاب Word من قالب");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(GenerateWordLetterButton))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var dialog = _serviceProvider.GetRequiredService<GenerateWordLetterDialog>();
                dialog.Owner = this;
                dialog.SetComplaintContext(fullCase);

                if (dialog.ShowDialog() == true && dialog.GenerationResult != null)
                {
                    var res = dialog.GenerationResult;
                    if (dialog.HasDataChanges)
                    {
                        await SelectCaseAsync(fullCase.Id);
                        await LoadPendingCorrespondencesCountAsync();
                    }

                    var details = $"تم حفظ الخطاب في:\n{res.OutputFilePath}";
                    if (res.LoggedCorrespondence != null)
                    {
                        details += $"\nتم تسجيل المراسلة الصادرة رقم {res.LoggedCorrespondence.YearlySequenceNumber}";
                    }
                    if (res.AddedAttachment != null)
                    {
                        details += $"\nتم إرفاق الملف بالشكوى: {res.AddedAttachment.FileName}";
                    }

                    _notificationService.ShowSuccess("تم إنشاء خطاب Word بنجاح", details);
                }
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("إنشاء خطاب Word من قالب", ex);
            }
        }

        private async void ExportCaseDossier_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصدير ملفها الشامل");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(ExportCaseDossierButton))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ ملف الشكوى الشامل (ZIP)",
                    Filter = "حزمة ملف الشكوى المضغوطة (*.zip)|*.zip",
                    DefaultExt = ".zip",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultCaseDossierZipFileName(fullCase)
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsureZipExtension(saveFileDialog.FileName);
                CaseDossierExportResult? dossierResult = null;

                var progressDialog = new ExportProgressDialog(
                    "تصدير ملف الشكوى الشامل (ZIP)",
                    async (progress, token) =>
                    {
                        dossierResult = await _exportPrintCoordinator.ExportCaseDossierAsync(fullCase, filePath, progress, token);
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
                            $"تم تصدير ملف الشكوى الشامل مع تنبيه: تعذر تضمين {dossierResult.MissingOrUnreadableAttachments.Count + dossierResult.SkippedBlockedFiles.Count} ملف (التفاصيل في ملخص_حزمة_الشكوى.txt).");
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
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير ملف الشكوى الشامل", ex);
            }
        }

        private async void ExportSingleCasePdf_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصديرها بصيغة PDF");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(ExportSingleCasePdfButton))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير الشكوى بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultSingleCasePdfFileName(fullCase.Id)
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportSingleCasePdfButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير PDF...");
                    try
                    {
                        await _exportPrintCoordinator.ExportSingleCasePdfAsync(fullCase, filePath, App.CurrentUser?.Id);
                        _notificationService.ShowSuccess("تم تصدير تقرير PDF بنجاح", $"تم حفظ تقرير الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} في:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء تقرير الشكوى بصيغة PDF...");
            }
            catch (IOException)
            {
                SetStatus(StatusReady);
                _notificationService.ShowError(
                    "تعذر حفظ ملف PDF",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Edge أو Adobe Reader)، برجاء إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير تقرير الشكوى بصيغة PDF", ex);
            }
        }

        private async void ExportFilteredCasesPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var displayedIds = GetCurrentlyDisplayedCaseItems().Select(c => c.Id).ToList();
                if (displayedIds.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً لتصديرها إلى PDF");
                    return;
                }

                SyncViewModelFromSidebarControls();
                var filterSummary = _listFilterViewModel.BuildActiveFilterSummaryForPdf();

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير ملخص الشكاوى المفلترة بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultFilteredCasesPdfFileName()
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsurePdfExtension(saveFileDialog.FileName);

                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير PDF...");
                    try
                    {
                        var filteredCases = await _caseService.GetCasesByIdsForExportAsync(displayedIds);
                        await _exportPrintCoordinator.ExportFilteredCasesPdfAsync(
                            filteredCases,
                            filePath,
                            filterSummary,
                            App.CurrentUser?.Id);
                        _notificationService.ShowSuccess("تم تصدير تقرير PDF بنجاح", $"تم تصدير {filteredCases.Count} شكوى إلى:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء تقرير ملخص الشكاوى بصيغة PDF...");
            }
            catch (IOException)
            {
                SetStatus(StatusReady);
                _notificationService.ShowError(
                    "تعذر حفظ ملف PDF",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Edge أو Adobe Reader)، برجاء إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير ملخص الشكاوى بصيغة PDF", ex);
            }
        }

        private async void ExportCaseCorrespondencesPdf_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصدير مراسلاتها بصيغة PDF");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(CorrespondencesPanel.ExportPdfActionButton))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var correspondences = fullCase.Correspondences?.ToList() ?? new List<Correspondence>();
                if (correspondences.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد مراسلات مسجلة لهذه الشكوى لتصديرها إلى PDF");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير مراسلات الشكوى بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultCaseCorrespondencesPdfFileName(fullCase.Id)
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(CorrespondencesPanel.ExportPdfActionButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير المراسلات PDF...");
                    try
                    {
                        await _exportPrintCoordinator.ExportCaseCorrespondencesPdfAsync(
                            fullCase,
                            correspondences,
                            filePath,
                            App.CurrentUser?.Id);
                        _notificationService.ShowSuccess("تم تصدير تقرير المراسلات بنجاح", $"تم تصدير {correspondences.Count} مراسلة إلى:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء تقرير المراسلات بصيغة PDF...");
            }
            catch (IOException)
            {
                SetStatus(StatusReady);
                _notificationService.ShowError(
                    "تعذر حفظ ملف PDF",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Edge أو Adobe Reader)، برجاء إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير تقرير المراسلات بصيغة PDF", ex);
            }
        }

        private async void ExportAllCorrespondencesPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                List<Correspondence> correspondences = new();
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus(StatusLoading);
                    try { correspondences = await _exportPrintCoordinator.GetAllCorrespondencesAsync(); }
                    finally { SetStatus(StatusReady); }
                }, "جاري تحميل المراسلات...");

                if (correspondences.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد مراسلات مسجلة في النظام لتصديرها إلى PDF");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير المراسلات بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultAllCorrespondencesPdfFileName()
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsurePdfExtension(saveFileDialog.FileName);

                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير المراسلات PDF...");
                    try
                    {
                        await _exportPrintCoordinator.ExportAllCorrespondencesPdfAsync(
                            correspondences,
                            filePath,
                            App.CurrentUser?.Id);
                        _notificationService.ShowSuccess("تم تصدير تقرير المراسلات بنجاح", $"تم تصدير {correspondences.Count} مراسلة إلى:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء تقرير المراسلات بصيغة PDF...");
            }
            catch (IOException)
            {
                SetStatus(StatusReady);
                _notificationService.ShowError(
                    "تعذر حفظ ملف PDF",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Edge أو Adobe Reader)، برجاء إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير تقرير المراسلات بصيغة PDF", ex);
            }
        }

        private async Task<Case> LoadFullCaseForPrintAsync(int caseId, Case fallbackCase)
        {
            Case fullCase = fallbackCase;
            await _loadingService.ExecuteWithLoadingAsync(async () =>
            {
                await _caseDataLoadLock.WaitAsync();
                try
                {
                    fullCase = await _exportPrintCoordinator.LoadFullCaseForPrintAsync(caseId, fallbackCase);
                }
                finally
                {
                    _caseDataLoadLock.Release();
                }
            }, "جاري تجهيز التقرير للطباعة...");

            return fullCase;
        }

        private async void PrintAllCasesButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var displayedCases = await LoadCurrentlyDisplayedFullCasesAsync();
                if (displayedCases.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً للطباعة");
                    return;
                }

                var printPreviewWindow = new PrintPreviewWindow(_exportPrintCoordinator.PrintService, displayedCases)
                {
                    Owner = this
                };
                printPreviewWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في طباعة قائمة الشكاوى", ex.Message, "تأكد من إعدادات الطباعة وحاول مرة أخرى");
            }
        }

        // ============================================================
        // Case Card, Quick Actions & Window Lifecycle
        // ============================================================
        private async void CaseCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is Border border && border.DataContext is CaseListItem caseItem)
            {
                e.Handled = true;
                try
                {
                    await SwitchToCaseAsync(caseItem.Id);
                }
                catch (Exception ex)
                {
                    _notificationService.ShowError("خطأ في تحميل بيانات الشكوى", ex.Message);
                }
            }
        }

        private async void QuickView_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button && button.Tag is int caseId)
            {
                try
                {
                    await SwitchToCaseAsync(caseId);
                    if (_editorViewModel.SelectedCase?.Id == caseId)
                    {
                        _notificationService.ShowInfo("تم عرض تفاصيل الشكوى");
                    }
                }
                catch (Exception ex)
                {
                    _notificationService.ShowError("خطأ في عرض تفاصيل الشكوى", ex.Message);
                }
            }
        }

        private async void QuickEdit_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button && button.Tag is int caseId)
            {
                try
                {
                    await SwitchToCaseAsync(caseId);
                    if (_editorViewModel.SelectedCase?.Id != caseId) return;

                    var selectedCase = _editorViewModel.SelectedCase;

                    if (selectedCase != null)
                    {
                        var caseDetailWindow = new CaseDetailWindow(
                            _caseService,
                            _serviceProvider.GetRequiredService<IEmployeeService>(),
                            _attachmentsViewModel.FileManager,
                            selectedCase,
                            _serviceProvider.GetService<ISettingsService>(),
                            lookupManagementService: _lookupManagementService,
                            meterFaultService: _serviceProvider.GetService<ICaseMeterFaultService>(),
                            technicalDetailsService: _serviceProvider.GetService<ICaseTechnicalDetailsService>())
                        {
                            Owner = this
                        };

                        var saved = caseDetailWindow.ShowDialog() == true;
                        if (saved || caseDetailWindow.HasChildChanges)
                        {
                            await RefreshCasesPreservingFiltersAsync(StatusSaved, selectCaseId: caseId);
                        }
                    }
                }
                catch (Exception ex)
                {
                    SetStatus(StatusReady);
                    _notificationService.ShowError("فشل في فتح نافذة التعديل", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
                }
            }
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            this.Closing += MainWindow_Closing;
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_allowClose)
            {
                if (_isNavigatingToDashboard && System.Windows.Application.Current != null)
                {
                    System.Windows.Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                }
                return;
            }

            if (_isClosingInProgress)
            {
                e.Cancel = true;
                return;
            }

            if (_editorViewModel.IsSaving)
            {
                e.Cancel = true;
                _shutdownAfterClose = false;
                _isNavigatingToDashboard = false;
                WpfMessageBox.Show(
                    "جاري حفظ التغييرات حالياً، يرجى الانتظار لحظات حتى ينتهي الحفظ ثم المحاولة مرة أخرى.",
                    "حفظ قيد التنفيذ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (HasAnyUnsavedChanges())
            {
                e.Cancel = true;
                _isClosingInProgress = true;

                var choice = ArabicConfirmDialog.ShowThreeChoice(
                    this,
                    "تغييرات غير محفوظة",
                    "توجد تعديلات غير محفوظة على الشكوى الحالية.\nهل ترغب في حفظ التغييرات قبل الإغلاق؟",
                    primaryButtonText: "حفظ التغييرات",
                    secondaryButtonText: "تجاهل والإغلاق",
                    cancelButtonText: "رجوع",
                    tone: ArabicConfirmTone.Warning,
                    isPrimaryDestructive: false,
                    isSecondaryDestructive: true);

                if (choice == ArabicConfirmResult.Cancel)
                {
                    _isClosingInProgress = false;
                    _shutdownAfterClose = false;
                    _isNavigatingToDashboard = false;
                    return;
                }

                if (choice == ArabicConfirmResult.Secondary)
                {
                    _editorViewModel.HasUnsavedChanges = false;
                    TechnicalDetailsPanel?.DiscardUnsavedChanges();
                CaseActionsPanel?.DiscardUnsavedChanges();
                    if (!_isNavigatingToDashboard && !_isSwitchingUser)
                    {
                        _shutdownAfterClose = true;
                        _ = RunExitBackupAndCloseAsync();
                    }
                    else
                    {
                        _allowClose = true;
                        _ = Dispatcher.InvokeAsync(Close);
                    }
                    return;
                }

                _ = SaveAndCloseAsync();
                return;
            }

            if (_isNavigatingToDashboard)
            {
                if (System.Windows.Application.Current != null)
                {
                    System.Windows.Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                }
                _allowClose = true;
                return;
            }

            e.Cancel = true;
            _isClosingInProgress = true;

            if (ArabicConfirmDialog.Confirm(
                this,
                "تأكيد الخروج",
                "هل أنت متأكد من رغبتك في إغلاق النظام؟",
                confirmButtonText: "نعم، خروج",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Question,
                isDestructive: false))
            {
                _shutdownAfterClose = true;
                _ = RunExitBackupAndCloseAsync();
            }
            else
            {
                _isClosingInProgress = false;
                _shutdownAfterClose = false;
            }
        }

        private void RefreshExternalBackupReminder()
        {
            if (ExternalBackupReminderBorder == null || ExternalBackupReminderTextBlock == null) return;

            try
            {
                var backupService = _serviceProvider.GetService<IBackupService>();
                var health = backupService?.GetBackupHealthStatus();
                if (health != null &&
                    health.SecondaryFolderConfigured &&
                    health.IsSecondaryStale &&
                    !string.IsNullOrWhiteSpace(health.ExternalBackupReminderMessage))
                {
                    ExternalBackupReminderTextBlock.Text = health.ExternalBackupReminderMessage;
                    ExternalBackupReminderBorder.ToolTip = health.ExternalBackupReminderMessage;
                    ExternalBackupReminderBorder.Visibility = Visibility.Visible;
                }
                else
                {
                    ExternalBackupReminderTextBlock.Text = string.Empty;
                    ExternalBackupReminderBorder.ToolTip = null;
                    ExternalBackupReminderBorder.Visibility = Visibility.Collapsed;
                }
            }
            catch
            {
                ExternalBackupReminderBorder.Visibility = Visibility.Collapsed;
            }
        }

        private async Task RunExitBackupAndCloseAsync()
        {
            try
            {
                if (System.Windows.Application.Current is App currentApp &&
                    currentApp.ShouldRunGracefulExitBackupOnWindowClose(this))
                {
                    await currentApp.RunGracefulExitBackupAsync(this);
                }
            }
            finally
            {
                _allowClose = true;
                await Dispatcher.InvokeAsync(Close);
            }
        }

        private async Task SaveAndCloseAsync()
        {
            try
            {
                bool saved = await SaveAllPendingChangesAsync(refreshAfterSave: false);
                if (saved)
                {
                    _editorViewModel.HasUnsavedChanges = false;
                    if (!_isNavigatingToDashboard &&
                        !_isSwitchingUser &&
                        System.Windows.Application.Current is App currentApp &&
                        currentApp.ShouldRunGracefulExitBackupOnWindowClose(this))
                    {
                        await currentApp.RunGracefulExitBackupAsync(this);
                    }
                    _allowClose = true;
                    await Dispatcher.InvokeAsync(Close);
                }
                else
                {
                    _isClosingInProgress = false;
                    _shutdownAfterClose = false;
                    _isNavigatingToDashboard = false;
                    WpfMessageBox.Show(
                        "تعذر حفظ التغييرات، لذلك بقيت النافذة مفتوحة.\nيرجى مراجعة البيانات والمحاولة مرة أخرى، أو اختيار الإغلاق بدون حفظ.",
                        "لم يتم حفظ التغييرات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                _isClosingInProgress = false;
                _shutdownAfterClose = false;
                _isNavigatingToDashboard = false;
                WpfMessageBox.Show(
                    $"حدث خطأ أثناء حفظ التغييرات قبل الإغلاق، وبقيت النافذة مفتوحة:\n{ex.Message}",
                    "خطأ في الحفظ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            if (_currentUserSession != null)
            {
                _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
            }

            if (_timer != null)
            {
                _timer.Stop();
                _timer.Tick -= Timer_Tick;
            }
            if (_quickSearchDebounceTimer != null)
            {
                _quickSearchDebounceTimer.Stop();
                _quickSearchDebounceTimer.Tick -= QuickSearchDebounceTimer_Tick;
            }
            if (_caseDataLoadLock.CurrentCount > 0)
            {
                try
                {
                    _caseDataLoadLock.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
            }
            base.OnClosed(e);

            if (_isSwitchingUser) return;

            if (_isNavigatingToDashboard)
            {
                var app = System.Windows.Application.Current;
                try
                {
                    if (app != null) app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    var dashboardWindow = _serviceProvider.GetRequiredService<DashboardWindow>();
                    dashboardWindow.Show();
                }
                finally
                {
                    if (app != null) app.ShutdownMode = ShutdownMode.OnLastWindowClose;
                }
            }
            else if (_shutdownAfterClose || !System.Windows.Application.Current.Windows.OfType<DashboardWindow>().Any())
            {
                System.Windows.Application.Current.Shutdown();
            }
        }

        private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
        {
            var current = child;
            while (current != null)
            {
                if (current is T target) return target;
                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }
    }
}
