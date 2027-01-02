using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfApplication = System.Windows.Application;
using WpfButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class LoginWindow : Window
{
    private readonly IServiceProvider _serviceProvider;
    private readonly IAuthService _authService;
    private readonly IPasswordHasher _passwordHasher;
    private List<LoginEmployeeOption> _employees = new();
    private bool _isLoggingIn;
    private bool _loginSucceeded;

    public LoginWindow(
        IServiceProvider serviceProvider,
        IAuthService authService,
        IPasswordHasher passwordHasher)
        : this(serviceProvider, authService, passwordHasher, appResources: null)
    {
    }

    internal LoginWindow(
        IServiceProvider serviceProvider,
        IAuthService authService,
        IPasswordHasher passwordHasher,
        ResourceDictionary? appResources)
    {
        if (appResources != null)
        {
            Resources.MergedDictionaries.Add(appResources);
        }

        using (StaTestResourceContext.Push(appResources))
        {
            InitializeComponent();
        }

        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));

        this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        this.Loaded += LoginWindow_Loaded;
        this.PreviewKeyDown += LoginWindow_PreviewKeyDown;
    }

    private async void LoginWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        await LoadActiveEmployeesAsync();
    }

    private async Task LoadActiveEmployeesAsync(int? selectEmployeeId = null)
    {
        try
        {
            using (BusyScope.Enter(LoginButton))
            {
                _employees = (await _authService.GetActiveEmployeesForLoginAsync()).ToList();
            }

            EmployeeComboBox.ItemsSource = _employees;

            if (_employees.Count == 0)
            {
                ShowError("لا يوجد موظفون نشطون في النظام حالياً.");
                LoginButton.IsEnabled = false;
                return;
            }

            LoginButton.IsEnabled = true;

            LoginEmployeeOption? preferred = null;
            if (selectEmployeeId.HasValue)
            {
                preferred = _employees.FirstOrDefault(emp => emp.Id == selectEmployeeId.Value);
            }

            preferred ??= _employees.FirstOrDefault(emp => EmployeeRoles.IsAdmin(emp.Role))
                ?? _employees[0];

            EmployeeComboBox.SelectedItem = preferred;
            UpdateSelectedEmployeeUi();

            if (preferred.RequiresInitialPasswordSetup)
            {
                EmployeeComboBox.Focus();
            }
            else
            {
                PasswordBox.Focus();
                Keyboard.Focus(PasswordBox);
            }
        }
        catch (Exception ex)
        {
            ShowError($"تعذر تحميل قائمة الموظفين: {ex.Message}");
        }
    }

    private void EmployeeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ClearError();
        PasswordBox.Clear();
        UpdateSelectedEmployeeUi();
    }

    private void UpdateSelectedEmployeeUi()
    {
        if (EmployeeComboBox.SelectedItem is LoginEmployeeOption selected && selected.RequiresInitialPasswordSetup)
        {
            FirstTimePasswordNotice.Visibility = Visibility.Visible;
            PasswordInputPanel.Visibility = Visibility.Collapsed;
            LoginButton.Content = "بانتظار كلمة مرور من المدير";
            LoginButton.IsEnabled = false;
            LoginButton.ToolTip = "لا يمكن تسجيل الدخول قبل أن يحدد مدير النظام كلمة مرور مؤقتة لهذا الحساب من شاشة إدارة الموظفين.";
        }
        else
        {
            FirstTimePasswordNotice.Visibility = Visibility.Collapsed;
            PasswordInputPanel.Visibility = Visibility.Visible;
            LoginButton.Content = "دخول";
            LoginButton.IsEnabled = !_isLoggingIn && _employees.Count > 0;
            LoginButton.ToolTip = "تسجيل الدخول إلى النظام (Enter)";
        }

        if (IsLoaded)
        {
            WindowBoundsHelper.ClampToWorkArea(this);
        }
    }

    private void ShowError(string message)
    {
        ErrorTextBlock.Text = message;
        ErrorTextBlock.Visibility = Visibility.Visible;
        if (IsLoaded)
        {
            WindowBoundsHelper.ClampToWorkArea(this);
        }
    }

    private void ClearError()
    {
        ErrorTextBlock.Text = string.Empty;
        ErrorTextBlock.Visibility = Visibility.Collapsed;
        if (IsLoaded)
        {
            WindowBoundsHelper.ClampToWorkArea(this);
        }
    }

    private void LoginWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (EmployeeComboBox.IsDropDownOpen)
            {
                return;
            }

            e.Handled = true;
            ExitButton_Click(sender, e);
        }
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.ButtonState == MouseButtonState.Pressed)
        {
            if (e.OriginalSource is DependencyObject source && FindAncestorButton(source) != null)
            {
                return;
            }

            DragMove();
        }
    }

    private static WpfButtonBase? FindAncestorButton(DependencyObject? current)
    {
        while (current != null)
        {
            if (current is WpfButtonBase button)
            {
                return button;
            }

            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    private async void LoginButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoggingIn)
        {
            return;
        }

        ClearError();

        if (EmployeeComboBox.SelectedItem is not LoginEmployeeOption selectedEmployee)
        {
            ShowError("يرجى اختيار الموظف أولاً.");
            EmployeeComboBox.Focus();
            return;
        }

        if (selectedEmployee.RequiresInitialPasswordSetup)
        {
            ShowError("لا توجد كلمة مرور مُعينة لهذا الحساب حالياً. يرجى طلب تعيين كلمة مرور مؤقتة من مدير النظام عبر شاشة «إدارة الموظفين».");
            return;
        }

        var password = PasswordBox.Password;
        if (string.IsNullOrEmpty(password))
        {
            ShowError("يرجى إدخال كلمة المرور.");
            PasswordBox.Focus();
            return;
        }

        _isLoggingIn = true;
        LoginButton.IsEnabled = false;

        try
        {
            var result = await _authService.AuthenticateAsync(selectedEmployee.Id, password);

            switch (result.Status)
            {
                case AuthStatus.Success when result.Employee != null:
                    PasswordBox.Clear();
                    CompleteLogin(result.Employee);
                    break;

                case AuthStatus.RequiresInitialPasswordSetup:
                    PasswordBox.Clear();
                    ShowError(result.ErrorMessage ?? "لا توجد كلمة مرور مُعينة لهذا الحساب حالياً. يرجى طلب تعيين كلمة مرور مؤقتة من مدير النظام عبر شاشة «إدارة الموظفين».");
                    await LoadActiveEmployeesAsync(selectedEmployee.Id);
                    break;

                case AuthStatus.RequiresPasswordChange when result.Employee != null:
                {
                    PasswordBox.Clear();
                    var changeDialog = new ChangePasswordDialog(
                        _authService,
                        _passwordHasher,
                        result.Employee.Id,
                        result.Employee.Name,
                        ChangePasswordMode.ForcedChange)
                    {
                        Owner = this
                    };

                    if (changeDialog.ShowDialog() == true && changeDialog.UpdatedEmployee != null)
                    {
                        CompleteLogin(changeDialog.UpdatedEmployee);
                    }
                    else
                    {
                        ShowError("تم إلغاء تغيير كلمة المرور الإجباري. يجب تغيير كلمة المرور للمتابعة.");
                        PasswordBox.Focus();
                    }
                    break;
                }

                case AuthStatus.LockedOut:
                    PasswordBox.Clear();
                    ShowError(result.ErrorMessage ?? "تم إيقاف محاولات الدخول مؤقتاً بسبب تكرار كلمة المرور الخاطئة. يرجى الانتظار ثم المحاولة مرة أخرى.");
                    PasswordBox.Focus();
                    break;

                case AuthStatus.InactiveEmployee:
                    PasswordBox.Clear();
                    ShowError(result.ErrorMessage ?? "هذا الحساب غير نشط ولا يمكن تسجيل الدخول به.");
                    await LoadActiveEmployeesAsync();
                    break;

                default:
                    ShowError(result.ErrorMessage ?? "كلمة المرور غير صحيحة.");
                    PasswordBox.Focus();
                    PasswordBox.SelectAll();
                    break;
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء التحقق من الدخول:\n{ex.Message}",
                "خطأ في النظام",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isLoggingIn = false;
            if (IsLoaded && !_loginSucceeded)
            {
                UpdateSelectedEmployeeUi();
            }
        }
    }

    private void CompleteLogin(Employee employee)
    {
        _loginSucceeded = true;

        if (WpfApplication.Current is App currentApp)
        {
            currentApp.CompleteLoginAndOpenDashboard(employee, this);
        }
        else
        {
            App.SetCurrentUser(employee);
            var dashboardWindow = _serviceProvider.GetRequiredService<DashboardWindow>();
            dashboardWindow.Show();
            this.Close();
        }
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        WpfApplication.Current?.Shutdown();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);

        if (!_loginSucceeded)
        {
            WpfApplication.Current?.Shutdown();
        }
    }
}
