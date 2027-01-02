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
        private bool _dashboardShownForNavigation;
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
            AttachmentsPanel.GetAvailableCorrespondences = () => _correspondencesViewModel.Correspondences;
            AttachmentsPanel.AttachRequested += AttachButton_Click;
            AttachmentsPanel.PasteClipboardImageRequested += PasteClipboardImageButton_Click;
            AttachmentsPanel.OpenFileRequested += OpenAttachmentFileButton_Click;
            AttachmentsPanel.OpenLocationRequested += OpenAttachmentLocationButton_Click;
            AttachmentsPanel.DetailsRequested += AttachmentDetailsButton_Click;
            AttachmentsPanel.EditDescriptionRequested += EditAttachmentDescriptionButton_Click;
            AttachmentsPanel.MoveRequested += MoveAttachmentButton_Click;
            AttachmentsPanel.OpenCaseFolderRequested += OpenCaseFolderButton_Click;
            AttachmentsPanel.BackupZipRequested += BackupAttachmentsZipButton_Click;
            AttachmentsPanel.DeleteRequested += DeleteAttachmentButton_Click;
            AttachmentsPanel.LinkToCorrespondenceRequested += AttachmentsPanel_LinkToCorrespondenceRequested;
            AttachmentsPanel.UnlinkFromCorrespondenceRequested += AttachmentsPanel_UnlinkFromCorrespondenceRequested;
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
            CorrespondencesPanel.OpenPaperOriginalRequested += CorrespondencesPanel_OpenPaperOriginalRequested;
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
                BackupMenuItem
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
                || WpfVisualTreeHelper.FindParent<System.Windows.Controls.Primitives.TextBoxBase>(focused) != null
                || WpfVisualTreeHelper.FindParent<PasswordBox>(focused) != null
                || WpfVisualTreeHelper.FindParent<System.Windows.Controls.ComboBox>(focused) != null
                || WpfVisualTreeHelper.FindParent<DatePicker>(focused) != null;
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
            if (PrintCaseMenuItem != null)
            {
                PrintCaseMenuItem.IsEnabled = hasSavedCase;
                PrintCaseMenuItem.ToolTip = state.PrintButtonToolTip;
            }
            if (ExportSingleCaseWordMenuItem != null)
            {
                ExportSingleCaseWordMenuItem.IsEnabled = hasSavedCase;
                ExportSingleCaseWordMenuItem.ToolTip = hasSavedCase
                    ? "تصدير بطاقة الشكوى بصيغة Word (.docx) قابلة للتعديل"
                    : "اختر شكوى من القائمة أولاً لتصدير بطاقتها بصيغة Word";
            }
            if (GenerateWordLetterMenuItem != null)
            {
                GenerateWordLetterMenuItem.IsEnabled = hasSavedCase;
                GenerateWordLetterMenuItem.ToolTip = hasSavedCase
                    ? "إنشاء خطاب Word من قالب قابل للتعديل مع خيار التسجيل التلقائي في المراسلات"
                    : "اختر شكوى من القائمة أولاً لإنشاء خطاب من قالب";
            }
            if (ExportCaseDossierMenuItem != null)
            {
                ExportCaseDossierMenuItem.IsEnabled = hasSavedCase;
                ExportCaseDossierMenuItem.ToolTip = hasSavedCase
                    ? "تصدير ملف الشكوى الشامل بضغطة واحدة (بطاقة Word + المراسلات + المرفقات في ZIP)"
                    : "اختر شكوى من القائمة أولاً لتصدير ملفها الشامل";
            }
            if (ExportSingleCasePdfMenuItem != null)
            {
                ExportSingleCasePdfMenuItem.IsEnabled = hasSavedCase;
                ExportSingleCasePdfMenuItem.ToolTip = state.ExportPdfButtonToolTip;
            }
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


        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            this.Closing += MainWindow_Closing;
        }

        private void MainWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (_allowClose)
            {
                if (_isNavigatingToDashboard)
                {
                    EnsureDashboardWindowShownBeforeClose();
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
                EnsureDashboardWindowShownBeforeClose();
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
            if (AttachmentsPanel != null)
            {
                AttachmentsPanel.EditDescriptionRequested -= EditAttachmentDescriptionButton_Click;
            }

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
                    if (!_dashboardShownForNavigation)
                    {
                        EnsureDashboardWindowShownBeforeClose();
                    }
                }
                finally
                {
                    if (app != null) app.ShutdownMode = ShutdownMode.OnLastWindowClose;
                }
            }
            else if (_shutdownAfterClose || System.Windows.Application.Current == null || !System.Windows.Application.Current.Windows.OfType<DashboardWindow>().Any())
            {
                System.Windows.Application.Current?.Shutdown();
            }
        }

        private void EnsureDashboardWindowShownBeforeClose()
        {
            if (_dashboardShownForNavigation)
            {
                return;
            }

            var app = System.Windows.Application.Current;
            if (app != null)
            {
                app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            }

            ActivateOrCreateDashboardWindow(
                app,
                () => _serviceProvider.GetRequiredService<DashboardWindow>());
            _dashboardShownForNavigation = true;
        }

        internal static DashboardWindow ActivateOrCreateDashboardWindow(
            System.Windows.Application? app,
            Func<DashboardWindow> createDashboard)
        {
            ArgumentNullException.ThrowIfNull(createDashboard);

            var existing = app?.Windows.OfType<DashboardWindow>().FirstOrDefault();
            if (existing != null)
            {
                if (existing.WindowState == WindowState.Minimized)
                {
                    existing.WindowState = WindowState.Normal;
                }

                if (!existing.IsVisible)
                {
                    existing.Show();
                }

                if (app != null)
                {
                    app.MainWindow = existing;
                }

                existing.Activate();
                return existing;
            }

            var dashboardWindow = createDashboard();
            if (app != null)
            {
                app.MainWindow = dashboardWindow;
            }

            dashboardWindow.Show();
            dashboardWindow.Activate();
            return dashboardWindow;
        }

    }
}
