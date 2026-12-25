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
        private readonly IServiceProvider _serviceProvider;
        private readonly NotificationService _notificationService;
        private List<Employee> _allEmployees = new();
        private Employee? _editingEmployee;

        public ManageEmployeesWindow(IEmployeeService employeeService, IServiceProvider serviceProvider)
        {
            InitializeComponent();
            _employeeService = employeeService;
            _serviceProvider = serviceProvider;
            _notificationService = new NotificationService(this);

            this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            this.Loaded += ManageEmployeesWindow_Loaded;
        }

        private async void ManageEmployeesWindow_Loaded(object sender, RoutedEventArgs e)
        {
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

        private async Task LoadEmployees()
        {
            using var _ = BusyScope.Enter(RefreshEmployeesButton);
            try
            {
                _allEmployees = (await _employeeService.GetAllEmployeesAsync()).ToList();
                await Dispatcher.InvokeAsync(() =>
                {
                    var snapshot = new List<Employee>(_allEmployees);
                    EmployeesDataGrid.ItemsSource = null;
                    EmployeesDataGrid.ItemsSource = snapshot;
                    UpdateEmployeesEmptyState(snapshot.Count);
                });
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في تحميل الموظفين: {ex.Message}", NotificationType.Error);
            }
        }

        private void AddEmployee_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Clear form
                _editingEmployee = null;
                NameTextBox.Text = string.Empty;
                PositionTextBox.Text = string.Empty;
                PerformanceNumberTextBox.Text = string.Empty;
                IsActiveCheckBox.IsChecked = true;
                
                // Show form
                EmployeeFormPanel.Visibility = Visibility.Visible;
                AddButton.Content = "إضافة";
                AddButton.Tag = null; // New employee
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في إعداد نموذج الإضافة: {ex.Message}", NotificationType.Error);
            }
        }

        private void EditEmployee_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (EmployeesDataGrid.SelectedItem is Employee selectedEmployee)
                {
                    _editingEmployee = selectedEmployee;

                    // Fill form with selected employee data
                    NameTextBox.Text = selectedEmployee.Name;
                    PositionTextBox.Text = selectedEmployee.Position ?? string.Empty;
                    PerformanceNumberTextBox.Text = selectedEmployee.PerformanceNumber;
                    IsActiveCheckBox.IsChecked = selectedEmployee.IsActive;
                    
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

        private async void AddButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Validate inputs
                if (string.IsNullOrWhiteSpace(NameTextBox.Text))
                {
                    WpfMessageBox.Show("يرجى إدخال اسم الموظف", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (string.IsNullOrWhiteSpace(PerformanceNumberTextBox.Text))
                {
                    WpfMessageBox.Show("يرجى إدخال رقم الأداء", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                using (BusyScope.Enter(AddButton))
                {
                    if (AddButton.Tag is int employeeId)
                    {
                        // Update existing employee while preserving CreatedDate and explicit IsActive choice
                        var originalEmployee = _editingEmployee ?? _allEmployees.FirstOrDefault(emp => emp.Id == employeeId);
                        var employee = new Employee
                        {
                            Id = employeeId,
                            Name = NameTextBox.Text.Trim(),
                            Position = PositionTextBox.Text.Trim(),
                            PerformanceNumber = PerformanceNumberTextBox.Text.Trim(),
                            IsActive = IsActiveCheckBox.IsChecked ?? originalEmployee?.IsActive ?? false,
                            CreatedDate = originalEmployee?.CreatedDate ?? DateTime.Now
                        };

                        await _employeeService.UpdateEmployeeAsync(employee);
                        _editingEmployee = null;
                        _notificationService.ShowNotification("تم تحديث الموظف بنجاح", NotificationType.Success);
                    }
                    else
                    {
                        // Add new employee
                        var employee = new Employee
                        {
                            Name = NameTextBox.Text.Trim(),
                            Position = PositionTextBox.Text.Trim(),
                            PerformanceNumber = PerformanceNumberTextBox.Text.Trim(),
                            IsActive = IsActiveCheckBox.IsChecked ?? true,
                            CreatedDate = DateTime.Now
                        };

                        await _employeeService.CreateEmployeeAsync(employee);
                        _notificationService.ShowNotification("تم إضافة الموظف بنجاح", NotificationType.Success);
                    }

                    // Hide form and reload data
                    EmployeeFormPanel.Visibility = Visibility.Collapsed;
                    AddButton.Tag = null;
                    await LoadEmployees();
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في حفظ الموظف: {ex.Message}", NotificationType.Error);
            }
        }

        private async void DeleteEmployee_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (EmployeesDataGrid.SelectedItem is Employee selectedEmployee)
                {
                    var result = WpfMessageBox.Show(
                        $"هل أنت متأكد من حذف الموظف '{selectedEmployee.Name}'؟",
                        "تأكيد الحذف",
                        MessageBoxButton.YesNo,
                        MessageBoxImage.Warning);

                    if (result == MessageBoxResult.Yes)
                    {
                        using (BusyScope.Enter(DeleteEmployeeActionButton))
                        {
                            await _employeeService.DeleteEmployeeAsync(selectedEmployee.Id);
                            _notificationService.ShowNotification("تم حذف الموظف بنجاح", NotificationType.Success);
                            await LoadEmployees();
                        }
                    }
                }
                else
                {
                    WpfMessageBox.Show("يرجى اختيار موظف للحذف", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في حذف الموظف: {ex.Message}", NotificationType.Error);
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            _editingEmployee = null;
            AddButton.Tag = null;
            EmployeeFormPanel.Visibility = Visibility.Collapsed;
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            try
            {
                var searchTerm = SearchTextBox.Text.ToLower();
                var filteredEmployees = _allEmployees.Where(emp =>
                    emp.Name.ToLower().Contains(searchTerm) ||
                    emp.Position?.ToLower().Contains(searchTerm) == true ||
                    emp.PerformanceNumber.ToLower().Contains(searchTerm)
                ).ToList();

                EmployeesDataGrid.ItemsSource = filteredEmployees;
                UpdateEmployeesEmptyState(filteredEmployees.Count);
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
