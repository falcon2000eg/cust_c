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
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class CustomersWindow : Window
{
    private readonly ICaseService _caseService;
    private readonly IEmployeeService _employeeService;
    private readonly IFileManagerService _fileManagerService;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly ISettingsService? _settingsService;
    private readonly ICaseTechnicalDetailsService? _technicalDetailsService;

    private List<CustomerListItem> _allCustomers = new();
    private int? _editingCustomerId;
    private string? _editingOriginalSubscriberNumber;
    private bool _isLoading;
    private bool _isSaving;

    public bool HasChanges { get; private set; }

    public CustomersWindow(
        ICaseService caseService,
        IEmployeeService employeeService,
        IFileManagerService fileManagerService,
        ICurrentUserSession? currentUserSession = null,
        ISettingsService? settingsService = null,
        ICaseTechnicalDetailsService? technicalDetailsService = null)
        : this(caseService, employeeService, fileManagerService, currentUserSession, settingsService, technicalDetailsService, testResources: null)
    {
    }

    internal CustomersWindow(
        ICaseService caseService,
        IEmployeeService employeeService,
        IFileManagerService fileManagerService,
        ICurrentUserSession? currentUserSession,
        ISettingsService? settingsService,
        ICaseTechnicalDetailsService? technicalDetailsService,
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

        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        var appServices = System.Windows.Application.Current is App currentApp ? currentApp.Services : null;
        _currentUserSession = currentUserSession ?? appServices?.GetService<ICurrentUserSession>();
        _settingsService = settingsService ?? appServices?.GetService<ISettingsService>();
        _technicalDetailsService = technicalDetailsService ?? appServices?.GetService<ICaseTechnicalDetailsService>();

        if (_currentUserSession != null)
        {
            _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
        }

        SubscriberNumberInputHelper.Attach(SubscriberNumberTextBox, tb =>
        {
            if (!_editingCustomerId.HasValue)
            {
                ValidationHelper.ValidateSubscriberNumber(tb, isRequired: true);
            }
        });

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += CustomersWindow_Loaded;
        Closed += CustomersWindow_Closed;
    }

    private void CustomersWindow_Closed(object? sender, EventArgs e)
    {
        if (_currentUserSession != null)
        {
            _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
        }
    }

    private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
    {
        void Apply()
        {
            if (_currentUserSession != null && !_currentUserSession.IsAuthenticated)
            {
                Close();
                return;
            }

            UpdateActionButtonsState();
        }

        if (Dispatcher.CheckAccess())
        {
            Apply();
        }
        else
        {
            Dispatcher.InvokeAsync(Apply);
        }
    }

    private bool IsCurrentUserAdmin()
    {
        return _currentUserSession?.IsAdmin ?? EmployeeRoles.IsAdmin(App.CurrentUser?.Role);
    }

    private async void CustomersWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        await LoadCustomersAsync();
    }

    public async Task ReloadAfterDatabaseRestoreAsync()
    {
        await LoadCustomersAsync();
    }

    private async Task LoadCustomersAsync()
    {
        if (_isLoading)
        {
            return;
        }

        _isLoading = true;
        try
        {
            using (BusyScope.Enter(RefreshButton, SaveCustomerButton, OpenProfileButton, DeleteCustomerButton))
            {
                _allCustomers = await _caseService.GetCustomersAsync();
                ApplySearchFilter();
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر تحميل سجل المشتركين:\n{ex.Message}",
                "خطأ في التحميل",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isLoading = false;
            UpdateActionButtonsState();
        }
    }

    private void ApplySearchFilter()
    {
        var query = SearchTextBox?.Text?.Trim() ?? string.Empty;
        var normQuery = ArabicTextNormalizer.Normalize(query);
        bool hasSearch = !string.IsNullOrWhiteSpace(query);

        var filtered = !hasSearch
            ? _allCustomers
            : _allCustomers.Where(c =>
                ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normQuery) ||
                SubscriberNumberFormatter.MatchesSearch(c.SubscriberNumber, query) ||
                SubscriberNumberFormatter.MatchesSearch(c.NormalizedSubscriberNumber, query) ||
                CaseFilterHelper.MatchesPhone(c.Phone, query) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.Address, normQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.Notes, normQuery)).ToList();

        CustomersDataGrid.ItemsSource = filtered;
        CountTextBlock.Text = hasSearch
            ? $"عرض {filtered.Count} من {_allCustomers.Count} مشترك"
            : $"إجمالي: {_allCustomers.Count} مشترك";
        ClearSearchButton.IsEnabled = hasSearch;

        if (filtered.Count == 0)
        {
            EmptyStateTitleTextBlock.Text = _allCustomers.Count == 0
                ? "لا يوجد مشتركون مسجلون حالياً"
                : "لا يوجد مشتركون مطابقون للبحث";
            EmptyStateHintTextBlock.Text = _allCustomers.Count == 0
                ? "يمكنك إضافة مشترك جديد من النموذج الجانبي، كما يتم ربط المشتركين تلقائياً عند تسجيل أي شكوى."
                : "جرّب تعديل كلمات البحث أو اضغط على «مسح».";
            EmptyStatePanel.Visibility = Visibility.Visible;
        }
        else
        {
            EmptyStatePanel.Visibility = Visibility.Collapsed;
        }

        UpdateActionButtonsState();
    }

    private void UpdateActionButtonsState()
    {
        bool hasSelection = CustomersDataGrid?.SelectedItem is CustomerListItem;
        bool isAdmin = IsCurrentUserAdmin();
        bool busy = _isLoading || _isSaving;

        if (OpenProfileButton != null)
        {
            OpenProfileButton.IsEnabled = hasSelection && !busy;
            OpenProfileButton.ToolTip = hasSelection
                ? "عرض ملف المشترك المحدد وتاريخ جميع شكاواه"
                : "اختر مشتركاً من الجدول لعرض ملفه وتاريخ شكاواه";
        }

        if (DeleteCustomerButton != null)
        {
            DeleteCustomerButton.Visibility = isAdmin ? Visibility.Visible : Visibility.Collapsed;
            DeleteCustomerButton.IsEnabled = isAdmin && hasSelection && !busy;
            DeleteCustomerButton.ToolTip = !isAdmin
                ? CurrentUserSession.AdminOnlyErrorMessage
                : (hasSelection
                    ? "حذف ملف المشترك المحدد من السجل مع الإبقاء على جميع شكاواه"
                    : "اختر مشتركاً من الجدول لحذفه (مدير النظام فقط)");
        }
    }

    private void ResetFormToAddMode()
    {
        _editingCustomerId = null;
        _editingOriginalSubscriberNumber = null;
        FormHeaderTextBlock.Text = "إضافة مشترك جديد";
        SaveCustomerButtonTextBlock.Text = "حفظ المشترك";
        CustomerNameTextBox.Text = string.Empty;
        ValidationHelper.ClearValidationError(CustomerNameTextBox);
        SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, string.Empty);
        ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
        PhoneTextBox.Text = string.Empty;
        ValidationHelper.ClearValidationError(PhoneTextBox);
        AddressTextBox.Text = string.Empty;
        NotesTextBox.Text = string.Empty;
        CustomersDataGrid.SelectedItem = null;
        UpdateActionButtonsState();
    }

    private void LoadSelectedCustomerIntoForm(CustomerListItem item)
    {
        _editingCustomerId = item.Id;
        _editingOriginalSubscriberNumber = item.SubscriberNumber;
        FormHeaderTextBlock.Text = "تعديل بيانات المشترك";
        SaveCustomerButtonTextBlock.Text = "حفظ التعديلات";
        CustomerNameTextBox.Text = item.CustomerName;
        ValidationHelper.ClearValidationError(CustomerNameTextBox);
        SubscriberNumberInputHelper.SetTextWithoutMasking(SubscriberNumberTextBox, item.SubscriberNumber);
        ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
        PhoneTextBox.Text = item.Phone ?? string.Empty;
        ValidationHelper.ClearValidationError(PhoneTextBox);
        AddressTextBox.Text = item.Address ?? string.Empty;
        NotesTextBox.Text = item.Notes ?? string.Empty;
    }

    private void CustomersDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CustomersDataGrid.SelectedItem is CustomerListItem selected)
        {
            LoadSelectedCustomerIntoForm(selected);
        }

        UpdateActionButtonsState();
    }

    private async void CustomersDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WpfVisualTreeHelper.FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        await OpenSelectedProfileAsync();
    }

    private async void OpenProfileButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenSelectedProfileAsync();
    }

    private async Task OpenSelectedProfileAsync()
    {
        if (CustomersDataGrid.SelectedItem is not CustomerListItem selected)
        {
            return;
        }

        var profileWindow = new SubscriberProfileWindow(
            _caseService,
            _employeeService,
            _fileManagerService,
            _settingsService,
            _currentUserSession,
            _technicalDetailsService)
        {
            Owner = this
        };
        profileWindow.InitializeForCustomerId(selected.Id, selected.SubscriberNumber);
        profileWindow.ShowDialog();

        if (profileWindow.HasChanges)
        {
            HasChanges = true;
            await LoadCustomersAsync();
        }
    }

    private void NewCustomerModeButton_Click(object sender, RoutedEventArgs e)
    {
        ResetFormToAddMode();
        CustomerNameTextBox.Focus();
    }

    private async void SaveCustomerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving || _isLoading)
        {
            return;
        }

        var currentUserId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;
        if (!currentUserId.HasValue || currentUserId.Value <= 0)
        {
            WpfMessageBox.Show(
                "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                "خطأ في الجلسة",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var name = CustomerNameTextBox.Text?.Trim() ?? string.Empty;
        System.Windows.Controls.Control? firstInvalid = null;

        if (!ValidationHelper.ValidateRequiredField(CustomerNameTextBox, "اسم المشترك"))
        {
            firstInvalid ??= CustomerNameTextBox;
        }

        var rawSub = SubscriberNumberTextBox.Text?.Trim() ?? string.Empty;
        bool isUnchangedLegacy = _editingCustomerId.HasValue &&
                                 SubscriberNumberInputHelper.IsUnchangedLegacyValue(SubscriberNumberTextBox, _editingOriginalSubscriberNumber);

        string subToSave = string.Empty;
        if (isUnchangedLegacy)
        {
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            subToSave = _editingOriginalSubscriberNumber!;
        }
        else if (string.IsNullOrWhiteSpace(rawSub))
        {
            ValidationHelper.ValidateRequiredField(SubscriberNumberTextBox, "رقم المشترك");
            firstInvalid ??= SubscriberNumberTextBox;
        }
        else if (SubscriberNumberFormatter.TryFormat(rawSub, out var canonical))
        {
            ValidationHelper.ClearValidationError(SubscriberNumberTextBox);
            subToSave = canonical;
        }
        else
        {
            ValidationHelper.ValidateSubscriberNumber(SubscriberNumberTextBox, isRequired: true);
            firstInvalid ??= SubscriberNumberTextBox;
        }

        if (!ValidationHelper.ValidatePhoneNumber(PhoneTextBox, isRequired: false))
        {
            firstInvalid ??= PhoneTextBox;
        }

        if (firstInvalid != null)
        {
            ValidationHelper.FocusFirstInvalidControl(firstInvalid);
            return;
        }

        _isSaving = true;
        UpdateActionButtonsState();
        try
        {
            using (BusyScope.Enter(SaveCustomerButton, RefreshButton, OpenProfileButton, DeleteCustomerButton))
            {
                if (_editingCustomerId.HasValue)
                {
                    await _caseService.UpdateCustomerAsync(new Customer
                    {
                        Id = _editingCustomerId.Value,
                        CustomerName = name,
                        SubscriberNumber = subToSave,
                        Phone = PhoneTextBox.Text?.Trim(),
                        Address = AddressTextBox.Text?.Trim(),
                        Notes = NotesTextBox.Text?.Trim()
                    }, currentUserId.Value);
                }
                else
                {
                    await _caseService.CreateCustomerAsync(new Customer
                    {
                        CustomerName = name,
                        SubscriberNumber = subToSave,
                        Phone = PhoneTextBox.Text?.Trim(),
                        Address = AddressTextBox.Text?.Trim(),
                        Notes = NotesTextBox.Text?.Trim()
                    }, currentUserId.Value);
                }
            }

            HasChanges = true;
            ResetFormToAddMode();
            await LoadCustomersAsync();

            WpfMessageBox.Show(
                "تم حفظ بيانات المشترك بنجاح.",
                "تم الحفظ",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر حفظ بيانات المشترك:\n{ex.Message}",
                "خطأ في الحفظ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isSaving = false;
            UpdateActionButtonsState();
        }
    }

    private async void DeleteCustomerButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsCurrentUserAdmin())
        {
            WpfMessageBox.Show(
                CurrentUserSession.AdminOnlyErrorMessage,
                "صلاحيات غير كافية",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (_isSaving || _isLoading)
        {
            return;
        }

        if (CustomersDataGrid.SelectedItem is not CustomerListItem selected)
        {
            return;
        }

        _isSaving = true;
        UpdateActionButtonsState();
        try
        {
            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد حذف ملف المشترك",
                $"هل أنت متأكد من حذف ملف المشترك «{selected.CustomerName}» ({SubscriberNumberFormatter.FormatForDisplay(selected.SubscriberNumber)}) من سجل المشتركين؟\n\nلن يتم حذف أي شكوى مرتبطة به (عدد الشكاوى: {selected.TotalCasesCount})، وستبقى جميع الشكاوى محفوظة كما هي.",
                confirmButtonText: "نعم، حذف المشترك",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Danger,
                isDestructive: true);

            if (!confirmed)
            {
                return;
            }

            var currentUserId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;
            using (BusyScope.Enter(DeleteCustomerButton, SaveCustomerButton, RefreshButton))
            {
                await _caseService.DeleteCustomerAsync(selected.Id, currentUserId);
            }

            HasChanges = true;
            ResetFormToAddMode();
            await LoadCustomersAsync();
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر حذف المشترك:\n{ex.Message}",
                "خطأ في الحذف",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isSaving = false;
            UpdateActionButtonsState();
        }
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplySearchFilter();
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchTextBox.Text = string.Empty;
        ApplySearchFilter();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadCustomersAsync();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

}
