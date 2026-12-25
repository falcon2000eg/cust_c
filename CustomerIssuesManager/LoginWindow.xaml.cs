using CustomerIssuesManager.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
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
    private bool _isLoggingIn;
    private bool _loginSucceeded;

    public LoginWindow(IServiceProvider serviceProvider, IAuthService authService)
    {
        InitializeComponent();
        _serviceProvider = serviceProvider;
        _authService = authService;

        this.Loaded += LoginWindow_Loaded;
        this.PreviewKeyDown += LoginWindow_PreviewKeyDown;
    }

    private void LoginWindow_Loaded(object sender, RoutedEventArgs e)
    {
        PerformanceNumberTextBox.Focus();
        Keyboard.Focus(PerformanceNumberTextBox);
    }

    private void LoginWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        // LoginWindow is opened non-modally via Show(); intercept Esc directly so it exits cleanly
        // without triggering WPF's DialogResult setter.
        if (e.Key == Key.Escape)
        {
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

        _isLoggingIn = true;
        LoginButton.IsEnabled = false;

        try
        {
            string perfText = PerformanceNumberTextBox.Text.Trim();

            // Validate input
            if (string.IsNullOrWhiteSpace(perfText))
            {
                WpfMessageBox.Show("الرجاء إدخال رقم الأداء.", "بيانات غير مكتملة", MessageBoxButton.OK, MessageBoxImage.Warning);
                PerformanceNumberTextBox.Focus();
                return;
            }

            // Validate that input contains only digits
            if (!perfText.All(char.IsDigit))
            {
                WpfMessageBox.Show("رقم الأداء يجب أن يحتوي على أرقام فقط.", "خطأ في الإدخال", MessageBoxButton.OK, MessageBoxImage.Error);
                PerformanceNumberTextBox.Focus();
                return;
            }

            if (!int.TryParse(perfText, out int performanceNumber))
            {
                WpfMessageBox.Show("رقم الأداء يجب أن يكون عددًا صحيحًا.", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
                PerformanceNumberTextBox.Focus();
                return;
            }

            // Validate performance number range
            if (performanceNumber <= 0)
            {
                WpfMessageBox.Show("رقم الأداء يجب أن يكون أكبر من صفر.", "خطأ في الإدخال", MessageBoxButton.OK, MessageBoxImage.Error);
                PerformanceNumberTextBox.Focus();
                return;
            }

            try
            {
                var employee = await _authService.LoginByPerformanceNumberAsync(perfText);

                if (employee != null)
                {
                    // Store the logged-in user's information
                    App.SetCurrentUser(employee);
                    _loginSucceeded = true;

                    // Open the dashboard window after login
                    var dashboardWindow = _serviceProvider.GetRequiredService<DashboardWindow>();
                    dashboardWindow.Show();

                    // Close the login window
                    this.Close();
                }
                else
                {
                    WpfMessageBox.Show("رقم الأداء غير صحيح أو الحساب غير نشط.", "خطأ في الدخول", MessageBoxButton.OK, MessageBoxImage.Error);
                    PerformanceNumberTextBox.Focus();
                    PerformanceNumberTextBox.SelectAll();
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"حدث خطأ أثناء التحقق من الدخول:\n{ex.Message}", "خطأ في النظام", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ غير متوقع:\n{ex.Message}", "خطأ في النظام", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isLoggingIn = false;
            LoginButton.IsEnabled = true;
        }
    }

    private void ExitButton_Click(object sender, RoutedEventArgs e)
    {
        WpfApplication.Current.Shutdown();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);

        if (!_loginSucceeded)
        {
            WpfApplication.Current.Shutdown();
        }
    }
}
