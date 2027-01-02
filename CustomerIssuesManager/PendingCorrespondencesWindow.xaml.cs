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
using System.Windows.Input;
using System.Windows.Media;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class PendingCorrespondencesWindow : Window
{
    private enum OverdueFilterMode
    {
        All,
        Overdue7Days,
        Overdue14Days,
        OverdueExpectedReply
    }

    private readonly ICaseService _caseService;
    private readonly ICorrespondenceService _correspondenceService;
    private readonly IEmployeeService _employeeService;
    private readonly IServiceProvider _serviceProvider;
    private List<PendingCorrespondenceItem> _allPendingItems = new();
    private OverdueFilterMode _overdueFilter = OverdueFilterMode.All;
    private bool _isLoading;
    private bool _isRecordingReply;

    public PendingCorrespondenceItem? SelectedCorrespondenceToOpen { get; private set; }
    public bool HasChanges { get; private set; }

    public PendingCorrespondencesWindow(
        ICaseService caseService,
        ICorrespondenceService correspondenceService,
        IEmployeeService employeeService,
        IServiceProvider serviceProvider)
        : this(caseService, correspondenceService, employeeService, serviceProvider, testResources: null)
    {
    }

    internal PendingCorrespondencesWindow(
        ICaseService caseService,
        ICorrespondenceService correspondenceService,
        IEmployeeService employeeService,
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

        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _correspondenceService = correspondenceService ?? throw new ArgumentNullException(nameof(correspondenceService));
        _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += PendingCorrespondencesWindow_Loaded;
    }

    private async void PendingCorrespondencesWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        await LoadPendingCorrespondencesAsync();
    }

    public void StartWithOverdueExpectedReplyFilter()
    {
        _overdueFilter = OverdueFilterMode.OverdueExpectedReply;
    }

    public async Task ReloadAfterDatabaseRestoreAsync()
    {
        await LoadPendingCorrespondencesAsync();
    }

    private async Task LoadPendingCorrespondencesAsync()
    {
        if (_isLoading)
        {
            return;
        }

        _isLoading = true;
        try
        {
            using (BusyScope.Enter(RefreshButton, OpenCaseButton, RecordReplyButton))
            {
                var items = await _correspondenceService.GetPendingReplyCorrespondencesAsync();
                _allPendingItems = items ?? new List<PendingCorrespondenceItem>();
                UpdateChipCountsAndHeader();
                ApplyFilter();
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر تحميل المراسلات بانتظار الرد:\n{ex.Message}",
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

    private void UpdateChipCountsAndHeader()
    {
        int totalCount = _allPendingItems.Count;
        int overdue7Count = _allPendingItems.Count(x => x.WaitingDays >= 7);
        int overdue14Count = _allPendingItems.Count(x => x.WaitingDays >= 14);
        int overdueExpectedCount = _allPendingItems.Count(x => x.IsOverdueExpectedReply);

        FilterAllButton.Content = $"الكل ({totalCount})";
        FilterOverdue7Button.Content = $"متأخرة 7+ أيام ({overdue7Count})";
        FilterOverdue14Button.Content = $"حرجة 14+ يوم ({overdue14Count})";
        FilterOverdueExpectedButton.Content = $"تجاوزت الموعد المتوقع ({overdueExpectedCount})";

        HeaderSummaryTextBlock.Text = totalCount == 0
            ? "لا توجد مراسلات بانتظار الرد حالياً"
            : $"إجمالي بانتظار الرد: {totalCount} | تجاوزت الموعد المتوقع: {overdueExpectedCount} | متأخرة 7+ أيام: {overdue7Count} | حرجة 14+ يوم: {overdue14Count}";

        UpdateFilterChipStyles();
    }

    private void UpdateFilterChipStyles()
    {
        if (TryFindResource("PendingFilterChipStyle") is not Style normalStyle ||
            TryFindResource("PendingFilterChipActiveStyle") is not Style activeStyle)
        {
            return;
        }

        FilterAllButton.Style = _overdueFilter == OverdueFilterMode.All ? activeStyle : normalStyle;
        FilterOverdue7Button.Style = _overdueFilter == OverdueFilterMode.Overdue7Days ? activeStyle : normalStyle;
        FilterOverdue14Button.Style = _overdueFilter == OverdueFilterMode.Overdue14Days ? activeStyle : normalStyle;
        FilterOverdueExpectedButton.Style = _overdueFilter == OverdueFilterMode.OverdueExpectedReply ? activeStyle : normalStyle;
    }

    private void ApplyFilter()
    {
        var searchText = SearchTextBox?.Text?.Trim() ?? string.Empty;
        var normalizedQuery = ArabicTextNormalizer.Normalize(searchText);
        bool hasSearch = !string.IsNullOrEmpty(normalizedQuery);

        var filtered = _allPendingItems.Where(item =>
        {
            if (_overdueFilter == OverdueFilterMode.Overdue7Days && item.WaitingDays < 7)
            {
                return false;
            }

            if (_overdueFilter == OverdueFilterMode.Overdue14Days && item.WaitingDays < 14)
            {
                return false;
            }

            if (_overdueFilter == OverdueFilterMode.OverdueExpectedReply && !item.IsOverdueExpectedReply)
            {
                return false;
            }

            if (!hasSearch)
            {
                return true;
            }

            return CaseNumberHelper.MatchesSearch(item.CaseNumber, searchText) ||
                   SubscriberNumberFormatter.MatchesSearch(item.SubscriberNumber, searchText) ||
                   ArabicTextNormalizer.ContainsPreNormalized(item.CustomerName, normalizedQuery) ||
                   ArabicTextNormalizer.ContainsPreNormalized(item.YearlySequenceNumber, normalizedQuery) ||
                   ArabicTextNormalizer.ContainsPreNormalized(item.ManualReferenceNumber, normalizedQuery) ||
                   ArabicTextNormalizer.ContainsPreNormalized(item.Sender, normalizedQuery) ||
                   ArabicTextNormalizer.ContainsPreNormalized(item.Receiver, normalizedQuery) ||
                   ArabicTextNormalizer.ContainsPreNormalized(item.Subject, normalizedQuery) ||
                   ArabicTextNormalizer.ContainsPreNormalized(item.CaseStatus, normalizedQuery) ||
                   ArabicTextNormalizer.ContainsPreNormalized(item.CasePriority, normalizedQuery);
        }).ToList();

        PendingDataGrid.ItemsSource = filtered;
        ResultsCountTextBlock.Text = $"المعروض: {filtered.Count} من {_allPendingItems.Count}";
        ClearSearchButton.IsEnabled = hasSearch || _overdueFilter != OverdueFilterMode.All;

        UpdateEmptyState(filtered.Count);
        UpdateActionButtonsState();
    }

    private void UpdateEmptyState(int displayedCount)
    {
        if (displayedCount > 0)
        {
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        if (_allPendingItems.Count == 0)
        {
            if (TryFindResource("IconToggleActivateGeometry") is System.Windows.Media.Geometry okGeom)
            {
                EmptyStateIconPath.Data = okGeom;
            }
            if (TryFindResource("SuccessBrush") is System.Windows.Media.Brush okBrush)
            {
                EmptyStateIconPath.Fill = okBrush;
            }
            EmptyStateTitleTextBlock.Text = "لا توجد مراسلات بانتظار الرد حالياً";
            EmptyStateHintTextBlock.Text = "جميع المراسلات المسجلة تم الرد عليها.";
        }
        else
        {
            if (TryFindResource("IconSearchGeometry") is System.Windows.Media.Geometry searchGeom)
            {
                EmptyStateIconPath.Data = searchGeom;
            }
            if (TryFindResource("TextMutedBrush") is System.Windows.Media.Brush mutedBrush)
            {
                EmptyStateIconPath.Fill = mutedBrush;
            }
            EmptyStateTitleTextBlock.Text = "لا توجد مراسلات مطابقة لبحثك";
            EmptyStateHintTextBlock.Text = "جرّب تعديل كلمات البحث أو مسح الفلتر.";
        }

        EmptyStatePanel.Visibility = Visibility.Visible;
    }

    private void UpdateActionButtonsState()
    {
        var selected = PendingDataGrid?.SelectedItem as PendingCorrespondenceItem;
        bool hasSelection = selected != null;
        bool canAct = hasSelection && !_isLoading && !_isRecordingReply;
        if (OpenCaseButton != null)
        {
            OpenCaseButton.IsEnabled = canAct;
        }
        if (RecordReplyButton != null)
        {
            RecordReplyButton.IsEnabled = canAct;
        }
        if (OpenPaperOriginalButton != null)
        {
            bool hasPaper = canAct && selected!.HasAttachments &&
                            _serviceProvider.GetService<IFileManagerService>() != null;
            OpenPaperOriginalButton.IsEnabled = hasPaper;
            OpenPaperOriginalButton.ToolTip = hasPaper
                ? $"فتح الأصل الورقي المرتبط بهذه المراسلة ({selected!.AttachmentsCount})"
                : "اختر مراسلة تحتوي على أصل ورقي مرتبط لفتحه";
        }
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter();
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        _overdueFilter = OverdueFilterMode.All;
        SearchTextBox.Text = string.Empty;
        UpdateFilterChipStyles();
        ApplyFilter();
    }

    private void FilterAllButton_Click(object sender, RoutedEventArgs e)
    {
        _overdueFilter = OverdueFilterMode.All;
        UpdateFilterChipStyles();
        ApplyFilter();
    }

    private void FilterOverdue7Button_Click(object sender, RoutedEventArgs e)
    {
        _overdueFilter = _overdueFilter == OverdueFilterMode.Overdue7Days
            ? OverdueFilterMode.All
            : OverdueFilterMode.Overdue7Days;
        UpdateFilterChipStyles();
        ApplyFilter();
    }

    private void FilterOverdue14Button_Click(object sender, RoutedEventArgs e)
    {
        _overdueFilter = _overdueFilter == OverdueFilterMode.Overdue14Days
            ? OverdueFilterMode.All
            : OverdueFilterMode.Overdue14Days;
        UpdateFilterChipStyles();
        ApplyFilter();
    }

    private void FilterOverdueExpectedButton_Click(object sender, RoutedEventArgs e)
    {
        _overdueFilter = _overdueFilter == OverdueFilterMode.OverdueExpectedReply
            ? OverdueFilterMode.All
            : OverdueFilterMode.OverdueExpectedReply;
        UpdateFilterChipStyles();
        ApplyFilter();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadPendingCorrespondencesAsync();
    }

    private void PendingDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtonsState();
    }

    private void PendingDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WpfVisualTreeHelper.FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        OpenSelectedCase();
    }

    private void OpenCaseButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSelectedCase();
    }

    private void OpenSelectedCase()
    {
        if (_isLoading || _isRecordingReply)
        {
            return;
        }

        if (PendingDataGrid.SelectedItem is not PendingCorrespondenceItem selected)
        {
            return;
        }

        SelectedCorrespondenceToOpen = selected;
        DialogResult = true;
        Close();
    }

    private async void RecordReplyButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _isRecordingReply)
        {
            return;
        }

        if (PendingDataGrid.SelectedItem is not PendingCorrespondenceItem selected)
        {
            return;
        }

        var currentUserSession = _serviceProvider.GetService<ICurrentUserSession>();
        int? currentUserId = currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;
        if (!currentUserId.HasValue || currentUserId.Value <= 0)
        {
            WpfMessageBox.Show(
                "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                "خطأ في الجلسة",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _isRecordingReply = true;
        UpdateActionButtonsState();
        try
        {
            Case? fullCase;
            using (BusyScope.Enter(RefreshButton, OpenCaseButton, RecordReplyButton))
            {
                fullCase = await _caseService.GetCaseByIdAsync(selected.CaseId);
            }

            var targetCorrespondence = fullCase?.Correspondences?
                .FirstOrDefault(c => c.Id == selected.CorrespondenceId);

            if (targetCorrespondence == null)
            {
                WpfMessageBox.Show(
                    "هذه المراسلة غير موجودة حالياً في قاعدة البيانات، وقد تكون قد حُذفت.",
                    "المراسلة غير موجودة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                await LoadPendingCorrespondencesAsync();
                return;
            }

            var fileManagerService = _serviceProvider.GetService<IFileManagerService>();
            var dialog = new CorrespondenceDialog(_correspondenceService, _employeeService);
            dialog.ConfigureAttachmentSupport(
                selected.CaseId,
                _caseService,
                fileManagerService,
                currentUserId.Value,
                fullCase?.Attachments?.ToList());
            dialog.LoadForEdit(targetCorrespondence);
            dialog.Owner = this;

            if (dialog.ShowDialog() == true)
            {
                var updatedPayload = new Correspondence
                {
                    Id = targetCorrespondence.Id,
                    CaseId = targetCorrespondence.CaseId,
                    ManualReferenceNumber = dialog.ManualReferenceNumber,
                    Sender = dialog.Sender,
                    Receiver = dialog.Receiver,
                    Subject = dialog.Subject,
                    MessageContent = dialog.MessageContent,
                    DateReceived = dialog.DateReceived,
                    ResponseContent = dialog.ResponseContent,
                    ResponseDate = dialog.ResponseDate,
                    RequiresReply = dialog.RequiresReply,
                    ExpectedReplyDate = dialog.ExpectedReplyDate
                };

                CorrespondenceAttachmentSyncResult? syncResult = null;
                using (BusyScope.Enter(RefreshButton, OpenCaseButton, RecordReplyButton, OpenPaperOriginalButton))
                {
                    await _correspondenceService.UpdateCorrespondenceAsync(
                        updatedPayload,
                        currentUserId.Value,
                        dialog.SelectedAuthorEmployeeId);

                    if (dialog.HasPendingAttachmentChanges && fileManagerService != null)
                    {
                        syncResult = await CorrespondenceAttachmentSyncHelper.ApplyPendingChangesAsync(
                            selected.CaseId,
                            targetCorrespondence.Id,
                            currentUserId.Value,
                            dialog.PendingUnlinkAttachmentIds,
                            dialog.PendingLinkAttachmentIds,
                            dialog.PendingNewAttachments,
                            _caseService,
                            fileManagerService,
                            _serviceProvider.GetService<TimeProvider>());
                    }
                }

                HasChanges = true;
                await LoadPendingCorrespondencesAsync();

                if (syncResult?.HasFailures == true)
                {
                    WpfMessageBox.Show(
                        $"{syncResult.BuildArabicSummaryMessage()}\n\nتعذر تنفيذ بعض عمليات الأصل الورقي:\n{syncResult.BuildFailureDetailsMessage()}",
                        "حفظ جزئي للأصل الورقي",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر حفظ الرد على المراسلة:\n{ex.Message}",
                "خطأ في الحفظ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isRecordingReply = false;
            UpdateActionButtonsState();
        }
    }

    private async void OpenPaperOriginalButton_Click(object sender, RoutedEventArgs e)
    {
        if (PendingDataGrid.SelectedItem is PendingCorrespondenceItem selected && selected.HasAttachments)
        {
            await OpenPaperOriginalForPendingItemAsync(selected);
        }
    }

    private async void RowOpenPaperOriginalButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: PendingCorrespondenceItem item } && item.HasAttachments)
        {
            PendingDataGrid.SelectedItem = item;
            await OpenPaperOriginalForPendingItemAsync(item);
        }
    }

    private async Task OpenPaperOriginalForPendingItemAsync(PendingCorrespondenceItem item)
    {
        if (_isLoading || _isRecordingReply)
        {
            return;
        }

        var fileManagerService = _serviceProvider.GetService<IFileManagerService>();
        if (fileManagerService == null)
        {
            WpfMessageBox.Show(
                "خدمة فتح الملفات غير متاحة حالياً.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            var attachments = await _correspondenceService.GetCorrespondenceAttachmentsAsync(item.CorrespondenceId);
            if (attachments.Count == 0)
            {
                WpfMessageBox.Show(
                    "لا يوجد أصل ورقي مرتبط بهذه المراسلة حالياً.",
                    "لا توجد مرفقات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                await LoadPendingCorrespondencesAsync();
                return;
            }

            CorrespondenceAttachmentSyncHelper.OpenPaperOriginals(
                PendingDataGrid,
                attachments,
                fileManagerService,
                () => RecordReplyButton_Click(this, new RoutedEventArgs()));
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح الأصل الورقي للمراسلة:\n{ex.Message}",
                "خطأ في فتح الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

}
