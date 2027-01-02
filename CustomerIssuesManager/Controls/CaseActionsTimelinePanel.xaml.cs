using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager.Controls;

public partial class CaseActionsTimelinePanel : System.Windows.Controls.UserControl
{
    private ICaseActionService? _caseActionService;
    private IEmployeeService? _employeeService;
    private ICurrentUserSession? _currentUserSession;
    private TimeProvider _timeProvider = TimeProvider.System;

    private List<Employee> _employees = new();
    private int? _currentCaseId;
    private CaseAction? _editingAction;
    private int _loadVersion;
    private bool _isBusy;
    private bool _isLoadingForm;
    private bool _isFormDirty;

    public event EventHandler? ActionsChanged;

    public CaseActionsTimelinePanel()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
        ActionTypeComboBox.ItemsSource = CaseActionTypes.All;
    }

    internal CaseActionsTimelinePanel(ResourceDictionary resources)
    {
        Resources.MergedDictionaries.Add(resources);
        InitializeComponent();
        ActionTypeComboBox.ItemsSource = CaseActionTypes.All;
    }

    public CaseAction? SelectedAction => ActionsDataGrid.SelectedItem as CaseAction;
    public bool IsInlineFormOpen => ActionFormPanel.Visibility == Visibility.Visible;
    public bool HasUnsavedChanges => IsInlineFormOpen && _isFormDirty && !string.IsNullOrWhiteSpace(ActionNotesTextBox.Text);

    public void DiscardUnsavedChanges() => HideFormSilently();

    public void Initialize(
        ICaseActionService caseActionService,
        IEmployeeService employeeService,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null)
    {
        _caseActionService = caseActionService ?? throw new ArgumentNullException(nameof(caseActionService));
        _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
        UpdateToolbarState();
    }

    public void ClearState(string emptyTitle, string emptyHint)
    {
        _loadVersion++;
        _currentCaseId = null;
        HideFormSilently();
        SetLegacyActionsTaken(null);
        ActionsDataGrid.ItemsSource = null;
        UpdateEmptyState(0, emptyTitle, emptyHint);
        UpdateToolbarState();
    }

    public void SetLegacyActionsTaken(string? legacyActionsTaken)
    {
        if (string.IsNullOrWhiteSpace(legacyActionsTaken))
        {
            LegacyActionsTakenTextBlock.Text = string.Empty;
            LegacyActionsTakenBanner.Visibility = Visibility.Collapsed;
            LegacyActionsExpander.IsExpanded = false;
            return;
        }

        LegacyActionsTakenTextBlock.Text = legacyActionsTaken.Trim();
        LegacyActionsTakenBanner.Visibility = Visibility.Visible;
    }

    public void BindActions(IReadOnlyList<CaseAction> actions, string emptyTitle, string emptyHint)
    {
        ActionsDataGrid.ItemsSource = null;
        ActionsDataGrid.ItemsSource = actions;
        UpdateEmptyState(actions.Count, emptyTitle, emptyHint);
        UpdateToolbarState();
    }

    public async Task LoadForCaseAsync(Case? selectedCase)
    {
        if (selectedCase == null || selectedCase.Id <= 0)
        {
            ClearState(
                "اختر شكوى من القائمة لعرض السجل الزمني للإجراءات",
                "يمكنك إضافة ومتابعة الإجراءات الزمنية للشكوى المحددة.");
            return;
        }

        int version = ++_loadVersion;
        _currentCaseId = selectedCase.Id;
        HideFormSilently();
        SetLegacyActionsTaken(selectedCase.ActionsTaken);
        UpdateToolbarState();

        if (_caseActionService == null)
        {
            return;
        }

        try
        {
            var actions = await _caseActionService.GetActionsByCaseIdAsync(selectedCase.Id);
            if (version != _loadVersion || _currentCaseId != selectedCase.Id)
            {
                return;
            }

            BindActions(
                actions,
                "لا توجد إجراءات مسجّلة في السجل الزمني لهذه الشكوى",
                "اضغط «إضافة إجراء» لتسجيل أول خطوة متابعة مع الاحتفاظ بالنص التاريخي كما هو.");
        }
        catch (Exception ex)
        {
            if (version == _loadVersion)
            {
                WpfMessageBox.Show(
                    $"تعذر تحميل السجل الزمني للإجراءات:\n{ex.Message}",
                    "خطأ في التحميل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }

    private async Task EnsureEmployeesLoadedAsync()
    {
        if (_employeeService == null)
        {
            return;
        }

        var employees = await _employeeService.GetAllEmployeesAsync();
        _employees = employees
            .OrderByDescending(e => e.IsActive)
            .ThenBy(e => e.Name)
            .ToList();
        PerformedByComboBox.ItemsSource = _employees;
    }

    private void UpdateEmptyState(int count, string emptyTitle, string emptyHint)
    {
        if (count > 0)
        {
            ActionsEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        ActionsEmptyStateTitleTextBlock.Text = emptyTitle;
        ActionsEmptyStateHintTextBlock.Text = emptyHint;
        ActionsEmptyStatePanel.Visibility = Visibility.Visible;
    }

    private void UpdateToolbarState()
    {
        bool hasCase = _currentCaseId.HasValue && _currentCaseId.Value > 0 && _caseActionService != null;
        bool hasSelection = SelectedAction != null;
        bool canAct = hasCase && !_isBusy;

        AddActionButton.IsEnabled = canAct;
        AddActionButton.ToolTip = hasCase
            ? "إضافة إجراء جديد إلى السجل الزمني للشكوى"
            : "اختر شكوى محفوظة أولاً لإضافة إجراء";

        EditActionButton.IsEnabled = canAct && hasSelection;
        EditActionButton.ToolTip = hasSelection
            ? "تعديل الإجراء المحدد"
            : "اختر إجراءً من الجدول لتعديله";

        DeleteActionButton.IsEnabled = canAct && hasSelection;
        DeleteActionButton.ToolTip = hasSelection
            ? "حذف الإجراء المحدد من السجل الزمني"
            : "اختر إجراءً من الجدول لحذفه";

        RefreshActionsButton.IsEnabled = canAct;
    }

    private async Task ShowFormAsync(CaseAction? actionToEdit)
    {
        if (_caseActionService == null || !_currentCaseId.HasValue || _currentCaseId.Value <= 0)
        {
            return;
        }

        try
        {
            await EnsureEmployeesLoadedAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"CaseActionsTimelinePanel.EnsureEmployeesLoadedAsync error: {ex.Message}");
        }

        _isLoadingForm = true;
        try
        {
            _editingAction = actionToEdit;
            ValidationHelper.ClearValidationError(ActionTypeComboBox);
            ValidationHelper.ClearValidationError(ActionDatePicker);
            ValidationHelper.ClearValidationError(ActionNotesTextBox);

            if (actionToEdit == null)
            {
                ActionFormTitleTextBlock.Text = "إضافة إجراء جديد";
                SaveActionButtonText.Text = "حفظ الإجراء";
                ActionTypeComboBox.SelectedItem = CaseActionTypes.Default;
                ActionDatePicker.SelectedDate = _timeProvider.GetLocalNow().Date;
                ActionNotesTextBox.Text = string.Empty;

                var currentUserId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;
                PerformedByComboBox.SelectedValue = currentUserId;
            }
            else
            {
                ActionFormTitleTextBlock.Text = "تعديل الإجراء";
                SaveActionButtonText.Text = "حفظ التعديلات";
                ActionTypeComboBox.SelectedItem = CaseActionTypes.Normalize(actionToEdit.ActionType);
                ActionDatePicker.SelectedDate = actionToEdit.ActionDate.Date;
                ActionNotesTextBox.Text = actionToEdit.Notes;
                PerformedByComboBox.SelectedValue = actionToEdit.PerformedByEmployeeId;
            }

            _isFormDirty = false;
            ActionFormPanel.Visibility = Visibility.Visible;
        }
        finally
        {
            _isLoadingForm = false;
        }

        ActionNotesTextBox.Focus();
    }

    private void HideFormSilently()
    {
        _editingAction = null;
        _isFormDirty = false;
        ActionFormPanel.Visibility = Visibility.Collapsed;
        ValidationHelper.ClearValidationError(ActionTypeComboBox);
        ValidationHelper.ClearValidationError(ActionDatePicker);
        ValidationHelper.ClearValidationError(ActionNotesTextBox);
    }

    private bool TryCloseFormWithGuard()
    {
        if (!IsInlineFormOpen)
        {
            return true;
        }

        if (_isFormDirty && !string.IsNullOrWhiteSpace(ActionNotesTextBox.Text))
        {
            var owner = Window.GetWindow(this);
            var confirmed = ArabicConfirmDialog.Confirm(
                owner,
                "تجاهل ملاحظات الإجراء؟",
                "توجد بيانات غير محفوظة في نموذج الإجراء الحالي. هل تريد إغلاق النموذج وتجاهلها؟",
                confirmButtonText: "نعم، تجاهل",
                cancelButtonText: "رجوع",
                tone: ArabicConfirmTone.Warning,
                isDestructive: true);

            if (!confirmed)
            {
                return false;
            }
        }

        HideFormSilently();
        return true;
    }

    private void ActionFormPanel_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && IsInlineFormOpen)
        {
            if (ActionTypeComboBox.IsDropDownOpen ||
                PerformedByComboBox.IsDropDownOpen ||
                ActionDatePicker.IsDropDownOpen)
            {
                return;
            }

            TryCloseFormWithGuard();
            e.Handled = true;
        }
    }

    private void FormInput_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_isLoadingForm)
        {
            _isFormDirty = true;
            if (sender == ActionTypeComboBox)
            {
                ValidationHelper.ClearValidationError(ActionTypeComboBox);
            }
        }
    }

    private void ActionDatePicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_isLoadingForm)
        {
            _isFormDirty = true;
            ValidationHelper.ClearValidationError(ActionDatePicker);
        }
    }

    private void ActionNotesTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isLoadingForm)
        {
            _isFormDirty = true;
            ValidationHelper.ClearValidationError(ActionNotesTextBox);
        }
    }

    private async void AddActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy)
        {
            return;
        }

        try
        {
            await ShowFormAsync(null);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح نموذج إضافة إجراء:\n{ex.Message}",
                "خطأ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void EditActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || SelectedAction == null)
        {
            return;
        }

        try
        {
            await ShowFormAsync(SelectedAction);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح نموذج تعديل الإجراء:\n{ex.Message}",
                "خطأ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void ActionsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_isBusy || FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        if (SelectedAction != null)
        {
            try
            {
                await ShowFormAsync(SelectedAction);
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر فتح نموذج تعديل الإجراء:\n{ex.Message}",
                    "خطأ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }

    private async void SaveActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _caseActionService == null || !_currentCaseId.HasValue)
        {
            return;
        }

        var selectedType = ActionTypeComboBox.SelectedItem as string;
        if (string.IsNullOrWhiteSpace(selectedType) || !CaseActionTypes.IsValid(selectedType))
        {
            ValidationHelper.SetFieldError(ActionTypeComboBox, "يرجى اختيار نوع الإجراء.");
            ActionTypeComboBox.Focus();
            return;
        }

        if (!ActionDatePicker.SelectedDate.HasValue)
        {
            ValidationHelper.SetFieldError(ActionDatePicker, "يرجى تحديد تاريخ الإجراء.");
            ActionDatePicker.Focus();
            return;
        }

        var actionDate = ActionDatePicker.SelectedDate.Value;
        var dateCheck = CaseDateValidator.ValidateNotFutureDate(
            actionDate,
            "تاريخ الإجراء",
            originalStoredValue: _editingAction?.ActionDate,
            today: _timeProvider.GetLocalNow().Date);
        if (!dateCheck.IsValid)
        {
            ValidationHelper.SetFieldError(ActionDatePicker, dateCheck.ErrorMessage ?? "التاريخ غير صالح.");
            ActionDatePicker.Focus();
            return;
        }

        var notes = ActionNotesTextBox.Text?.Trim() ?? string.Empty;
        if (!ValidationHelper.ValidateRequiredField(ActionNotesTextBox, "تفاصيل الإجراء"))
        {
            ActionNotesTextBox.Focus();
            return;
        }

        int? performedById = PerformedByComboBox.SelectedValue is int empId && empId > 0 ? empId : null;
        int? actorId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;
        int targetCaseId = _currentCaseId.Value;

        _isBusy = true;
        UpdateToolbarState();
        SaveActionButton.IsEnabled = false;
        CancelActionFormButton.IsEnabled = false;

        try
        {
            if (_editingAction == null)
            {
                await _caseActionService.AddActionAsync(
                    targetCaseId,
                    actionDate,
                    selectedType,
                    notes,
                    performedById,
                    actorId);
            }
            else
            {
                await _caseActionService.UpdateActionAsync(
                    _editingAction.Id,
                    actionDate,
                    selectedType,
                    notes,
                    performedById,
                    actorId);
            }

            HideFormSilently();
            await ReloadCurrentCaseActionsAsync(targetCaseId);
            ActionsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر حفظ الإجراء", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ أثناء حفظ الإجراء:\n{ex.Message}", "خطأ في الحفظ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            SaveActionButton.IsEnabled = true;
            CancelActionFormButton.IsEnabled = true;
            UpdateToolbarState();
        }
    }

    private void CancelActionFormButton_Click(object sender, RoutedEventArgs e)
    {
        TryCloseFormWithGuard();
    }

    private async void DeleteActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || _caseActionService == null || !_currentCaseId.HasValue || SelectedAction == null)
        {
            return;
        }

        var actionToDelete = SelectedAction;
        var owner = Window.GetWindow(this);
        var confirmed = ArabicConfirmDialog.Confirm(
            owner,
            "تأكيد حذف الإجراء",
            $"هل أنت متأكد من حذف الإجراء ({actionToDelete.ActionType}) بتاريخ {DateDisplayFormatter.FormatDate(actionToDelete.ActionDate)} من السجل الزمني؟",
            confirmButtonText: "نعم، حذف الإجراء",
            cancelButtonText: "إلغاء",
            tone: ArabicConfirmTone.Danger,
            isDestructive: true);

        if (!confirmed)
        {
            return;
        }

        int targetCaseId = _currentCaseId.Value;
        int? actorId = _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id;

        _isBusy = true;
        UpdateToolbarState();
        try
        {
            await _caseActionService.DeleteActionAsync(actionToDelete.Id, actorId);
            if (_editingAction?.Id == actionToDelete.Id)
            {
                HideFormSilently();
            }

            await ReloadCurrentCaseActionsAsync(targetCaseId);
            ActionsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or UnauthorizedAccessException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر حذف الإجراء", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حدث خطأ أثناء حذف الإجراء:\n{ex.Message}", "خطأ في الحذف", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isBusy = false;
            UpdateToolbarState();
        }
    }

    private async void RefreshActionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isBusy || !_currentCaseId.HasValue)
        {
            return;
        }

        try
        {
            await ReloadCurrentCaseActionsAsync(_currentCaseId.Value);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر تحديث السجل الزمني للإجراءات:\n{ex.Message}",
                "خطأ في التحديث",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task ReloadCurrentCaseActionsAsync(int caseId)
    {
        if (_caseActionService == null)
        {
            return;
        }

        int version = ++_loadVersion;
        var actions = await _caseActionService.GetActionsByCaseIdAsync(caseId);
        if (version != _loadVersion || _currentCaseId != caseId)
        {
            return;
        }

        BindActions(
            actions,
            "لا توجد إجراءات مسجّلة في السجل الزمني لهذه الشكوى",
            "اضغط «إضافة إجراء» لتسجيل أول خطوة متابعة مع الاحتفاظ بالنص التاريخي كما هو.");
    }

    private void ActionsDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateToolbarState();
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
