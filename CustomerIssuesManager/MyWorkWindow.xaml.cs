using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class MyWorkWindow : Window
{
    private readonly IMyWorkQueueService _myWorkQueueService;
    private readonly ICurrentUserSession _currentUserSession;
    private MyWorkScope _currentScope = MyWorkScope.AssignedToMe;
    private bool _hasExplicitScopeSelection;
    private bool _isLoading;

    public int? SelectedCaseIdToOpen { get; private set; }
    public int? SelectedCorrespondenceIdToOpen { get; private set; }

    public MyWorkWindow(
        IMyWorkQueueService myWorkQueueService,
        ICurrentUserSession currentUserSession)
    {
        InitializeComponent();
        _myWorkQueueService = myWorkQueueService ?? throw new ArgumentNullException(nameof(myWorkQueueService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += MyWorkWindow_Loaded;
        PreviewKeyDown += MyWorkWindow_PreviewKeyDown;
    }

    public void StartOnOverdueSlaTab()
    {
        if (MyWorkTabControl != null)
        {
            MyWorkTabControl.SelectedIndex = 0;
        }
    }

    public async Task ReloadAfterDatabaseRestoreAsync()
    {
        await Dispatcher.InvokeAsync(async () =>
        {
            if (!IsLoaded)
            {
                return;
            }

            await LoadQueueAsync(allowAutoFallbackToAll: !_hasExplicitScopeSelection);
        }).Task.Unwrap();
    }

    internal void PrepareForDatabaseRestoreClose()
    {
        Close();
    }

    private async void MyWorkWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        await LoadQueueAsync(allowAutoFallbackToAll: !_hasExplicitScopeSelection);
    }

    private void MyWorkWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private async Task LoadQueueAsync(bool allowAutoFallbackToAll = false)
    {
        if (_isLoading)
        {
            return;
        }

        _isLoading = true;
        UpdateActionButtonState();
        try
        {
            using (BusyScope.Enter(RefreshButton, ScopeAssignedToMeButton, ScopeAllActiveButton, OpenCaseButton))
            {
                var summary = await _myWorkQueueService.GetMyWorkQueueAsync(_currentScope);

                // Sensible default: if user starts on "AssignedToMe" and has 0 assigned items,
                // automatically inspect "AllActive" so the window immediately surfaces active work if any exists.
                if (allowAutoFallbackToAll &&
                    _currentScope == MyWorkScope.AssignedToMe &&
                    summary.TotalCount == 0)
                {
                    var allSummary = await _myWorkQueueService.GetMyWorkQueueAsync(MyWorkScope.AllActive);
                    if (allSummary.TotalCount > 0)
                    {
                        _currentScope = MyWorkScope.AllActive;
                        summary = allSummary;
                    }
                }

                BindSummary(summary);
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر تحميل قائمة «المطلوب مني»:\n{ex.Message}",
                "خطأ في التحميل",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isLoading = false;
            UpdateActionButtonState();
        }
    }

    private void BindSummary(MyWorkQueueSummary summary)
    {
        OverdueSlaKpiTextBlock.Text = summary.OverdueSlaCount.ToString();
        UrgentDueSoonKpiTextBlock.Text = summary.UrgentAndDueSoonCount.ToString();
        DueCorrespondencesKpiTextBlock.Text = summary.DueAndOverdueCorrespondencesCount.ToString();
        TotalWorkKpiTextBlock.Text = summary.TotalCount.ToString();

        OverdueSlaTabItem.Header = $"متأخرة عن SLA ({summary.OverdueSlaCount})";
        UrgentDueSoonTabItem.Header = $"عاجلة وقريبة الانتهاء ({summary.UrgentAndDueSoonCount})";
        DueCorrespondencesTabItem.Header = $"مراسلات مستحقة ومتأخرة ({summary.DueAndOverdueCorrespondencesCount})";

        OverdueSlaDataGrid.ItemsSource = summary.OverdueSlaCases;
        OverdueSlaEmptyState.Visibility = summary.OverdueSlaCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        UrgentDueSoonDataGrid.ItemsSource = summary.UrgentAndDueSoonCases;
        UrgentDueSoonEmptyState.Visibility = summary.UrgentAndDueSoonCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        DueCorrespondencesDataGrid.ItemsSource = summary.DueAndOverdueCorrespondences;
        DueCorrespondencesEmptyState.Visibility = summary.DueAndOverdueCorrespondencesCount == 0 ? Visibility.Visible : Visibility.Collapsed;

        var userName = _currentUserSession.CurrentUser?.Name ?? App.CurrentUser?.Name;
        ScopeInfoTextBlock.Text = _currentScope == MyWorkScope.AssignedToMe
            ? (string.IsNullOrWhiteSpace(userName)
                ? "عرض المهام المُسندة للمستخدم الحالي فقط"
                : $"عرض المهام المُسندة إلى: {userName}")
            : "عرض جميع المهام النشطة على مستوى النظام";

        UpdateScopeChipStyles();
        UpdateActionButtonState();
    }

    private void UpdateScopeChipStyles()
    {
        if (TryFindResource("ScopeChipButtonStyle") is not Style normalStyle ||
            TryFindResource("ScopeChipActiveButtonStyle") is not Style activeStyle)
        {
            return;
        }

        ScopeAssignedToMeButton.Style = _currentScope == MyWorkScope.AssignedToMe ? activeStyle : normalStyle;
        ScopeAllActiveButton.Style = _currentScope == MyWorkScope.AllActive ? activeStyle : normalStyle;
    }

    private (int? CaseId, int? CorrespondenceId) GetSelectedTarget()
    {
        if (MyWorkTabControl == null)
        {
            return (null, null);
        }

        return MyWorkTabControl.SelectedIndex switch
        {
            0 when OverdueSlaDataGrid?.SelectedItem is MyWorkCaseItem overdue => (overdue.CaseId, null),
            1 when UrgentDueSoonDataGrid?.SelectedItem is MyWorkCaseItem urgent => (urgent.CaseId, null),
            2 when DueCorrespondencesDataGrid?.SelectedItem is MyWorkCorrespondenceItem corr => (corr.CaseId, corr.CorrespondenceId),
            _ => (null, null)
        };
    }

    private void UpdateActionButtonState()
    {
        if (OpenCaseButton == null)
        {
            return;
        }

        var (caseId, _) = GetSelectedTarget();
        bool canOpen = caseId.HasValue && caseId.Value > 0 && !_isLoading;
        OpenCaseButton.IsEnabled = canOpen;
        OpenCaseButton.ToolTip = canOpen
            ? "فتح الشكوى المحددة للعمل عليها"
            : "اختر صفاً من القائمة لفتح الشكوى مباشرة";
    }

    private async void ScopeAssignedToMeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentScope == MyWorkScope.AssignedToMe && _hasExplicitScopeSelection)
        {
            return;
        }

        _hasExplicitScopeSelection = true;
        _currentScope = MyWorkScope.AssignedToMe;
        UpdateScopeChipStyles();
        await LoadQueueAsync(allowAutoFallbackToAll: false);
    }

    private async void ScopeAllActiveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentScope == MyWorkScope.AllActive && _hasExplicitScopeSelection)
        {
            return;
        }

        _hasExplicitScopeSelection = true;
        _currentScope = MyWorkScope.AllActive;
        UpdateScopeChipStyles();
        await LoadQueueAsync(allowAutoFallbackToAll: false);
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadQueueAsync(allowAutoFallbackToAll: false);
    }

    private void MyWorkTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource == MyWorkTabControl)
        {
            UpdateActionButtonState();
        }
    }

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtonState();
    }

    private void Grid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        OpenSelectedItem();
    }

    private void OpenCaseButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSelectedItem();
    }

    private void OpenSelectedItem()
    {
        if (_isLoading)
        {
            return;
        }

        var (caseId, correspondenceId) = GetSelectedTarget();
        if (!caseId.HasValue || caseId.Value <= 0)
        {
            return;
        }

        SelectedCaseIdToOpen = caseId.Value;
        SelectedCorrespondenceIdToOpen = correspondenceId;
        DialogResult = true;
        Close();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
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
