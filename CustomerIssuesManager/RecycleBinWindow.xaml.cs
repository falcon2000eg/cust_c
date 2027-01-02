using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class RecycleBinWindow : Window
{
    private sealed class DeletedCaseRowView
    {
        public required DeletedCaseItem Source { get; init; }
        public int CaseId => Source.CaseId;
        public string CaseNumber => Source.CaseNumber;
        public string CustomerName => Source.CustomerName;
        public string TitleDisplay => string.IsNullOrWhiteSpace(Source.Title) ? "—" : Source.Title.Trim();
        public string SubscriberDisplay => SubscriberNumberFormatter.FormatForDisplay(Source.SubscriberNumber);
        public string CategoryName => Source.CategoryName;
        public string Status => Source.Status;
        public int AttachmentsCount => Source.AttachmentsCount;
        public int CorrespondencesCount => Source.CorrespondencesCount;
        public string DeletedByName => Source.DeletedByName;
        public string DeletedAtDisplay => DateDisplayFormatter.FormatDateTime(Source.DeletedAt, "—");
    }

    private sealed class DeletedCorrespondenceRowView
    {
        public required DeletedCorrespondenceItem Source { get; init; }
        public int CorrespondenceId => Source.CorrespondenceId;
        public int CaseId => Source.CaseId;
        public string YearlySequenceNumber => Source.YearlySequenceNumber;
        public string CaseNumber => Source.CaseNumber;
        public string CustomerName => Source.CustomerName;
        public string SubjectDisplay => string.IsNullOrWhiteSpace(Source.Subject) ? "—" : Source.Subject.Trim();
        public string SenderDisplay => string.IsNullOrWhiteSpace(Source.Sender) ? "—" : Source.Sender.Trim();
        public string SentDateDisplay => DateDisplayFormatter.FormatDate(Source.SentDate, "—");
        public bool IsParentCaseDeleted => Source.IsParentCaseDeleted;
        public string ParentCaseStatusDisplay => Source.IsParentCaseDeleted ? "في سلة المحذوفات" : "نشطة";
        public string DeletedByName => Source.DeletedByName;
        public string DeletedAtDisplay => DateDisplayFormatter.FormatDateTime(Source.DeletedAt, "—");
    }

    private readonly IRecycleBinService _recycleBinService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly NotificationService _notificationService;

    private List<DeletedCaseRowView> _allDeletedCases = new();
    private List<DeletedCorrespondenceRowView> _allDeletedCorrespondences = new();
    private bool _isClosingDueToDemotion;
    private bool _isBusy;

    public bool HasChanges { get; private set; }

    public RecycleBinWindow(
        IRecycleBinService recycleBinService,
        ICurrentUserSession currentUserSession)
        : this(recycleBinService, currentUserSession, appResources: null)
    {
    }

    internal RecycleBinWindow(
        IRecycleBinService recycleBinService,
        ICurrentUserSession currentUserSession,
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

        _recycleBinService = recycleBinService ?? throw new ArgumentNullException(nameof(recycleBinService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _notificationService = new NotificationService(this);

        _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += RecycleBinWindow_Loaded;
        Closed += RecycleBinWindow_Closed;
        PreviewKeyDown += RecycleBinWindow_PreviewKeyDown;
    }

    private void RecycleBinWindow_Closed(object? sender, EventArgs e)
    {
        _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
    }

    private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
    {
        if (_currentUserSession.IsAdmin)
        {
            return;
        }

        void CloseOnDemotion()
        {
            if (_isClosingDueToDemotion || !IsLoaded)
            {
                return;
            }

            if (_isBusy)
            {
                _pendingDemotionClose = true;
                return;
            }

            _isClosingDueToDemotion = true;
            Close();
        }

        if (Dispatcher.CheckAccess())
        {
            CloseOnDemotion();
        }
        else
        {
            Dispatcher.BeginInvoke((Action)CloseOnDemotion);
        }
    }

    private async void RecycleBinWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (!_currentUserSession.IsAdmin)
        {
            WpfMessageBox.Show(
                CurrentUserSession.AdminOnlyErrorMessage,
                "صلاحيات غير كافية",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            Close();
            return;
        }

        WindowBoundsHelper.ClampToWorkArea(this);
        await LoadRecycleBinAsync();
    }

    private void RecycleBinWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_isBusy)
        {
            e.Handled = true;
            Close();
        }
    }

    private bool _pendingDemotionClose;

    public async Task ReloadAfterDatabaseRestoreAsync()
    {
        await LoadRecycleBinAsync();
    }

    private bool IsCasesTabActive => RecycleBinTabControl?.SelectedIndex == 0;

    private async Task LoadRecycleBinAsync(bool manageBusyFlag = true)
    {
        if (!_currentUserSession.IsAdmin)
        {
            return;
        }

        if (manageBusyFlag)
        {
            _isBusy = true;
            UpdateActionButtonsState();
        }

        try
        {
            using (BusyScope.Enter(RefreshButton, RestoreSelectedButton, PermanentDeleteButton, EmptyRecycleBinButton))
            {
                var deletedCases = await _recycleBinService.GetDeletedCasesAsync();
                var deletedCorrs = await _recycleBinService.GetDeletedCorrespondencesAsync();

                _allDeletedCases = deletedCases
                    .Select(c => new DeletedCaseRowView { Source = c })
                    .ToList();

                _allDeletedCorrespondences = deletedCorrs
                    .Select(co => new DeletedCorrespondenceRowView { Source = co })
                    .ToList();

                await Dispatcher.InvokeAsync(ApplySearchFilterAndRefreshGrids);
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            WpfMessageBox.Show(ex.Message, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        }
        catch (Exception ex)
        {
            _notificationService.ShowNotification($"تعذر تحميل محتويات سلة المحذوفات: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            if (manageBusyFlag)
            {
                _isBusy = false;
                if (IsLoaded)
                {
                    UpdateActionButtonsState();
                }

                if (_pendingDemotionClose && !_currentUserSession.IsAdmin && !_isClosingDueToDemotion && IsLoaded)
                {
                    _isClosingDueToDemotion = true;
                    Close();
                }
            }
        }
    }

    private void ApplySearchFilterAndRefreshGrids()
    {
        var rawQuery = SearchTextBox?.Text?.Trim() ?? string.Empty;
        var normQuery = ArabicTextNormalizer.Normalize(rawQuery);
        var hasQuery = !string.IsNullOrEmpty(normQuery);

        var filteredCases = hasQuery
            ? _allDeletedCases.Where(c =>
                CaseNumberHelper.MatchesSearch(c.CaseNumber, rawQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.TitleDisplay, normQuery) ||
                SubscriberNumberFormatter.MatchesSearch(c.Source.SubscriberNumber, rawQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.CategoryName, normQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.DeletedByName, normQuery)).ToList()
            : _allDeletedCases;

        var filteredCorrs = hasQuery
            ? _allDeletedCorrespondences.Where(co =>
                ArabicTextNormalizer.ContainsPreNormalized(co.YearlySequenceNumber, normQuery) ||
                CaseNumberHelper.MatchesSearch(co.CaseNumber, rawQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(co.CustomerName, normQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(co.SubjectDisplay, normQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(co.SenderDisplay, normQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(co.DeletedByName, normQuery)).ToList()
            : _allDeletedCorrespondences;

        DeletedCasesDataGrid.ItemsSource = null;
        DeletedCasesDataGrid.ItemsSource = filteredCases;
        DeletedCasesEmptyPanel.Visibility = filteredCases.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DeletedCorrespondencesDataGrid.ItemsSource = null;
        DeletedCorrespondencesDataGrid.ItemsSource = filteredCorrs;
        DeletedCorrespondencesEmptyPanel.Visibility = filteredCorrs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DeletedCasesTabItem.Header = $"الشكاوى المحذوفة ({_allDeletedCases.Count})";
        DeletedCorrespondencesTabItem.Header = $"المراسلات المحذوفة ({_allDeletedCorrespondences.Count})";

        SummaryTextBlock.Text =
            $"إجمالي العناصر في سلة المحذوفات: {_allDeletedCases.Count} شكوى | {_allDeletedCorrespondences.Count} مراسلة" +
            (hasQuery ? $"  (المعروض بعد البحث: {filteredCases.Count} شكوى | {filteredCorrs.Count} مراسلة)" : string.Empty);

        UpdateActionButtonsState();
    }

    private void UpdateActionButtonsState()
    {
        if (!IsLoaded)
        {
            return;
        }

        var isAdmin = _currentUserSession.IsAdmin;
        var hasTotalItems = _allDeletedCases.Count > 0 || _allDeletedCorrespondences.Count > 0;

        bool hasSelection;
        string restoreTooltip;
        string deleteTooltip;

        if (IsCasesTabActive)
        {
            var selectedCase = DeletedCasesDataGrid.SelectedItem as DeletedCaseRowView;
            hasSelection = selectedCase != null;
            restoreTooltip = hasSelection
                ? $"استرجاع الشكوى رقم {selectedCase!.CaseNumber} مع جميع مرفقاتها ومراسلاتها"
                : "اختر شكوى من الجدول أولاً لاسترجاعها";
            deleteTooltip = hasSelection
                ? $"حذف الشكوى رقم {selectedCase!.CaseNumber} ومرفقاتها المدارة من القرص نهائياً"
                : "اختر شكوى من الجدول أولاً لحذفها نهائياً";
        }
        else
        {
            var selectedCorr = DeletedCorrespondencesDataGrid.SelectedItem as DeletedCorrespondenceRowView;
            hasSelection = selectedCorr != null;
            restoreTooltip = hasSelection
                ? (selectedCorr!.IsParentCaseDeleted
                    ? "لا يمكن استرجاع هذه المراسلة قبل استرجاع الشكوى الأم من تبويب الشكاوى المحذوفة"
                    : $"استرجاع المراسلة رقم {selectedCorr.YearlySequenceNumber} وإعادتها للشكوى")
                : "اختر مراسلة من الجدول أولاً لاسترجاعها";
            deleteTooltip = hasSelection
                ? $"حذف المراسلة رقم {selectedCorr!.YearlySequenceNumber} نهائياً بدون إمكانية التراجع"
                : "اختر مراسلة من الجدول أولاً لحذفها نهائياً";
        }

        bool canRestoreSelected = isAdmin && !_isBusy && hasSelection;
        if (!IsCasesTabActive && DeletedCorrespondencesDataGrid.SelectedItem is DeletedCorrespondenceRowView corrRow && corrRow.IsParentCaseDeleted)
        {
            canRestoreSelected = false;
        }

        RestoreSelectedButton.IsEnabled = canRestoreSelected;
        RestoreSelectedButton.ToolTip = restoreTooltip;

        PermanentDeleteButton.IsEnabled = isAdmin && !_isBusy && hasSelection;
        PermanentDeleteButton.ToolTip = deleteTooltip;

        EmptyRecycleBinButton.IsEnabled = isAdmin && !_isBusy && hasTotalItems;
        EmptyRecycleBinButton.ToolTip = hasTotalItems
            ? "حذف جميع الشكاوى والمراسلات الموجودة في سلة المحذوفات نهائياً"
            : "سلة المحذوفات فارغة حالياً";
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        ApplySearchFilterAndRefreshGrids();
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchTextBox.Text = string.Empty;
        SearchTextBox.Focus();
    }

    private void RecycleBinTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded && ReferenceEquals(e.OriginalSource, RecycleBinTabControl))
        {
            UpdateActionButtonsState();
        }
    }

    private void DeletedCasesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtonsState();
    }

    private void DeletedCorrespondencesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtonsState();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadRecycleBinAsync();
    }

    private async void RestoreSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_currentUserSession.IsAdmin)
        {
            return;
        }

        if (IsCasesTabActive)
        {
            if (DeletedCasesDataGrid.SelectedItem is not DeletedCaseRowView selectedCase)
            {
                return;
            }

            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد استرجاع الشكوى",
                $"هل تريد استرجاع الشكوى رقم '{selectedCase.CaseNumber}' للعميل '{selectedCase.CustomerName}' من سلة المحذوفات؟\n\nسيتم إعادتها للقائمة النشطة بكامل مرفقاتها وسجلها.",
                confirmButtonText: "نعم، استرجاع الشكوى",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Question,
                isDestructive: false);

            if (!confirmed)
            {
                return;
            }

            await ExecuteRecycleBinActionAsync(async () =>
            {
                await _recycleBinService.RestoreCaseAsync(selectedCase.CaseId, _currentUserSession.CurrentUserId);
                HasChanges = true;
                _notificationService.ShowSuccess($"تم استرجاع الشكوى رقم {selectedCase.CaseNumber} بنجاح");
            });
        }
        else
        {
            if (DeletedCorrespondencesDataGrid.SelectedItem is not DeletedCorrespondenceRowView selectedCorr)
            {
                return;
            }

            if (selectedCorr.IsParentCaseDeleted)
            {
                WpfMessageBox.Show(
                    "لا يمكن استرجاع هذه المراسلة لأن الشكوى المرتبطة بها موجودة حالياً في سلة المحذوفات. يرجى استرجاع الشكوى أولاً.",
                    "الشكوى الأم محذوفة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد استرجاع المراسلة",
                $"هل تريد استرجاع المراسلة رقم '{selectedCorr.YearlySequenceNumber}' وإعادتها للشكوى رقم '{selectedCorr.CaseNumber}'؟",
                confirmButtonText: "نعم، استرجاع المراسلة",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Question,
                isDestructive: false);

            if (!confirmed)
            {
                return;
            }

            await ExecuteRecycleBinActionAsync(async () =>
            {
                await _recycleBinService.RestoreCorrespondenceAsync(selectedCorr.CorrespondenceId, _currentUserSession.CurrentUserId);
                HasChanges = true;
                _notificationService.ShowSuccess($"تم استرجاع المراسلة رقم {selectedCorr.YearlySequenceNumber} بنجاح");
            });
        }
    }

    private async void PermanentDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_currentUserSession.IsAdmin)
        {
            return;
        }

        if (IsCasesTabActive)
        {
            if (DeletedCasesDataGrid.SelectedItem is not DeletedCaseRowView selectedCase)
            {
                return;
            }

            _isBusy = true;
            UpdateActionButtonsState();
            bool confirmed;
            try
            {
                confirmed = ArabicConfirmDialog.Confirm(
                    this,
                    "تأكيد الحذف النهائي",
                    $"تحذير شديد: أنت على وشك الحذف النهائي للشكوى رقم '{selectedCase.CaseNumber}' الخاصة بالعميل '{selectedCase.CustomerName}'.\n\n" +
                    $"• سيتم حذف الشكوى وجميع مراسلاتها ({selectedCase.CorrespondencesCount}) وسجلات مرفقاتها ({selectedCase.AttachmentsCount}) نهائياً ولا يمكن التراجع.\n" +
                    "• سيتم حذف ملفات المرفقات المدارة من القرص الصلب مع الإبقاء على سجل التدقيق.\n" +
                    "• لن يُعاد استخدام رقم الشكوى أبداً.\n\n" +
                    "هل أنت متأكد من الحذف النهائي؟",
                    confirmButtonText: "نعم، حذف نهائي",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Danger,
                    isDestructive: true);
            }
            finally
            {
                _isBusy = false;
                UpdateActionButtonsState();
            }

            if (!confirmed)
            {
                return;
            }

            await ExecuteRecycleBinActionAsync(async () =>
            {
                var result = await _recycleBinService.PermanentDeleteCaseAsync(selectedCase.CaseId, _currentUserSession.CurrentUserId);
                HasChanges = true;

                if (result.FileCleanupWarnings.Count > 0)
                {
                    WpfMessageBox.Show(
                        $"تم حذف الشكوى نهائياً من قاعدة البيانات، لكن تعذر حذف بعض الملفات من القرص (قد تكون مفتوحة في برنامج آخر):\n\n" +
                        string.Join("\n", result.FileCleanupWarnings.Take(6)),
                        "تم الحذف مع تنبيه للملفات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else
                {
                    _notificationService.ShowSuccess($"تم الحذف النهائي للشكوى رقم {selectedCase.CaseNumber} بنجاح");
                }
            });
        }
        else
        {
            if (DeletedCorrespondencesDataGrid.SelectedItem is not DeletedCorrespondenceRowView selectedCorr)
            {
                return;
            }

            _isBusy = true;
            UpdateActionButtonsState();
            bool confirmed;
            try
            {
                confirmed = ArabicConfirmDialog.Confirm(
                    this,
                    "تأكيد الحذف النهائي للمراسلة",
                    $"تحذير: أنت على وشك الحذف النهائي للمراسلة رقم '{selectedCorr.YearlySequenceNumber}'.\n\n" +
                    "لا يمكن التراجع عن الحذف النهائي، ولن يُعاد استخدام الرقم السنوي للمراسلة.\n\n" +
                    "هل أنت متأكد من الحذف النهائي؟",
                    confirmButtonText: "نعم، حذف نهائي",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Danger,
                    isDestructive: true);
            }
            finally
            {
                _isBusy = false;
                UpdateActionButtonsState();
            }

            if (!confirmed)
            {
                return;
            }

            await ExecuteRecycleBinActionAsync(async () =>
            {
                await _recycleBinService.PermanentDeleteCorrespondenceAsync(selectedCorr.CorrespondenceId, _currentUserSession.CurrentUserId);
                HasChanges = true;
                _notificationService.ShowSuccess($"تم الحذف النهائي للمراسلة رقم {selectedCorr.YearlySequenceNumber} بنجاح");
            });
        }
    }

    private async void EmptyRecycleBinButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_currentUserSession.IsAdmin)
        {
            return;
        }

        if (_allDeletedCases.Count == 0 && _allDeletedCorrespondences.Count == 0)
        {
            return;
        }

        _isBusy = true;
        UpdateActionButtonsState();
        bool confirmed;
        try
        {
            confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد تفريغ سلة المحذوفات",
                $"تحذير شديد: أنت على وشك تفريغ سلة المحذوفات بالكامل!\n\n" +
                $"• عدد الشكاوى التي سيتم حذفها نهائياً: {_allDeletedCases.Count}\n" +
                $"• عدد المراسلات المحذوفة: {_allDeletedCorrespondences.Count}\n" +
                "• سيتم حذف جميع ملفات المرفقات المدارة للشكاوى المحذوفة من القرص الصلب مع الاحتفاظ بسجل التدقيق.\n" +
                "• هذه العملية نهائية ولا يمكن التراجع عنها أبداً.\n\n" +
                "هل أنت متأكد من تفريغ سلة المحذوفات؟",
                confirmButtonText: "نعم، تفريغ نهائي",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Danger,
                isDestructive: true);
        }
        finally
        {
            _isBusy = false;
            UpdateActionButtonsState();
        }

        if (!confirmed)
        {
            return;
        }

        await ExecuteRecycleBinActionAsync(async () =>
        {
            var result = await _recycleBinService.EmptyRecycleBinAsync(_currentUserSession.CurrentUserId);
            HasChanges = true;

            if (result.FileCleanupWarnings.Count > 0)
            {
                WpfMessageBox.Show(
                    $"تم تفريغ سلة المحذوفات ({result.DeletedCasesCount} شكوى، {result.DeletedCorrespondencesCount} مراسلة)، مع وجود تنبيهات بخصوص بعض الملفات:\n\n" +
                    string.Join("\n", result.FileCleanupWarnings.Take(6)),
                    "تم التفريغ مع تنبيهات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            else
            {
                _notificationService.ShowSuccess(
                    $"تم تفريغ سلة المحذوفات نهائياً ({result.DeletedCasesCount} شكوى، {result.DeletedCorrespondencesCount} مراسلة)");
            }
        });
    }

    private async Task ExecuteRecycleBinActionAsync(Func<Task> action)
    {
        _isBusy = true;
        UpdateActionButtonsState();

        try
        {
            using (BusyScope.Enter(RestoreSelectedButton, PermanentDeleteButton, EmptyRecycleBinButton, RefreshButton))
            {
                await action();
            }

            await LoadRecycleBinAsync(manageBusyFlag: false);

            if (System.Windows.Application.Current is App currentApp)
            {
                await currentApp.RefreshOpenWindowsAfterRecycleBinChangesAsync();
            }
        }
        catch (UnauthorizedAccessException ex)
        {
            WpfMessageBox.Show(ex.Message, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        }
        catch (InvalidOperationException ex)
        {
            WpfMessageBox.Show(ex.Message, "تعذر تنفيذ العملية", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ أثناء تنفيذ العملية:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            if (IsLoaded)
            {
                UpdateActionButtonsState();
            }

            if (_pendingDemotionClose && !_currentUserSession.IsAdmin && !_isClosingDueToDemotion && IsLoaded)
            {
                _isClosingDueToDemotion = true;
                Close();
            }
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
