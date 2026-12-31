using CustomerIssuesManager.Converters;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Windows.Media.Effects;
using WpfMessageBox = System.Windows.MessageBox;
using WpfColor = System.Windows.Media.Color;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfCursors = System.Windows.Input.Cursors;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfOrientation = System.Windows.Controls.Orientation;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;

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

        private enum QuickFilterChipMode
        {
            All,
            Active,
            Urgent,
            CurrentMonth
        }

        private static readonly CaseMonthGroupConverter MonthGroupConverter = new();

        private readonly ICaseService _caseService;
        private readonly IServiceProvider _serviceProvider;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly NotificationService _notificationService;
        private readonly LoadingService _loadingService;
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _quickSearchDebounceTimer;
        private readonly SemaphoreSlim _caseDataLoadLock = new(1, 1);
        private volatile bool _isRestoringDatabase;
        private int _selectCaseVersion;
        private QuickFilterChipMode _activeQuickFilterChip = QuickFilterChipMode.All;
        private bool _initialDataLoaded;
        private bool _suppressSelectionChanged;
        private bool _isHandlingSelectionChange;
        private bool _isUpdatingFilters;
        private bool _isLoadingCase;
        private bool _hasUnsavedChanges;
        private bool _isSaving;
        private bool _isDeleting;
        private bool _isDeletingAttachment;
        private bool _isDeletingCorrespondence;
        private bool _isClosingInProgress;
        private bool _allowClose;
        private bool _shutdownAfterClose;
        private bool _isNavigatingToDashboard;
        private bool _isSwitchingUser;
        private bool _yearlySearchPlaceholderInitialized;
        private bool _isOpeningAttachmentDetails;
        private string? _originalSelectedPhone;
        private DateTime? _originalSelectedReceivedDate;
        private DateTime? _originalSelectedLastReadingDate;
        private List<Case> _allCases = new();
        private List<Case>? _advancedSearchResults;
        private List<Case>? _pendingInitialSearchResults;
        private int? _pendingInitialSelectedCaseId;
        private MainWindowInitialFilter? _pendingInitialFilter;
        private List<Employee> _allEmployees = new();
        private List<Employee> _activeEmployees = new();
        private List<IssueCategory> _allCategories = new();
        private List<IssueCategory> _activeCategories = new();
        private Case? _selectedCase;
        private int _selectedCaseIndex = -1;

        public MainWindow(ICaseService caseService, IServiceProvider serviceProvider)
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("MainWindow: Constructor started");
                InitializeComponent();
                System.Diagnostics.Debug.WriteLine("MainWindow: InitializeComponent completed");
                
                _caseService = caseService;
                _serviceProvider = serviceProvider;
                _currentUserSession = serviceProvider.GetService<ICurrentUserSession>();
                _notificationService = new NotificationService(this);
                _loadingService = new LoadingService(this);
                System.Diagnostics.Debug.WriteLine("MainWindow: Services initialized");

                if (_currentUserSession != null)
                {
                    _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
                }

                ApplyCurrentUserAndPermissions();

                // Clamp non-maximized size to screen work area
                this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);

                // Setup timer for clock
                _timer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromSeconds(1)
                };
                _timer.Tick += Timer_Tick;
                _timer.Start();
                Timer_Tick(this, EventArgs.Empty);

                // Setup 200ms debounce timer for instant sidebar search
                _quickSearchDebounceTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(200)
                };
                _quickSearchDebounceTimer.Tick += QuickSearchDebounceTimer_Tick;
                System.Diagnostics.Debug.WriteLine("MainWindow: Timer setup completed");

                // Initialize empty states & disabled editor controls before a case is selected
                UpdateChildGridEmptyStates(0, 0, 0);
                UpdateCaseActionControlsState();

                // Setup keyboard shortcuts
                SetupKeyboardShortcuts();
                System.Diagnostics.Debug.WriteLine("MainWindow: Keyboard shortcuts setup completed");

                // Setup form validation
                SetupFormValidation();
                System.Diagnostics.Debug.WriteLine("MainWindow: Form validation setup completed");

                // Defer initial async data loading until Loaded so constructor stays synchronous and safe
                this.Loaded += MainWindow_Loaded;
                System.Diagnostics.Debug.WriteLine("MainWindow: Constructor completed successfully");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"MainWindow: Constructor error: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"MainWindow: Constructor stack trace: {ex.StackTrace}");
                throw;
            }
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
            _isUpdatingFilters = true;
            try
            {
                _advancedSearchResults = null;
                _activeQuickFilterChip = filter.ActiveOnly
                    ? QuickFilterChipMode.Active
                    : QuickFilterChipMode.All;

                if (!string.IsNullOrWhiteSpace(filter.StatusFilter) && StatusFilterComboBox?.Items != null)
                {
                    SelectComboBoxItemByText(StatusFilterComboBox, filter.StatusFilter);
                }

                if (filter.YearFilter.HasValue && YearComboBox?.Items != null)
                {
                    SelectComboBoxItemByText(YearComboBox, filter.YearFilter.Value.ToString(CultureInfo.InvariantCulture));
                }

                if (filter.MonthFilter.HasValue && MonthComboBox?.Items != null)
                {
                    var monthLabel = CaseNumberHelper.GetMonthFilterOptions()
                        .FirstOrDefault(m => CaseNumberHelper.TryParseMonthFilter(m, out int parsed) && parsed == filter.MonthFilter.Value);
                    if (!string.IsNullOrWhiteSpace(monthLabel))
                    {
                        SelectComboBoxItemByText(MonthComboBox, monthLabel);
                    }
                }

                if (!string.IsNullOrWhiteSpace(filter.AgingBucketFilter) && AgingFilterComboBox?.Items != null)
                {
                    SelectComboBoxItemByText(AgingFilterComboBox, filter.AgingBucketFilter);
                    if (AdvancedFiltersExpander != null)
                    {
                        AdvancedFiltersExpander.IsExpanded = true;
                    }
                }

                if (!string.IsNullOrWhiteSpace(filter.SearchType) && SearchTypeComboBox?.Items != null)
                {
                    SelectComboBoxItemByText(SearchTypeComboBox, filter.SearchType);
                }

                if (!string.IsNullOrWhiteSpace(filter.SearchText) && QuickSearchBox != null)
                {
                    QuickSearchBox.Text = filter.SearchText;
                }
            }
            finally
            {
                _isUpdatingFilters = false;
            }

            SyncQuickFilterChipFromDropdowns();
            ApplyCurrentFilters();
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

                    var currentSort = GetComboBoxSelectedText(SortComboBox);
                    _advancedSearchResults = SortCaseList(initialResults, currentSort);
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
            var id = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;
            if (!id.HasValue || id.Value <= 0)
            {
                userId = 0;
                WpfMessageBox.Show(
                    "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                    "خطأ في الجلسة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return false;
            }

            userId = id.Value;
            return true;
        }

        private void SetCasesListSelectionSilently(Case? item)
        {
            _suppressSelectionChanged = true;
            try
            {
                CasesListBox.SelectedItem = item;
            }
            finally
            {
                _suppressSelectionChanged = false;
            }
        }

        private async Task<bool> ConfirmUnsavedChangesBeforeNavigationAsync()
        {
            if (_selectedCase == null || !_hasUnsavedChanges)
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
                SetCasesListSelectionSilently(_selectedCase);
                return false;
            }

            if (choice == ArabicConfirmResult.Secondary)
            {
                _hasUnsavedChanges = false;
                return true;
            }

            bool saved = await SaveChangesAsync(refreshAfterSave: false);
            if (!saved)
            {
                SetCasesListSelectionSilently(_selectedCase);
                return false;
            }

            _hasUnsavedChanges = false;
            return true;
        }

        private async Task SwitchToCaseAsync(int caseId)
        {
            if (_isRestoringDatabase)
            {
                return;
            }

            if (_selectedCase?.Id == caseId)
            {
                SetCasesListSelectionSilently(_selectedCase);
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
                CurrentUserNameLabel.Text = user != null ? $"👤 {user.Name}" : "غير مسجل";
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

            if (ManageEmployeesMenuItem != null)
            {
                ManageEmployeesMenuItem.Visibility = adminVisibility;
                ManageEmployeesMenuItem.IsEnabled = isAdmin;
            }

            if (ManageCategoriesMenuItem != null)
            {
                ManageCategoriesMenuItem.Visibility = adminVisibility;
                ManageCategoriesMenuItem.IsEnabled = isAdmin;
            }

            if (AuditLogMenuItem != null)
            {
                AuditLogMenuItem.Visibility = adminVisibility;
                AuditLogMenuItem.IsEnabled = isAdmin;
            }

            if (RecycleBinMenuItem != null)
            {
                RecycleBinMenuItem.Visibility = adminVisibility;
                RecycleBinMenuItem.IsEnabled = isAdmin;
            }

            if (BackupMenuItem != null)
            {
                BackupMenuItem.Visibility = adminVisibility;
                BackupMenuItem.IsEnabled = isAdmin;
            }

            if (SettingsMenuItem != null)
            {
                SettingsMenuItem.Visibility = adminVisibility;
                SettingsMenuItem.IsEnabled = isAdmin;
            }

            if (SettingsButton != null)
            {
                SettingsButton.Visibility = adminVisibility;
                SettingsButton.IsEnabled = isAdmin;
            }
        }

        public async Task<bool> EnsureUnsavedChangesResolvedForSwitchAsync()
        {
            if (_selectedCase == null || !_hasUnsavedChanges)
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
                _hasUnsavedChanges = false;
                return true;
            }

            bool saved = await SaveChangesAsync(refreshAfterSave: false);
            if (!saved)
            {
                WpfMessageBox.Show(
                    "تعذر حفظ التغييرات، لذلك تم إلغاء تبديل المستخدم.",
                    "لم يتم حفظ التغييرات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return false;
            }

            _hasUnsavedChanges = false;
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
            return _loadingService.IsLoading || _isRestoringDatabase || _isSaving || _isDeleting;
        }

        private void SetupKeyboardShortcuts()
        {
            // Add keyboard shortcuts
            this.KeyDown += MainWindow_KeyDown;

            // Focus search on Ctrl+F & hidden developer diagnostic shortcut Ctrl+Shift+D (Admin-only)
            this.PreviewKeyDown += (s, e) =>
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
                    _ = SaveChangesAsync();
                    e.Handled = true;
                    break;
                    
                case Key.Delete when Keyboard.Modifiers == ModifierKeys.Control:
                    if (!IsTextInputFocused() && !_isDeleting)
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
            if (!_isLoadingCase && !_isRestoringDatabase && _selectedCase != null)
            {
                _hasUnsavedChanges = true;
            }
        }

        private async Task NavigateToPreviousCaseAsync()
        {
            try
            {
                if (_selectedCaseIndex > 0 && _selectedCaseIndex - 1 < _allCases.Count)
                {
                    var target = _allCases[_selectedCaseIndex - 1];
                    await SwitchToCaseAsync(target.Id);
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
                if (_selectedCaseIndex >= 0 && _selectedCaseIndex < _allCases.Count - 1)
                {
                    var target = _allCases[_selectedCaseIndex + 1];
                    await SwitchToCaseAsync(target.Id);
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
                _selectedCase = null;
                _selectedCaseIndex = -1;
                _originalSelectedPhone = null;
                _originalSelectedReceivedDate = null;
                _originalSelectedLastReadingDate = null;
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
            TimeLabel.Text = $"🕐 {DateDisplayFormatter.FormatDateTimeWithSeconds(DateTime.Now)}";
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
                _advancedSearchResults = null;
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    await LoadCategoriesAsync();
                    await LoadStatusOptionsAsync();
                    await LoadPriorityOptionsAsync();
                    await LoadYearsAsync();
                    await LoadMonthsAsync();
                    await LoadSortOptionsAsync();
                    await LoadSearchTypeOptionsAsync();
                    await LoadEmployeesAsync();
                    await LoadAllCasesAsync();
                    await LoadPendingCorrespondencesCountAsync();
                    
                    // إعداد placeholder text للبحث بالرقم السنوي (مرة واحدة فقط)
                    if (!_yearlySearchPlaceholderInitialized)
                    {
                        _yearlySearchPlaceholderInitialized = true;
                        YearlyNumberSearchBox.Text = YearlySearchPlaceholder;
                        YearlyNumberSearchBox.Foreground = System.Windows.Media.Brushes.Gray;

                        YearlyNumberSearchBox.GotFocus += (s, e) =>
                        {
                            if (YearlyNumberSearchBox.Text == YearlySearchPlaceholder)
                            {
                                YearlyNumberSearchBox.Text = "";
                                YearlyNumberSearchBox.Foreground = System.Windows.Media.Brushes.Black;
                            }
                        };

                        YearlyNumberSearchBox.LostFocus += (s, e) =>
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
                {
                    _notificationService.ShowError("خطأ في تحميل البيانات الأولية", ex.Message);
                });
                SetStatus(StatusReady);
            }
        }

        public async Task PrepareForDatabaseRestoreAsync()
        {
            _isRestoringDatabase = true;

            // Wait for any in-flight child-grid load to finish, then immediately release (SemaphoreSlim is not re-entrant)
            await _caseDataLoadLock.WaitAsync();
            _caseDataLoadLock.Release();

            await Dispatcher.InvokeAsync(() =>
            {
                _quickSearchDebounceTimer.Stop();
                _selectedCase = null;
                _selectedCaseIndex = -1;
                _allCases = new List<Case>();
                _advancedSearchResults = null;
                _activeQuickFilterChip = QuickFilterChipMode.All;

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
                    _selectedCase = null;
                    _selectedCaseIndex = -1;
                    _allCases = new List<Case>();
                    _advancedSearchResults = null;
                    _activeQuickFilterChip = QuickFilterChipMode.All;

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

                // Clear restore flag BEFORE final filter/summary refresh so SearchResultsSummary & EmptyState update accurately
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
                System.Diagnostics.Debug.WriteLine("LoadCategoriesAsync: Starting to load categories...");
                _allCategories = (await _caseService.GetAllCategoriesAsync()).ToList();
                _activeCategories = _allCategories.Where(c => c.IsActive).ToList();
                System.Diagnostics.Debug.WriteLine($"LoadCategoriesAsync: Loaded {_allCategories.Count} categories ({_activeCategories.Count} active)");

                var filterCategories = CategoryPickerOption.BuildFilterOptions(_allCategories);

                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        var previousCategorySelectionId = (CategoryComboBox.SelectedItem as CategoryPickerOption)?.Id
                            ?? _selectedCase?.CategoryId;
                        var previousFilterSelection = CategoryFilterComboBox.SelectedItem as string;

                        var categoryOptions = _selectedCase != null
                            ? CategoryPickerOption.BuildOptions(_activeCategories, _selectedCase.CategoryId, _selectedCase.Category, _allCategories)
                            : CategoryPickerOption.BuildOptions(_activeCategories);

                        CategoryComboBox.DisplayMemberPath = "DisplayName";
                        CategoryComboBox.SelectedValuePath = "Id";
                        CategoryComboBox.ItemsSource = categoryOptions;
                        if (previousCategorySelectionId.HasValue && categoryOptions.Any(o => o.Id == previousCategorySelectionId.Value))
                        {
                            CategoryComboBox.SelectedValue = previousCategorySelectionId.Value;
                        }

                        // Populate filter combobox with "الكل" + all categories (active & inactive) so archived cases remain filterable
                        _isUpdatingFilters = true;
                        try
                        {
                            CategoryFilterComboBox.ItemsSource = filterCategories;
                            if (!string.IsNullOrWhiteSpace(previousFilterSelection) && filterCategories.Contains(previousFilterSelection))
                            {
                                CategoryFilterComboBox.SelectedItem = previousFilterSelection;
                            }
                            else
                            {
                                CategoryFilterComboBox.SelectedIndex = 0; // Select "الكل" by default
                            }
                        }
                        finally
                        {
                            _isUpdatingFilters = false;
                        }
                        System.Diagnostics.Debug.WriteLine($"LoadCategoriesAsync: Categories loaded to UI successfully. CategoryComboBox count: {CategoryComboBox.Items.Count}, CategoryFilterComboBox count: {CategoryFilterComboBox.Items.Count}");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"LoadCategoriesAsync: Error updating UI: {ex.Message}");
                        _notificationService.ShowError("خطأ في تحميل التصنيفات", ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadCategoriesAsync: Error loading categories: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"LoadCategoriesAsync: Stack trace: {ex.StackTrace}");

                await Dispatcher.InvokeAsync(() =>
                {
                    _notificationService.ShowDatabaseError("تحميل التصنيفات", ex);
                });
            }
        }

        public async Task RefreshCategoriesAfterManagementAsync()
        {
            await LoadCategoriesAsync();
            if (_selectedCase != null)
            {
                var updatedCase = await _caseService.GetCaseByIdAsync(_selectedCase.Id);
                if (updatedCase != null)
                {
                    var index = _allCases.FindIndex(c => c.Id == updatedCase.Id);
                    if (index >= 0)
                    {
                        _allCases[index].Category = updatedCase.Category;
                    }
                    _selectedCase.Category = updatedCase.Category;
                }
            }
            await Dispatcher.InvokeAsync(UpdateCasesList);
        }

        public async Task RefreshAfterRecycleBinChangesAsync()
        {
            await RefreshCasesPreservingFiltersAsync(StatusReady);
            await LoadPendingCorrespondencesCountAsync();
            if (_selectedCase != null)
            {
                var stillActive = await _caseService.GetCaseByIdAsync(_selectedCase.Id);
                if (stillActive == null)
                {
                    Interlocked.Increment(ref _selectCaseVersion);
                    _selectedCase = null;
                    _selectedCaseIndex = -1;
                    _hasUnsavedChanges = false;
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
                System.Diagnostics.Debug.WriteLine("LoadStatusOptionsAsync: Starting to load status options...");
                var statusOptions = await _caseService.GetAvailableStatusesAsync();
                System.Diagnostics.Debug.WriteLine($"LoadStatusOptionsAsync: Loaded {statusOptions?.Count() ?? 0} status options");
                
                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        // Remove existing event handler to avoid duplicates
                        StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                        
                        // Ensure we have a valid list of statuses
                        var statusList = statusOptions?.ToList() ?? new List<string>();
                        if (!statusList.Any())
                        {
                            statusList = new List<string> { "جديدة", "قيد التنفيذ", "تم حلها", "مغلقة" };
                            System.Diagnostics.Debug.WriteLine("LoadStatusOptionsAsync: Using fallback status list");
                        }
                        
                        // Ensure we have the basic statuses
                        var basicStatuses = new[] { "جديدة", "قيد التنفيذ", "تم حلها", "مغلقة" };
                        foreach (var status in basicStatuses)
                        {
                            if (!statusList.Contains(status))
                            {
                                statusList.Add(status);
                            }
                        }
                        
                        StatusComboBox.ItemsSource = statusList;
                        
                        // Add event handler for status changes
                        StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged;
                        
                        // Also populate the filter combobox with "الكل" option
                        var filterStatuses = new List<string> { "الكل" };
                        filterStatuses.AddRange(statusList);
                        _isUpdatingFilters = true;
                        try
                        {
                            StatusFilterComboBox.ItemsSource = filterStatuses;
                            StatusFilterComboBox.SelectedIndex = 0; // Select "الكل" by default
                        }
                        finally
                        {
                            _isUpdatingFilters = false;
                        }
                        
                        System.Diagnostics.Debug.WriteLine($"LoadStatusOptionsAsync: Loaded {statusList.Count} status options: {string.Join(", ", statusList)}");
                        
                        // Statuses loaded successfully
                        System.Diagnostics.Debug.WriteLine($"Statuses loaded successfully: {statusList.Count} statuses");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"LoadStatusOptionsAsync: Error updating UI: {ex.Message}");
                        _notificationService.ShowError("خطأ في تحميل خيارات حالة الشكوى", ex.Message);
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadStatusOptionsAsync: Error loading status options: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"LoadStatusOptionsAsync: Stack trace: {ex.StackTrace}");
                
                // Fallback to static status list if service fails
                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        // Remove existing event handler to avoid duplicates
                        StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                        
                        var fallbackStatuses = new[] { "جديدة", "قيد التنفيذ", "تم حلها", "مغلقة" };
                        StatusComboBox.ItemsSource = fallbackStatuses;
                        StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged;
                        
                        System.Diagnostics.Debug.WriteLine($"LoadStatusOptionsAsync: Using fallback status list: {string.Join(", ", fallbackStatuses)}");
                        _notificationService.ShowWarning("تم استخدام قائمة المشاكل الافتراضية", ex.Message, "سيتم استخدام القائمة الافتراضية حتى يتم حل مشكلة الاتصال بقاعدة البيانات");
                    }
                    catch (Exception uiEx)
                    {
                        System.Diagnostics.Debug.WriteLine($"LoadStatusOptionsAsync: Error setting fallback statuses: {uiEx.Message}");
                        _notificationService.ShowError("خطأ في تحميل خيارات حالة الشكوى", uiEx.Message);
                    }
                });
            }
        }

        private void StatusComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoadingCase || _selectedCase == null)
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
            if (_isLoadingCase || _selectedCase == null)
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
                var years = await _caseService.GetAvailableYearsAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    _isUpdatingFilters = true;
                    try
                    {
                        YearComboBox.Items.Clear();
                        YearComboBox.Items.Add("الكل");
                        foreach (var year in years)
                        {
                            YearComboBox.Items.Add(year.ToString());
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
                await Dispatcher.InvokeAsync(() =>
                {
                    _notificationService.ShowDatabaseError("تحميل السنوات", ex);
                });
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
            try
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _isUpdatingFilters = true;
                    try
                    {
                        SortComboBox.Items.Clear();
                        SortComboBox.Items.Add("تاريخ الإنشاء (الأحدث)");
                        SortComboBox.Items.Add("تاريخ الإنشاء (الأقدم)");
                        SortComboBox.Items.Add("رقم الشكوى");
                        SortComboBox.Items.Add("اسم العميل");
                        SortComboBox.Items.Add("رقم المشترك");
                        SortComboBox.Items.Add("حالة الشكوى");
                        SortComboBox.Items.Add("الأولوية");
                        SortComboBox.Items.Add("الموظف المسؤول");
                        SortComboBox.Items.Add("التصنيف");
                        SortComboBox.SelectedIndex = 0;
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
                    _notificationService.ShowDatabaseError("تحميل خيارات الترتيب", ex);
                });
            }
        }

        private async Task LoadSearchTypeOptionsAsync()
        {
            try
            {
                var searchTypes = new List<string>
                {
                    "الكل",
                    "رقم الشكوى",
                    "اسم العميل",
                    "موضوع الشكوى",
                    "رقم المشترك",
                    CaseFilterHelper.PhoneSearchType,
                    "التصنيف",
                    "حالة الشكوى",
                    "الأولوية",
                    "الموظف المسؤول"
                };

                await Dispatcher.InvokeAsync(() =>
                {
                    _isUpdatingFilters = true;
                    try
                    {
                        SearchTypeComboBox.ItemsSource = searchTypes;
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
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _notificationService.ShowError("خطأ في تحميل أنواع البحث", ex.Message);
                });
            }
        }

        private async Task LoadAllCasesAsync()
        {
            try
            {
                var cases = await _caseService.GetAllCasesAsync();
                _allCases = cases.ToList();
                
                await Dispatcher.InvokeAsync(() =>
                {
                    RefreshResponsibleEmployeeFilterOptions();
                    UpdateQuickFilterChipCounts();
                    UpdateCasesList();
                    _notificationService.ShowSuccess("تم تحميل البيانات بنجاح", $"تم تحميل {_allCases.Count} شكوى بنجاح");
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _notificationService.ShowDatabaseError("تحميل الشكاوى", ex);
                });
            }
        }

        private async Task LoadEmployeesAsync()
        {
            try
            {
                var employeeService = _serviceProvider.GetRequiredService<IEmployeeService>();
                var employees = (await employeeService.GetAllEmployeesAsync()).ToList();
                var activeEmployees = (await employeeService.GetActiveEmployeesAsync()).ToList();
                _allEmployees = employees;
                _activeEmployees = activeEmployees;

                await Dispatcher.InvokeAsync(() =>
                {
                    CreatedByComboBox.ItemsSource = new List<Employee>(employees);
                    ModifiedByComboBox.ItemsSource = new List<Employee>(employees);
                    SolvedByComboBox.ItemsSource = new List<Employee>(employees);

                    if (_selectedCase != null)
                    {
                        SetResponsibleEmployeePicker(_selectedCase.ResponsibleEmployeeId, _selectedCase.ResponsibleEmployee);
                    }
                    else
                    {
                        ResponsibleEmployeeComboBox.SelectionChanged -= ResponsibleEmployeeComboBox_SelectionChanged;
                        try
                        {
                            ResponsibleEmployeeComboBox.ItemsSource = EmployeePickerOption.BuildOptions(_activeEmployees);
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
                await Dispatcher.InvokeAsync(() =>
                {
                    _notificationService.ShowDatabaseError("تحميل بيانات الموظفين", ex);
                });
            }
        }

        private void RefreshResponsibleEmployeeFilterOptions()
        {
            if (ResponsibleEmployeeFilterComboBox == null)
            {
                return;
            }

            var previousSelection = GetComboBoxSelectedText(ResponsibleEmployeeFilterComboBox);
            var filterOptions = EmployeePickerOption.BuildFilterOptions(_activeEmployees, _allCases);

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
                _activeEmployees,
                responsibleEmployeeId,
                responsibleEmployee,
                _allEmployees);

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
            if (_isLoadingCase || _selectedCase == null)
            {
                return;
            }

            MarkUnsavedChanges();
        }

        private bool IsMonthlyGroupingEnabled()
        {
            return MonthlyGroupingCheckBox?.IsChecked == true;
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
                if (IsMonthlyGroupingEnabled())
                {
                    view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Case.CreatedDate), MonthGroupConverter));
                }
            }
        }

        private void UpdateQuickFilterChipCounts()
        {
            if (ChipActiveButton == null || ChipUrgentButton == null || ChipCurrentMonthButton == null || ChipAllButton == null)
            {
                return;
            }

            var now = DateTime.Now;
            int totalCount = _allCases.Count;
            int activeCount = _allCases.Count(c =>
                !string.Equals(c.Status?.Trim(), "تم حلها", StringComparison.Ordinal) &&
                !string.Equals(c.Status?.Trim(), "مغلقة", StringComparison.Ordinal));
            int urgentCount = _allCases.Count(c =>
                string.Equals(CasePriorities.Normalize(c.Priority), CasePriorities.Urgent, StringComparison.Ordinal));
            int currentMonthCount = _allCases.Count(c =>
                c.CreatedDate.HasValue &&
                c.CreatedDate.Value.Year == now.Year &&
                c.CreatedDate.Value.Month == now.Month);

            ChipActiveButton.Content = $"النشطة ({activeCount})";
            ChipUrgentButton.Content = $"عاجلة ({urgentCount})";
            ChipCurrentMonthButton.Content = $"الشهر الحالي ({currentMonthCount})";
            ChipAllButton.Content = $"الكل ({totalCount})";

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

            ChipActiveButton.Style = _activeQuickFilterChip == QuickFilterChipMode.Active ? activeStyle : normalStyle;
            ChipUrgentButton.Style = _activeQuickFilterChip == QuickFilterChipMode.Urgent ? activeStyle : normalStyle;
            ChipCurrentMonthButton.Style = _activeQuickFilterChip == QuickFilterChipMode.CurrentMonth ? activeStyle : normalStyle;
            ChipAllButton.Style = _activeQuickFilterChip == QuickFilterChipMode.All ? activeStyle : normalStyle;
        }

        private void UpdateCasesList()
        {
            if (CasesListBox == null)
            {
                return;
            }

            int? targetSelectedId = _selectedCase?.Id ?? (CasesListBox.SelectedItem is Case selected ? selected.Id : null);
            var sourceList = _advancedSearchResults ?? _allCases;
            var currentSort = GetComboBoxSelectedText(SortComboBox);
            var orderedSource = IsMonthlyGroupingEnabled()
                ? SortCaseListForMonthlyGrouping(sourceList, currentSort)
                : sourceList.ToList();

            _suppressSelectionChanged = true;
            try
            {
                CasesListBox.ItemsSource = null;
                CasesListBox.ItemsSource = orderedSource;

                ICollectionView? view = CollectionViewSource.GetDefaultView(CasesListBox.ItemsSource);
                if (_advancedSearchResults != null)
                {
                    ApplyCasesGrouping(view);
                    if (SearchResultsSummary != null)
                    {
                        SearchResultsSummary.Text = $"نتائج البحث المتقدم: {CasesListBox.Items.Count} شكوى";
                    }
                    UpdateCasesEmptyState(CasesListBox.Items.Count);
                    UpdateFilterIndicators();
                }
                else
                {
                    ApplyCurrentFilters();
                }

                UpdateCasesCount(CasesListBox.Items.Count);

                // Restore selection if it is still visible in the filtered list; otherwise clear list selection silently
                if (targetSelectedId.HasValue)
                {
                    var caseToSelect = CasesListBox.Items.OfType<Case>().FirstOrDefault(c => c.Id == targetSelectedId.Value);
                    CasesListBox.SelectedItem = caseToSelect;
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



        private SolidColorBrush GetStatusColor(string status)
        {
            return status switch
            {
                "جديدة" => new SolidColorBrush(WpfColor.FromRgb(0x1D, 0x4E, 0xD8)),      // #1D4ED8
                "قيد التنفيذ" => new SolidColorBrush(WpfColor.FromRgb(0xB4, 0x53, 0x09)), // #B45309
                "تم حلها" => new SolidColorBrush(WpfColor.FromRgb(0x15, 0x80, 0x3D)),     // #15803D
                "مغلقة" => new SolidColorBrush(WpfColor.FromRgb(0x47, 0x55, 0x69)),       // #475569
                _ => new SolidColorBrush(WpfColor.FromRgb(0x47, 0x55, 0x69))
            };
        }

        private void UpdateCasesEmptyState(int displayedCount)
        {
            if (CasesEmptyStatePanel == null)
            {
                return;
            }

            if (displayedCount > 0)
            {
                CasesEmptyStatePanel.Visibility = Visibility.Collapsed;
                return;
            }

            if (_allCases.Count == 0 && _advancedSearchResults == null)
            {
                CasesEmptyStateTitleTextBlock.Text = "لا توجد شكاوى مسجلة حالياً";
                CasesEmptyStateHintTextBlock.Text = "اضغط على «➕ إضافة شكوى جديدة» لتسجيل أول شكوى في النظام.";
            }
            else
            {
                CasesEmptyStateTitleTextBlock.Text = "لا توجد شكاوى مطابقة للبحث أو الفلاتر الحالية";
                CasesEmptyStateHintTextBlock.Text = "جرّب تعديل كلمات البحث أو تغيير خيارات الفلترة.";
            }

            CasesEmptyStatePanel.Visibility = Visibility.Visible;
        }

        private void UpdateChildGridEmptyStates(int attachmentsCount, int correspondencesCount, int auditLogsCount)
        {
            bool hasCase = _selectedCase != null;

            if (AttachmentsEmptyStatePanel != null)
            {
                if (attachmentsCount > 0)
                {
                    AttachmentsEmptyStatePanel.Visibility = Visibility.Collapsed;
                }
                else
                {
                    AttachmentsEmptyStateTitleTextBlock.Text = hasCase
                        ? "لا توجد مرفقات لهذه الشكوى حالياً"
                        : "اختر شكوى من القائمة لعرض مرفقاتها";
                    AttachmentsEmptyStateHintTextBlock.Text = hasCase
                        ? "يمكنك إضافة ملفات من زر «📎 إضافة مرفق» بالأعلى أو سحبها وإفلاتها هنا مباشرة."
                        : string.Empty;
                    AttachmentsEmptyStatePanel.Visibility = Visibility.Visible;
                }
            }

            if (CorrespondencesEmptyStatePanel != null)
            {
                if (correspondencesCount > 0)
                {
                    CorrespondencesEmptyStatePanel.Visibility = Visibility.Collapsed;
                }
                else
                {
                    CorrespondencesEmptyStateTitleTextBlock.Text = hasCase
                        ? "لا توجد مراسلات لهذه الشكوى حالياً"
                        : "اختر شكوى من القائمة لعرض مراسلاتها";
                    CorrespondencesEmptyStateHintTextBlock.Text = hasCase
                        ? "يمكنك إضافة مراسلة جديدة برقم سنوي تلقائي من زر «✉ إضافة مراسلة» بالأعلى."
                        : string.Empty;
                    CorrespondencesEmptyStatePanel.Visibility = Visibility.Visible;
                }
            }

            if (AuditLogEmptyStatePanel != null)
            {
                if (auditLogsCount > 0)
                {
                    AuditLogEmptyStatePanel.Visibility = Visibility.Collapsed;
                }
                else
                {
                    AuditLogEmptyStateTitleTextBlock.Text = hasCase
                        ? "لا توجد حركات مسجلة في سجل التدقيق لهذه الشكوى"
                        : "اختر شكوى من القائمة لعرض سجل التدقيق";
                    AuditLogEmptyStateHintTextBlock.Text = string.Empty;
                    AuditLogEmptyStatePanel.Visibility = Visibility.Visible;
                }
            }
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
                // Ensure lookup ComboBox sources are populated before loading case details
                if (CategoryComboBox.ItemsSource == null)
                {
                    await LoadCategoriesAsync();
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion)
                    {
                        return;
                    }
                }

                if (StatusComboBox.ItemsSource == null)
                {
                    await LoadStatusOptionsAsync();
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion)
                    {
                        return;
                    }
                }

                if (PriorityComboBox.ItemsSource == null)
                {
                    await LoadPriorityOptionsAsync();
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion)
                    {
                        return;
                    }
                }

                if (CreatedByComboBox.ItemsSource == null || ResponsibleEmployeeComboBox.ItemsSource == null)
                {
                    await LoadEmployeesAsync();
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion)
                    {
                        return;
                    }
                }

                // Always read fresh case + RowVersion + child collections directly from SQLite (4.1)
                Case? freshCase;
                await _caseDataLoadLock.WaitAsync();
                try
                {
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion)
                    {
                        return;
                    }

                    freshCase = await _caseService.GetCaseByIdAsync(caseId);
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

                // Sync freshly fetched case (including latest RowVersion) into in-memory lists
                ReplaceOrInsertCaseInList(_allCases, freshCase);
                if (_advancedSearchResults != null)
                {
                    var advIdx = _advancedSearchResults.FindIndex(c => c.Id == freshCase.Id);
                    if (advIdx >= 0)
                    {
                        _advancedSearchResults[advIdx] = freshCase;
                    }
                }

                _selectedCase = freshCase;
                _selectedCaseIndex = _allCases.FindIndex(c => c.Id == freshCase.Id);

                System.Diagnostics.Debug.WriteLine($"Selecting case {caseId} (RowVersion={freshCase.RowVersion}) with status: {freshCase.Status}");

                LoadCaseDetails(freshCase, reloadRelatedCollections: false);
                BindCaseChildGrids(freshCase);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isRestoringDatabase || selectionVersion != _selectCaseVersion)
                    {
                        return;
                    }

                    var currentCase = _selectedCase;
                    if (currentCase == null || currentCase.Id != caseId)
                    {
                        return;
                    }

                    _isLoadingCase = true;
                    try
                    {
                        if (StatusComboBox.SelectedItem?.ToString() != currentCase.Status)
                        {
                            StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                            try
                            {
                                StatusComboBox.SelectedItem = currentCase.Status;
                            }
                            finally
                            {
                                StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged;
                            }
                        }

                        var normalizedPriority = CasePriorities.Normalize(currentCase.Priority);
                        if (PriorityComboBox.SelectedItem?.ToString() != normalizedPriority)
                        {
                            PriorityComboBox.SelectionChanged -= PriorityComboBox_SelectionChanged;
                            try
                            {
                                PriorityComboBox.SelectedItem = normalizedPriority;
                            }
                            finally
                            {
                                PriorityComboBox.SelectionChanged += PriorityComboBox_SelectionChanged;
                            }
                        }

                        var selectedResponsibleId = (ResponsibleEmployeeComboBox.SelectedItem as EmployeePickerOption)?.Id;
                        if (selectedResponsibleId != currentCase.ResponsibleEmployeeId)
                        {
                            SetResponsibleEmployeePicker(currentCase.ResponsibleEmployeeId, currentCase.ResponsibleEmployee);
                        }
                    }
                    finally
                    {
                        _isLoadingCase = false;
                    }

                    var listMatch = CasesListBox.Items.OfType<Case>().FirstOrDefault(c => c.Id == currentCase.Id);
                    SetCasesListSelectionSilently(listMatch ?? currentCase);
                });
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في تحميل بيانات الشكوى", ex.Message);
            }
        }

        private void LoadCaseDetails(Case caseItem, bool reloadRelatedCollections = true)
        {
            System.Diagnostics.Debug.WriteLine($"Loading case details for case {caseItem.Id} with status: {caseItem.Status}");

            _isLoadingCase = true;
            try
            {
            // Preserve original legacy field values for unified legacy-safe validation
            _originalSelectedPhone = caseItem.Phone;
            _originalSelectedReceivedDate = caseItem.ReceivedDate;
            _originalSelectedLastReadingDate = caseItem.LastReadingDate;

            // Clear any existing validation errors
            ClearAllValidationErrors();
            
            // Load case details into the display area
            CustomerNameTextBox.Text = caseItem.CustomerName;
            TitleTextBox.Text = caseItem.Title ?? "";
            SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, caseItem.SubscriberNumber);
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            PhoneTextBox.Text = caseItem.Phone ?? "";
            AddressTextBox.Text = caseItem.Address ?? "";
            ProblemDescriptionTextBox.Text = caseItem.ProblemDescription ?? "";
            ActionsTakenTextBox.Text = caseItem.ActionsTaken ?? "";
            LastMeterReadingTextBox.Text = caseItem.LastMeterReading?.ToString(CultureInfo.InvariantCulture) ?? "";
            DebtAmountTextBox.Text = caseItem.DebtAmount?.ToString(CultureInfo.InvariantCulture) ?? "";
            
            LastReadingDatePicker.SelectedDate = caseItem.LastReadingDate;
            ReceivedDatePicker.SelectedDate = caseItem.ReceivedDate;
            
            // Set category (preserve legacy inactive category visibly so saving never loses/resets it)
            var categoryOptions = CategoryPickerOption.BuildOptions(
                _activeCategories,
                caseItem.CategoryId,
                caseItem.Category,
                _allCategories);
            CategoryComboBox.DisplayMemberPath = "DisplayName";
            CategoryComboBox.SelectedValuePath = "Id";
            CategoryComboBox.ItemsSource = categoryOptions;
            CategoryComboBox.SelectedValue = caseItem.CategoryId;
            
            if (StatusComboBox.ItemsSource != null)
            {
                // Temporarily remove event handler to avoid triggering during load
                StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                
                // Ensure the status exists in the ItemsSource before setting it
                var statusItems = StatusComboBox.ItemsSource as IEnumerable<string>;
                if (statusItems != null)
                {
                    var statusList = statusItems.ToList();
                    
                    // If the status doesn't exist in the list, add it temporarily
                    if (!statusList.Contains(caseItem.Status))
                    {
                        statusList.Add(caseItem.Status);
                        StatusComboBox.ItemsSource = statusList;
                        System.Diagnostics.Debug.WriteLine($"Added missing status '{caseItem.Status}' to the list");
                    }
                    
                    // Set the selected item
                    StatusComboBox.SelectedItem = caseItem.Status;
                    System.Diagnostics.Debug.WriteLine($"Set StatusComboBox.SelectedItem to: {caseItem.Status}");
                    
                    // Verify the selection was set correctly
                    if (StatusComboBox.SelectedItem?.ToString() == caseItem.Status)
                    {
                        System.Diagnostics.Debug.WriteLine("StatusComboBox.SelectedItem was set successfully");
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine($"StatusComboBox.SelectedItem verification failed. Expected: {caseItem.Status}, Actual: {StatusComboBox.SelectedItem}");
                    }
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine("StatusComboBox.ItemsSource is null or not IEnumerable<string>");
                }
                
                // Re-add event handler
                StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged;
            }
            else
            {
                System.Diagnostics.Debug.WriteLine("StatusComboBox.ItemsSource is null");
            }

            if (PriorityComboBox.ItemsSource != null)
            {
                PriorityComboBox.SelectionChanged -= PriorityComboBox_SelectionChanged;
                try
                {
                    PriorityComboBox.SelectedItem = CasePriorities.Normalize(caseItem.Priority);
                }
                finally
                {
                    PriorityComboBox.SelectionChanged += PriorityComboBox_SelectionChanged;
                }
            }
            
            // Set employee data - with null checks
            if (CreatedByComboBox.ItemsSource != null)
            {
                CreatedByComboBox.SelectedValue = caseItem.CreatedById;
            }
            
            if (ModifiedByComboBox.ItemsSource != null)
            {
                ModifiedByComboBox.SelectedValue = caseItem.ModifiedById;
            }
            
            if (SolvedByComboBox.ItemsSource != null)
            {
                SolvedByComboBox.SelectedValue = caseItem.SolvedById;
            }

            SetResponsibleEmployeePicker(caseItem.ResponsibleEmployeeId, caseItem.ResponsibleEmployee);
            
            // Update header labels & read-only CaseNumber displays
            var displayCaseNumber = CaseNumberHelper.GetDisplayNumber(caseItem, string.Empty);
            if (HeaderCaseNumberButton != null)
            {
                HeaderCaseNumberButton.Content = displayCaseNumber;
                HeaderCaseNumberButton.Visibility = string.IsNullOrWhiteSpace(displayCaseNumber)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
            if (CaseNumberTextBox != null)
            {
                CaseNumberTextBox.Text = displayCaseNumber;
            }
            CustomerNameLabel.Text = caseItem.CustomerName;
            SolvedByLabel.Text = caseItem.SolvedBy?.Name ?? "";

            // Load additional details sequentially when requested
            if (reloadRelatedCollections)
            {
                ClearCaseChildGrids();
                _ = LoadCaseRelatedCollectionsAsync(caseItem.Id);
            }

            _hasUnsavedChanges = false;
            UpdateCaseActionControlsState();
            }
            finally
            {
                _isLoadingCase = false;
            }
        }

        private void AttachmentsDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateCaseActionControlsState();
        }

        private void CorrespondencesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateCaseActionControlsState();
        }

        private void AuditLogDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateCaseActionControlsState();
        }

        private void UpdateCaseActionControlsState()
        {
            bool hasSavedCase = _selectedCase != null && _selectedCase.Id > 0;
            bool hasAttachmentSelection = hasSavedCase && AttachmentsDataGrid?.SelectedItem is Attachment;
            bool hasCorrespondenceSelection = hasSavedCase && CorrespondencesDataGrid?.SelectedItem is Correspondence;
            bool hasAuditSelection = hasSavedCase && AuditLogDataGrid?.SelectedItem is AuditLog;

            // Visually disable editor input fields when no case is selected (UI-UX-1)
            if (CustomerNameTextBox != null) CustomerNameTextBox.IsEnabled = hasSavedCase;
            if (TitleTextBox != null) TitleTextBox.IsEnabled = hasSavedCase;
            if (SubscriberNumberTextBox != null) SubscriberNumberTextBox.IsEnabled = hasSavedCase;
            if (ViewSubscriberProfileButton != null)
            {
                bool hasSubNumber = hasSavedCase && !string.IsNullOrWhiteSpace(SubscriberNumberTextBox?.Text);
                ViewSubscriberProfileButton.IsEnabled = hasSubNumber;
                ViewSubscriberProfileButton.ToolTip = hasSubNumber
                    ? "عرض ملف المشترك وسجل جميع شكاواه"
                    : "اختر شكوى تحتوي على رقم مشترك لعرض ملف المشترك وسجل شكاواه";
            }
            if (PhoneTextBox != null) PhoneTextBox.IsEnabled = hasSavedCase;
            if (AddressTextBox != null) AddressTextBox.IsEnabled = hasSavedCase;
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

            // Primary toolbar & menu actions requiring a selected case
            if (SaveButton != null)
            {
                SaveButton.IsEnabled = hasSavedCase;
                SaveButton.ToolTip = hasSavedCase
                    ? "حفظ التغييرات على الشكوى المحددة (Ctrl+S)"
                    : "اختر شكوى من القائمة أولاً لتعديلها وحفظ التغييرات";
            }
            if (PrintButton != null)
            {
                PrintButton.IsEnabled = hasSavedCase;
                PrintButton.ToolTip = hasSavedCase
                    ? "معاينة وطباعة تقرير الشكوى المحددة"
                    : "اختر شكوى من القائمة أولاً لطباعة تقريرها";
            }
            if (ExportSingleCasePdfButton != null)
            {
                ExportSingleCasePdfButton.IsEnabled = hasSavedCase;
                ExportSingleCasePdfButton.ToolTip = hasSavedCase
                    ? "تصدير تقرير الشكوى المحددة بصيغة PDF"
                    : "اختر شكوى من القائمة أولاً لتصدير تقريرها PDF";
            }
            if (PrintCaseMenuItem != null) PrintCaseMenuItem.IsEnabled = hasSavedCase;
            if (ExportSingleCasePdfMenuItem != null) ExportSingleCasePdfMenuItem.IsEnabled = hasSavedCase;
            if (DeleteCaseMenuItem != null) DeleteCaseMenuItem.IsEnabled = hasSavedCase;

            // Attachments tab buttons
            if (AttachButton != null)
            {
                AttachButton.IsEnabled = hasSavedCase;
                AttachButton.ToolTip = hasSavedCase
                    ? "إرفاق ملف أو عدة ملفات بالشكوى المحددة (أو اسحب الملفات وأفلتها بالأسفل)"
                    : "اختر شكوى من القائمة أولاً لإضافة مرفقات";
            }
            if (OpenCaseFolderButton != null)
            {
                OpenCaseFolderButton.IsEnabled = hasSavedCase;
                OpenCaseFolderButton.ToolTip = hasSavedCase
                    ? "فتح مجلد مرفقات الشكوى المحددة على الجهاز"
                    : "اختر شكوى من القائمة أولاً لفتح مجلد مرفقاتها";
            }
            if (BackupAttachmentsZipButton != null)
            {
                BackupAttachmentsZipButton.IsEnabled = hasSavedCase;
                BackupAttachmentsZipButton.ToolTip = hasSavedCase
                    ? "حفظ جميع مرفقات هذه الشكوى في ملف مضغوط ZIP"
                    : "اختر شكوى من القائمة أولاً لعمل نسخة مضغوطة من مرفقاتها";
            }
            if (OpenAttachmentFileButton != null)
            {
                OpenAttachmentFileButton.IsEnabled = hasAttachmentSelection;
                OpenAttachmentFileButton.ToolTip = hasAttachmentSelection
                    ? "فتح المرفق المحدد مباشرة (Enter)"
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
                AttachmentDetailsButton.IsEnabled = hasAttachmentSelection;
                AttachmentDetailsButton.ToolTip = hasAttachmentSelection
                    ? "عرض بيانات ومسار المرفق المحدد أو فتحه"
                    : "اختر مرفقاً من الجدول لعرض تفاصيله";
            }
            if (MoveAttachmentButton != null)
            {
                MoveAttachmentButton.IsEnabled = hasAttachmentSelection;
                MoveAttachmentButton.ToolTip = hasAttachmentSelection
                    ? "نقل المرفق المحدد إلى شكوى أخرى مع تحديث سجل التدقيق"
                    : "اختر مرفقاً من الجدول لنقله إلى شكوى أخرى";
            }
            if (DeleteAttachmentButton != null)
            {
                DeleteAttachmentButton.IsEnabled = hasAttachmentSelection;
                DeleteAttachmentButton.ToolTip = hasAttachmentSelection
                    ? "حذف المرفق المحدد من الشكوى"
                    : "اختر مرفقاً من الجدول لحذفه";
            }

            // Correspondences tab buttons
            if (AddCorrespondenceButton != null)
            {
                AddCorrespondenceButton.IsEnabled = hasSavedCase;
                AddCorrespondenceButton.ToolTip = hasSavedCase
                    ? "إضافة مراسلة جديدة برقم سنوي تلقائي"
                    : "اختر شكوى من القائمة أولاً لإضافة مراسلة";
            }
            if (EditCorrespondenceButton != null)
            {
                EditCorrespondenceButton.IsEnabled = hasCorrespondenceSelection;
                EditCorrespondenceButton.ToolTip = hasCorrespondenceSelection
                    ? "تعديل بيانات المراسلة المحددة أو تسجيل الرد"
                    : "اختر مراسلة من الجدول لتعديلها";
            }
            if (DeleteCorrespondenceButton != null)
            {
                DeleteCorrespondenceButton.IsEnabled = hasCorrespondenceSelection;
                DeleteCorrespondenceButton.ToolTip = hasCorrespondenceSelection
                    ? "حذف المراسلة المحددة"
                    : "اختر مراسلة من الجدول لحذفها";
            }
            if (ExportCaseCorrespondencesPdfButton != null)
            {
                ExportCaseCorrespondencesPdfButton.IsEnabled = hasSavedCase;
                ExportCaseCorrespondencesPdfButton.ToolTip = hasSavedCase
                    ? "تصدير مراسلات هذه الشكوى بصيغة PDF"
                    : "اختر شكوى من القائمة أولاً لتصدير مراسلاتها PDF";
            }

            // Audit log tab button
            if (ViewCaseAuditDetailsButton != null)
            {
                ViewCaseAuditDetailsButton.IsEnabled = hasAuditSelection;
                ViewCaseAuditDetailsButton.ToolTip = hasAuditSelection
                    ? "عرض فروق القيم القديمة والجديدة باللغة العربية (أو انقر مرتين على الصف)"
                    : "اختر حركة من سجل التدقيق لعرض تفاصيلها";
            }
        }

        private void UpdateOpenCaseFolderButtonState()
        {
            UpdateCaseActionControlsState();
        }

        /// <summary>
        /// Clears all validation errors from form fields
        /// </summary>
        private void ClearAllValidationErrors()
        {
            ValidationHelper.ClearValidationError(CustomerNameTextBox);
            ValidationHelper.ClearValidationError(TitleTextBox);
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            ValidationHelper.ClearValidationError(PhoneTextBox);
            ValidationHelper.ClearValidationError(AddressTextBox);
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
            AttachmentsDataGrid.ItemsSource = null;
            CorrespondencesDataGrid.ItemsSource = null;
            AuditLogDataGrid.ItemsSource = null;
            UpdateChildGridEmptyStates(0, 0, 0);
        }

        private void BindCaseChildGrids(Case? caseData)
        {
            // Materialize brand-new snapshot lists so WPF DataGrids never bind directly to live EF Core navigation collections
            var attachmentsSnapshot = caseData?.Attachments != null
                ? caseData.Attachments.ToList()
                : new List<Attachment>();

            var correspondencesSnapshot = caseData?.Correspondences != null
                ? caseData.Correspondences
                    .OrderBy(c => c.YearlySequenceNumber)
                    .ToList()
                : new List<Correspondence>();

            var auditLogsSnapshot = caseData?.AuditLogs != null
                ? caseData.AuditLogs
                    .OrderByDescending(l => l.Timestamp)
                    .ToList()
                : new List<AuditLog>();

            ClearCaseChildGrids();
            AttachmentsDataGrid.ItemsSource = attachmentsSnapshot;
            CorrespondencesDataGrid.ItemsSource = correspondencesSnapshot;
            AuditLogDataGrid.ItemsSource = auditLogsSnapshot;
            UpdateChildGridEmptyStates(attachmentsSnapshot.Count, correspondencesSnapshot.Count, auditLogsSnapshot.Count);
            UpdateCaseActionControlsState();
        }

        private async Task LoadCaseRelatedCollectionsAsync(int caseId)
        {
            if (_isRestoringDatabase)
                return;

            await _caseDataLoadLock.WaitAsync();
            try
            {
                if (_isRestoringDatabase)
                    return;

                var caseData = await _caseService.GetCaseByIdAsync(caseId);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isRestoringDatabase || _selectedCase?.Id != caseId)
                        return;

                    BindCaseChildGrids(caseData);
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _notificationService.ShowDatabaseError("تحميل بيانات الشكوى المرتبطة", ex);
                });
            }
            finally
            {
                _caseDataLoadLock.Release();
            }
        }

        /// <summary>
        /// تحديث جميع بيانات الحالة المحددة
        /// </summary>
        private async Task RefreshCaseDataAsync()
        {
            if (_isRestoringDatabase)
                return;

            var selectedCaseId = _selectedCase?.Id;
            if (!selectedCaseId.HasValue)
                return;

            await _caseDataLoadLock.WaitAsync();
            try
            {
                if (_isRestoringDatabase)
                    return;

                var updatedCase = await _caseService.GetCaseByIdAsync(selectedCaseId.Value);
                await Dispatcher.InvokeAsync(() =>
                {
                    if (_isRestoringDatabase || _selectedCase?.Id != selectedCaseId.Value)
                        return;

                    if (updatedCase != null)
                    {
                        ReplaceOrInsertCaseInList(_allCases, updatedCase);
                        if (_advancedSearchResults != null)
                        {
                            var advIdx = _advancedSearchResults.FindIndex(c => c.Id == updatedCase.Id);
                            if (advIdx >= 0)
                            {
                                _advancedSearchResults[advIdx] = updatedCase;
                            }
                        }

                        _selectedCase = updatedCase;
                        _selectedCaseIndex = _allCases.FindIndex(c => c.Id == updatedCase.Id);
                        LoadCaseDetails(updatedCase, reloadRelatedCollections: false);
                        BindCaseChildGrids(updatedCase);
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

        /// <summary>
        /// تحديث عرض الترقيم السنوي في جدول المراسلات
        /// </summary>
        private void UpdateCorrespondencesDisplay()
        {
            if (CorrespondencesDataGrid.ItemsSource is IEnumerable<Correspondence> correspondences)
            {
                // إعادة ترتيب المراسلات حسب الترقيم السنوي
                var orderedCorrespondences = correspondences
                    .OrderBy(c => c.YearlySequenceNumber)
                    .ToList();
                
                CorrespondencesDataGrid.ItemsSource = null;
                CorrespondencesDataGrid.ItemsSource = orderedCorrespondences;
            }
        }

        private void HighlightSelectedCase()
        {
            // Set the selected item in the ListBox
            if (_selectedCase != null)
            {
                CasesListBox.SelectedItem = _selectedCase;
            }
        }

        private void ClearCaseDisplay()
        {
            _isLoadingCase = true;
            try
            {
            CustomerNameTextBox.Text = "";
            TitleTextBox.Text = "";
            SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, string.Empty);
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            PhoneTextBox.Text = "";
            AddressTextBox.Text = "";
            ProblemDescriptionTextBox.Text = "";
            ActionsTakenTextBox.Text = "";
            LastMeterReadingTextBox.Text = "";
            DebtAmountTextBox.Text = "";
            
            LastReadingDatePicker.SelectedDate = null;
            ReceivedDatePicker.SelectedDate = null;
            CategoryComboBox.ItemsSource = CategoryPickerOption.BuildOptions(_activeCategories);
            CategoryComboBox.SelectedItem = null;
            
            // Temporarily remove event handler to avoid triggering during clear
            StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
            try
            {
                StatusComboBox.SelectedItem = null;
            }
            finally
            {
                StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged;
            }

            PriorityComboBox.SelectionChanged -= PriorityComboBox_SelectionChanged;
            try
            {
                PriorityComboBox.SelectedItem = null;
            }
            finally
            {
                PriorityComboBox.SelectionChanged += PriorityComboBox_SelectionChanged;
            }
            
            CreatedByComboBox.SelectedItem = null;
            ModifiedByComboBox.SelectedItem = null;
            SolvedByComboBox.SelectedItem = null;

            ResponsibleEmployeeComboBox.SelectionChanged -= ResponsibleEmployeeComboBox_SelectionChanged;
            try
            {
                ResponsibleEmployeeComboBox.ItemsSource = EmployeePickerOption.BuildOptions(_activeEmployees);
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
            if (CaseNumberTextBox != null)
            {
                CaseNumberTextBox.Text = string.Empty;
            }
            if (FormValidationSummaryBanner != null)
            {
                FormValidationSummaryBanner.Visibility = Visibility.Collapsed;
            }
            CustomerNameLabel.Text = "اختر شكوى من القائمة";
            SolvedByLabel.Text = "";
            
            ClearCaseChildGrids();
            _hasUnsavedChanges = false;
            _originalSelectedLastReadingDate = null;
            UpdateCaseActionControlsState();
            }
            finally
            {
                _isLoadingCase = false;
            }
        }

        private async Task RefreshCasesPreservingFiltersAsync(
            string completionStatus = StatusReady,
            int? selectCaseId = null,
            bool clearAdvancedSearch = false)
        {
            if (_isRestoringDatabase)
            {
                return;
            }

            SetStatus(StatusLoading);
            using var _ = BusyScope.Enter(RefreshButton);
            try
            {
                int? targetSelectId = selectCaseId ?? _selectedCase?.Id;
                List<Case> freshCases = new();

                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    await LoadCategoriesAsync();
                    await LoadYearsAsync();
                    await LoadEmployeesAsync();
                    freshCases = (await _caseService.GetAllCasesAsync()).ToList();
                    await LoadPendingCorrespondencesCountAsync();
                }, "جاري تحديث البيانات...");

                var currentSort = GetComboBoxSelectedText(SortComboBox);
                _allCases = SortCaseList(freshCases, currentSort);

                if (clearAdvancedSearch)
                {
                    _advancedSearchResults = null;
                }
                else if (_advancedSearchResults != null)
                {
                    var freshById = _allCases.ToDictionary(c => c.Id);
                    var refreshedResults = new List<Case>(_advancedSearchResults.Count + 1);
                    var seenIds = new HashSet<int>();

                    foreach (var oldItem in _advancedSearchResults)
                    {
                        if (freshById.TryGetValue(oldItem.Id, out var updated) && seenIds.Add(updated.Id))
                        {
                            refreshedResults.Add(updated);
                        }
                    }

                    // If a new case was just created while viewing advanced search results, include it so auto-open works smoothly
                    if (selectCaseId.HasValue &&
                        freshById.TryGetValue(selectCaseId.Value, out var newlyCreated) &&
                        seenIds.Add(newlyCreated.Id))
                    {
                        refreshedResults.Insert(0, newlyCreated);
                    }

                    _advancedSearchResults = SortCaseList(refreshedResults, currentSort);
                }

                RefreshResponsibleEmployeeFilterOptions();
                UpdateQuickFilterChipCounts();
                UpdateCasesList();

                if (targetSelectId.HasValue && _allCases.Any(c => c.Id == targetSelectId.Value))
                {
                    await SelectCaseAsync(targetSelectId.Value);
                }
                else if (_selectedCase != null && !_allCases.Any(c => c.Id == _selectedCase.Id))
                {
                    _selectedCase = null;
                    _selectedCaseIndex = -1;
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
            if (!await ConfirmUnsavedChangesBeforeNavigationAsync())
            {
                return;
            }

            await RefreshCasesPreservingFiltersAsync(StatusReady);
        }

        private bool IsUnchangedLegacyPhone()
        {
            return _selectedCase != null &&
                   string.Equals(PhoneTextBox.Text ?? string.Empty, _originalSelectedPhone ?? string.Empty, StringComparison.Ordinal);
        }

        private bool IsUnchangedNullLegacyReceivedDate()
        {
            return _selectedCase != null &&
                   _originalSelectedReceivedDate == null &&
                   ReceivedDatePicker.SelectedDate == null;
        }

        private static void ReplaceOrInsertCaseInList(List<Case> list, Case updatedCase)
        {
            var idx = list.FindIndex(c => c.Id == updatedCase.Id);
            if (idx >= 0)
            {
                list[idx] = updatedCase;
            }
            else
            {
                list.Insert(0, updatedCase);
            }
        }

        private async Task<bool> SaveChangesAsync(bool refreshAfterSave = true)
        {
            if (_isSaving)
            {
                return false;
            }

            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("لا توجد شكوى محددة للحفظ");
                return false;
            }

            if (!TryGetCurrentUserId(out int currentUserId))
            {
                return false;
            }

            _isSaving = true;
            try
            {
                var targetCase = _selectedCase;
                bool isUnchangedLegacySubscriberNumber =
                    SubscriberNumberInputHelper.IsUnchangedLegacyValue(SubscriberNumberTextBox, targetCase.SubscriberNumber);

                // Validate form fields using rules unified with CaseDetailWindow
                if (!ValidateForm(allowUnchangedLegacySubscriberNumber: isUnchangedLegacySubscriberNumber))
                {
                    return false;
                }

                string? subscriberNumberToSave;
                if (isUnchangedLegacySubscriberNumber)
                {
                    // الحفاظ على رقم المشترك القديم كما هو إذا لم يقم المستخدم بتعديله
                    subscriberNumberToSave = targetCase.SubscriberNumber;
                }
                else if (string.IsNullOrWhiteSpace(SubscriberNumberTextBox.Text))
                {
                    subscriberNumberToSave = null;
                }
                else if (SubscriberNumberFormatter.TryFormat(SubscriberNumberTextBox.Text, out var canonicalSubscriberNumber))
                {
                    subscriberNumberToSave = canonicalSubscriberNumber;
                }
                else
                {
                    ValidationHelper.ValidateSubscriberNumber(SubscriberNumberTextBox, isRequired: false);
                    return false;
                }

                string? phoneToSave;
                if (IsUnchangedLegacyPhone())
                {
                    phoneToSave = _originalSelectedPhone;
                }
                else
                {
                    var trimmedPhone = PhoneTextBox.Text?.Trim();
                    phoneToSave = string.IsNullOrEmpty(trimmedPhone) ? null : trimmedPhone;
                }

                decimal? parsedLastMeterReading = null;
                if (!string.IsNullOrWhiteSpace(LastMeterReadingTextBox.Text) &&
                    ValidationHelper.TryParseNonNegativeDecimal(LastMeterReadingTextBox.Text, out var lastMeter))
                {
                    parsedLastMeterReading = lastMeter;
                }

                decimal? parsedDebtAmount = null;
                if (!string.IsNullOrWhiteSpace(DebtAmountTextBox.Text) &&
                    ValidationHelper.TryParseNonNegativeDecimal(DebtAmountTextBox.Text, out var debt))
                {
                    parsedDebtAmount = debt;
                }

                if (!string.IsNullOrWhiteSpace(subscriberNumberToSave))
                {
                    try
                    {
                        var matchingCases = await _caseService.FindCasesBySubscriberNumberAsync(
                            subscriberNumberToSave,
                            excludeCaseId: targetCase.Id);

                        if (matchingCases.Count > 0 &&
                            !SubscriberNumberInputHelper.ConfirmDuplicateSubscriberNumber(subscriberNumberToSave, matchingCases))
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
                var newStatus = StatusComboBox.SelectedItem is string statusText && !string.IsNullOrWhiteSpace(statusText)
                    ? statusText.Trim()
                    : "جديدة";
                var newPriority = CasePriorities.Normalize(PriorityComboBox.SelectedItem as string);
                var newResponsibleEmployeeId = (ResponsibleEmployeeComboBox.SelectedItem as EmployeePickerOption)?.Id;
                var trimmedCustomerName = CustomerNameTextBox.Text.Trim();
                var trimmedTitle = TitleTextBox.Text?.Trim();
                var trimmedAddress = AddressTextBox.Text?.Trim();
                var trimmedProblemDescription = ProblemDescriptionTextBox.Text.Trim();
                var trimmedActionsTaken = ActionsTakenTextBox.Text?.Trim();

                // Build a detached payload carrying loaded RowVersion so _selectedCase inside _allCases is NEVER mutated before save succeeds
                var casePayload = new Case
                {
                    Id = targetCase.Id,
                    CaseNumber = targetCase.CaseNumber,
                    RowVersion = targetCase.RowVersion,
                    CustomerName = trimmedCustomerName,
                    Title = string.IsNullOrEmpty(trimmedTitle) ? null : trimmedTitle,
                    SubscriberNumber = subscriberNumberToSave,
                    Phone = phoneToSave,
                    Address = string.IsNullOrEmpty(trimmedAddress) ? null : trimmedAddress,
                    CategoryId = selectedCategory?.Id ?? targetCase.CategoryId,
                    Category = null!,
                    Status = newStatus,
                    Priority = newPriority,
                    ProblemDescription = trimmedProblemDescription,
                    ActionsTaken = string.IsNullOrEmpty(trimmedActionsTaken) ? null : trimmedActionsTaken,
                    LastMeterReading = parsedLastMeterReading,
                    LastReadingDate = LastReadingDatePicker.SelectedDate,
                    DebtAmount = parsedDebtAmount,
                    ReceivedDate = ReceivedDatePicker.SelectedDate,
                    CreatedDate = targetCase.CreatedDate,
                    CreatedById = targetCase.CreatedById,
                    CreatedBy = null!,
                    SolvedDate = targetCase.SolvedDate,
                    SolvedById = targetCase.SolvedById,
                    ResponsibleEmployeeId = newResponsibleEmployeeId,
                    ResponsibleEmployee = null
                };

                bool savedSuccessfully = false;

                using (BusyScope.Enter(SaveButton, RefreshButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus(StatusSaving);
                    try
                    {
                        // Save to database using detached payload
                        await _caseService.UpdateCaseAsync(casePayload, currentUserId);

                        // Apply saved state onto targetCase as fallback before fetching fresh graph
                        targetCase.CustomerName = casePayload.CustomerName;
                        targetCase.Title = casePayload.Title;
                        targetCase.SubscriberNumber = casePayload.SubscriberNumber;
                        targetCase.Phone = casePayload.Phone;
                        targetCase.Address = casePayload.Address;
                        targetCase.CategoryId = casePayload.CategoryId;
                        if (selectedCategory != null)
                        {
                            targetCase.Category = _allCategories.FirstOrDefault(c => c.Id == selectedCategory.Id)
                                ?? new IssueCategory
                                {
                                    Id = selectedCategory.Id,
                                    CategoryName = selectedCategory.CategoryName,
                                    ColorCode = selectedCategory.ColorCode,
                                    IsActive = selectedCategory.IsActive
                                };
                        }
                        targetCase.Status = casePayload.Status;
                        targetCase.Priority = casePayload.Priority;
                        targetCase.ProblemDescription = casePayload.ProblemDescription;
                        targetCase.ActionsTaken = casePayload.ActionsTaken;
                        targetCase.LastMeterReading = casePayload.LastMeterReading;
                        targetCase.LastReadingDate = casePayload.LastReadingDate;
                        targetCase.DebtAmount = casePayload.DebtAmount;
                        targetCase.ReceivedDate = casePayload.ReceivedDate;
                        targetCase.ResponsibleEmployeeId = casePayload.ResponsibleEmployeeId;
                        targetCase.ResponsibleEmployee = casePayload.ResponsibleEmployee;
                        targetCase.ModifiedDate = casePayload.ModifiedDate;
                        targetCase.ModifiedById = casePayload.ModifiedById;
                        targetCase.ModifiedBy = casePayload.ModifiedBy;
                        targetCase.SolvedDate = casePayload.SolvedDate;
                        targetCase.SolvedById = casePayload.SolvedById;
                        targetCase.SolvedBy = casePayload.SolvedBy;
                        targetCase.RowVersion = casePayload.RowVersion;

                        // Refresh the saved case in-place (preserving all sidebar filters & _advancedSearchResults)
                        Case updatedCase = targetCase;
                        if (refreshAfterSave)
                        {
                            var fetchedCase = await _caseService.GetCaseByIdAsync(targetCase.Id);
                            if (fetchedCase != null)
                            {
                                updatedCase = fetchedCase;
                            }
                        }

                        var currentSort = GetComboBoxSelectedText(SortComboBox);
                        ReplaceOrInsertCaseInList(_allCases, updatedCase);
                        _allCases = SortCaseList(_allCases, currentSort);

                        if (_advancedSearchResults != null)
                        {
                            var advIdx = _advancedSearchResults.FindIndex(c => c.Id == updatedCase.Id);
                            if (advIdx >= 0)
                            {
                                _advancedSearchResults[advIdx] = updatedCase;
                                _advancedSearchResults = SortCaseList(_advancedSearchResults, currentSort);
                            }
                        }

                        _selectedCase = updatedCase;
                        _selectedCaseIndex = _allCases.FindIndex(c => c.Id == updatedCase.Id);
                        _originalSelectedPhone = updatedCase.Phone;
                        _originalSelectedReceivedDate = updatedCase.ReceivedDate;
                        _originalSelectedLastReadingDate = updatedCase.LastReadingDate;

                        // Reset unsaved flag BEFORE updating list/filters so leaving an active filter never prompts falsely
                        _hasUnsavedChanges = false;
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
                _isSaving = false;
            }
        }

        /// <summary>
        /// Validates all form fields before saving (unified with CaseDetailWindow rules)
        /// </summary>
        /// <returns>True if all validations pass, false otherwise</returns>
        private bool ValidateForm(bool allowUnchangedLegacySubscriberNumber = false)
        {
            var errors = new List<string>();
            bool isValid = true;
            System.Windows.Controls.Control? firstInvalidControl = null;

            void RecordInvalid(System.Windows.Controls.Control control, string message)
            {
                firstInvalidControl ??= control;
                errors.Add(message);
                isValid = false;
            }

            // 1. Customer Name (required)
            if (!ValidationHelper.ValidateRequiredField(CustomerNameTextBox, "اسم العميل"))
            {
                RecordInvalid(CustomerNameTextBox, "• اسم العميل مطلوب");
            }

            // 2. Title (optional, max length)
            var candidateTitle = TitleTextBox.Text?.Trim();
            if (!string.IsNullOrEmpty(candidateTitle) && candidateTitle.Length > CaseService.MaxCaseTitleLength)
            {
                var titleError = $"موضوع الشكوى لا يمكن أن يزيد عن {CaseService.MaxCaseTitleLength} حرفاً";
                ValidationHelper.SetFieldError(TitleTextBox, titleError);
                RecordInvalid(TitleTextBox, $"• {titleError}");
            }
            else
            {
                ValidationHelper.ClearValidationError(TitleTextBox);
            }

            // 3. Subscriber Number (optional; unchanged legacy preserved; otherwise 14-digit canonical)
            if (allowUnchangedLegacySubscriberNumber)
            {
                ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            }
            else if (string.IsNullOrWhiteSpace(SubscriberNumberTextBox.Text))
            {
                ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            }
            else if (!ValidationHelper.ValidateSubscriberNumber(SubscriberNumberTextBox, isRequired: false))
            {
                RecordInvalid(SubscriberNumberTextBox, $"• رقم المشترك غير مكتمل أو غير صحيح (يجب أن يتكون من 14 رقماً بالصيغة: {SubscriberNumberFormatter.ExampleFormat})");
            }

            // 4. Phone (optional; unchanged legacy preserved; otherwise 7-15 digits)
            if (IsUnchangedLegacyPhone())
            {
                ValidationHelper.ClearValidationError(PhoneTextBox);
            }
            else if (!ValidationHelper.ValidatePhoneNumber(PhoneTextBox, isRequired: false))
            {
                RecordInvalid(PhoneTextBox, "• رقم الهاتف غير صحيح (يجب أن يتكون من 7 إلى 15 رقماً دون حروف)");
            }

            // 5. Problem Description (required)
            if (!ValidationHelper.ValidateRequiredField(ProblemDescriptionTextBox, "وصف الشكوى"))
            {
                RecordInvalid(ProblemDescriptionTextBox, "• وصف الشكوى مطلوب");
            }

            // 6. Category, Status, Priority (required)
            if (!ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "تصنيف الشكوى"))
            {
                RecordInvalid(CategoryComboBox, "• تصنيف الشكوى مطلوب");
            }

            if (!ValidationHelper.ValidateRequiredComboBox(StatusComboBox, "حالة الشكوى"))
            {
                RecordInvalid(StatusComboBox, "• حالة الشكوى مطلوبة");
            }

            if (!ValidationHelper.ValidateRequiredComboBox(PriorityComboBox, "الأولوية"))
            {
                RecordInvalid(PriorityComboBox, "• أولوية الشكوى مطلوبة");
            }

            // 7. Last Meter Reading (optional non-negative numeric)
            if (string.IsNullOrWhiteSpace(LastMeterReadingTextBox.Text))
            {
                ValidationHelper.ClearValidationError(LastMeterReadingTextBox);
            }
            else if (!ValidationHelper.ValidateMeterReading(LastMeterReadingTextBox) ||
                     !ValidationHelper.TryParseNonNegativeDecimal(LastMeterReadingTextBox.Text, out _))
            {
                RecordInvalid(LastMeterReadingTextBox, "• قيمة آخر قراءة للعداد غير صحيحة (يرجى إدخال رقم غير سالب)");
            }

            // 8. Debt Amount (optional non-negative numeric)
            if (string.IsNullOrWhiteSpace(DebtAmountTextBox.Text))
            {
                ValidationHelper.ClearValidationError(DebtAmountTextBox);
            }
            else if (!ValidationHelper.ValidateDebtAmount(DebtAmountTextBox) ||
                     !ValidationHelper.TryParseNonNegativeDecimal(DebtAmountTextBox.Text, out _))
            {
                RecordInvalid(DebtAmountTextBox, "• مبلغ المديونية غير صحيح (يرجى إدخال رقم غير سالب)");
            }

            // 9. Received Date (required & not future; preserve untouched legacy null/date)
            if (IsUnchangedNullLegacyReceivedDate())
            {
                ValidationHelper.ClearValidationError(ReceivedDatePicker);
            }
            else if (!ValidationHelper.ValidateRequiredNotFutureDatePicker(
                ReceivedDatePicker,
                "تاريخ الاستلام",
                _originalSelectedReceivedDate,
                out var receivedDateError))
            {
                RecordInvalid(ReceivedDatePicker, $"• {receivedDateError ?? "تاريخ الاستلام غير صالح"}");
            }

            // 10. Last Reading Date (optional & not future; preserve untouched legacy date)
            if (!ValidationHelper.ValidateDateNotInFuture(
                LastReadingDatePicker,
                "تاريخ آخر قراءة",
                _originalSelectedLastReadingDate,
                out var lastReadingDateError))
            {
                RecordInvalid(LastReadingDatePicker, $"• {lastReadingDateError ?? "تاريخ آخر قراءة غير صالح"}");
            }

            // Show inline validation banner & focus first invalid control (no blocking popup as sole cue)
            if (!isValid)
            {
                if (CaseDetailsTabControl != null && CaseDetailsTabControl.Items.Count > 0)
                {
                    CaseDetailsTabControl.SelectedIndex = 0;
                }

                if (FormValidationSummaryBanner != null && FormValidationSummaryTextBlock != null)
                {
                    FormValidationSummaryTextBlock.Text = $"يرجى تصحيح الحقول المحددة بالأسفل ({errors.Count} خطأ) ثم إعادة المحاولة.";
                    FormValidationSummaryBanner.Visibility = Visibility.Visible;
                }

                ValidationHelper.FocusFirstInvalidControl(firstInvalidControl);
            }
            else if (FormValidationSummaryBanner != null)
            {
                FormValidationSummaryBanner.Visibility = Visibility.Collapsed;
            }

            return isValid;
        }

        /// <summary>
        /// Sets up real-time validation for form fields (unified with CaseDetailWindow)
        /// </summary>
        private void SetupFormValidation()
        {
            // Add TextChanged event handlers for real-time validation & unsaved-changes tracking
            CustomerNameTextBox.TextChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateRequiredField(CustomerNameTextBox, "اسم العميل");
                MarkUnsavedChanges();
            };

            SubscriberNumberInputHelper.Attach(SubscriberNumberTextBox, tb =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateSubscriberNumber(tb, isRequired: false);
                MarkUnsavedChanges();
            });
            
            // Optional fields
            TitleTextBox.TextChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ClearValidationError(TitleTextBox);
                MarkUnsavedChanges();
            };

            PhoneTextBox.TextChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                if (IsUnchangedLegacyPhone())
                {
                    ValidationHelper.ClearValidationError(PhoneTextBox);
                }
                else
                {
                    ValidationHelper.ValidatePhoneNumber(PhoneTextBox, isRequired: false);
                }
                MarkUnsavedChanges();
            };
            
            AddressTextBox.TextChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ClearValidationError(AddressTextBox);
                MarkUnsavedChanges();
            };

            ProblemDescriptionTextBox.TextChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateRequiredField(ProblemDescriptionTextBox, "وصف الشكوى");
                MarkUnsavedChanges();
            };

            ActionsTakenTextBox.TextChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                MarkUnsavedChanges();
            };
            
            LastMeterReadingTextBox.TextChanged += (s, e) => 
            {
                if (_isLoadingCase) return;
                if (!string.IsNullOrWhiteSpace(LastMeterReadingTextBox.Text))
                {
                    ValidationHelper.ValidateMeterReading(LastMeterReadingTextBox);
                }
                else
                {
                    ValidationHelper.ClearValidationError(LastMeterReadingTextBox);
                }
                MarkUnsavedChanges();
            };
            
            DebtAmountTextBox.TextChanged += (s, e) => 
            {
                if (_isLoadingCase) return;
                if (!string.IsNullOrWhiteSpace(DebtAmountTextBox.Text))
                {
                    ValidationHelper.ValidateDebtAmount(DebtAmountTextBox);
                }
                else
                {
                    ValidationHelper.ClearValidationError(DebtAmountTextBox);
                }
                MarkUnsavedChanges();
            };

            // Add SelectionChanged event handlers for editable ComboBoxes (CreatedBy/ModifiedBy/SolvedBy are read-only)
            CategoryComboBox.SelectionChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "تصنيف المشكلة");
                MarkUnsavedChanges();
            };

            // Add SelectedDateChanged event handlers for DatePickers
            ReceivedDatePicker.SelectedDateChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                if (IsUnchangedNullLegacyReceivedDate())
                {
                    ValidationHelper.ClearValidationError(ReceivedDatePicker);
                }
                else
                {
                    ValidationHelper.ValidateRequiredNotFutureDatePicker(
                        ReceivedDatePicker,
                        "تاريخ الاستلام",
                        _originalSelectedReceivedDate,
                        out _);
                }
                MarkUnsavedChanges();
            };

            LastReadingDatePicker.SelectedDateChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateDateNotInFuture(
                    LastReadingDatePicker,
                    "تاريخ آخر قراءة",
                    _originalSelectedLastReadingDate,
                    out _);
                MarkUnsavedChanges();
            };
        }

        // Event handlers
        private async void AddButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!await ConfirmUnsavedChangesBeforeNavigationAsync())
                {
                    return;
                }

                var caseDetailWindow = _serviceProvider.GetRequiredService<CaseDetailWindow>();
                caseDetailWindow.Owner = this;
                var saved = caseDetailWindow.ShowDialog() == true;
                var createdCase = caseDetailWindow.SavedCase;
                if (saved || createdCase != null || caseDetailWindow.CreatedCases.Count > 0)
                {
                    // Preserve active filters/search AND automatically open the newly created case in the editor (UI-UX-2 & 4.3)
                    await RefreshCasesPreservingFiltersAsync(StatusAdded, selectCaseId: createdCase?.Id);
                    if (createdCase != null)
                    {
                        var count = Math.Max(1, caseDetailWindow.CreatedCases.Count);
                        var msg = count > 1
                            ? $"تم إضافة {count} حالات جديدة وفتح آخر حالة في المحرر."
                            : $"تم إضافة الحالة الجديدة ({CaseNumberHelper.GetDisplayNumber(createdCase)}) وفتحها للمتابعة.";
                        _notificationService.ShowSuccess(msg);
                    }
                }
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowDatabaseError("إضافة مشكلة جديدة", ex);
            }
        }

        private async void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isDeleting)
            {
                return;
            }

            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("يرجى تحديد مشكلة للحذف");
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId))
            {
                return;
            }

            _isDeleting = true;
            try
            {
                var targetCase = _selectedCase;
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
                            await _caseService.DeleteCaseAsync(targetCase.Id, currentUserId);
                            Interlocked.Increment(ref _selectCaseVersion);
                            _selectedCase = null;
                            _selectedCaseIndex = -1;
                            _originalSelectedPhone = null;
                            _originalSelectedReceivedDate = null;
                            _originalSelectedLastReadingDate = null;
                            _hasUnsavedChanges = false;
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
                _isDeleting = false;
            }
        }

        private async void ManageEmployeesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var manageEmployeesWindow = _serviceProvider.GetRequiredService<ManageEmployeesWindow>();
                manageEmployeesWindow.Owner = this;
                manageEmployeesWindow.ShowDialog();
                await LoadEmployeesAsync();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة إدارة الموظفين", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private async void ManageCategoriesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var categoriesWindow = _serviceProvider.GetRequiredService<ManageCategoriesWindow>();
                categoriesWindow.Owner = this;
                categoriesWindow.ShowDialog();

                if (categoriesWindow.HasChanges)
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

        private void AuditLogMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var auditLogWindow = _serviceProvider.GetRequiredService<AuditLogWindow>();
                auditLogWindow.Owner = this;
                auditLogWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة سجل التدقيق العام", ex.Message, "حاول مرة أخرى");
            }
        }

        private async void RecycleBinMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var recycleBinWindow = _serviceProvider.GetRequiredService<RecycleBinWindow>();
                recycleBinWindow.Owner = this;
                recycleBinWindow.ShowDialog();

                if (recycleBinWindow.HasChanges)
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
            if (AuditLogDataGrid.SelectedItem is not AuditLog selectedLog)
            {
                _notificationService.ShowWarning("يرجى اختيار حركة من سجل التدقيق أولاً لعرض تفاصيلها");
                return;
            }

            var caseLabel = _selectedCase != null
                ? $"شكوى {CaseNumberHelper.GetDisplayNumber(_selectedCase)}"
                : null;

            var dialog = new AuditLogDetailsDialog(selectedLog, caseLabel)
            {
                Owner = this
            };
            dialog.ShowDialog();
        }

        private void ViewCaseAuditDetailsButton_Click(object sender, RoutedEventArgs e)
        {
            OpenSelectedCaseAuditDetails();
        }

        private void AuditLogDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
            {
                return;
            }

            if (AuditLogDataGrid.SelectedItem is AuditLog)
            {
                OpenSelectedCaseAuditDetails();
            }
        }

        private void ChangePassword_Click(object sender, RoutedEventArgs e)
        {
            var currentUser = _currentUserSession?.CurrentUser ?? App.CurrentUser;
            if (currentUser == null)
            {
                return;
            }

            try
            {
                var authService = _serviceProvider.GetRequiredService<IAuthService>();
                var passwordHasher = _serviceProvider.GetRequiredService<IPasswordHasher>();
                var dialog = new ChangePasswordDialog(
                    authService,
                    passwordHasher,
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
            if (_isClosingInProgress)
            {
                return;
            }

            _isNavigatingToDashboard = true;
            _shutdownAfterClose = false;
            this.Close();
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosingInProgress)
            {
                return;
            }

            _shutdownAfterClose = true;
            _isNavigatingToDashboard = false;
            this.Close();
        }

        private void ShortcutsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var shortcutsWindow = new ShortcutsWindow
                {
                    Owner = this
                };
                shortcutsWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة الاختصارات", ex.Message);
            }
        }

        private void HelpGuide_Click(object sender, RoutedEventArgs e)
        {
            var helpText = @"📖 دليل استخدام النظام

🎯 الوظائف الأساسية:
• إضافة مشكلة جديدة: Ctrl+N
• حفظ التغييرات: Ctrl+S
• حذف المشكلة: Ctrl+Delete (خارج حقول الكتابة)
• تحديث البيانات: F5
• التركيز على البحث السريع: Ctrl+F
• التنقل بين المشاكل: Ctrl+↑ / Ctrl+↓
• مسح التحديد: Esc

🔍 البحث والفلترة:
• استخدم حقل البحث السريع للبحث باسم العميل أو رقم المشترك (بشرطات أو بدون)
• افتح «فلاتر متقدمة» لتصفية القائمة حسب الحالة والتصنيف والأولوية والسنة والموظف المسؤول
• يمكنك فتح «⚙ المزيد ← ⌨ اختصارات لوحة المفاتيح» في أي وقت لعرض كل الاختصارات الفعّالة.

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
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var diagnosticWindow = _serviceProvider.GetRequiredService<DiagnosticWindow>();
                diagnosticWindow.Owner = this;
                diagnosticWindow.Show();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة التشخيص", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            var version = AppVersionHelper.GetDisplayVersion();
            var aboutText = $@"نظام إدارة مشاكل العملاء

الإصدار: {version}
المطور: مصطفى اسماعيل

المميزات:
• إدارة ومتابعة مشاكل العملاء والمرفقات والمراسلات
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
            if (comboBox?.SelectedItem == null)
            {
                return null;
            }

            if (comboBox.SelectedItem is string str)
            {
                return str;
            }

            if (comboBox.SelectedItem is ComboBoxItem item)
            {
                return item.Content?.ToString();
            }

            return comboBox.SelectedItem.ToString();
        }

        private void HeaderCaseNumberButton_Click(object sender, RoutedEventArgs e)
        {
            var caseNumber = _selectedCase?.CaseNumber?.Trim();
            if (string.IsNullOrWhiteSpace(caseNumber))
            {
                return;
            }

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

        private void MonthlyGroupingCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || _isUpdatingFilters || _isRestoringDatabase || CasesListBox?.ItemsSource == null)
            {
                return;
            }

            // Preserve selected case without firing SelectionChanged or a false unsaved-changes prompt
            UpdateCasesList();
        }

        private void ApplyQuickFilterChip(QuickFilterChipMode targetMode)
        {
            if (_isRestoringDatabase || _loadingService.IsLoading)
            {
                return;
            }

            _quickSearchDebounceTimer.Stop();
            var nextMode = targetMode == QuickFilterChipMode.All
                ? QuickFilterChipMode.All
                : (_activeQuickFilterChip == targetMode ? QuickFilterChipMode.All : targetMode);

            _isUpdatingFilters = true;
            try
            {
                _advancedSearchResults = null;
                var previousMode = _activeQuickFilterChip;
                _activeQuickFilterChip = nextMode;

                // Synchronize corresponding dropdowns cleanly so AdvancedFiltersExpander & ClearFilters stay accurate
                if (nextMode == QuickFilterChipMode.All)
                {
                    if (StatusFilterComboBox?.Items.Count > 0) StatusFilterComboBox.SelectedIndex = 0;
                    if (PriorityFilterComboBox?.Items.Count > 0) PriorityFilterComboBox.SelectedIndex = 0;
                    if (YearComboBox?.Items.Count > 0) YearComboBox.SelectedIndex = 0;
                    if (MonthComboBox?.Items.Count > 0) MonthComboBox.SelectedIndex = 0;
                }
                else if (nextMode == QuickFilterChipMode.Active)
                {
                    if (StatusFilterComboBox?.Items.Count > 0) StatusFilterComboBox.SelectedIndex = 0;
                    if (previousMode == QuickFilterChipMode.Urgent && PriorityFilterComboBox?.Items.Count > 0)
                        PriorityFilterComboBox.SelectedIndex = 0;
                    if (previousMode == QuickFilterChipMode.CurrentMonth)
                    {
                        if (YearComboBox?.Items.Count > 0) YearComboBox.SelectedIndex = 0;
                        if (MonthComboBox?.Items.Count > 0) MonthComboBox.SelectedIndex = 0;
                    }
                }
                else if (nextMode == QuickFilterChipMode.Urgent)
                {
                    if (PriorityFilterComboBox != null)
                        PriorityFilterComboBox.SelectedItem = CasePriorities.Urgent;
                    if (previousMode == QuickFilterChipMode.CurrentMonth)
                    {
                        if (YearComboBox?.Items.Count > 0) YearComboBox.SelectedIndex = 0;
                        if (MonthComboBox?.Items.Count > 0) MonthComboBox.SelectedIndex = 0;
                    }
                }
                else if (nextMode == QuickFilterChipMode.CurrentMonth)
                {
                    var now = DateTime.Now;
                    var currentYearText = now.Year.ToString(CultureInfo.InvariantCulture);
                    if (YearComboBox != null)
                    {
                        if (!YearComboBox.Items.Contains(currentYearText))
                        {
                            YearComboBox.Items.Insert(1, currentYearText);
                        }
                        YearComboBox.SelectedItem = currentYearText;
                    }

                    if (MonthComboBox != null)
                    {
                        MonthComboBox.SelectedItem = CaseNumberHelper.FormatMonthFilterOption(now.Month);
                    }

                    if (previousMode == QuickFilterChipMode.Urgent && PriorityFilterComboBox?.Items.Count > 0)
                        PriorityFilterComboBox.SelectedIndex = 0;
                }
            }
            finally
            {
                _isUpdatingFilters = false;
            }

            UpdateQuickFilterChipStyles();
            UpdateCasesList();
        }

        private void ChipActiveButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.Active);
        private void ChipUrgentButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.Urgent);
        private void ChipCurrentMonthButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.CurrentMonth);
        private void ChipAllButton_Click(object sender, RoutedEventArgs e) => ApplyQuickFilterChip(QuickFilterChipMode.All);

        private void SyncQuickFilterChipFromDropdowns()
        {
            var statusFilter = GetComboBoxSelectedText(StatusFilterComboBox);
            var priorityFilter = GetComboBoxSelectedText(PriorityFilterComboBox);
            var yearFilter = GetComboBoxSelectedText(YearComboBox);
            var monthFilter = GetComboBoxSelectedText(MonthComboBox);

            var now = DateTime.Now;
            var currentYearStr = now.Year.ToString(CultureInfo.InvariantCulture);
            var currentMonthStr = CaseNumberHelper.FormatMonthFilterOption(now.Month);

            if (_activeQuickFilterChip == QuickFilterChipMode.Active && IsSpecificDropdownFilter(statusFilter))
            {
                _activeQuickFilterChip = QuickFilterChipMode.All;
            }
            else if (_activeQuickFilterChip == QuickFilterChipMode.Urgent &&
                     !string.Equals(priorityFilter, CasePriorities.Urgent, StringComparison.Ordinal))
            {
                _activeQuickFilterChip = QuickFilterChipMode.All;
            }
            else if (_activeQuickFilterChip == QuickFilterChipMode.CurrentMonth &&
                     (!string.Equals(yearFilter, currentYearStr, StringComparison.Ordinal) ||
                      !string.Equals(monthFilter, currentMonthStr, StringComparison.Ordinal)))
            {
                _activeQuickFilterChip = QuickFilterChipMode.All;
            }

            if (_activeQuickFilterChip == QuickFilterChipMode.All)
            {
                if (string.Equals(priorityFilter, CasePriorities.Urgent, StringComparison.Ordinal) &&
                    !IsSpecificDropdownFilter(statusFilter) &&
                    !IsSpecificDropdownFilter(yearFilter) &&
                    !IsSpecificDropdownFilter(monthFilter))
                {
                    _activeQuickFilterChip = QuickFilterChipMode.Urgent;
                }
                else if (string.Equals(yearFilter, currentYearStr, StringComparison.Ordinal) &&
                         string.Equals(monthFilter, currentMonthStr, StringComparison.Ordinal) &&
                         !IsSpecificDropdownFilter(statusFilter) &&
                         !IsSpecificDropdownFilter(priorityFilter))
                {
                    _activeQuickFilterChip = QuickFilterChipMode.CurrentMonth;
                }
            }

            UpdateQuickFilterChipStyles();
        }

        private void OnSidebarFilterChanged()
        {
            if (_isUpdatingFilters || _isRestoringDatabase)
            {
                return;
            }

            SyncQuickFilterChipFromDropdowns();

            if (_advancedSearchResults != null)
            {
                _advancedSearchResults = null;
                UpdateCasesList();
                return;
            }

            ApplyCurrentFilters();
        }

        private void UpdateQuickSearchPlaceholder()
        {
            if (QuickSearchPlaceholderTextBlock == null || QuickSearchBox == null)
            {
                return;
            }

            var hasText = !string.IsNullOrEmpty(QuickSearchBox.Text);
            QuickSearchPlaceholderTextBlock.Visibility = hasText ? Visibility.Collapsed : Visibility.Visible;

            var selectedType = GetComboBoxSelectedText(SearchTypeComboBox);
            var includeFullText = FullTextSearchCheckBox?.IsChecked == true;

            QuickSearchPlaceholderTextBlock.Text = selectedType switch
            {
                "رقم الشكوى" => "ابحث برقم الشكوى (مثال: 2026-01-0001)...",
                "اسم العميل" => "ابحث باسم العميل...",
                "موضوع الشكوى" or "عنوان القضية" => "ابحث في موضوع الشكوى...",
                "رقم المشترك" => "ابحث برقم المشترك (بشرطات أو بدون)...",
                CaseFilterHelper.PhoneSearchType => "ابحث برقم الهاتف...",
                "التصنيف" => "ابحث باسم التصنيف...",
                "حالة الشكوى" or "حالة المشكلة" => "ابحث بحالة الشكوى (جديدة، قيد التنفيذ...)...",
                "الأولوية" => "ابحث بالأولوية (عاجلة، عالية، عادية، منخفضة)...",
                "الموظف المسؤول" => "ابحث باسم الموظف المسؤول...",
                _ when includeFullText => "ابحث أيضاً في وصف الشكوى والإجراءات وعنوان السكن...",
                _ => "ابحث برقم الشكوى أو اسم العميل أو الموضوع أو رقم المشترك أو الهاتف..."
            };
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
            if (_isUpdatingFilters || _isRestoringDatabase || _loadingService.IsLoading)
            {
                return;
            }

            OnSidebarFilterChanged();
        }

        private async void QuickSearchBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != Key.Enter)
            {
                return;
            }

            e.Handled = true;
            _quickSearchDebounceTimer.Stop();

            if (_isUpdatingFilters || _isRestoringDatabase || _loadingService.IsLoading || _isSaving || _isDeleting)
            {
                return;
            }

            OnSidebarFilterChanged();

            var displayed = GetCurrentlyDisplayedCases();
            if (displayed.Count == 1)
            {
                try
                {
                    // Route through unsaved-changes-aware navigation so edits on another case are never silently discarded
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

        private void StatusFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            OnSidebarFilterChanged();
        }

        private void CategoryFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            OnSidebarFilterChanged();
        }

        private void PriorityFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            OnSidebarFilterChanged();
        }

        private void ResponsibleEmployeeFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            OnSidebarFilterChanged();
        }

        private void MonthComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            OnSidebarFilterChanged();
        }

        private void AgingFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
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
                    await RefreshCasesPreservingFiltersAsync(StatusReady, selectCaseId: _selectedCase?.Id);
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
            if (string.IsNullOrWhiteSpace(rawSub))
            {
                return;
            }

            try
            {
                var profileWindow = _serviceProvider.GetRequiredService<SubscriberProfileWindow>();
                profileWindow.Owner = this;
                if (_selectedCase?.CustomerId is int cid && cid > 0 &&
                    string.Equals(
                        SubscriberNumberFormatter.NormalizeForLookup(rawSub),
                        SubscriberNumberFormatter.NormalizeForLookup(_selectedCase.SubscriberNumber),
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
                    await RefreshCasesPreservingFiltersAsync(StatusReady, selectCaseId: _selectedCase?.Id);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("خطأ في فتح ملف المشترك", ex.Message);
            }
        }

        private void ApplyCurrentFilters()
        {
            if (_isUpdatingFilters || _isRestoringDatabase || CasesListBox?.ItemsSource == null)
            {
                return;
            }

            ICollectionView? view = CollectionViewSource.GetDefaultView(CasesListBox.ItemsSource);
            if (view == null)
            {
                return;
            }

            var searchText = QuickSearchBox?.Text?.Trim() ?? string.Empty;
            var yearFilter = GetComboBoxSelectedText(YearComboBox);
            var monthFilter = GetComboBoxSelectedText(MonthComboBox);
            var agingFilter = GetComboBoxSelectedText(AgingFilterComboBox);
            var searchType = GetComboBoxSelectedText(SearchTypeComboBox);
            var statusFilter = GetComboBoxSelectedText(StatusFilterComboBox);
            var categoryFilter = GetComboBoxSelectedText(CategoryFilterComboBox);
            var priorityFilter = GetComboBoxSelectedText(PriorityFilterComboBox);
            var responsibleEmployeeFilter = GetComboBoxSelectedText(ResponsibleEmployeeFilterComboBox);
            var includeFullText = FullTextSearchCheckBox?.IsChecked == true;
            var activeChip = _activeQuickFilterChip;
            var currentDate = DateTime.Now;
            var today = currentDate.Date;

            bool hasBaseFilter = CaseFilterHelper.HasActiveFilter(
                searchText,
                yearFilter,
                statusFilter,
                categoryFilter,
                priorityFilter,
                responsibleEmployeeFilter,
                monthFilter,
                agingFilter);
            bool hasChipFilter = activeChip != QuickFilterChipMode.All;

            using (view.DeferRefresh())
            {
                view.GroupDescriptions.Clear();
                if (IsMonthlyGroupingEnabled())
                {
                    view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(Case.CreatedDate), MonthGroupConverter));
                }

                if (!hasBaseFilter && !hasChipFilter)
                {
                    view.Filter = null;
                }
                else
                {
                    view.Filter = item =>
                    {
                        if (item is not Case caseItem)
                        {
                            return false;
                        }

                        if (activeChip == QuickFilterChipMode.Active &&
                            (string.Equals(caseItem.Status?.Trim(), "تم حلها", StringComparison.Ordinal) ||
                             string.Equals(caseItem.Status?.Trim(), "مغلقة", StringComparison.Ordinal)))
                        {
                            return false;
                        }

                        if (activeChip == QuickFilterChipMode.Urgent &&
                            !string.Equals(CasePriorities.Normalize(caseItem.Priority), CasePriorities.Urgent, StringComparison.Ordinal))
                        {
                            return false;
                        }

                        if (activeChip == QuickFilterChipMode.CurrentMonth)
                        {
                            var eff = CaseAgingHelper.GetEffectiveCaseDate(caseItem);
                            if (!eff.HasValue || eff.Value.Year != currentDate.Year || eff.Value.Month != currentDate.Month)
                            {
                                return false;
                            }
                        }

                        return CaseFilterHelper.MatchesFilter(
                            caseItem,
                            searchText,
                            searchType,
                            yearFilter,
                            statusFilter,
                            categoryFilter,
                            priorityFilter,
                            responsibleEmployeeFilter,
                            monthFilter,
                            agingFilter,
                            includeFullText,
                            today);
                    };
                }
            }

            var displayedCount = CasesListBox.Items.Count;
            UpdateSearchResultsSummary(displayedCount);
            UpdateCasesCount(displayedCount);
            UpdateCasesEmptyState(displayedCount);
            UpdateFilterIndicators();
        }

        private static bool IsSpecificDropdownFilter(string? value)
        {
            var trimmed = value?.Trim();
            return !string.IsNullOrEmpty(trimmed) &&
                   !string.Equals(trimmed, CaseFilterHelper.AllSentinel, StringComparison.Ordinal);
        }

        private void UpdateFilterIndicators()
        {
            var searchText = QuickSearchBox?.Text?.Trim();
            var statusFilter = GetComboBoxSelectedText(StatusFilterComboBox);
            var categoryFilter = GetComboBoxSelectedText(CategoryFilterComboBox);
            var priorityFilter = GetComboBoxSelectedText(PriorityFilterComboBox);
            var yearFilter = GetComboBoxSelectedText(YearComboBox);
            var monthFilter = GetComboBoxSelectedText(MonthComboBox);
            var agingFilter = GetComboBoxSelectedText(AgingFilterComboBox);
            var responsibleFilter = GetComboBoxSelectedText(ResponsibleEmployeeFilterComboBox);

            int activeAdvancedCount = 0;
            if (IsSpecificDropdownFilter(statusFilter)) activeAdvancedCount++;
            if (IsSpecificDropdownFilter(categoryFilter)) activeAdvancedCount++;
            if (IsSpecificDropdownFilter(priorityFilter)) activeAdvancedCount++;
            if (IsSpecificDropdownFilter(yearFilter)) activeAdvancedCount++;
            if (IsSpecificDropdownFilter(monthFilter)) activeAdvancedCount++;
            if (CaseAgingHelper.IsSpecificAgingFilter(agingFilter)) activeAdvancedCount++;
            if (IsSpecificDropdownFilter(responsibleFilter)) activeAdvancedCount++;

            if (AdvancedFiltersExpander != null)
            {
                AdvancedFiltersExpander.Header = activeAdvancedCount > 0
                    ? $"فلاتر متقدمة (نشط: {activeAdvancedCount})"
                    : "فلاتر متقدمة";
            }

            if (ClearFiltersButton != null)
            {
                bool hasAnyActiveFilter =
                    _advancedSearchResults != null ||
                    _activeQuickFilterChip != QuickFilterChipMode.All ||
                    (FullTextSearchCheckBox?.IsChecked == true) ||
                    CaseFilterHelper.HasActiveFilter(
                        searchText,
                        yearFilter,
                        statusFilter,
                        categoryFilter,
                        priorityFilter,
                        responsibleFilter,
                        monthFilter,
                        agingFilter);

                ClearFiltersButton.IsEnabled = hasAnyActiveFilter;
            }
        }

        private void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isRestoringDatabase)
            {
                return;
            }

            _quickSearchDebounceTimer.Stop();
            _isUpdatingFilters = true;
            try
            {
                if (QuickSearchBox != null) QuickSearchBox.Text = string.Empty;
                if (FullTextSearchCheckBox != null) FullTextSearchCheckBox.IsChecked = false;
                if (StatusFilterComboBox?.Items.Count > 0) StatusFilterComboBox.SelectedIndex = 0;
                if (CategoryFilterComboBox?.Items.Count > 0) CategoryFilterComboBox.SelectedIndex = 0;
                if (PriorityFilterComboBox?.Items.Count > 0) PriorityFilterComboBox.SelectedIndex = 0;
                if (YearComboBox?.Items.Count > 0) YearComboBox.SelectedIndex = 0;
                if (MonthComboBox?.Items.Count > 0) MonthComboBox.SelectedIndex = 0;
                if (AgingFilterComboBox?.Items.Count > 0) AgingFilterComboBox.SelectedIndex = 0;
                if (SearchTypeComboBox?.Items.Count > 0) SearchTypeComboBox.SelectedIndex = 0;
                if (ResponsibleEmployeeFilterComboBox?.Items.Count > 0) ResponsibleEmployeeFilterComboBox.SelectedIndex = 0;
                _activeQuickFilterChip = QuickFilterChipMode.All;
                _advancedSearchResults = null;
            }
            finally
            {
                _isUpdatingFilters = false;
            }

            UpdateQuickFilterChipStyles();
            UpdateCasesList();
            UpdateFilterIndicators();
        }

        private void UpdateSearchResultsSummary(int resultCount)
        {
            if (SearchResultsSummary != null)
            {
                SearchResultsSummary.Text = $"تم العثور على {resultCount} نتيجة";
            }
        }

        private void YearComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            OnSidebarFilterChanged();
        }

        private void SearchTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateQuickSearchPlaceholder();
            OnSidebarFilterChanged();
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
                    correspondences = (await _caseService.SearchCorrespondencesByYearlyNumberAsync(yearlyNumber)).ToList();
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
            if (_suppressSelectionChanged || _isRestoringDatabase)
            {
                return;
            }

            if (CasesListBox.SelectedItem is Case selectedCase)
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

        private static List<Case> SortCaseList(IEnumerable<Case> source, string? sortBy)
        {
            return sortBy switch
            {
                "تاريخ الإنشاء (الأحدث)" => source.OrderByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList(),
                "تاريخ الإنشاء (الأقدم)" => source.OrderBy(c => c.CreatedDate).ThenBy(c => c.Id).ToList(),
                "رقم الشكوى" => source.OrderByDescending(c => c.CaseNumber ?? string.Empty, StringComparer.Ordinal).ThenByDescending(c => c.Id).ToList(),
                "اسم العميل" => source.OrderBy(c => c.CustomerName).ToList(),
                "رقم المشترك" => source.OrderBy(c => c.SubscriberNumber ?? "").ToList(),
                "حالة الشكوى" or "حالة المشكلة" => source.OrderBy(c => c.Status).ToList(),
                "الأولوية" => source.OrderBy(c => CasePriorities.GetSortOrder(c.Priority)).ThenByDescending(c => c.CreatedDate).ToList(),
                "الموظف المسؤول" => source
                    .OrderBy(c => string.IsNullOrWhiteSpace(c.ResponsibleEmployee?.Name) ? 1 : 0)
                    .ThenBy(c => c.ResponsibleEmployee?.Name ?? string.Empty)
                    .ThenByDescending(c => c.CreatedDate)
                    .ToList(),
                "التصنيف" => source.OrderBy(c => c.Category?.CategoryName).ToList(),
                _ => source.OrderByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList()
            };
        }

        private static List<Case> SortCaseListForMonthlyGrouping(IEnumerable<Case> source, string? sortBy)
        {
            var grouped = source.OrderByDescending(c => CaseNumberHelper.GetMonthGroupKey(c.CreatedDate), StringComparer.Ordinal);
            return sortBy switch
            {
                "تاريخ الإنشاء (الأحدث)" => grouped.ThenByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList(),
                "تاريخ الإنشاء (الأقدم)" => grouped.ThenBy(c => c.CreatedDate).ThenBy(c => c.Id).ToList(),
                "رقم الشكوى" => grouped.ThenByDescending(c => c.CaseNumber ?? string.Empty, StringComparer.Ordinal).ThenByDescending(c => c.Id).ToList(),
                "اسم العميل" => grouped.ThenBy(c => c.CustomerName).ToList(),
                "رقم المشترك" => grouped.ThenBy(c => c.SubscriberNumber ?? "").ToList(),
                "حالة الشكوى" or "حالة المشكلة" => grouped.ThenBy(c => c.Status).ToList(),
                "الأولوية" => grouped.ThenBy(c => CasePriorities.GetSortOrder(c.Priority)).ThenByDescending(c => c.CreatedDate).ToList(),
                "الموظف المسؤول" => grouped
                    .ThenBy(c => string.IsNullOrWhiteSpace(c.ResponsibleEmployee?.Name) ? 1 : 0)
                    .ThenBy(c => c.ResponsibleEmployee?.Name ?? string.Empty)
                    .ThenByDescending(c => c.CreatedDate)
                    .ToList(),
                "التصنيف" => grouped.ThenBy(c => c.Category?.CategoryName).ToList(),
                _ => grouped.ThenByDescending(c => c.CreatedDate).ThenByDescending(c => c.Id).ToList()
            };
        }

        private void SortComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isUpdatingFilters || _isRestoringDatabase)
            {
                return;
            }

            var sortBy = GetComboBoxSelectedText(SortComboBox);
            if (!string.IsNullOrEmpty(sortBy))
            {
                SortCases(sortBy);
            }
        }

        private void SortCases(string sortBy)
        {
            if (_advancedSearchResults != null)
            {
                _advancedSearchResults = SortCaseList(_advancedSearchResults, sortBy);
            }
            else
            {
                _allCases = SortCaseList(_allCases, sortBy);
            }

            UpdateCasesList();
        }

        private async void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            await SaveChangesAsync();
        }

        private async void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى للطباعة");
                return;
            }

            try
            {
                Case? fullCase;
                using (BusyScope.Enter(PrintButton))
                {
                    fullCase = await LoadFullCaseForPrintAsync(_selectedCase.Id, _selectedCase);
                }
                if (fullCase == null)
                {
                    _notificationService.ShowWarning("تعذر تحميل بيانات الشكوى المحددة للطباعة");
                    return;
                }

                var printService = _serviceProvider.GetRequiredService<IPrintService>();
                var printPreviewWindow = new PrintPreviewWindow(printService, fullCase)
                {
                    Owner = this
                };
                printPreviewWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في الطباعة", ex.Message, "تأكد من إعدادات الطباعة وحاول مرة أخرى");
            }
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            RefreshData();
        }

        private void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var settingsWindow = _serviceProvider.GetRequiredService<SettingsWindow>();
                settingsWindow.Owner = this;
                settingsWindow.ShowDialog();
                RefreshExternalBackupReminder();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح الإعدادات", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private async void AttachButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loadingService.IsLoading || _isSaving || _isRestoringDatabase)
            {
                return;
            }

            if (_selectedCase == null)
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

                if (openFileDialog.ShowDialog(this) != true)
                    return;

                var selectedPaths = openFileDialog.FileNames
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                await AttachFilesToSelectedCaseAsync(selectedPaths, skippedDirectories: 0);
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
            bool canAcceptDrop =
                _selectedCase != null &&
                !_loadingService.IsLoading &&
                !_isSaving &&
                !_isRestoringDatabase &&
                e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop);

            e.Effects = canAcceptDrop ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
            e.Handled = true;
        }

        private async void AttachmentsDropTarget_Drop(object sender, System.Windows.DragEventArgs e)
        {
            e.Handled = true;
            if (_loadingService.IsLoading || _isSaving || _isRestoringDatabase)
            {
                return;
            }

            if (_selectedCase == null)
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
                WpfMessageBox.Show(
                    $"حصل خطأ أثناء معالجة الملفات المسحوبة:\n{ex.Message}",
                    "خطأ في إضافة المرفقات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async Task AttachFilesToSelectedCaseAsync(IReadOnlyList<string> rawPaths, int skippedDirectories)
        {
            if (_selectedCase == null || _loadingService.IsLoading || _isSaving || _isRestoringDatabase)
            {
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId))
            {
                return;
            }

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

            var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
            var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
            bool defaultIsCopy = fileManager.IsCopyMode(settingsService.GetAttachmentManagementMode());

            var modeDialog = new AttachmentModeDialog(existingFiles, defaultIsCopy, fileManager)
            {
                Owner = this
            };

            if (modeDialog.ShowDialog() != true)
            {
                return;
            }

            bool useCopyMode = modeDialog.CopyToCaseFolder;
            string description = modeDialog.AttachmentDescription;
            int selectedCaseId = _selectedCase.Id;
            AttachmentBatchResult? batchResult = null;

            string loadingText = existingFiles.Count == 1
                ? (useCopyMode ? "جاري نسخ وإضافة المرفق..." : "جاري ربط وإضافة المرفق...")
                : (useCopyMode ? $"جاري نسخ وإضافة {existingFiles.Count} مرفقات..." : $"جاري ربط وإضافة {existingFiles.Count} مرفقات...");

            using (BusyScope.Enter(AttachButton, DeleteAttachmentButton))
            await _loadingService.ExecuteWithLoadingAsync(async () =>
            {
                SetStatus(StatusSaving);
                try
                {
                    batchResult = await AttachmentQuickActionHelper.AddFilesToCaseAsync(
                        selectedCaseId,
                        currentUserId,
                        existingFiles,
                        useCopyMode,
                        description,
                        _caseService,
                        fileManager);

                    if (batchResult.SucceededCount > 0)
                    {
                        await RefreshCaseDataAsync();
                    }
                }
                finally
                {
                    SetStatus(batchResult?.SucceededCount > 0 ? StatusAdded : StatusReady);
                }
            }, loadingText);

            UpdateOpenCaseFolderButtonState();

            if (batchResult == null)
            {
                return;
            }

            var summary = AttachmentQuickActionHelper.BuildBatchSummaryMessage(batchResult, useCopyMode, skippedDirectories);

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

        private void OpenAttachmentFileButton_Click(object sender, RoutedEventArgs e)
        {
            if (AttachmentsDataGrid.SelectedItem is not Attachment attachment)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار مرفق من الجدول أولاً لفتحه.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
            AttachmentQuickActionHelper.OpenFile(attachment.FilePath, attachment.FileName, fileManager);
        }

        private void OpenAttachmentLocationButton_Click(object sender, RoutedEventArgs e)
        {
            if (AttachmentsDataGrid.SelectedItem is not Attachment attachment)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار مرفق من الجدول أولاً لفتح موقعه.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
            AttachmentQuickActionHelper.OpenFileLocation(attachment.FilePath, fileManager);
        }

        private void AttachmentsDataGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter && AttachmentsDataGrid.SelectedItem is Attachment attachment)
            {
                e.Handled = true;
                var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
                AttachmentQuickActionHelper.OpenFile(attachment.FilePath, attachment.FileName, fileManager);
            }
        }

        private async void DeleteAttachmentButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isDeletingAttachment)
            {
                return;
            }

            if (AttachmentsDataGrid.SelectedItem is Attachment attachment)
            {
                _isDeletingAttachment = true;
                try
                {
                    var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
                    bool isManagedCopy = fileManager.IsManagedAttachmentPath(attachment.FilePath);

                    string confirmMessage = isManagedCopy
                        ? $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل وحذف النسخة المحفوظة داخل مجلد مرفقات البرنامج."
                        : $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل من البرنامج فقط، وسيبقى الملف الأصلي في مكانه دون حذف.";

                    if (ArabicConfirmDialog.Confirm(
                        this,
                        "تأكيد حذف المرفق",
                        confirmMessage,
                        confirmButtonText: "نعم، حذف المرفق",
                        cancelButtonText: "إلغاء",
                        tone: ArabicConfirmTone.Danger,
                        isDestructive: true))
                    {
                        string? managedFileDeleteWarning = null;
                        bool attachmentDeleted = false;

                        using (BusyScope.Enter(AttachButton, DeleteAttachmentButton))
                        await _loadingService.ExecuteWithLoadingAsync(async () =>
                        {
                            SetStatus(StatusDeleting);
                            try
                            {
                                await _caseService.DeleteAttachmentAsync(attachment.Id, App.CurrentUser?.Id);

                                // Delete physical file ONLY if it is inside the app's managed attachments folder
                                if (isManagedCopy)
                                {
                                    try
                                    {
                                        fileManager.DeleteManagedFile(attachment.FilePath);
                                    }
                                    catch (Exception fileEx)
                                    {
                                        managedFileDeleteWarning =
                                            $"تم حذف المرفق من سجل الشكوى، لكن تعذر حذف نسخة الملف من المجلد (قد يكون مفتوحاً في برنامج آخر).\n\nالتفاصيل: {fileEx.Message}";
                                    }
                                }

                                // تحديث البيانات تلقائياً
                                await RefreshCaseDataAsync();
                                attachmentDeleted = true;
                            }
                            finally
                            {
                                SetStatus(attachmentDeleted ? StatusDeleted : StatusReady);
                            }
                        }, "جاري حذف المرفق...");

                        UpdateOpenCaseFolderButtonState();

                        if (!string.IsNullOrEmpty(managedFileDeleteWarning))
                        {
                            WpfMessageBox.Show(
                                managedFileDeleteWarning,
                                "تنبيه",
                                MessageBoxButton.OK,
                                MessageBoxImage.Warning);
                        }

                        if (attachmentDeleted)
                        {
                            _notificationService.ShowSuccess("تم حذف المرفق بنجاح");
                        }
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
                    _isDeletingAttachment = false;
                }
            }
            else
            {
                _notificationService.ShowWarning("يرجى اختيار مرفق للحذف");
            }
        }

        private void OpenCaseFolderButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedCase == null || _selectedCase.Id <= 0)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار شكوى محفوظة أولاً لفتح مجلد المرفقات الخاص بها.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            try
            {
                var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
                if (!fileManager.TryOpenCaseFolder(_selectedCase.Id, out var errorMessage))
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
                WpfMessageBox.Show(
                    $"تعذر فتح مجلد الشكوى:\n{ex.Message}",
                    "خطأ في فتح المجلد",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void MoveAttachmentButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedCase == null || _selectedCase.Id <= 0)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار شكوى محفوظة أولاً لنقل أحد مرفقاتها.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (AttachmentsDataGrid.SelectedItem is not Attachment attachment)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار مرفق من الجدول أولاً لنقله إلى شكوى أخرى.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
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

            try
            {
                var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
                var moveDialog = new MoveAttachmentDialog(
                    attachment,
                    _selectedCase.Id,
                    _selectedCase.CustomerName,
                    _caseService,
                    fileManager,
                    App.CurrentUser.Id)
                {
                    Owner = this
                };

                if (moveDialog.ShowDialog() == true && moveDialog.SelectedTargetCase != null)
                {
                    var targetCase = moveDialog.SelectedTargetCase;
                    await RefreshCaseDataAsync();
                    UpdateOpenCaseFolderButtonState();
                    SetStatus($"تم نقل المرفق إلى الشكوى رقم {targetCase.Id}");
                    _notificationService.ShowSuccess(
                        "تم نقل المرفق بنجاح",
                        $"تم نقل المرفق '{attachment.FileName}' إلى الشكوى رقم {targetCase.Id} ({targetCase.CustomerName}).");
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر نقل المرفق '{attachment.FileName}':\n{ex.Message}",
                    "خطأ في نقل المرفق",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void BackupAttachmentsZipButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedCase == null || _selectedCase.Id <= 0)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار شكوى محفوظة أولاً لعمل نسخة مضغوطة لمرفقاتها.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            try
            {
                var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
                var result = await AttachmentZipBackupHelper.BackupCaseAttachmentsToZipAsync(
                    this,
                    _selectedCase.Id,
                    _caseService,
                    fileManager,
                    SetStatus,
                    AttachButton,
                    MoveAttachmentButton,
                    BackupAttachmentsZipButton,
                    DeleteAttachmentButton);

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
                WpfMessageBox.Show(
                    $"حصل خطأ أثناء عمل نسخة مضغوطة للمرفقات:\n{ex.Message}",
                    "خطأ في النسخ الاحتياطي للمرفقات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void AttachmentDetailsButton_Click(object sender, RoutedEventArgs e)
        {
            _ = OpenSelectedAttachmentDetailsAsync(showSelectionWarning: true);
        }

        private void AttachmentsDataGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
            {
                return;
            }

            _ = OpenSelectedAttachmentDetailsAsync(showSelectionWarning: false);
        }

        private async Task OpenSelectedAttachmentDetailsAsync(bool showSelectionWarning)
        {
            if (_isOpeningAttachmentDetails)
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

            _isOpeningAttachmentDetails = true;
            try
            {
                var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
                var detailsWindow = new AttachmentDetailsWindow(
                    attachment,
                    fileManager,
                    _caseService,
                    _selectedCase?.CustomerName)
                {
                    Owner = this
                };
                detailsWindow.ShowDialog();

                if (detailsWindow.AttachmentMoved && detailsWindow.MovedToCase != null)
                {
                    var targetCase = detailsWindow.MovedToCase;
                    await RefreshCaseDataAsync();
                    UpdateOpenCaseFolderButtonState();
                    SetStatus($"تم نقل المرفق إلى الشكوى رقم {targetCase.Id}");
                    _notificationService.ShowSuccess(
                        "تم نقل المرفق بنجاح",
                        $"تم نقل المرفق '{attachment.FileName}' إلى الشكوى رقم {targetCase.Id} ({targetCase.CustomerName}).");
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر فتح تفاصيل المرفق '{attachment.FileName}'.\n\nالتفاصيل: {ex.Message}",
                    "خطأ في عرض تفاصيل المرفق",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _isOpeningAttachmentDetails = false;
            }
        }

        private async void CorrespondenceButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى لإضافة مراسلة");
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId))
            {
                return;
            }

            try
            {
                var correspondenceDialog = _serviceProvider.GetRequiredService<CorrespondenceDialog>();
                correspondenceDialog.Owner = this;
                if (correspondenceDialog.ShowDialog() == true)
                {
                    using (BusyScope.Enter(AddCorrespondenceButton, EditCorrespondenceButton, DeleteCorrespondenceButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        var correspondenceAdded = false;
                        SetStatus(StatusSaving);
                        try
                        {
                            var correspondence = new Correspondence
                            {
                                CaseId = _selectedCase.Id,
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
                                CreatedById = correspondenceDialog.SelectedAuthorEmployeeId,
                                CreatedDate = DateTime.Now
                            };

                            await _caseService.AddCorrespondenceAsync(
                                correspondence,
                                currentUserId,
                                correspondenceDialog.SelectedAuthorEmployeeId);
                            
                            // تحديث البيانات تلقائياً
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

        private async void EditCorrespondenceButton_Click(object sender, RoutedEventArgs e)
        {
            await EditSelectedCorrespondenceAsync(showSelectionWarning: true);
        }

        private async void CorrespondencesDataGrid_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
                return;

            await EditSelectedCorrespondenceAsync(showSelectionWarning: false);
        }

        private async Task EditSelectedCorrespondenceAsync(bool showSelectionWarning)
        {
            if (_selectedCase == null)
            {
                if (showSelectionWarning)
                {
                    WpfMessageBox.Show(
                        "يرجى اختيار شكوى أولاً قبل تعديل المراسلة.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                return;
            }

            if (CorrespondencesDataGrid.SelectedItem is not Correspondence selectedCorrespondence)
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

            if (!TryGetCurrentUserId(out int currentUserId))
            {
                return;
            }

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

                    using (BusyScope.Enter(AddCorrespondenceButton, EditCorrespondenceButton, DeleteCorrespondenceButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        var correspondenceSaved = false;
                        SetStatus(StatusSaving);
                        try
                        {
                            await _caseService.UpdateCorrespondenceAsync(
                                updatedPayload,
                                currentUserId,
                                correspondenceDialog.SelectedAuthorEmployeeId);

                            // تحديث بيانات المراسلات وسجل التدقيق تلقائياً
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

        private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
        {
            var current = child;
            while (current != null)
            {
                if (current is T target)
                    return target;

                current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }

        private async void DeleteCorrespondenceButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isDeletingCorrespondence)
            {
                return;
            }

            if (CorrespondencesDataGrid.SelectedItem is Correspondence correspondence)
            {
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
                        using (BusyScope.Enter(AddCorrespondenceButton, EditCorrespondenceButton, DeleteCorrespondenceButton))
                        await _loadingService.ExecuteWithLoadingAsync(async () =>
                        {
                            var correspondenceDeleted = false;
                            SetStatus(StatusDeleting);
                            try
                            {
                                await _caseService.DeleteCorrespondenceAsync(correspondence.Id, App.CurrentUser?.Id);
                                
                                // تحديث البيانات تلقائياً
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
            else
            {
                _notificationService.ShowWarning("يرجى اختيار مراسلة للحذف");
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

        private async Task LoadPendingCorrespondencesCountAsync()
        {
            try
            {
                var pending = await _caseService.GetPendingReplyCorrespondencesAsync();
                int count = pending?.Count ?? 0;

                await Dispatcher.InvokeAsync(() =>
                {
                    if (PendingCorrespondencesButton != null)
                    {
                        PendingCorrespondencesButton.Content = count > 0
                            ? $"⏳ مراسلات بانتظار الرد ({count})"
                            : "⏳ مراسلات بانتظار الرد";
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadPendingCorrespondencesCountAsync error: {ex.Message}");
            }
        }

        private async void PendingCorrespondencesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loadingService.IsLoading || _isSaving || _isRestoringDatabase)
            {
                return;
            }

            try
            {
                var pendingWindow = _serviceProvider.GetRequiredService<PendingCorrespondencesWindow>();
                pendingWindow.Owner = this;
                var dialogResult = pendingWindow.ShowDialog();

                if (pendingWindow.HasChanges)
                {
                    if (_selectedCase != null)
                    {
                        await RefreshCaseDataAsync();
                    }
                    await LoadPendingCorrespondencesCountAsync();
                }
                else
                {
                    await LoadPendingCorrespondencesCountAsync();
                }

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
            if (_isRestoringDatabase)
            {
                return;
            }

            if (_selectedCase?.Id != caseId)
            {
                if (!await ConfirmUnsavedChangesBeforeNavigationAsync())
                {
                    return;
                }
            }

            // Ensure case exists in _allCases (e.g., created concurrently)
            if (_allCases.All(c => c.Id != caseId))
            {
                var freshCases = (await _caseService.GetAllCasesAsync()).ToList();
                _allCases = SortCaseList(freshCases, GetComboBoxSelectedText(SortComboBox));
                RefreshResponsibleEmployeeFilterOptions();
                UpdateQuickFilterChipCounts();
                UpdateCasesList();
            }

            var targetCase = _allCases.FirstOrDefault(c => c.Id == caseId);
            if (targetCase == null)
            {
                WpfMessageBox.Show(
                    "الشكوى المرتبطة بهذه المراسلة غير موجودة حالياً في قاعدة البيانات.",
                    "الشكوى غير موجودة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            // If target case is currently hidden by sidebar filters, quick chips, or advanced search, reset filters so jump always succeeds
            bool isVisibleInSidebar = CasesListBox.Items.OfType<Case>().Any(c => c.Id == caseId);
            if (!isVisibleInSidebar)
            {
                _quickSearchDebounceTimer.Stop();
                _isUpdatingFilters = true;
                try
                {
                    if (QuickSearchBox != null) QuickSearchBox.Text = string.Empty;
                    if (StatusFilterComboBox?.Items.Count > 0) StatusFilterComboBox.SelectedIndex = 0;
                    if (CategoryFilterComboBox?.Items.Count > 0) CategoryFilterComboBox.SelectedIndex = 0;
                    if (PriorityFilterComboBox?.Items.Count > 0) PriorityFilterComboBox.SelectedIndex = 0;
                    if (YearComboBox?.Items.Count > 0) YearComboBox.SelectedIndex = 0;
                    if (MonthComboBox?.Items.Count > 0) MonthComboBox.SelectedIndex = 0;
                    if (SearchTypeComboBox?.Items.Count > 0) SearchTypeComboBox.SelectedIndex = 0;
                    if (ResponsibleEmployeeFilterComboBox?.Items.Count > 0) ResponsibleEmployeeFilterComboBox.SelectedIndex = 0;
                    _activeQuickFilterChip = QuickFilterChipMode.All;
                    _advancedSearchResults = null;
                }
                finally
                {
                    _isUpdatingFilters = false;
                }

                UpdateQuickFilterChipStyles();
                UpdateCasesList();
                UpdateFilterIndicators();
            }

            await SwitchToCaseAsync(caseId);
            if (_selectedCase?.Id != caseId)
            {
                return;
            }

            if (CasesListBox.Items.OfType<Case>().FirstOrDefault(c => c.Id == caseId) is Case visibleCase)
            {
                CasesListBox.ScrollIntoView(visibleCase);
            }

            if (CaseDetailsTabControl != null && CorrespondencesTabItem != null)
            {
                CaseDetailsTabControl.SelectedItem = CorrespondencesTabItem;
            }

            if (CorrespondencesDataGrid?.ItemsSource is IEnumerable<Correspondence> correspondences)
            {
                var targetCorrespondence = correspondences.FirstOrDefault(c => c.Id == correspondenceId);
                if (targetCorrespondence != null)
                {
                    CorrespondencesDataGrid.SelectedItem = targetCorrespondence;
                    CorrespondencesDataGrid.ScrollIntoView(targetCorrespondence);
                    CorrespondencesDataGrid.Focus();
                }
            }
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
                    var currentSort = GetComboBoxSelectedText(SortComboBox);
                    _advancedSearchResults = SortCaseList(results, currentSort);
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
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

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

        private List<Case> GetCurrentlyDisplayedCases()
        {
            if (CasesListBox == null)
            {
                return new List<Case>();
            }

            return CasesListBox.Items.OfType<Case>().ToList();
        }

        private void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Snapshot only the currently filtered/displayed cases synchronously on the UI thread
                var filteredCases = GetCurrentlyDisplayedCases();
                if (filteredCases.Count == 0)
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
                    FileName = $"customer_issues_export_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = saveFileDialog.FileName;
                var extension = Path.GetExtension(filePath);
                bool exportAsCsv;

                if (string.Equals(extension, ".csv", StringComparison.OrdinalIgnoreCase))
                {
                    exportAsCsv = true;
                }
                else if (string.Equals(extension, ".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    exportAsCsv = false;
                }
                else
                {
                    exportAsCsv = saveFileDialog.FilterIndex == 2;
                    filePath += exportAsCsv ? ".csv" : ".xlsx";
                }

                var progressDialog = new ExportProgressDialog(
                    exportAsCsv ? "📊 تصدير البيانات إلى CSV" : "📊 تصدير البيانات إلى Excel",
                    (progress, token) => exportAsCsv
                        ? _caseService.ExportCasesToCsvAsync(filteredCases, filePath, progress, token)
                        : _caseService.ExportCasesToExcelAsync(filteredCases, filePath, progress, token))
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
                    _notificationService.ShowSuccess($"تم تصدير {filteredCases.Count} شكوى بنجاح إلى {filePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowFileError("تصدير البيانات", ex);
            }
        }

        private string? BuildActiveFilterSummaryForPdf()
        {
            if (_advancedSearchResults != null)
            {
                return "نتائج البحث المتقدم";
            }

            var parts = new List<string>();

            var searchText = QuickSearchBox?.Text?.Trim();
            if (!string.IsNullOrWhiteSpace(searchText))
            {
                parts.Add($"بحث: \"{searchText}\"");
            }

            var statusFilter = GetComboBoxSelectedText(StatusFilterComboBox);
            if (!string.IsNullOrWhiteSpace(statusFilter) && statusFilter != "الكل")
            {
                parts.Add($"الحالة: {statusFilter}");
            }

            var categoryFilter = GetComboBoxSelectedText(CategoryFilterComboBox);
            if (!string.IsNullOrWhiteSpace(categoryFilter) && categoryFilter != "الكل")
            {
                parts.Add($"التصنيف: {categoryFilter}");
            }

            var priorityFilter = GetComboBoxSelectedText(PriorityFilterComboBox);
            if (!string.IsNullOrWhiteSpace(priorityFilter) && priorityFilter != "الكل")
            {
                parts.Add($"الأولوية: {priorityFilter}");
            }

            var responsibleFilter = GetComboBoxSelectedText(ResponsibleEmployeeFilterComboBox);
            if (!string.IsNullOrWhiteSpace(responsibleFilter) && responsibleFilter != "الكل")
            {
                parts.Add($"الموظف المسؤول: {responsibleFilter}");
            }

            var yearFilter = GetComboBoxSelectedText(YearComboBox);
            if (!string.IsNullOrWhiteSpace(yearFilter) && yearFilter != "الكل")
            {
                parts.Add($"السنة: {yearFilter}");
            }

            var monthFilter = GetComboBoxSelectedText(MonthComboBox);
            if (!string.IsNullOrWhiteSpace(monthFilter) && monthFilter != "الكل")
            {
                parts.Add($"الشهر: {monthFilter}");
            }

            var agingFilter = GetComboBoxSelectedText(AgingFilterComboBox);
            if (CaseAgingHelper.IsSpecificAgingFilter(agingFilter))
            {
                parts.Add($"عمر النشطة: {agingFilter}");
            }

            if (_activeQuickFilterChip == QuickFilterChipMode.Active)
            {
                parts.Add("النطاق السريع: الشكاوى النشطة");
            }

            return parts.Count > 0 ? string.Join(" | ", parts) : "جميع الشكاوى";
        }

        private static string EnsurePdfExtension(string filePath)
        {
            return string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase)
                ? filePath
                : filePath + ".pdf";
        }

        private async void ExportSingleCasePdf_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصديرها بصيغة PDF");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case? fullCase;
                using (BusyScope.Enter(ExportSingleCasePdfButton))
                {
                    try
                    {
                        fullCase = await LoadFullCaseForPrintAsync(_selectedCase.Id, _selectedCase);
                    }
                    finally
                    {
                        SetStatus(StatusReady);
                    }
                }

                if (fullCase == null)
                {
                    _notificationService.ShowWarning("تعذر تحميل بيانات الشكوى المحددة لتصديرها إلى PDF");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير الحالة بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_حالة_{fullCase.Id}_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);
                var pdfService = _serviceProvider.GetRequiredService<IPdfReportService>();

                using (BusyScope.Enter(ExportSingleCasePdfButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير PDF...");
                    try
                    {
                        await pdfService.GenerateSingleCaseReportAsync(fullCase, filePath);
                        await _caseService.LogSystemAuditAsync(
                            actionType: "تصدير بيانات",
                            actionDescription: $"تم تصدير تقرير الحالة رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} بصيغة PDF",
                            newValues: new
                            {
                                ExportType = "PDF",
                                RowCount = 1,
                                Scope = $"حالة واحدة ({CaseNumberHelper.GetDisplayNumber(fullCase)})",
                                FileName = Path.GetFileName(filePath)
                            },
                            caseId: fullCase.Id,
                            actorId: App.CurrentUser?.Id);
                        _notificationService.ShowSuccess("تم تصدير تقرير PDF بنجاح", $"تم حفظ تقرير الحالة رقم {fullCase.Id} في:\n{filePath}");
                    }
                    finally
                    {
                        SetStatus(StatusReady);
                    }
                }, "جاري إنشاء تقرير الحالة بصيغة PDF...");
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
                _notificationService.ShowFileError("تصدير تقرير الحالة بصيغة PDF", ex);
            }
        }

        private async void ExportFilteredCasesPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Snapshot exact displayed/filtered rows synchronously on the UI thread
                var filteredCases = GetCurrentlyDisplayedCases();
                if (filteredCases.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً لتصديرها إلى PDF");
                    return;
                }

                var filterSummary = BuildActiveFilterSummaryForPdf();

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير ملخص الشكاوى المفلترة بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_ملخص_الشكاوى_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);
                var pdfService = _serviceProvider.GetRequiredService<IPdfReportService>();

                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير PDF...");
                    try
                    {
                        await pdfService.GenerateFilteredCasesSummaryReportAsync(
                            filteredCases,
                            filePath,
                            reportTitle: "تقرير ملخص الشكاوى المفلترة",
                            filterSummary: filterSummary);
                        await _caseService.LogSystemAuditAsync(
                            actionType: "تصدير بيانات",
                            actionDescription: $"تم تصدير ملخص الشكاوى المعروضة ({filteredCases.Count} شكوى) بصيغة PDF",
                            newValues: new
                            {
                                ExportType = "PDF",
                                RowCount = filteredCases.Count,
                                Scope = string.IsNullOrWhiteSpace(filterSummary) ? "الشكاوى المعروضة" : filterSummary,
                                FileName = Path.GetFileName(filePath)
                            },
                            actorId: App.CurrentUser?.Id);
                        _notificationService.ShowSuccess(
                            "تم تصدير تقرير PDF بنجاح",
                            $"تم تصدير {filteredCases.Count} شكوى إلى:\n{filePath}");
                    }
                    finally
                    {
                        SetStatus(StatusReady);
                    }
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

        private async void ExportCaseCorrespondencesPdf_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصدير مراسلاتها بصيغة PDF");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case? fullCase;
                using (BusyScope.Enter(ExportCaseCorrespondencesPdfButton))
                {
                    try
                    {
                        fullCase = await LoadFullCaseForPrintAsync(_selectedCase.Id, _selectedCase);
                    }
                    finally
                    {
                        SetStatus(StatusReady);
                    }
                }

                var correspondences = fullCase?.Correspondences?.ToList() ?? new List<Correspondence>();
                if (correspondences.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد مراسلات مسجلة لهذه الشكوى لتصديرها إلى PDF");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير مراسلات الحالة بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_مراسلات_حالة_{fullCase!.Id}_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);
                var pdfService = _serviceProvider.GetRequiredService<IPdfReportService>();

                using (BusyScope.Enter(ExportCaseCorrespondencesPdfButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير المراسلات PDF...");
                    try
                    {
                        await pdfService.GenerateCorrespondenceReportAsync(
                            correspondences,
                            filePath,
                            reportTitle: $"تقرير مراسلات الحالة رقم {fullCase.Id}",
                            singleCaseContext: fullCase);
                        await _caseService.LogSystemAuditAsync(
                            actionType: "تصدير بيانات",
                            actionDescription: $"تم تصدير مراسلات الحالة رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} ({correspondences.Count} مراسلة) بصيغة PDF",
                            newValues: new
                            {
                                ExportType = "PDF",
                                RowCount = correspondences.Count,
                                Scope = $"مراسلات حالة ({CaseNumberHelper.GetDisplayNumber(fullCase)})",
                                FileName = Path.GetFileName(filePath)
                            },
                            caseId: fullCase.Id,
                            actorId: App.CurrentUser?.Id);
                        _notificationService.ShowSuccess(
                            "تم تصدير تقرير المراسلات بنجاح",
                            $"تم تصدير {correspondences.Count} مراسلة إلى:\n{filePath}");
                    }
                    finally
                    {
                        SetStatus(StatusReady);
                    }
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
                    try
                    {
                        correspondences = (await _caseService.GetAllCorrespondencesAsync()).ToList();
                    }
                    finally
                    {
                        SetStatus(StatusReady);
                    }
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
                    FileName = $"تقرير_المراسلات_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);
                var pdfService = _serviceProvider.GetRequiredService<IPdfReportService>();

                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير المراسلات PDF...");
                    try
                    {
                        await pdfService.GenerateCorrespondenceReportAsync(
                            correspondences,
                            filePath,
                            reportTitle: "تقرير جميع المراسلات");
                        await _caseService.LogSystemAuditAsync(
                            actionType: "تصدير بيانات",
                            actionDescription: $"تم تصدير تقرير جميع المراسلات ({correspondences.Count} مراسلة) بصيغة PDF",
                            newValues: new
                            {
                                ExportType = "PDF",
                                RowCount = correspondences.Count,
                                Scope = "جميع المراسلات",
                                FileName = Path.GetFileName(filePath)
                            },
                            actorId: App.CurrentUser?.Id);
                        _notificationService.ShowSuccess(
                            "تم تصدير تقرير المراسلات بنجاح",
                            $"تم تصدير {correspondences.Count} مراسلة إلى:\n{filePath}");
                    }
                    finally
                    {
                        SetStatus(StatusReady);
                    }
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

        private async Task<Case?> LoadFullCaseForPrintAsync(int caseId, Case fallbackCase)
        {
            Case? fullCase = null;
            await _loadingService.ExecuteWithLoadingAsync(async () =>
            {
                await _caseDataLoadLock.WaitAsync();
                try
                {
                    fullCase = await _caseService.GetCaseByIdAsync(caseId) ?? fallbackCase;
                }
                finally
                {
                    _caseDataLoadLock.Release();
                }
            }, "جاري تجهيز التقرير للطباعة...");

            return fullCase;
        }

        private void PrintAllCasesButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var displayedCases = GetCurrentlyDisplayedCases();
                if (displayedCases.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً للطباعة");
                    return;
                }

                var printService = _serviceProvider.GetRequiredService<IPrintService>();
                var printPreviewWindow = new PrintPreviewWindow(printService, displayedCases)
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

        // Case Card and Quick Action Event Handlers
        private async void CaseCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is Border border && border.DataContext is Case caseItem)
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
                    if (_selectedCase?.Id == caseId)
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
                // Open the case detail window for editing after handling any unsaved changes
                try
                {
                    await SwitchToCaseAsync(caseId);
                    if (_selectedCase?.Id != caseId)
                    {
                        return;
                    }

                    var selectedCase = (_advancedSearchResults ?? _allCases).FirstOrDefault(c => c.Id == caseId)
                        ?? _allCases.FirstOrDefault(c => c.Id == caseId);
                    if (selectedCase != null)
                    {
                        var employeeService = _serviceProvider.GetRequiredService<IEmployeeService>();
                        var fileManagerService = _serviceProvider.GetRequiredService<IFileManagerService>();
                        var settingsService = _serviceProvider.GetService<ISettingsService>();
                        var caseDetailWindow = new CaseDetailWindow(_caseService, employeeService, fileManagerService, selectedCase, settingsService);
                        caseDetailWindow.Owner = this;
                        var saved = caseDetailWindow.ShowDialog() == true;
                        if (saved || caseDetailWindow.HasChildChanges)
                        {
                            // Refresh case & list in-place while preserving active filters & advanced search (4.1 & 4.3)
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

            // Add window closing event handler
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

            // Handle in-flight SaveChangesAsync cleanly instead of triggering a false save-failure popup
            if (_isSaving)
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

            if (_selectedCase != null && _hasUnsavedChanges)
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
                    _hasUnsavedChanges = false;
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

                // User chose Save: await full save flow before closing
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
            if (ExternalBackupReminderBorder == null || ExternalBackupReminderTextBlock == null)
            {
                return;
            }

            try
            {
                var backupService = _serviceProvider.GetService<IBackupService>();
                var health = backupService?.GetBackupHealthStatus();
                if (health != null &&
                    health.SecondaryFolderConfigured &&
                    health.IsSecondaryStale &&
                    !string.IsNullOrWhiteSpace(health.ExternalBackupReminderMessage))
                {
                    ExternalBackupReminderTextBlock.Text = $"ℹ {health.ExternalBackupReminderMessage}";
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
                bool saved = await SaveChangesAsync(refreshAfterSave: false);
                if (saved)
                {
                    _hasUnsavedChanges = false;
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
                        "تعذر حفظ التغييرات، عشان كده النافذة فضلت مفتوحة.\nيرجى مراجعة البيانات والمحاولة مرة تانية، أو اختيار الإغلاق بدون حفظ.",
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
                    $"حصل خطأ أثناء حفظ التغييرات قبل الإغلاق، والنافذة فضلت مفتوحة:\n{ex.Message}",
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

            _timer?.Stop();
            if (_quickSearchDebounceTimer != null)
            {
                _quickSearchDebounceTimer.Stop();
                _quickSearchDebounceTimer.Tick -= QuickSearchDebounceTimer_Tick;
            }
            base.OnClosed(e);

            if (_isSwitchingUser)
            {
                return;
            }

            if (_isNavigatingToDashboard)
            {
                var app = System.Windows.Application.Current;
                try
                {
                    if (app != null)
                    {
                        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                    }

                    var dashboardWindow = _serviceProvider.GetRequiredService<DashboardWindow>();
                    dashboardWindow.Show();
                }
                finally
                {
                    if (app != null)
                    {
                        app.ShutdownMode = ShutdownMode.OnLastWindowClose;
                    }
                }
            }
            else if (_shutdownAfterClose || !System.Windows.Application.Current.Windows.OfType<DashboardWindow>().Any())
            {
                System.Windows.Application.Current.Shutdown();
            }
        }
    }
}
