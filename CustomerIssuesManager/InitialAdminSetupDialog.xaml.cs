using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;

namespace CustomerIssuesManager;

public partial class InitialAdminSetupDialog : Window
{
    private readonly IAuthService _authService;
    private readonly IPasswordHasher _passwordHasher;
    private List<LoginEmployeeOption> _activeEmployees = new();
    private bool _createNewMode;
    private bool _isSubmitting;
    private bool _allowCloseAfterSuccess;

    public Employee? SetupAdmin { get; private set; }

    public InitialAdminSetupDialog(IAuthService authService, IPasswordHasher passwordHasher)
        : this(authService, passwordHasher, testResources: null)
    {
    }

    internal InitialAdminSetupDialog(
        IAuthService authService,
        IPasswordHasher passwordHasher,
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

        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += InitialAdminSetupDialog_Loaded;
        Closing += InitialAdminSetupDialog_Closing;
    }

    private void InitialAdminSetupDialog_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_allowCloseAfterSuccess)
        {
            return;
        }

        if (_isSubmitting)
        {
            e.Cancel = true;
        }
    }

    private async void InitialAdminSetupDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        try
        {
            using (BusyScope.Enter(ConfirmButton))
            {
                _activeEmployees = (await _authService.GetActiveEmployeesForLoginAsync()).ToList();
            }

            if (_activeEmployees.Count > 0)
            {
                _createNewMode = false;
                ExistingEmployeePanel.Visibility = Visibility.Visible;
                NewAdminPanel.Visibility = Visibility.Collapsed;
                ModeHintTextBlock.Text =
                    "لا يوجد مدير نظام نشط حالياً. اختر أحد الموظفين النشطين لترقيته إلى «مدير النظام» وعيّن كلمة المرور الخاصة به.";

                ExistingEmployeesComboBox.ItemsSource = _activeEmployees;
                var preferred = _activeEmployees.FirstOrDefault(emp => emp.PerformanceNumber == "1")
                    ?? _activeEmployees[0];
                ExistingEmployeesComboBox.SelectedItem = preferred;

                PasswordBox.Focus();
                Keyboard.Focus(PasswordBox);
            }
            else
            {
                _createNewMode = true;
                ExistingEmployeePanel.Visibility = Visibility.Collapsed;
                NewAdminPanel.Visibility = Visibility.Visible;
                ModeHintTextBlock.Text =
                    "لا يوجد موظفون نشطون في قاعدة البيانات حالياً. يرجى إنشاء حساب «مدير النظام» الأول وتعيين كلمة المرور الخاصة به.";

                NewAdminNameTextBox.Focus();
                Keyboard.Focus(NewAdminNameTextBox);
            }

            WindowBoundsHelper.ClampToWorkArea(this);
        }
        catch (Exception ex)
        {
            ShowError($"تعذر تحميل قائمة الموظفين: {ex.Message}");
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

    private async void ConfirmButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting)
        {
            return;
        }

        ClearError();

        int? selectedEmployeeId = null;
        string? newName = null;
        string? newPerf = null;
        string? newPosition = null;

        if (!_createNewMode)
        {
            if (ExistingEmployeesComboBox.SelectedItem is not LoginEmployeeOption selected)
            {
                ShowError("يرجى اختيار موظف لترقيته إلى مدير نظام.");
                ExistingEmployeesComboBox.Focus();
                return;
            }

            selectedEmployeeId = selected.Id;
        }
        else
        {
            newName = NewAdminNameTextBox.Text.Trim();
            newPerf = NewAdminPerfTextBox.Text.Trim();
            newPosition = NewAdminPositionTextBox.Text.Trim();

            if (string.IsNullOrWhiteSpace(newName))
            {
                ShowError("يرجى إدخال اسم مدير النظام.");
                NewAdminNameTextBox.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(newPerf))
            {
                ShowError("يرجى إدخال رقم الأداء لمدير النظام.");
                NewAdminPerfTextBox.Focus();
                return;
            }
        }

        var password = PasswordBox.Password;
        var confirmPassword = ConfirmPasswordBox.Password;

        var validation = _passwordHasher.ValidatePasswordPolicy(password);
        if (!validation.IsValid)
        {
            ShowError(validation.ErrorMessage ?? "كلمة المرور غير صالحة.");
            PasswordBox.Focus();
            return;
        }

        if (!string.Equals(password, confirmPassword, StringComparison.Ordinal))
        {
            ShowError("كلمة المرور وتأكيد كلمة المرور غير متطابقتين.");
            ConfirmPasswordBox.Focus();
            ConfirmPasswordBox.SelectAll();
            return;
        }

        _isSubmitting = true;
        ConfirmButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        try
        {
            using (BusyScope.Enter())
            {
                SetupAdmin = await _authService.CompleteInitialAdminSetupAsync(
                    selectedEmployeeId,
                    newName,
                    newPerf,
                    newPosition,
                    password);
            }

            PasswordBox.Clear();
            ConfirmPasswordBox.Clear();
            _allowCloseAfterSuccess = true;
            if (IsLoaded)
            {
                try
                {
                    DialogResult = true;
                }
                catch (InvalidOperationException)
                {
                    Close();
                }
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _isSubmitting = false;
            if (!_allowCloseAfterSuccess)
            {
                ConfirmButton.IsEnabled = true;
                CancelButton.IsEnabled = true;
            }
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting)
        {
            return;
        }

        if (IsLoaded)
        {
            try
            {
                DialogResult = false;
            }
            catch (InvalidOperationException)
            {
                Close();
            }
        }
    }
}
