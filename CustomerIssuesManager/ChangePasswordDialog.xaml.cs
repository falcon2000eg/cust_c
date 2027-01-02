using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Windows;
using System.Windows.Input;

namespace CustomerIssuesManager;

public enum ChangePasswordMode
{
    FirstTimeSetup,
    ForcedChange,
    SelfChange
}

public partial class ChangePasswordDialog : Window
{
    private readonly IAuthService _authService;
    private readonly IPasswordHasher _passwordHasher;
    private readonly int _employeeId;
    private readonly string _employeeName;
    private readonly ChangePasswordMode _mode;
    private bool _isSubmitting;
    private bool _allowCloseAfterSuccess;

    public Employee? UpdatedEmployee { get; private set; }

    public ChangePasswordDialog(
        IAuthService authService,
        IPasswordHasher passwordHasher,
        int employeeId,
        string employeeName,
        ChangePasswordMode mode)
        : this(authService, passwordHasher, employeeId, employeeName, mode, testResources: null)
    {
    }

    internal ChangePasswordDialog(
        IAuthService authService,
        IPasswordHasher passwordHasher,
        int employeeId,
        string employeeName,
        ChangePasswordMode mode,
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
        _employeeId = employeeId;
        _employeeName = employeeName;
        _mode = mode;

        ConfigureModeUi();

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += ChangePasswordDialog_Loaded;
        Closing += ChangePasswordDialog_Closing;
    }

    private void ChangePasswordDialog_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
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

    private void ConfigureModeUi()
    {
        switch (_mode)
        {
            case ChangePasswordMode.FirstTimeSetup:
                Title = "تعيين كلمة المرور لأول مرة";
                HeaderTitleTextBlock.Text = "تعيين كلمة المرور لأول مرة";
                if (TryFindResource("IconKeyGeometry") is System.Windows.Media.Geometry firstTimeIcon)
                {
                    HeaderIconPath.Data = firstTimeIcon;
                }
                HeaderSubtitleTextBlock.Text = $"الحساب: {_employeeName}";
                CurrentPasswordPanel.Visibility = Visibility.Collapsed;
                InfoBannerBorder.Visibility = Visibility.Visible;
                InfoBannerTextBlock.Text =
                    "هذا هو تسجيل الدخول الأول لهذا الحساب. يرجى اختيار كلمة مرور جديدة وتأكيدها للمتابعة.";
                SaveButtonTextBlock.Text = "حفظ كلمة المرور والدخول";
                break;

            case ChangePasswordMode.ForcedChange:
                Title = "تغيير كلمة المرور المؤقتة";
                HeaderTitleTextBlock.Text = "تغيير كلمة المرور الإجباري";
                if (TryFindResource("IconLockGeometry") is System.Windows.Media.Geometry lockIcon)
                {
                    HeaderIconPath.Data = lockIcon;
                }
                HeaderSubtitleTextBlock.Text = $"الحساب: {_employeeName}";
                CurrentPasswordPanel.Visibility = Visibility.Visible;
                CurrentPasswordLabel.Content = "كلمة المرور المؤقتة الحالية: *";
                InfoBannerBorder.Visibility = Visibility.Visible;
                InfoBannerTextBlock.Text =
                    "تم إعادة تعيين كلمة المرور لحسابك بواسطة مدير النظام. يرجى إدخال كلمة المرور المؤقتة ثم اختيار كلمة مرور جديدة للمتابعة.";
                SaveButtonTextBlock.Text = "تغيير كلمة المرور والدخول";
                break;

            default:
                Title = "تغيير كلمة المرور";
                HeaderTitleTextBlock.Text = "تغيير كلمة المرور";
                if (TryFindResource("IconKeyGeometry") is System.Windows.Media.Geometry keyIcon)
                {
                    HeaderIconPath.Data = keyIcon;
                }
                HeaderSubtitleTextBlock.Text = $"الحساب: {_employeeName}";
                CurrentPasswordPanel.Visibility = Visibility.Visible;
                CurrentPasswordLabel.Content = "كلمة المرور الحالية: *";
                InfoBannerBorder.Visibility = Visibility.Collapsed;
                SaveButtonTextBlock.Text = "حفظ كلمة المرور";
                break;
        }
    }

    private void ChangePasswordDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        if (_mode == ChangePasswordMode.FirstTimeSetup)
        {
            NewPasswordBox.Focus();
            Keyboard.Focus(NewPasswordBox);
        }
        else
        {
            CurrentPasswordBox.Focus();
            Keyboard.Focus(CurrentPasswordBox);
        }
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

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSubmitting)
        {
            return;
        }

        ClearError();

        var currentPassword = CurrentPasswordBox.Password;
        var newPassword = NewPasswordBox.Password;
        var confirmPassword = ConfirmPasswordBox.Password;

        if (_mode != ChangePasswordMode.FirstTimeSetup && string.IsNullOrEmpty(currentPassword))
        {
            ShowError("يرجى إدخال كلمة المرور الحالية.");
            CurrentPasswordBox.Focus();
            return;
        }

        var validation = _passwordHasher.ValidatePasswordPolicy(newPassword);
        if (!validation.IsValid)
        {
            ShowError(validation.ErrorMessage ?? "كلمة المرور الجديدة غير صالحة.");
            NewPasswordBox.Focus();
            return;
        }

        if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
        {
            ShowError("كلمة المرور الجديدة وتأكيدها غير متطابقتين.");
            ConfirmPasswordBox.Focus();
            ConfirmPasswordBox.SelectAll();
            return;
        }

        _isSubmitting = true;
        SaveButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        try
        {
            using (BusyScope.Enter())
            {
                if (_mode == ChangePasswordMode.FirstTimeSetup)
                {
                    UpdatedEmployee = await _authService.SetInitialPasswordAsync(_employeeId, newPassword);
                }
                else
                {
                    UpdatedEmployee = await _authService.ChangeOwnPasswordAsync(_employeeId, currentPassword, newPassword);
                }
            }

            CurrentPasswordBox.Clear();
            NewPasswordBox.Clear();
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
                SaveButton.IsEnabled = true;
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
