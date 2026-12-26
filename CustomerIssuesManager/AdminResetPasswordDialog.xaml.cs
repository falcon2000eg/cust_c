using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Windows;
using System.Windows.Input;

namespace CustomerIssuesManager;

public partial class AdminResetPasswordDialog : Window
{
    private readonly IAuthService _authService;
    private readonly IPasswordHasher _passwordHasher;
    private readonly Employee _targetEmployee;
    private bool _isSubmitting;

    public AdminResetPasswordDialog(
        IAuthService authService,
        IPasswordHasher passwordHasher,
        Employee targetEmployee)
    {
        InitializeComponent();
        _authService = authService ?? throw new ArgumentNullException(nameof(authService));
        _passwordHasher = passwordHasher ?? throw new ArgumentNullException(nameof(passwordHasher));
        _targetEmployee = targetEmployee ?? throw new ArgumentNullException(nameof(targetEmployee));

        TargetEmployeeTextBlock.Text = $"الموظف: {_targetEmployee.Name} (رقم الأداء: {_targetEmployee.PerformanceNumber})";

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += AdminResetPasswordDialog_Loaded;
        Closing += AdminResetPasswordDialog_Closing;
    }

    private void AdminResetPasswordDialog_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isSubmitting)
        {
            e.Cancel = true;
        }
    }

    private void AdminResetPasswordDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        TempPasswordBox.Focus();
        Keyboard.Focus(TempPasswordBox);
    }

    private void ShowError(string message)
    {
        ErrorTextBlock.Text = message;
        ErrorTextBlock.Visibility = Visibility.Visible;
    }

    private void ClearError()
    {
        ErrorTextBlock.Text = string.Empty;
        ErrorTextBlock.Visibility = Visibility.Collapsed;
    }

    private async void ResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting)
        {
            return;
        }

        ClearError();

        var tempPassword = TempPasswordBox.Password;
        var confirmPassword = ConfirmTempPasswordBox.Password;

        var validation = _passwordHasher.ValidatePasswordPolicy(tempPassword);
        if (!validation.IsValid)
        {
            ShowError(validation.ErrorMessage ?? "كلمة المرور المؤقتة غير صالحة.");
            TempPasswordBox.Focus();
            return;
        }

        if (!string.Equals(tempPassword, confirmPassword, StringComparison.Ordinal))
        {
            ShowError("كلمة المرور المؤقتة وتأكيدها غير متطابقتين.");
            ConfirmTempPasswordBox.Focus();
            ConfirmTempPasswordBox.SelectAll();
            return;
        }

        _isSubmitting = true;
        try
        {
            using (BusyScope.Enter(ResetButton, CancelButton))
            {
                await _authService.AdminResetPasswordAsync(_targetEmployee.Id, tempPassword);
            }

            TempPasswordBox.Clear();
            ConfirmTempPasswordBox.Clear();
            if (IsLoaded)
            {
                try
                {
                    DialogResult = true;
                }
                catch (InvalidOperationException)
                {
                    // Ignore if window is closing or non-modal
                }

                Close();
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
        }
        finally
        {
            _isSubmitting = false;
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
                // Ignore if already closing
            }

            Close();
        }
    }
}
