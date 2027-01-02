using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class ManageEmployeesWindow : Window
    {
        private readonly IEmployeeService _employeeService;
        private readonly IAuthService _authService;
        private readonly IPasswordHasher _passwordHasher;
        private readonly ICurrentUserSession _currentUserSession;
        private readonly IServiceProvider _serviceProvider;
        private readonly NotificationService _notificationService;
        private List<Employee> _allEmployees = new();
        private Employee? _editingEmployee;
        private bool _isClosingDueToDemotion;
        private bool _isActionInProgress;
        public bool HasChanges { get; private set; }

        public ManageEmployeesWindow(
            IEmployeeService employeeService,
            IAuthService authService,
            IPasswordHasher passwordHasher,
            ICurrentUserSession currentUserSession,
            IServiceProvider serviceProvider)
            : this(employeeService, authService, passwordHasher, currentUserSession, serviceProvider, testResources: null)
        {
        }

        internal ManageEmployeesWindow(
            IEmployeeService employeeService,
            IAuthService authService,
            IPasswordHasher passwordHasher,
            ICurrentUserSession currentUserSession,
            IServiceProvider serviceProvider,
            ResourceDictionary? testResources)
        {
            if (testResources != null)
            {
                Resources.MergedDictionaries.Add(testResources);
            }

            using (StaTestResourceContext.Push(testResources))
            {
                InitializeComponent();
            }

            _employeeService = employeeService;
            _authService = authService;
            _passwordHasher = passwordHasher;
            _currentUserSession = currentUserSession;
            _serviceProvider = serviceProvider;
            _notificationService = new NotificationService(this);

            _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
            this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            this.Loaded += ManageEmployeesWindow_Loaded;
            this.Closed += ManageEmployeesWindow_Closed;
        }

        private void ManageEmployeesWindow_Closed(object? sender, EventArgs e)
        {
            _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
        }

        private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
        {
            if (_currentUserSession.IsAdmin)
            {
                return;
            }

            void CloseOnDemotion()
            {
                if (_isClosingDueToDemotion || !IsLoaded)
                {
                    return;
                }

                if (_isActionInProgress)
                {
                    _pendingDemotionClose = true;
                    return;
                }

                _isClosingDueToDemotion = true;
                Close();
            }

            if (Dispatcher.CheckAccess())
            {
                CloseOnDemotion();
            }
            else
            {
                Dispatcher.BeginInvoke((Action)CloseOnDemotion);
            }
        }

        private async void ManageEmployeesWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin)
            {
                WpfMessageBox.Show(
                    CurrentUserSession.AdminOnlyErrorMessage,
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Close();
                return;
            }

            WindowBoundsHelper.ClampToWorkArea(this);
            await LoadEmployees();
        }

        public async Task ReloadAfterDatabaseRestoreAsync()
        {
            await LoadEmployees();
        }

        private void UpdateEmployeesEmptyState(int displayedCount)
        {
            if (EmployeesEmptyStatePanel != null)
            {
                EmployeesEmptyStatePanel.Visibility = displayedCount == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
        }

        private void UpdateSelectionActionButtons()
        {
            var selected = EmployeesDataGrid?.SelectedItem as Employee;
            bool hasSelection = selected != null;

            if (EditEmployeeActionButton != null)
            {
                EditEmployeeActionButton.IsEnabled = hasSelection;
                EditEmployeeActionButton.ToolTip = hasSelection
                    ? $"تعديل بيانات وصلاحية الموظف '{selected!.Name}'"
                    : "اختر موظفاً من الجدول لتعديل بياناته وصلاحيته";
            }

            if (ResetPasswordActionButton != null)
            {
                ResetPasswordActionButton.IsEnabled = hasSelection;
                ResetPasswordActionButton.ToolTip = hasSelection
                    ? $"تعيين كلمة مرور مؤقتة للموظف '{selected!.Name}' وإلغاء أي قفل مؤقت"
                    : "اختر موظفاً من الجدول لتعيين كلمة مرور مؤقتة وإلغاء أي قفل مؤقت";
            }

            if (UnlockEmployeeActionButton != null)
            {
                bool canUnlock = hasSelection && selected!.HasLockoutState;
                UnlockEmployeeActionButton.IsEnabled = canUnlock;
                UnlockEmployeeActionButton.ToolTip = !hasSelection
                    ? "اختر موظفاً من الجدول لإلغاء قفل محاولات الدخول"
                    : canUnlock
                        ? $"إلغاء قفل محاولات الدخول وتصفير العداد للموظف '{selected!.Name}'"
                        : "لا يوجد قفل أو محاولات دخول فاشلة مسجلة على هذا الحساب حالياً";
            }

            if (DeleteEmployeeActionButton != null)
            {
                bool canDeactivate = hasSelection && selected!.IsActive;
                DeleteEmployeeActionButton.IsEnabled = canDeactivate;
                DeleteEmployeeActionButton.ToolTip = !hasSelection
                    ? "اختر موظفاً من الجدول لإيقاف حسابه في النظام"
                    : canDeactivate
                        ? $"إيقاف حساب الموظف '{selected!.Name}' في النظام"
                        : "هذا الحساب موقوف بالفعل (يمكنك إعادة تفعيله من «تعديل»)";
            }
        }

        private void EmployeesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateSelectionActionButtons();
        }

        private bool _pendingDemotionClose;

        private async Task LoadEmployees()
        {
            using var _ = BusyScope.Enter(RefreshEmployeesButton);
            try
            {
                _allEmployees = (await _employeeService.GetAllEmployeesAsync()).ToList();
                await Dispatcher.InvokeAsync(ApplyEmployeesSearchFilter);
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في تحميل الموظفين: {ex.Message}", NotificationType.Error);
            }
        }

        private void SelectRoleInComboBox(string? role)
        {
            var normalized = EmployeeRoles.Normalize(role);
            RoleComboBox.SelectedIndex = EmployeeRoles.IsAdmin(normalized) ? 1 : 0;
        }

        private string GetSelectedRoleFromComboBox()
        {
            if (RoleComboBox.SelectedItem is ComboBoxItem item && item.Tag is string tag && EmployeeRoles.IsValid(tag))
            {
                return EmployeeRoles.Normalize(tag);
            }

            return EmployeeRoles.Employee;
        }

        private void AddEmployee_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin)
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                // Clear form
                _editingEmployee = null;
                NameTextBox.Text = string.Empty;
                PositionTextBox.Text = string.Empty;
                PerformanceNumberTextBox.Text = string.Empty;
                TempPasswordBox.Clear();
                ConfirmTempPasswordBox.Clear();
                NewEmployeePasswordPanel.Visibility = Visibility.Visible;
                IsActiveCheckBox.IsChecked = true;
                SelectRoleInComboBox(EmployeeRoles.Employee);
                
                // Show form
                EmployeeFormPanel.Visibility = Visibility.Visible;
                AddButton.Content = "إضافة";
                AddButton.Tag = null; // New employee
                NameTextBox.Focus();
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في إعداد نموذج الإضافة: {ex.Message}", NotificationType.Error);
            }
        }

        private void EditEmployee_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin)
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                if (EmployeesDataGrid.SelectedItem is Employee selectedEmployee)
                {
                    _editingEmployee = selectedEmployee;

                    // Fill form with selected employee data
                    NameTextBox.Text = selectedEmployee.Name;
                    PositionTextBox.Text = selectedEmployee.Position ?? string.Empty;
                    PerformanceNumberTextBox.Text = selectedEmployee.PerformanceNumber;
                    TempPasswordBox.Clear();
                    ConfirmTempPasswordBox.Clear();
                    NewEmployeePasswordPanel.Visibility = Visibility.Collapsed;
                    IsActiveCheckBox.IsChecked = selectedEmployee.IsActive;
                    SelectRoleInComboBox(selectedEmployee.Role);
                    
                    // Show form
                    EmployeeFormPanel.Visibility = Visibility.Visible;
                    AddButton.Content = "تحديث";
                    AddButton.Tag = selectedEmployee.Id; // Existing employee
                }
                else
                {
                    WpfMessageBox.Show("يرجى اختيار موظف للتعديل", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في تحميل بيانات الموظف: {ex.Message}", NotificationType.Error);
            }
        }

        private async void ResetPassword_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin)
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (EmployeesDataGrid.SelectedItem is not Employee selectedEmployee)
            {
                WpfMessageBox.Show("يرجى اختيار موظف لإعادة تعيين كلمة المرور الخاصة به.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                var resetDialog = new AdminResetPasswordDialog(_authService, _passwordHasher, selectedEmployee)
                {
                    Owner = this
                };

                if (resetDialog.ShowDialog() == true)
                {
                    _notificationService.ShowNotification(
                        $"تم تعيين كلمة مرور مؤقتة للموظف '{selectedEmployee.Name}'. سيُطلب منه تغييرها عند الدخول القادم.",
                        NotificationType.Success);
                    HasChanges = true;
                    await LoadEmployees();
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(ex.Message, "تعذر إعادة تعيين كلمة المرور", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void UnlockEmployee_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin)
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (EmployeesDataGrid.SelectedItem is not Employee selectedEmployee)
            {
                WpfMessageBox.Show("يرجى اختيار موظف لإلغاء قفل تسجيل الدخول.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد إلغاء قفل تسجيل الدخول",
                $"هل ترغب في إلغاء قفل محاولات الدخول وتصفير عداد المحاولات الفاشلة للموظف '{selectedEmployee.Name}'؟",
                confirmButtonText: "نعم، فك القفل",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Info,
                isDestructive: false);

            if (!confirmed)
            {
                return;
            }

            try
            {
                using (BusyScope.Enter(UnlockEmployeeActionButton))
                {
                    await _authService.AdminUnlockEmployeeAsync(selectedEmployee.Id);
                }

                _notificationService.ShowNotification(
                    $"تم إلغاء قفل تسجيل الدخول للموظف '{selectedEmployee.Name}' بنجاح.",
                    NotificationType.Success);
                HasChanges = true;
                await LoadEmployees();
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(ex.Message, "تعذر إلغاء القفل", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void AddButton_Click(object sender, RoutedEventArgs e)
        {
            if (!_currentUserSession.IsAdmin)
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                // Validate inputs with inline error messages & focus first invalid
                System.Windows.Controls.Control? firstInvalid = null;
                if (!ValidationHelper.ValidateRequiredField(NameTextBox, "اسم الموظف"))
                {
                    firstInvalid ??= NameTextBox;
                }

                if (!ValidationHelper.ValidateRequiredField(PerformanceNumberTextBox, "رقم الأداء"))
                {
                    firstInvalid ??= PerformanceNumberTextBox;
                }

                bool isNewEmployee = AddButton.Tag is not int;
                string tempPassword = TempPasswordBox.Password;
                string confirmTempPassword = ConfirmTempPasswordBox.Password;
                if (isNewEmployee)
                {
                    var passwordPolicy = _passwordHasher.ValidatePasswordPolicy(tempPassword);
                    if (!passwordPolicy.IsValid)
                    {
                        ValidationHelper.SetFieldError(TempPasswordBox, passwordPolicy.ErrorMessage ?? "يرجى إدخال كلمة مرور مؤقتة صالحة.");
                        firstInvalid ??= TempPasswordBox;
                    }
                    else
                    {
                        ValidationHelper.ClearValidationError(TempPasswordBox);
                    }

                    if (!string.Equals(tempPassword, confirmTempPassword, StringComparison.Ordinal))
                    {
                        ValidationHelper.SetFieldError(ConfirmTempPasswordBox, "كلمة المرور المؤقتة وتأكيدها غير متطابقتين.");
                        firstInvalid ??= ConfirmTempPasswordBox;
                    }
                    else
                    {
                        ValidationHelper.ClearValidationError(ConfirmTempPasswordBox);
                    }
                }
                else
                {
                    ValidationHelper.ClearValidationError(TempPasswordBox);
                    ValidationHelper.ClearValidationError(ConfirmTempPasswordBox);
                }

                if (firstInvalid != null)
                {
                    ValidationHelper.FocusFirstInvalidControl(firstInvalid);
                    return;
                }

                var selectedRole = GetSelectedRoleFromComboBox();

                using (BusyScope.Enter(AddButton))
                {
                    if (AddButton.Tag is int employeeId)
                    {
                        // Update existing employee while preserving CreatedDate, PasswordHash, MustChangePassword
                        var originalEmployee = _editingEmployee ?? _allEmployees.FirstOrDefault(emp => emp.Id == employeeId);
                        var employee = new Employee
                        {
                            Id = employeeId,
                            Name = NameTextBox.Text.Trim(),
                            Position = PositionTextBox.Text.Trim(),
                            PerformanceNumber = PerformanceNumberTextBox.Text.Trim(),
                            IsActive = IsActiveCheckBox.IsChecked ?? originalEmployee?.IsActive ?? false,
                            Role = selectedRole,
                            CreatedDate = originalEmployee?.CreatedDate ?? DateTime.Now
                        };

                        await _employeeService.UpdateEmployeeAsync(employee);
                        _editingEmployee = null;
                        if (!IsLoaded || !_currentUserSession.IsAdmin)
                        {
                            return;
                        }
                        _notificationService.ShowNotification("تم تحديث الموظف بنجاح", NotificationType.Success);
                    }
                    else
                    {
                        var employee = new Employee
                        {
                            Name = NameTextBox.Text.Trim(),
                            Position = PositionTextBox.Text.Trim(),
                            PerformanceNumber = PerformanceNumberTextBox.Text.Trim(),
                            IsActive = IsActiveCheckBox.IsChecked ?? true,
                            Role = selectedRole,
                            CreatedDate = DateTime.Now
                        };

                        await _employeeService.CreateEmployeeAsync(employee, tempPassword);
                        TempPasswordBox.Clear();
                        ConfirmTempPasswordBox.Clear();
                        _notificationService.ShowNotification(
                            "تم إضافة الموظف وتعيين كلمة مرور مؤقتة بنجاح (سيُطلب منه تغييرها عند أول دخول)",
                            NotificationType.Success);
                    }

                    // Hide form and reload data
                    NewEmployeePasswordPanel.Visibility = Visibility.Collapsed;
                    EmployeeFormPanel.Visibility = Visibility.Collapsed;
                    AddButton.Tag = null;
                    HasChanges = true;
                    await LoadEmployees();
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                WpfMessageBox.Show(ex.Message, "تعذر الحفظ", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في حفظ الموظف: {ex.Message}", NotificationType.Error);
            }
        }

        private async void DeleteEmployee_Click(object sender, RoutedEventArgs e)
        {
            if (_isActionInProgress)
            {
                return;
            }

            if (!_currentUserSession.IsAdmin)
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            _isActionInProgress = true;
            try
            {
                if (EmployeesDataGrid.SelectedItem is Employee selectedEmployee)
                {
                    var confirmed = ArabicConfirmDialog.Confirm(
                        this,
                        "تأكيد إيقاف الحساب",
                        $"هل أنت متأكد من إيقاف حساب الموظف '{selectedEmployee.Name}'؟\n\nلن يتمكن الموظف من تسجيل الدخول حتى تتم إعادة تفعيل حسابه بواسطة مدير النظام.",
                        confirmButtonText: "نعم، إيقاف الحساب",
                        cancelButtonText: "إلغاء",
                        tone: ArabicConfirmTone.Danger,
                        isDestructive: true);

                    if (confirmed)
                    {
                        using (BusyScope.Enter(DeleteEmployeeActionButton))
                        {
                            await _employeeService.DeleteEmployeeAsync(selectedEmployee.Id);
                            if (!IsLoaded || !_currentUserSession.IsAdmin)
                            {
                                return;
                            }
                            _notificationService.ShowNotification("تم إيقاف حساب الموظف بنجاح", NotificationType.Success);
                            HasChanges = true;
                            await LoadEmployees();
                        }
                    }
                }
                else
                {
                    WpfMessageBox.Show("يرجى اختيار موظف لإيقاف حسابه", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException)
            {
                WpfMessageBox.Show(ex.Message, "تعذر إيقاف الحساب", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في إيقاف حساب الموظف: {ex.Message}", NotificationType.Error);
            }
            finally
            {
                _isActionInProgress = false;
                if (_pendingDemotionClose && !_currentUserSession.IsAdmin && !_isClosingDueToDemotion && IsLoaded)
                {
                    _isClosingDueToDemotion = true;
                    Close();
                }
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            _editingEmployee = null;
            AddButton.Tag = null;
            TempPasswordBox.Clear();
            ConfirmTempPasswordBox.Clear();
            NewEmployeePasswordPanel.Visibility = Visibility.Collapsed;
            EmployeeFormPanel.Visibility = Visibility.Collapsed;
        }

        private void ApplyEmployeesSearchFilter()
        {
            var normalizedTerm = ArabicTextNormalizer.Normalize(SearchTextBox?.Text);
            var filteredEmployees = string.IsNullOrEmpty(normalizedTerm)
                ? new List<Employee>(_allEmployees)
                : _allEmployees.Where(emp =>
                    ArabicTextNormalizer.ContainsPreNormalized(emp.Name, normalizedTerm) ||
                    ArabicTextNormalizer.ContainsPreNormalized(emp.Position, normalizedTerm) ||
                    ArabicTextNormalizer.ContainsPreNormalized(emp.PerformanceNumber, normalizedTerm)
                ).ToList();

            EmployeesDataGrid.ItemsSource = filteredEmployees;
            UpdateEmployeesEmptyState(filteredEmployees.Count);
            UpdateSelectionActionButtons();
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            try
            {
                ApplyEmployeesSearchFilter();
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في البحث: {ex.Message}", NotificationType.Error);
            }
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            _ = LoadEmployees();
        }
    }
}
