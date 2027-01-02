using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class SubscriberProfileWindow : Window
{
    private readonly ICaseService _caseService;
    private readonly IEmployeeService _employeeService;
    private readonly IFileManagerService _fileManagerService;
    private readonly ISettingsService? _settingsService;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly ICaseTechnicalDetailsService? _technicalDetailsService;

    private int? _customerId;
    private string? _subscriberNumber;
    private SubscriberProfileSummary? _profile;
    private bool _isLoading;
    private bool _isOpeningCase;

    public bool HasChanges { get; private set; }

    public SubscriberProfileWindow(
        ICaseService caseService,
        IEmployeeService employeeService,
        IFileManagerService fileManagerService,
        ISettingsService? settingsService = null,
        ICurrentUserSession? currentUserSession = null,
        ICaseTechnicalDetailsService? technicalDetailsService = null)
        : this(
            caseService,
            employeeService,
            fileManagerService,
            preloadedResources: null,
            settingsService: settingsService,
            currentUserSession: currentUserSession,
            technicalDetailsService: technicalDetailsService)
    {
    }

    internal SubscriberProfileWindow(
        ICaseService caseService,
        IEmployeeService employeeService,
        IFileManagerService fileManagerService,
        ResourceDictionary? preloadedResources,
        ISettingsService? settingsService = null,
        ICurrentUserSession? currentUserSession = null,
        ICaseTechnicalDetailsService? technicalDetailsService = null)
    {
        if (preloadedResources != null)
        {
            Resources.MergedDictionaries.Add(preloadedResources);
        }

        using (StaTestResourceContext.Push(preloadedResources))
        {
            InitializeComponent();
        }

        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        var appServices = System.Windows.Application.Current is App currentApp ? currentApp.Services : null;
        _settingsService = settingsService ?? appServices?.GetService<ISettingsService>();
        _currentUserSession = currentUserSession ?? appServices?.GetService<ICurrentUserSession>();
        _technicalDetailsService = technicalDetailsService ?? appServices?.GetService<ICaseTechnicalDetailsService>();

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += SubscriberProfileWindow_Loaded;
    }

    public void InitializeForSubscriberNumber(string subscriberNumber)
    {
        _customerId = null;
        _subscriberNumber = subscriberNumber?.Trim();
    }

    public void InitializeForCustomerId(int customerId, string? fallbackSubscriberNumber = null)
    {
        _customerId = customerId;
        _subscriberNumber = fallbackSubscriberNumber?.Trim();
    }

    private async void SubscriberProfileWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        await LoadProfileAsync();
    }

    public async Task ReloadAfterDatabaseRestoreAsync()
    {
        await LoadProfileAsync();
    }

    internal Task LoadProfileInternalAsync() => LoadProfileAsync();

    private async Task LoadProfileAsync()
    {
        if (_isLoading)
        {
            return;
        }

        _isLoading = true;
        try
        {
            using (BusyScope.Enter(RefreshButton, EditCustomerInfoButton, NewCaseForSubscriberButton, OpenSelectedCaseButton))
            {
                SubscriberProfileSummary? profile = null;
                if (_customerId.HasValue && _customerId.Value > 0)
                {
                    profile = await _caseService.GetSubscriberProfileByCustomerIdAsync(_customerId.Value);
                }

                if (profile == null && !string.IsNullOrWhiteSpace(_subscriberNumber))
                {
                    profile = await _caseService.GetSubscriberProfileAsync(_subscriberNumber);
                }

                _profile = profile;
                if (profile?.CustomerRecord != null)
                {
                    _customerId = profile.CustomerRecord.Id;
                }

                if (profile != null && !string.IsNullOrWhiteSpace(profile.DisplaySubscriberNumber))
                {
                    _subscriberNumber = profile.DisplaySubscriberNumber;
                }

                List<SubscriberTransferHistoryItemDto> transferHistory = new();
                var effectiveSub = profile?.DisplaySubscriberNumber ?? _subscriberNumber;
                if (_technicalDetailsService != null && !string.IsNullOrWhiteSpace(effectiveSub))
                {
                    transferHistory = await _technicalDetailsService.GetTransferHistoryBySubscriberNumberAsync(effectiveSub);
                }

                BindProfileToUi(profile);
                BindTransferHistoryToUi(transferHistory);
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر تحميل ملف المشترك:\n{ex.Message}",
                "خطأ في التحميل",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isLoading = false;
            UpdateSelectionState();
        }
    }

    private void BindProfileToUi(SubscriberProfileSummary? profile)
    {
        if (profile == null)
        {
            CustomerNameTitleTextBlock.Text = "👤 ملف مشترك غير مسجّل";
            SubscriberNumberHeaderTextBlock.Text = SubscriberNumberFormatter.FormatForDisplay(_subscriberNumber);
            SubscriberFormatBadgeText.Text = "غير مسجّل";
            EditCustomerNameTextBox.Text = string.Empty;
            EditPhoneTextBox.Text = string.Empty;
            EditAddressTextBox.Text = string.Empty;
            EditNotesTextBox.Text = string.Empty;
            KnownNamesSummaryTextBlock.Text = "لا توجد شكاوى أو بيانات مسجلة لهذا الرقم حالياً.";
            TotalCasesValueText.Text = "0";
            OpenCasesValueText.Text = "0";
            ClosedSolvedValueText.Text = "0";
            OverdueCasesValueText.Text = "0";
            CorrespondencesValueText.Text = "0";
            AttachmentsValueText.Text = "0";
            DateRangeSummaryTextBlock.Text = string.Empty;
            CasesTimelineDataGrid.ItemsSource = null;
            EmptyStatePanel.Visibility = Visibility.Visible;
            return;
        }

        CustomerNameTitleTextBlock.Text = $"👤 {profile.PrimaryCustomerName}";
        SubscriberNumberHeaderTextBlock.Text = string.IsNullOrWhiteSpace(profile.DisplaySubscriberNumber)
            ? "—"
            : profile.DisplaySubscriberNumber;

        SubscriberFormatBadgeText.Text = profile.IsCanonicalSubscriberNumber
            ? "رقم قياسي (14 رقم)"
            : "رقم قديم (Legacy)";
        if (TryFindResource(profile.IsCanonicalSubscriberNumber ? "PrimaryBrush" : "WarningBrush") is System.Windows.Media.Brush badgeBrush)
        {
            SubscriberFormatBadge.Background = badgeBrush;
        }

        EditCustomerNameTextBox.Text = profile.PrimaryCustomerName;
        EditPhoneTextBox.Text = profile.Phone ?? string.Empty;
        EditAddressTextBox.Text = profile.Address ?? string.Empty;
        EditNotesTextBox.Text = profile.Notes ?? string.Empty;

        EditCustomerInfoButton.Content = profile.CustomerRecord != null
            ? "💾 حفظ تعديلات المشترك"
            : "💾 تسجيل في سجل المشتركين";

        if (profile.KnownCustomerNames.Count > 1)
        {
            KnownNamesSummaryTextBlock.Text =
                $"الأسماء المسجلة في شكاوى هذا الرقم: {string.Join(" • ", profile.KnownCustomerNames)}";
        }
        else
        {
            KnownNamesSummaryTextBlock.Text = profile.CustomerRecord != null
                ? "المشترك مسجّل في سجل المشتركين المستقل."
                : "هذا المشترك مستنتج من شكاوى سابقة؛ يمكنك الضغط على «تسجيل في سجل المشتركين» لحفظ بياناته وملاحظاته.";
        }

        TotalCasesValueText.Text = profile.TotalCases.ToString(CultureInfo.InvariantCulture);
        OpenCasesValueText.Text = $"{profile.OpenCases} ({profile.NewCases} جديدة / {profile.InProgressCases} قيد التنفيذ)";
        ClosedSolvedValueText.Text = $"{profile.SolvedCases + profile.ClosedCases} ({profile.SolvedCases} محلولة / {profile.ClosedCases} مغلقة)";
        OverdueCasesValueText.Text = profile.OverdueCases.ToString(CultureInfo.InvariantCulture);
        CorrespondencesValueText.Text = profile.PendingReplyCorrespondences > 0
            ? $"{profile.TotalCorrespondences} (بانتظار رد: {profile.PendingReplyCorrespondences})"
            : profile.TotalCorrespondences.ToString(CultureInfo.InvariantCulture);
        AttachmentsValueText.Text = profile.TotalAttachments.ToString(CultureInfo.InvariantCulture);

        if (profile.FirstCaseDate.HasValue && profile.LastCaseDate.HasValue)
        {
            var firstStr = DateDisplayFormatter.FormatDate(profile.FirstCaseDate.Value, "—");
            var lastStr = DateDisplayFormatter.FormatDate(profile.LastCaseDate.Value, "—");
            DateRangeSummaryTextBlock.Text = $"من {firstStr} إلى {lastStr}";
        }
        else
        {
            DateRangeSummaryTextBlock.Text = string.Empty;
        }

        CasesTimelineDataGrid.ItemsSource = profile.Cases;
        EmptyStatePanel.Visibility = profile.Cases.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BindTransferHistoryToUi(IReadOnlyList<SubscriberTransferHistoryItemDto> transferHistory)
    {
        if (TransferHistorySectionBorder == null || TransferHistoryDataGrid == null)
        {
            return;
        }

        if (transferHistory.Count == 0)
        {
            TransferHistoryDataGrid.ItemsSource = null;
            TransferHistorySectionBorder.Visibility = Visibility.Collapsed;
            if (TransferHistoryCountTextBlock != null)
            {
                TransferHistoryCountTextBlock.Text = string.Empty;
            }
            return;
        }

        TransferHistoryDataGrid.ItemsSource = transferHistory;
        if (TransferHistoryCountTextBlock != null)
        {
            TransferHistoryCountTextBlock.Text = $"({transferHistory.Count} عملية نقل — انقر مرتين لفتح الشكوى)";
        }
        TransferHistorySectionBorder.Visibility = Visibility.Visible;
        if (TransferHistoryExpander != null)
        {
            TransferHistoryExpander.IsExpanded = true;
        }
    }

    private void UpdateSelectionState()
    {
        bool hasCase = CasesTimelineDataGrid?.SelectedItem is SubscriberCaseTimelineItem;
        bool canAct = hasCase && !_isLoading && !_isOpeningCase;
        if (OpenSelectedCaseButton != null)
        {
            OpenSelectedCaseButton.IsEnabled = canAct;
            OpenSelectedCaseButton.ToolTip = hasCase
                ? "فتح تفاصيل الشكوى المحددة وتعديلها"
                : "اختر شكوى من الجدول لفتح تفاصيلها وتعديلها";
        }
    }

    private async void EditCustomerInfoButton_Click(object sender, RoutedEventArgs e)
    {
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

        var name = EditCustomerNameTextBox.Text?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(name))
        {
            WpfMessageBox.Show(
                "يرجى إدخال اسم المشترك قبل الحفظ.",
                "بيانات ناقصة",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            EditCustomerNameTextBox.Focus();
            return;
        }

        if (!ValidationHelper.ValidatePhoneNumber(EditPhoneTextBox, isRequired: false))
        {
            EditPhoneTextBox.Focus();
            return;
        }

        var subscriberNumber = _profile?.DisplaySubscriberNumber ?? _subscriberNumber ?? string.Empty;
        if (string.IsNullOrWhiteSpace(subscriberNumber))
        {
            WpfMessageBox.Show(
                "لا يوجد رقم مشترك مرتبط بهذه الشاشة.",
                "بيانات ناقصة",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            using (BusyScope.Enter(EditCustomerInfoButton, RefreshButton))
            {
                if (_profile?.CustomerRecord != null)
                {
                    var updated = new Customer
                    {
                        Id = _profile.CustomerRecord.Id,
                        CustomerName = name,
                        SubscriberNumber = _profile.CustomerRecord.SubscriberNumber,
                        Phone = EditPhoneTextBox.Text?.Trim(),
                        Address = EditAddressTextBox.Text?.Trim(),
                        Notes = EditNotesTextBox.Text?.Trim()
                    };
                    await _caseService.UpdateCustomerAsync(updated, currentUserId.Value);
                }
                else
                {
                    var created = new Customer
                    {
                        CustomerName = name,
                        SubscriberNumber = subscriberNumber,
                        Phone = EditPhoneTextBox.Text?.Trim(),
                        Address = EditAddressTextBox.Text?.Trim(),
                        Notes = EditNotesTextBox.Text?.Trim()
                    };
                    var saved = await _caseService.CreateCustomerAsync(created, currentUserId.Value);
                    _customerId = saved.Id;
                }
            }

            HasChanges = true;
            await LoadProfileAsync();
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
    }

    private async void NewCaseForSubscriberButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var detailWindow = new CaseDetailWindow(
                _caseService,
                _employeeService,
                _fileManagerService,
                null,
                _settingsService,
                currentUserSession: _currentUserSession,
                technicalDetailsService: _technicalDetailsService)
            {
                Owner = this
            };

            detailWindow.PrefillSubscriberDetails(
                customerName: EditCustomerNameTextBox.Text?.Trim(),
                subscriberNumber: _profile?.DisplaySubscriberNumber ?? _subscriberNumber,
                phone: EditPhoneTextBox.Text?.Trim(),
                address: EditAddressTextBox.Text?.Trim());

            var result = detailWindow.ShowDialog();
            if (result == true || detailWindow.CreatedCases.Count > 0)
            {
                HasChanges = true;
                await LoadProfileAsync();
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح نافذة إضافة شكوى جديدة:\n{ex.Message}",
                "خطأ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadProfileAsync();
    }

    private void CasesTimelineDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateSelectionState();
    }

    private async void CasesTimelineDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        await OpenSelectedCaseAsync();
    }

    private async void TransferHistoryDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        if (TransferHistoryDataGrid.SelectedItem is SubscriberTransferHistoryItemDto selected)
        {
            await OpenCaseByIdAsync(selected.CaseId);
        }
    }

    private async void OpenSelectedCaseButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenSelectedCaseAsync();
    }

    private async Task OpenSelectedCaseAsync()
    {
        if (CasesTimelineDataGrid.SelectedItem is not SubscriberCaseTimelineItem selected)
        {
            return;
        }

        await OpenCaseByIdAsync(selected.CaseId);
    }

    private async Task OpenCaseByIdAsync(int caseId)
    {
        if (_isLoading || _isOpeningCase || caseId <= 0)
        {
            return;
        }

        _isOpeningCase = true;
        UpdateSelectionState();
        try
        {
            Case? fullCase;
            using (BusyScope.Enter(OpenSelectedCaseButton, RefreshButton))
            {
                fullCase = await _caseService.GetCaseByIdAsync(caseId);
            }

            if (fullCase == null)
            {
                WpfMessageBox.Show(
                    "هذه الشكوى غير موجودة حالياً في قاعدة البيانات أو تم نقلها إلى سلة المحذوفات.",
                    "الشكوى غير موجودة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                await LoadProfileAsync();
                return;
            }

            var detailWindow = new CaseDetailWindow(
                _caseService,
                _employeeService,
                _fileManagerService,
                fullCase,
                _settingsService,
                currentUserSession: _currentUserSession,
                technicalDetailsService: _technicalDetailsService)
            {
                Owner = this
            };

            var saved = detailWindow.ShowDialog() == true;
            if (saved || detailWindow.HasChildChanges)
            {
                HasChanges = true;
                await LoadProfileAsync();
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء فتح تفاصيل الشكوى:\n{ex.Message}",
                "خطأ في فتح الشكوى",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isOpeningCase = false;
            UpdateSelectionState();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
    {
        var current = child;
        while (current != null)
        {
            if (current is T target)
            {
                return target;
            }

            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }
}
