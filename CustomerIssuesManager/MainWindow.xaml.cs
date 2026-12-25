using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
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
    public partial class MainWindow : Window
    {
        private const string StatusReady = "جاهز";
        private const string StatusLoading = "جاري التحميل...";
        private const string StatusSaving = "جاري الحفظ...";
        private const string StatusSaved = "تم الحفظ";
        private const string StatusAdded = "تمت الإضافة";
        private const string StatusDeleting = "جاري الحذف...";
        private const string StatusDeleted = "تم الحذف";

        private readonly ICaseService _caseService;
        private readonly IServiceProvider _serviceProvider;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly NotificationService _notificationService;
        private readonly LoadingService _loadingService;
        private readonly DispatcherTimer _timer;
        private readonly SemaphoreSlim _caseDataLoadLock = new(1, 1);
        private volatile bool _isRestoringDatabase;
        private bool _isUpdatingFilters;
        private bool _isLoadingCase;
        private bool _hasUnsavedChanges;
        private bool _isSaving;
        private bool _isClosingInProgress;
        private bool _allowClose;
        private bool _shutdownAfterClose;
        private bool _isNavigatingToDashboard;
        private bool _isSwitchingUser;
        private bool _yearlySearchPlaceholderInitialized;
        private bool _isOpeningAttachmentDetails;
        private List<Case> _allCases = new();
        private List<Case>? _advancedSearchResults;
        private List<Employee> _allEmployees = new();
        private List<Employee> _activeEmployees = new();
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
                System.Diagnostics.Debug.WriteLine("MainWindow: Timer setup completed");

                // Initialize empty states for child tabs before a case is selected
                UpdateChildGridEmptyStates(0, 0, 0);

                // Setup keyboard shortcuts
                SetupKeyboardShortcuts();
                System.Diagnostics.Debug.WriteLine("MainWindow: Keyboard shortcuts setup completed");

                // Setup form validation
                SetupFormValidation();
                System.Diagnostics.Debug.WriteLine("MainWindow: Form validation setup completed");

                // Load initial data
                System.Diagnostics.Debug.WriteLine("MainWindow: Starting initial data load");
                var _ = LoadInitialDataAsync();
                System.Diagnostics.Debug.WriteLine("MainWindow: Constructor completed successfully");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"MainWindow: Constructor error: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"MainWindow: Constructor stack trace: {ex.StackTrace}");
                throw;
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

            var savePromptResult = WpfMessageBox.Show(
                "في تعديلات مش محفوظة على المشكلة الحالية.\nهل عايز تحفظ التغييرات قبل تبديل المستخدم؟",
                "تغييرات غير محفوظة",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Warning,
                MessageBoxResult.Cancel);

            if (savePromptResult == MessageBoxResult.Cancel)
            {
                return false;
            }

            if (savePromptResult == MessageBoxResult.No)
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
                    QuickSearchBox.Focus();
                    e.Handled = true;
                }
            };
        }

        private void MainWindow_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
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
                    if (!IsTextInputFocused())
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
                    NavigateToPreviousCase();
                    e.Handled = true;
                    break;
                    
                case Key.Down when Keyboard.Modifiers == ModifierKeys.Control:
                    NavigateToNextCase();
                    e.Handled = true;
                    break;
                    
                case Key.Escape:
                    ClearSelection();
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

        private void NavigateToPreviousCase()
        {
            if (_selectedCaseIndex > 0)
            {
                _selectedCaseIndex--;
                SelectCaseByIndex(_selectedCaseIndex);
            }
        }

        private void NavigateToNextCase()
        {
            if (_selectedCaseIndex < _allCases.Count - 1)
            {
                _selectedCaseIndex++;
                SelectCaseByIndex(_selectedCaseIndex);
            }
        }

        private void SelectCaseByIndex(int index)
        {
            if (index >= 0 && index < _allCases.Count)
            {
                var caseToSelect = _allCases[index];
                SelectCase(caseToSelect.Id);
            }
        }

        private void ClearSelection()
        {
            _selectedCase = null;
            _selectedCaseIndex = -1;
            ClearCaseDisplay();
            _notificationService.ShowInfo("تم مسح التحديد");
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

            var countText = $"المشاكل: {count}";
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
                    await LoadSortOptionsAsync();
                    await LoadSearchTypeOptionsAsync();
                    await LoadEmployeesAsync();
                    await LoadAllCasesAsync();
                    
                    // إعداد placeholder text للبحث بالرقم السنوي (مرة واحدة فقط)
                    if (!_yearlySearchPlaceholderInitialized)
                    {
                        _yearlySearchPlaceholderInitialized = true;
                        YearlyNumberSearchBox.Text = "مثال: 2024-0001";
                        YearlyNumberSearchBox.Foreground = System.Windows.Media.Brushes.Gray;

                        YearlyNumberSearchBox.GotFocus += (s, e) =>
                        {
                            if (YearlyNumberSearchBox.Text == "مثال: 2024-0001")
                            {
                                YearlyNumberSearchBox.Text = "";
                                YearlyNumberSearchBox.Foreground = System.Windows.Media.Brushes.Black;
                            }
                        };

                        YearlyNumberSearchBox.LostFocus += (s, e) =>
                        {
                            if (string.IsNullOrWhiteSpace(YearlyNumberSearchBox.Text))
                            {
                                YearlyNumberSearchBox.Text = "مثال: 2024-0001";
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
                _selectedCase = null;
                _selectedCaseIndex = -1;
                _allCases = new List<Case>();
                _advancedSearchResults = null;

                CasesListBox.SelectionChanged -= CasesListBox_SelectionChanged;
                CasesListBox.SelectedItem = null;
                CasesListBox.ItemsSource = null;
                CasesListBox.SelectionChanged += CasesListBox_SelectionChanged;

                ClearCaseDisplay();
                ClearCaseChildGrids();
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
                    _selectedCase = null;
                    _selectedCaseIndex = -1;
                    _allCases = new List<Case>();
                    _advancedSearchResults = null;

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
                    await LoadSortOptionsAsync();
                    await LoadSearchTypeOptionsAsync();
                    await LoadEmployeesAsync();
                    await LoadAllCasesAsync();
                }, "جاري تحديث البيانات بعد الاستعادة...");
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
                var categories = await _caseService.GetAllCategoriesAsync();
                System.Diagnostics.Debug.WriteLine($"LoadCategoriesAsync: Loaded {categories?.Count() ?? 0} categories");
                
                // Add "الكل" option for filter
                var filterCategories = new List<string> { "الكل" };
                var categoryNames = categories?.Select(c => c.CategoryName).ToList() ?? new List<string>();
                filterCategories.AddRange(categoryNames);
                
                await Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        // Load full category objects for the main ComboBox
                        CategoryComboBox.ItemsSource = categories?.ToList() ?? new List<IssueCategory>();
                        CategoryComboBox.DisplayMemberPath = "CategoryName";
                        CategoryComboBox.SelectedValuePath = "Id";
                        
                        // Also populate the filter combobox with "الكل" option
                        _isUpdatingFilters = true;
                        try
                        {
                            CategoryFilterComboBox.ItemsSource = filterCategories;
                            CategoryFilterComboBox.SelectedIndex = 0; // Select "الكل" by default
                        }
                        finally
                        {
                            _isUpdatingFilters = false;
                        }
                        System.Diagnostics.Debug.WriteLine($"LoadCategoriesAsync: Categories loaded to UI successfully. CategoryComboBox count: {CategoryComboBox.Items.Count}, CategoryFilterComboBox count: {CategoryFilterComboBox.Items.Count}");
                        
                        // Categories loaded successfully
                        System.Diagnostics.Debug.WriteLine($"Categories loaded successfully: {categories?.Count() ?? 0} categories");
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
                        _notificationService.ShowError("خطأ في تحميل خيارات حالة المشكلة", ex.Message);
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
                        _notificationService.ShowError("خطأ في تحميل خيارات حالة المشكلة", uiEx.Message);
                    }
                });
            }
        }

        private void StatusComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (StatusComboBox.SelectedItem is string selectedStatus)
            {
                System.Diagnostics.Debug.WriteLine($"StatusComboBox selection changed to: {selectedStatus}");
                if (_selectedCase != null)
                {
                    var oldStatus = _selectedCase.Status;
                    _selectedCase.Status = selectedStatus;
                    
                    System.Diagnostics.Debug.WriteLine($"Updated case status from '{oldStatus}' to '{selectedStatus}'");
                    
                    // Show a brief notification that the status has been updated
                    _notificationService.ShowInfo($"تم تحديث حالة المشكلة من '{oldStatus}' إلى '{selectedStatus}'");
                    
                    // Update the case card in the list to reflect the status change
                    UpdateCasesList();
                    
                    // Mark the case as modified so it will be saved when the user clicks Save
                    _selectedCase.ModifiedDate = DateTime.Now;
                    MarkUnsavedChanges();
                    
                    // Force a UI update to show the change immediately
                    Dispatcher.Invoke(() =>
                    {
                        // This will trigger a UI refresh
                        StatusComboBox.GetBindingExpression(System.Windows.Controls.ComboBox.SelectedItemProperty)?.UpdateTarget();
                    });
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine("_selectedCase is null, cannot update status");
                }
            }
            else
            {
                System.Diagnostics.Debug.WriteLine($"StatusComboBox.SelectedItem is not a string: {StatusComboBox.SelectedItem}");
            }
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
            if (PriorityComboBox.SelectedItem is string selectedPriority && _selectedCase != null)
            {
                var oldPriority = CasePriorities.Normalize(_selectedCase.Priority);
                var newPriority = CasePriorities.Normalize(selectedPriority);
                if (!string.Equals(oldPriority, newPriority, StringComparison.Ordinal))
                {
                    _selectedCase.Priority = newPriority;
                    _selectedCase.ModifiedDate = DateTime.Now;
                    MarkUnsavedChanges();
                    _notificationService.ShowInfo($"تم تحديث أولوية المشكلة من '{oldPriority}' إلى '{newPriority}'");
                    UpdateCasesList();
                }
            }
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
                        SortComboBox.Items.Add("اسم العميل");
                        SortComboBox.Items.Add("رقم المشترك");
                        SortComboBox.Items.Add("حالة المشكلة");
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
                    "اسم العميل",
                    "عنوان القضية",
                    "رقم المشترك",
                    "التصنيف",
                    "حالة المشكلة",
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
                    UpdateCasesList();
                    _notificationService.ShowSuccess("تم تحميل البيانات بنجاح", $"تم تحميل {_allCases.Count} مشكلة بنجاح");
                });
            }
            catch (Exception ex)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    _notificationService.ShowDatabaseError("تحميل الحالات", ex);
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
            if (ResponsibleEmployeeComboBox.SelectedItem is EmployeePickerOption selectedOption && _selectedCase != null)
            {
                if (_selectedCase.ResponsibleEmployeeId != selectedOption.Id)
                {
                    var oldName = !string.IsNullOrWhiteSpace(_selectedCase.ResponsibleEmployee?.Name)
                        ? _selectedCase.ResponsibleEmployee.Name
                        : EmployeePickerOption.UnassignedLabel;
                    var newName = selectedOption.Id.HasValue
                        ? selectedOption.ActualName
                        : EmployeePickerOption.UnassignedLabel;

                    _selectedCase.ResponsibleEmployeeId = selectedOption.Id;
                    _selectedCase.ResponsibleEmployee = selectedOption.Id.HasValue
                        ? _allEmployees.FirstOrDefault(emp => emp.Id == selectedOption.Id.Value)
                        : null;
                    _selectedCase.ModifiedDate = DateTime.Now;
                    MarkUnsavedChanges();

                    _notificationService.ShowInfo($"تم تحديث الموظف المسؤول من '{oldName}' إلى '{newName}'");
                    UpdateCasesList();
                }
            }
        }

        private void UpdateCasesList()
        {
            if (CasesListBox == null)
            {
                return;
            }

            var currentSelection = CasesListBox.SelectedItem;
            var sourceList = _advancedSearchResults ?? _allCases;

            CasesListBox.ItemsSource = null;
            CasesListBox.ItemsSource = sourceList.ToList();

            if (_advancedSearchResults != null)
            {
                if (SearchResultsSummary != null)
                {
                    SearchResultsSummary.Text = $"نتائج البحث المتقدم: {CasesListBox.Items.Count} مشكلة";
                }
                UpdateCasesEmptyState(CasesListBox.Items.Count);
            }
            else
            {
                ApplyCurrentFilters();
            }

            UpdateCasesCount(CasesListBox.Items.Count);

            // Restore selection if it is still visible in the list
            if (currentSelection is Case selectedCase)
            {
                var caseToSelect = CasesListBox.Items.OfType<Case>().FirstOrDefault(c => c.Id == selectedCase.Id);
                if (caseToSelect != null)
                {
                    CasesListBox.SelectedItem = caseToSelect;
                }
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
                CasesEmptyStateTitleTextBlock.Text = "لا توجد مشاكل مسجلة حالياً";
                CasesEmptyStateHintTextBlock.Text = "اضغط على «➕ إضافة حالة جديدة» لتسجيل أول مشكلة في النظام.";
            }
            else
            {
                CasesEmptyStateTitleTextBlock.Text = "لا توجد مشاكل مطابقة للبحث أو الفلاتر الحالية";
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
                        ? "لا توجد مرفقات لهذه المشكلة حالياً"
                        : "اختر مشكلة من القائمة لعرض مرفقاتها";
                    AttachmentsEmptyStateHintTextBlock.Text = hasCase
                        ? "يمكنك إضافة ملف جديد من زر «📎 إضافة مرفق» بالأعلى."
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
                        ? "لا توجد مراسلات لهذه المشكلة حالياً"
                        : "اختر مشكلة من القائمة لعرض مراسلاتها";
                    CorrespondencesEmptyStateHintTextBlock.Text = hasCase
                        ? "يمكنك إضافة مراسلة جديدة برقم سنوي تلقائي من زر «✉️ إضافة مراسلة» بالأعلى."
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
                        ? "لا توجد حركات مسجلة في سجل التدقيق لهذه المشكلة"
                        : "اختر مشكلة من القائمة لعرض سجل التدقيق";
                    AuditLogEmptyStateHintTextBlock.Text = string.Empty;
                    AuditLogEmptyStatePanel.Visibility = Visibility.Visible;
                }
            }
        }

        private async void SelectCase(int caseId)
        {
            if (_isRestoringDatabase)
                return;

            _selectedCase = (_advancedSearchResults ?? _allCases).FirstOrDefault(c => c.Id == caseId)
                ?? _allCases.FirstOrDefault(c => c.Id == caseId);
            if (_selectedCase != null)
            {
                _selectedCaseIndex = _allCases.IndexOf(_selectedCase);
                
                System.Diagnostics.Debug.WriteLine($"Selecting case {caseId} with status: {_selectedCase.Status}");
                
                // Ensure categories and statuses are loaded first
                if (CategoryComboBox.ItemsSource == null)
                {
                    await LoadCategoriesAsync();
                }
                if (StatusComboBox.ItemsSource == null)
                {
                    await LoadStatusOptionsAsync();
                }
                if (PriorityComboBox.ItemsSource == null)
                {
                    await LoadPriorityOptionsAsync();
                }
                if (CreatedByComboBox.ItemsSource == null || ResponsibleEmployeeComboBox.ItemsSource == null)
                {
                    await LoadEmployeesAsync();
                }
                
                // Load case details after ensuring ItemsSource is loaded
                LoadCaseDetails(_selectedCase, reloadRelatedCollections: false);
                await LoadCaseRelatedCollectionsAsync(_selectedCase.Id);
                
                // Verify that the status was set correctly
                await Dispatcher.InvokeAsync(() =>
                {
                    _isLoadingCase = true;
                    try
                    {
                        if (StatusComboBox.SelectedItem?.ToString() != _selectedCase.Status)
                        {
                            System.Diagnostics.Debug.WriteLine($"Status verification failed. Expected: {_selectedCase.Status}, Actual: {StatusComboBox.SelectedItem}");
                            StatusComboBox.SelectionChanged -= StatusComboBox_SelectionChanged;
                            try
                            {
                                StatusComboBox.SelectedItem = _selectedCase.Status;
                            }
                            finally
                            {
                                StatusComboBox.SelectionChanged += StatusComboBox_SelectionChanged;
                            }
                        }
                        else
                        {
                            System.Diagnostics.Debug.WriteLine("Status was set correctly");
                        }

                        var normalizedPriority = CasePriorities.Normalize(_selectedCase.Priority);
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
                        if (selectedResponsibleId != _selectedCase.ResponsibleEmployeeId)
                        {
                            SetResponsibleEmployeePicker(_selectedCase.ResponsibleEmployeeId, _selectedCase.ResponsibleEmployee);
                        }
                    }
                    finally
                    {
                        _isLoadingCase = false;
                    }
                });
                
                // Temporarily remove the event handler to avoid infinite loop
                CasesListBox.SelectionChanged -= CasesListBox_SelectionChanged;
                CasesListBox.SelectedItem = _selectedCase;
                CasesListBox.SelectionChanged += CasesListBox_SelectionChanged;
            }
        }

        private void LoadCaseDetails(Case caseItem, bool reloadRelatedCollections = true)
        {
            System.Diagnostics.Debug.WriteLine($"Loading case details for case {caseItem.Id} with status: {caseItem.Status}");

            _isLoadingCase = true;
            try
            {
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
            LastMeterReadingTextBox.Text = caseItem.LastMeterReading?.ToString() ?? "";
            DebtAmountTextBox.Text = caseItem.DebtAmount?.ToString() ?? "";
            
            LastReadingDatePicker.SelectedDate = caseItem.LastReadingDate;
            ReceivedDatePicker.SelectedDate = caseItem.ReceivedDate;
            
            // Set category and status - with null checks
            if (CategoryComboBox.ItemsSource != null)
            {
                CategoryComboBox.SelectedValue = caseItem.CategoryId;
            }
            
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
            
            // Update header labels
            CustomerNameLabel.Text = caseItem.CustomerName;
            SolvedByLabel.Text = caseItem.SolvedBy?.Name ?? "";

            // Load additional details sequentially when requested
            if (reloadRelatedCollections)
            {
                ClearCaseChildGrids();
                _ = LoadCaseRelatedCollectionsAsync(caseItem.Id);
            }

            _hasUnsavedChanges = false;
            UpdateOpenCaseFolderButtonState();
            }
            finally
            {
                _isLoadingCase = false;
            }
        }

        private void UpdateOpenCaseFolderButtonState()
        {
            bool hasSavedCase = _selectedCase != null && _selectedCase.Id > 0;
            if (OpenCaseFolderButton != null)
            {
                OpenCaseFolderButton.IsEnabled = hasSavedCase;
            }
            if (MoveAttachmentButton != null)
            {
                MoveAttachmentButton.IsEnabled = hasSavedCase;
            }
            if (BackupAttachmentsZipButton != null)
            {
                BackupAttachmentsZipButton.IsEnabled = hasSavedCase;
            }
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
                    _notificationService.ShowDatabaseError("تحميل بيانات المشكلة المرتبطة", ex);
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
                        _selectedCase = updatedCase;
                        LoadCaseDetails(updatedCase, reloadRelatedCollections: false);
                        BindCaseChildGrids(updatedCase);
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
            
            CustomerNameLabel.Text = "اختر مشكلة من القائمة";
            SolvedByLabel.Text = "";
            
            ClearCaseChildGrids();
            _hasUnsavedChanges = false;
            UpdateOpenCaseFolderButtonState();
            }
            finally
            {
                _isLoadingCase = false;
            }
        }

        private async void RefreshData()
        {
            await LoadInitialDataAsync();
        }

        private async Task<bool> SaveChangesAsync(bool refreshAfterSave = true)
        {
            if (_isSaving)
            {
                return false;
            }

            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("لا توجد مشكلة محددة للحفظ");
                return false;
            }

            _isSaving = true;
            try
            {
                bool isUnchangedLegacySubscriberNumber =
                    SubscriberNumberInputHelper.IsUnchangedLegacyValue(SubscriberNumberTextBox, _selectedCase.SubscriberNumber);

                // Validate required fields before saving
                if (!ValidateForm(allowUnchangedLegacySubscriberNumber: isUnchangedLegacySubscriberNumber))
                {
                    return false;
                }

                string? subscriberNumberToSave;
                if (isUnchangedLegacySubscriberNumber)
                {
                    // الحفاظ على رقم المشترك القديم كما هو إذا لم يقم المستخدم بتعديله
                    subscriberNumberToSave = _selectedCase.SubscriberNumber;
                }
                else if (SubscriberNumberFormatter.TryFormat(SubscriberNumberTextBox.Text, out var canonicalSubscriberNumber))
                {
                    subscriberNumberToSave = canonicalSubscriberNumber;
                }
                else
                {
                    ValidationHelper.ValidateSubscriberNumber(SubscriberNumberTextBox);
                    return false;
                }

                if (!string.IsNullOrWhiteSpace(subscriberNumberToSave))
                {
                    try
                    {
                        var matchingCases = await _caseService.FindCasesBySubscriberNumberAsync(
                            subscriberNumberToSave,
                            excludeCaseId: _selectedCase.Id);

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

                bool savedSuccessfully = false;

                using (BusyScope.Enter(SaveButton, RefreshButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus(StatusSaving);
                    try
                    {
                        // Update case properties from UI
                        _selectedCase.CustomerName = CustomerNameTextBox.Text.Trim();
                        var trimmedTitle = TitleTextBox.Text?.Trim();
                        _selectedCase.Title = string.IsNullOrEmpty(trimmedTitle) ? null : trimmedTitle;
                        _selectedCase.SubscriberNumber = subscriberNumberToSave;
                        _selectedCase.Phone = PhoneTextBox.Text;
                        _selectedCase.Address = AddressTextBox.Text;
                        _selectedCase.ProblemDescription = ProblemDescriptionTextBox.Text;
                        _selectedCase.ActionsTaken = ActionsTakenTextBox.Text;
                        
                        if (string.IsNullOrWhiteSpace(LastMeterReadingTextBox.Text))
                        {
                            _selectedCase.LastMeterReading = null;
                        }
                        else if (decimal.TryParse(LastMeterReadingTextBox.Text, out var lastMeter))
                        {
                            _selectedCase.LastMeterReading = lastMeter;
                        }
                        
                        if (string.IsNullOrWhiteSpace(DebtAmountTextBox.Text))
                        {
                            _selectedCase.DebtAmount = null;
                        }
                        else if (decimal.TryParse(DebtAmountTextBox.Text, out var debt))
                        {
                            _selectedCase.DebtAmount = debt;
                        }
                        
                        _selectedCase.LastReadingDate = LastReadingDatePicker.SelectedDate;
                        _selectedCase.ReceivedDate = ReceivedDatePicker.SelectedDate;
                        
                        if (CategoryComboBox.SelectedItem is IssueCategory category)
                        {
                            _selectedCase.CategoryId = category.Id;
                            _selectedCase.Category = category;
                        }
                        
                        if (StatusComboBox.SelectedItem is string status)
                        {
                            var oldStatus = _selectedCase.Status;
                            _selectedCase.Status = status;
                            System.Diagnostics.Debug.WriteLine($"Status changed from '{oldStatus}' to '{status}'");
                            
                            if (oldStatus != status)
                            {
                                _notificationService.ShowInfo($"تم تغيير حالة المشكلة من '{oldStatus}' إلى '{status}'");
                            }
                        }
                        else
                        {
                            _selectedCase.Status = "جديدة";
                            System.Diagnostics.Debug.WriteLine("No status selected, using default status: جديدة");
                        }

                        _selectedCase.Priority = CasePriorities.Normalize(PriorityComboBox.SelectedItem as string);
                        _selectedCase.ResponsibleEmployeeId = (ResponsibleEmployeeComboBox.SelectedItem as EmployeePickerOption)?.Id;
                        _selectedCase.ResponsibleEmployee = null;

                        // Save to database
                        await _caseService.UpdateCaseAsync(_selectedCase, App.CurrentUser?.Id ?? 1);
                        _hasUnsavedChanges = false;
                        savedSuccessfully = true;
                        
                        // Refresh the list when staying open
                        if (refreshAfterSave)
                        {
                            await LoadInitialDataAsync(StatusSaved);
                        }
                        else
                        {
                            SetStatus(StatusSaved);
                        }
                        
                        _notificationService.ShowSuccess("تم حفظ التغييرات بنجاح", "تم حفظ جميع التغييرات في قاعدة البيانات");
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
        /// Validates all form fields before saving
        /// </summary>
        /// <returns>True if all validations pass, false otherwise</returns>
        private bool ValidateForm(bool allowUnchangedLegacySubscriberNumber = false)
        {
            var errors = new List<string>();
            bool isValid = true;

            // Validate required fields
            if (!ValidationHelper.ValidateRequiredField(CustomerNameTextBox, "اسم العميل"))
            {
                errors.Add("• اسم العميل مطلوب");
                isValid = false;
            }

            if (allowUnchangedLegacySubscriberNumber)
            {
                ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            }
            else if (!ValidationHelper.ValidateSubscriberNumber(SubscriberNumberTextBox))
            {
                errors.Add($"• رقم المشترك لازم يكون 14 رقم بالصيغة {SubscriberNumberFormatter.ExampleFormat}");
                isValid = false;
            }

            // Optional fields - only validate format if they have content
            if (!string.IsNullOrWhiteSpace(PhoneTextBox.Text))
            {
                // Phone number is optional, no validation needed
            }

            if (!string.IsNullOrWhiteSpace(AddressTextBox.Text))
            {
                // Address is optional, no validation needed
            }

            if (!string.IsNullOrWhiteSpace(ProblemDescriptionTextBox.Text))
            {
                // Problem description is optional, no validation needed
            }

            if (!ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "تصنيف المشكلة"))
            {
                errors.Add("• تصنيف المشكلة مطلوب");
                isValid = false;
            }

            if (!ValidationHelper.ValidateRequiredComboBox(StatusComboBox, "حالة المشكلة"))
            {
                errors.Add("• حالة المشكلة مطلوبة");
                isValid = false;
            }

            if (!ValidationHelper.ValidateRequiredComboBox(PriorityComboBox, "الأولوية"))
            {
                errors.Add("• أولوية المشكلة مطلوبة");
                isValid = false;
            }

            // Optional numeric fields - only validate format if they have content
            if (!string.IsNullOrWhiteSpace(LastMeterReadingTextBox.Text))
            {
                if (!ValidationHelper.ValidateMeterReading(LastMeterReadingTextBox))
                {
                    errors.Add("• آخر قراءة عداد غير صحيحة");
                    isValid = false;
                }
            }

            if (!string.IsNullOrWhiteSpace(DebtAmountTextBox.Text))
            {
                if (!ValidationHelper.ValidateDebtAmount(DebtAmountTextBox))
                {
                    errors.Add("• المديونية غير صحيحة");
                    isValid = false;
                }
            }

            if (!ValidationHelper.ValidateRequiredDatePicker(ReceivedDatePicker, "تاريخ الاستلام"))
            {
                errors.Add("• تاريخ الاستلام مطلوب");
                isValid = false;
            }

            if (!ValidationHelper.ValidateRequiredComboBox(CreatedByComboBox, "أنشأ بواسطة"))
            {
                errors.Add("• أنشأ بواسطة مطلوب");
                isValid = false;
            }

            // Show validation summary if there are errors
            if (!isValid)
            {
                ValidationHelper.ShowValidationSummary(errors);
            }

            return isValid;
        }

        /// <summary>
        /// Sets up real-time validation for form fields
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
                ValidationHelper.ValidateSubscriberNumber(tb);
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
                ValidationHelper.ClearValidationError(PhoneTextBox);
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
                ValidationHelper.ClearValidationError(ProblemDescriptionTextBox);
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

            // Add SelectionChanged event handlers for ComboBoxes
            CategoryComboBox.SelectionChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateRequiredComboBox(CategoryComboBox, "تصنيف المشكلة");
                MarkUnsavedChanges();
            };

            StatusComboBox.SelectionChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateRequiredComboBox(StatusComboBox, "حالة المشكلة");
                MarkUnsavedChanges();
            };

            PriorityComboBox.SelectionChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateRequiredComboBox(PriorityComboBox, "الأولوية");
                MarkUnsavedChanges();
            };

            CreatedByComboBox.SelectionChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateRequiredComboBox(CreatedByComboBox, "أنشأ بواسطة");
                MarkUnsavedChanges();
            };

            ModifiedByComboBox.SelectionChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                MarkUnsavedChanges();
            };

            SolvedByComboBox.SelectionChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                MarkUnsavedChanges();
            };

            // Add SelectedDateChanged event handlers for DatePickers
            ReceivedDatePicker.SelectedDateChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                ValidationHelper.ValidateRequiredDatePicker(ReceivedDatePicker, "تاريخ الاستلام");
                MarkUnsavedChanges();
            };

            LastReadingDatePicker.SelectedDateChanged += (s, e) =>
            {
                if (_isLoadingCase) return;
                MarkUnsavedChanges();
            };
        }

        // Event handlers
        private async void AddButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var caseDetailWindow = _serviceProvider.GetRequiredService<CaseDetailWindow>();
                caseDetailWindow.Owner = this;
                if (caseDetailWindow.ShowDialog() == true)
                {
                    // Refresh the list after adding
                    await LoadInitialDataAsync(StatusAdded);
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
            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("يرجى تحديد مشكلة للحذف");
                return;
            }

            var result = WpfMessageBox.Show(
                $"تحذير: أنت على وشك حذف المشكلة الخاصة بالعميل '{_selectedCase.CustomerName}' بشكل نهائي.\n\nالحذف نهائي ولا يمكن التراجع عنه، وسيتم حذف جميع المرفقات والمراسلات المرتبطة بهذه المشكلة.\n\nهل أنت متأكد من الحذف النهائي؟",
                "تأكيد الحذف النهائي",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No);

            if (result == MessageBoxResult.Yes)
            {
                using (BusyScope.Enter(SaveButton, RefreshButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus(StatusDeleting);
                    try
                    {
                        await _caseService.DeleteCaseAsync(_selectedCase.Id, App.CurrentUser?.Id ?? 1);
                        _selectedCase = null;
                        _selectedCaseIndex = -1;
                        _hasUnsavedChanges = false;
                        ClearCaseDisplay();
                        await LoadInitialDataAsync(StatusDeleted);
                        _notificationService.ShowSuccess("تم حذف المشكلة بنجاح");
                    }
                    catch (Exception ex)
                    {
                        SetStatus(StatusReady);
                        _notificationService.ShowDatabaseError("حذف المشكلة", ex);
                    }
                }, "جاري حذف المشكلة...");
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
• يمكنك فتح «⚙️ المزيد ← ⌨️ اختصارات لوحة المفاتيح» في أي وقت لعرض كل الاختصارات الفعّالة.

هل تريد فتح نافذة اختصارات لوحة المفاتيح الآن؟";

            var result = WpfMessageBox.Show(
                helpText,
                "دليل الاستخدام",
                MessageBoxButton.YesNo,
                MessageBoxImage.Information,
                MessageBoxResult.No);

            if (result == MessageBoxResult.Yes)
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
            var aboutText = @"نظام إدارة مشاكل العملاء

الإصدار: 5.0.0
المطور: مصطفى اسماعيل

المميزات:
• إدارة ومتابعة مشاكل العملاء والمرفقات والمراسلات
• ترقيم سنوي تلقائي للمراسلات وسجل تدقيق شامل
• تصدير إلى Excel و CSV وتقارير PDF وطباعة مباشرة
• نسخ احتياطي واستعادة آمنة لقاعدة البيانات

تم التطوير باستخدام:
• .NET 8.0 / WPF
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

        private void OnSidebarFilterChanged()
        {
            if (_isUpdatingFilters || _isRestoringDatabase)
            {
                return;
            }

            if (_advancedSearchResults != null)
            {
                _advancedSearchResults = null;
                UpdateCasesList();
                return;
            }

            ApplyCurrentFilters();
        }

        private void QuickSearchBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            OnSidebarFilterChanged();
        }

        private void QuickSearchButton_Click(object sender, RoutedEventArgs e)
        {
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
            var searchType = GetComboBoxSelectedText(SearchTypeComboBox);
            var statusFilter = GetComboBoxSelectedText(StatusFilterComboBox);
            var categoryFilter = GetComboBoxSelectedText(CategoryFilterComboBox);
            var priorityFilter = GetComboBoxSelectedText(PriorityFilterComboBox);
            var responsibleEmployeeFilter = GetComboBoxSelectedText(ResponsibleEmployeeFilterComboBox);

            if (!CaseFilterHelper.HasActiveFilter(searchText, yearFilter, statusFilter, categoryFilter, priorityFilter, responsibleEmployeeFilter))
            {
                view.Filter = null;
            }
            else
            {
                view.Filter = item =>
                    item is Case caseItem &&
                    CaseFilterHelper.MatchesFilter(
                        caseItem,
                        searchText,
                        searchType,
                        yearFilter,
                        statusFilter,
                        categoryFilter,
                        priorityFilter,
                        responsibleEmployeeFilter);
            }

            var displayedCount = CasesListBox.Items.Count;
            UpdateSearchResultsSummary(displayedCount);
            UpdateCasesCount(displayedCount);
            UpdateCasesEmptyState(displayedCount);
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
            OnSidebarFilterChanged();
        }

        private async void YearlyNumberSearch_Click(object sender, RoutedEventArgs e)
        {
            var yearlyNumber = YearlyNumberSearchBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(yearlyNumber))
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

        private void CasesListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (CasesListBox.SelectedItem is Case selectedCase)
            {
                SelectCase(selectedCase.Id);
            }
        }

        private static List<Case> SortCaseList(IEnumerable<Case> source, string? sortBy)
        {
            return sortBy switch
            {
                "تاريخ الإنشاء (الأحدث)" => source.OrderByDescending(c => c.CreatedDate).ToList(),
                "تاريخ الإنشاء (الأقدم)" => source.OrderBy(c => c.CreatedDate).ToList(),
                "اسم العميل" => source.OrderBy(c => c.CustomerName).ToList(),
                "رقم المشترك" => source.OrderBy(c => c.SubscriberNumber ?? "").ToList(),
                "حالة المشكلة" => source.OrderBy(c => c.Status).ToList(),
                "الأولوية" => source.OrderBy(c => CasePriorities.GetSortOrder(c.Priority)).ThenByDescending(c => c.CreatedDate).ToList(),
                "الموظف المسؤول" => source
                    .OrderBy(c => string.IsNullOrWhiteSpace(c.ResponsibleEmployee?.Name) ? 1 : 0)
                    .ThenBy(c => c.ResponsibleEmployee?.Name ?? string.Empty)
                    .ThenByDescending(c => c.CreatedDate)
                    .ToList(),
                "التصنيف" => source.OrderBy(c => c.Category?.CategoryName).ToList(),
                _ => source.OrderByDescending(c => c.CreatedDate).ToList()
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
                _notificationService.ShowWarning("يرجى اختيار مشكلة للطباعة");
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
                    _notificationService.ShowWarning("تعذر تحميل بيانات المشكلة المحددة للطباعة");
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
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح الإعدادات", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private async void AttachButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار مشكلة لإضافة مرفق");
                return;
            }

            try
            {
                var openFileDialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "اختر ملف للمرفق",
                    Filter = "جميع الملفات|*.*|مستندات|*.pdf;*.doc;*.docx|صور|*.jpg;*.jpeg;*.png;*.gif",
                    Multiselect = false
                };

                if (openFileDialog.ShowDialog() != true)
                    return;

                string selectedFilePath = openFileDialog.FileName;
                if (string.IsNullOrWhiteSpace(selectedFilePath) || !File.Exists(selectedFilePath))
                {
                    WpfMessageBox.Show(
                        "الملف اللي اخترته مش موجود أو مش ممكن الوصول ليه حالياً.",
                        "الملف غير موجود",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
                var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();

                var sourceFileInfo = fileManager.GetFileInfo(selectedFilePath);
                string formattedSize = sourceFileInfo != null
                    ? fileManager.FormatFileSize(sourceFileInfo.Length)
                    : "غير معروف";

                bool defaultIsCopy = fileManager.IsCopyMode(settingsService.GetAttachmentManagementMode());
                var modeDialog = new AttachmentModeDialog(
                    Path.GetFileName(selectedFilePath),
                    formattedSize,
                    defaultIsCopy)
                {
                    Owner = this
                };

                if (modeDialog.ShowDialog() != true)
                    return;

                bool useCopyMode = modeDialog.CopyToCaseFolder;
                string description = string.IsNullOrWhiteSpace(modeDialog.AttachmentDescription)
                    ? $"مرفق تم إضافته في {DateDisplayFormatter.FormatDateTime(DateTime.Now)}"
                    : modeDialog.AttachmentDescription;

                int selectedCaseId = _selectedCase.Id;
                string? errorDialogTitle = null;
                string? errorDialogMessage = null;
                MessageBoxImage errorDialogIcon = MessageBoxImage.Error;
                bool attachmentAdded = false;

                using (BusyScope.Enter(AttachButton, DeleteAttachmentButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus(StatusSaving);
                    try
                    {
                        string storedPath;
                        string? copiedPathForRollback = null;

                        if (useCopyMode)
                        {
                            try
                            {
                                storedPath = await Task.Run(() =>
                                    fileManager.CopyFileToCaseFolder(selectedFilePath, selectedCaseId, description));
                            }
                            catch (Exception copyEx)
                            {
                                errorDialogTitle = "خطأ في نسخ المرفق";
                                errorDialogMessage = $"فشل نسخ الملف لمجلد المشكلة، ولم يتم حفظ المرفق.\n\nالتفاصيل: {copyEx.Message}";
                                return;
                            }

                            if (string.IsNullOrWhiteSpace(storedPath) || !File.Exists(storedPath))
                            {
                                errorDialogTitle = "خطأ في نسخ المرفق";
                                errorDialogMessage = "فشل نسخ الملف لمجلد المشكلة (الملف المنسوخ غير متاح)، ولم يتم حفظ المرفق.";
                                return;
                            }

                            copiedPathForRollback = storedPath;
                        }
                        else
                        {
                            storedPath = Path.GetFullPath(selectedFilePath);
                            if (!File.Exists(storedPath))
                            {
                                errorDialogTitle = "الملف غير موجود";
                                errorDialogMessage = "الملف الأصلي مش موجود حالياً، ولم يتم حفظ المرفق.";
                                errorDialogIcon = MessageBoxImage.Warning;
                                return;
                            }
                        }

                        var storedFileInfo = fileManager.GetFileInfo(storedPath);
                        long? fileSize = storedFileInfo?.Length;

                        var attachment = new Attachment
                        {
                            CaseId = selectedCaseId,
                            FileName = Path.GetFileName(storedPath),
                            FilePath = storedPath,
                            FileType = Path.GetExtension(storedPath),
                            FileSize = fileSize,
                            Description = description,
                            UploadDate = DateTime.Now,
                            UploadedById = App.CurrentUser?.Id ?? 1
                        };

                        try
                        {
                            await _caseService.AddAttachmentAsync(attachment);
                        }
                        catch (Exception dbEx)
                        {
                            if (!string.IsNullOrWhiteSpace(copiedPathForRollback))
                            {
                                try
                                {
                                    fileManager.DeleteManagedFile(copiedPathForRollback);
                                }
                                catch
                                {
                                    // Best-effort cleanup of copied file if DB save failed
                                }
                            }

                            errorDialogTitle = "خطأ في حفظ المرفق";
                            errorDialogMessage = $"حصل خطأ أثناء حفظ بيانات المرفق في قاعدة البيانات.\n\nالتفاصيل: {dbEx.Message}";
                            return;
                        }

                        await RefreshCaseDataAsync();
                        attachmentAdded = true;
                    }
                    finally
                    {
                        SetStatus(attachmentAdded ? StatusAdded : StatusReady);
                    }
                }, useCopyMode ? "جاري نسخ وإضافة المرفق..." : "جاري ربط وإضافة المرفق...");

                UpdateOpenCaseFolderButtonState();

                if (!string.IsNullOrEmpty(errorDialogMessage))
                {
                    WpfMessageBox.Show(errorDialogMessage, errorDialogTitle ?? "خطأ", MessageBoxButton.OK, errorDialogIcon);
                }
                else if (attachmentAdded)
                {
                    _notificationService.ShowSuccess(
                        useCopyMode ? "تم نسخ وإضافة المرفق بنجاح" : "تم ربط وإضافة المرفق بنجاح");
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"حصل خطأ أثناء إضافة المرفق:\n{ex.Message}",
                    "خطأ في إضافة المرفق",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void DeleteAttachmentButton_Click(object sender, RoutedEventArgs e)
        {
            if (AttachmentsDataGrid.SelectedItem is Attachment attachment)
            {
                try
                {
                    var fileManager = _serviceProvider.GetRequiredService<IFileManagerService>();
                    bool isManagedCopy = fileManager.IsManagedAttachmentPath(attachment.FilePath);

                    string confirmMessage = isManagedCopy
                        ? $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل وحذف النسخة المحفوظة داخل مجلد مرفقات البرنامج."
                        : $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل من البرنامج فقط، والملف الأصلي هيفضل موجود في مكانه بدون حذف.";

                    var result = WpfMessageBox.Show(
                        confirmMessage,
                        "تأكيد الحذف",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (result == MessageBoxResult.Yes)
                    {
                        string? managedFileDeleteWarning = null;
                        bool attachmentDeleted = false;

                        using (BusyScope.Enter(AttachButton, DeleteAttachmentButton))
                        await _loadingService.ExecuteWithLoadingAsync(async () =>
                        {
                            SetStatus(StatusDeleting);
                            try
                            {
                                await _caseService.DeleteAttachmentAsync(attachment.Id);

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
                                            $"تم حذف المرفق من سجل المشكلة، لكن تعذر مسح نسخة الملف من المجلد (ممكن يكون مفتوح في برنامج تاني).\n\nالتفاصيل: {fileEx.Message}";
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
                        $"حصل خطأ أثناء حذف المرفق:\n{ex.Message}",
                        "خطأ في حذف المرفق",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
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
                    "يرجى اختيار قضية محفوظة أولاً لفتح مجلد المرفقات الخاص بها.",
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
                        errorMessage ?? "مجلد مرفقات القضية غير موجود حالياً على الجهاز.",
                        "مجلد القضية غير موجود",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر فتح مجلد القضية:\n{ex.Message}",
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
                    "يرجى اختيار قضية محفوظة أولاً لنقل أحد مرفقاتها.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            if (AttachmentsDataGrid.SelectedItem is not Attachment attachment)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار مرفق من الجدول أولاً لنقله إلى قضية أخرى.",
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
                    SetStatus($"تم نقل المرفق إلى القضية رقم {targetCase.Id}");
                    _notificationService.ShowSuccess(
                        "تم نقل المرفق بنجاح",
                        $"تم نقل المرفق '{attachment.FileName}' إلى القضية رقم {targetCase.Id} ({targetCase.CustomerName}).");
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
                    "يرجى اختيار قضية محفوظة أولاً لعمل نسخة مضغوطة لمرفقاتها.",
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
                    SetStatus($"تم نقل المرفق إلى القضية رقم {targetCase.Id}");
                    _notificationService.ShowSuccess(
                        "تم نقل المرفق بنجاح",
                        $"تم نقل المرفق '{attachment.FileName}' إلى القضية رقم {targetCase.Id} ({targetCase.CustomerName}).");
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
                _notificationService.ShowWarning("يرجى اختيار مشكلة لإضافة مراسلة");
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
                                SentDate = DateTime.Now,
                                DateReceived = correspondenceDialog.DateReceived,
                                ResponseContent = correspondenceDialog.ResponseContent,
                                ResponseDate = correspondenceDialog.ResponseDate,
                                CreatedById = correspondenceDialog.SelectedAuthorEmployeeId,
                                CreatedDate = DateTime.Now
                            };

                            int modifierId = App.CurrentUser?.Id ?? correspondenceDialog.SelectedAuthorEmployeeId;
                            await _caseService.AddCorrespondenceAsync(
                                correspondence,
                                modifierId,
                                correspondenceDialog.SelectedAuthorEmployeeId);
                            
                            // تحديث البيانات تلقائياً
                            await RefreshCaseDataAsync();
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
                        "يرجى اختيار مشكلة أولاً قبل تعديل المراسلة.",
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
                        ResponseDate = correspondenceDialog.ResponseDate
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
                                App.CurrentUser?.Id ?? 1,
                                correspondenceDialog.SelectedAuthorEmployeeId);

                            // تحديث بيانات المراسلات وسجل التدقيق تلقائياً
                            await RefreshCaseDataAsync();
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
            if (CorrespondencesDataGrid.SelectedItem is Correspondence correspondence)
            {
                try
                {
                    var result = WpfMessageBox.Show(
                        $"هل أنت متأكد من حذف المراسلة؟",
                        "تأكيد الحذف",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Question);

                    if (result == MessageBoxResult.Yes)
                    {
                        using (BusyScope.Enter(AddCorrespondenceButton, EditCorrespondenceButton, DeleteCorrespondenceButton))
                        await _loadingService.ExecuteWithLoadingAsync(async () =>
                        {
                            var correspondenceDeleted = false;
                            SetStatus(StatusDeleting);
                            try
                            {
                                await _caseService.DeleteCorrespondenceAsync(correspondence.Id);
                                
                                // تحديث البيانات تلقائياً
                                await RefreshCaseDataAsync();
                                correspondenceDeleted = true;
                                
                                _notificationService.ShowSuccess("تم حذف المراسلة بنجاح");
                            }
                            finally
                            {
                                SetStatus(correspondenceDeleted ? StatusDeleted : StatusReady);
                            }
                        }, "جاري حذف المراسلة...");
                    }
                }
                catch (Exception ex)
                {
                    _notificationService.ShowDatabaseError("حذف المراسلة", ex);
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
                _notificationService.ShowError("فشل في فتح نافذة جميع المشاكل", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private void AdvancedSearchButton_Click(object sender, RoutedEventArgs e)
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
                    _notificationService.ShowSuccess("تم إنشاء نسخة احتياطية بنجاح");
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

        private async void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Snapshot only the currently filtered/displayed cases synchronously on the UI thread
                var filteredCases = GetCurrentlyDisplayedCases();
                if (filteredCases.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد مشاكل معروضة حالياً للتصدير");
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

                if (saveFileDialog.ShowDialog() == true)
                {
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

                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        if (exportAsCsv)
                        {
                            await _caseService.ExportCasesToCsvAsync(filteredCases, filePath);
                        }
                        else
                        {
                            await _caseService.ExportCasesToExcelAsync(filteredCases, filePath);
                        }

                        _notificationService.ShowSuccess($"تم تصدير {filteredCases.Count} مشكلة بنجاح إلى {filePath}");
                    }, "جاري تصدير البيانات...");
                }
            }
            catch (IOException)
            {
                _notificationService.ShowError(
                    "تعذر حفظ ملف التصدير",
                    "الملف مفتوح حالياً في برنامج آخر (مثل Excel)، برجاء إغلاقه والمحاولة مرة أخرى.",
                    "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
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

            return parts.Count > 0 ? string.Join(" | ", parts) : "جميع المشاكل";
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
                _notificationService.ShowWarning("يرجى اختيار مشكلة أولاً لتصديرها بصيغة PDF");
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
                    _notificationService.ShowWarning("تعذر تحميل بيانات المشكلة المحددة لتصديرها إلى PDF");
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

                if (saveFileDialog.ShowDialog() != true)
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
                    _notificationService.ShowWarning("لا توجد مشاكل معروضة حالياً لتصديرها إلى PDF");
                    return;
                }

                var filterSummary = BuildActiveFilterSummaryForPdf();

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير ملخص المشاكل المفلترة بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_ملخص_المشاكل_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog() != true)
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
                            reportTitle: "تقرير ملخص المشاكل المفلترة",
                            filterSummary: filterSummary);
                        _notificationService.ShowSuccess(
                            "تم تصدير تقرير PDF بنجاح",
                            $"تم تصدير {filteredCases.Count} مشكلة إلى:\n{filePath}");
                    }
                    finally
                    {
                        SetStatus(StatusReady);
                    }
                }, "جاري إنشاء تقرير ملخص المشاكل بصيغة PDF...");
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
                _notificationService.ShowFileError("تصدير ملخص المشاكل بصيغة PDF", ex);
            }
        }

        private async void ExportCaseCorrespondencesPdf_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار مشكلة أولاً لتصدير مراسلاتها بصيغة PDF");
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
                    _notificationService.ShowWarning("لا توجد مراسلات مسجلة لهذه المشكلة لتصديرها إلى PDF");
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

                if (saveFileDialog.ShowDialog() != true)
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

                if (saveFileDialog.ShowDialog() != true)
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
                    _notificationService.ShowWarning("لا توجد مشاكل معروضة حالياً للطباعة");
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
                _notificationService.ShowError("فشل في طباعة قائمة المشاكل", ex.Message, "تأكد من إعدادات الطباعة وحاول مرة أخرى");
            }
        }

        private async void ShowPrintPreview_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var printService = _serviceProvider.GetRequiredService<IPrintService>();

                if (_selectedCase != null)
                {
                    var fullCase = await LoadFullCaseForPrintAsync(_selectedCase.Id, _selectedCase);
                    if (fullCase == null)
                    {
                        _notificationService.ShowWarning("تعذر تحميل بيانات المشكلة المحددة للمعاينة");
                        return;
                    }

                    var printPreviewWindow = new PrintPreviewWindow(printService, fullCase)
                    {
                        Owner = this
                    };
                    printPreviewWindow.ShowDialog();
                }
                else
                {
                    var displayedCases = GetCurrentlyDisplayedCases();
                    if (displayedCases.Count == 0)
                    {
                        _notificationService.ShowWarning("لا توجد مشاكل معروضة حالياً للمعاينة");
                        return;
                    }

                    var printPreviewWindow = new PrintPreviewWindow(printService, displayedCases)
                    {
                        Owner = this
                    };
                    printPreviewWindow.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في معاينة الطباعة", ex.Message, "تأكد من إعدادات الطباعة وحاول مرة أخرى");
            }
        }

        // Case Card and Quick Action Event Handlers
        private void CaseCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is Border border && border.DataContext is Case caseItem)
            {
                SelectCase(caseItem.Id);
                e.Handled = true;
            }
        }

        private void QuickView_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button && button.Tag is int caseId)
            {
                // Select the case and show details
                SelectCase(caseId);
                _notificationService.ShowInfo("تم عرض تفاصيل المشكلة");
            }
        }

        private async void QuickEdit_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button && button.Tag is int caseId)
            {
                // Select the case and open edit mode
                SelectCase(caseId);
                
                // Open the case detail window for editing
                try
                {
                    var selectedCase = (_advancedSearchResults ?? _allCases).FirstOrDefault(c => c.Id == caseId)
                        ?? _allCases.FirstOrDefault(c => c.Id == caseId);
                    if (selectedCase != null)
                    {
                        var employeeService = _serviceProvider.GetRequiredService<IEmployeeService>();
                        var fileManagerService = _serviceProvider.GetRequiredService<IFileManagerService>();
                        var caseDetailWindow = new CaseDetailWindow(_caseService, employeeService, fileManagerService, selectedCase);
                        caseDetailWindow.Owner = this;
                        if (caseDetailWindow.ShowDialog() == true)
                        {
                            // Refresh the list after editing
                            await LoadInitialDataAsync(StatusSaved);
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
            WindowBoundsHelper.ClampToWorkArea(this);
            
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

            if (_selectedCase != null && _hasUnsavedChanges)
            {
                e.Cancel = true;
                _isClosingInProgress = true;

                var savePromptResult = WpfMessageBox.Show(
                    "في تعديلات مش محفوظة على المشكلة الحالية.\nهل عايز تحفظ التغييرات قبل الإغلاق؟",
                    "تغييرات غير محفوظة",
                    MessageBoxButton.YesNoCancel,
                    MessageBoxImage.Warning,
                    MessageBoxResult.Cancel);

                if (savePromptResult == MessageBoxResult.Cancel)
                {
                    _isClosingInProgress = false;
                    _shutdownAfterClose = false;
                    _isNavigatingToDashboard = false;
                    return;
                }

                if (savePromptResult == MessageBoxResult.No)
                {
                    _hasUnsavedChanges = false;
                    _allowClose = true;
                    _ = Dispatcher.InvokeAsync(Close);
                    return;
                }

                // User chose Yes: await full save flow before closing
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

            var result = WpfMessageBox.Show(
                "هل أنت متأكد إنك عايز تخرج من النظام؟",
                "تأكيد الخروج",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);

            if (result == MessageBoxResult.Yes)
            {
                _shutdownAfterClose = true;
                _allowClose = true;
                _ = Dispatcher.InvokeAsync(Close);
            }
            else
            {
                _isClosingInProgress = false;
                _shutdownAfterClose = false;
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
            base.OnClosed(e);

            if (_isSwitchingUser)
            {
                return;
            }

            if (_isNavigatingToDashboard)
            {
                var app = System.Windows.Application.Current;
                if (app != null)
                {
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                }

                var dashboardWindow = _serviceProvider.GetRequiredService<DashboardWindow>();
                dashboardWindow.Show();

                if (app != null)
                {
                    app.ShutdownMode = ShutdownMode.OnLastWindowClose;
                }
            }
            else if (_shutdownAfterClose || !System.Windows.Application.Current.Windows.OfType<DashboardWindow>().Any())
            {
                System.Windows.Application.Current.Shutdown();
            }
        }
    }
}
