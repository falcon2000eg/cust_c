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
using System.Windows.Media;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager.Controls;

public partial class LookupListEditorControl : System.Windows.Controls.UserControl
{
    private ILookupManagementService? _lookupService;
    private ICurrentUserSession? _currentUserSession;
    private NotificationService? _notificationService;
    private LookupEntityKind _entityKind = LookupEntityKind.BusinessActivity;
    private List<LookupItemSummary> _allItems = new();
    private LookupItemSummary? _editingItem;
    private bool _isUiReady;
    private bool _isSaving;

    public event EventHandler? DataChanged;

    public bool IsFormOpen => EditorFormPanel?.Visibility == Visibility.Visible;

    public LookupListEditorControl()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
        _isUiReady = true;
    }

    public void Initialize(
        LookupEntityKind entityKind,
        ILookupManagementService lookupService,
        ICurrentUserSession currentUserSession,
        NotificationService notificationService)
    {
        _entityKind = entityKind;
        _lookupService = lookupService ?? throw new ArgumentNullException(nameof(lookupService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));

        if (UsageCountColumn != null)
        {
            UsageCountColumn.Header = LookupEntityMetadata.GetUsageColumnHeader(_entityKind);
        }

        var singular = LookupEntityMetadata.GetSingularArabicTitle(_entityKind);
        if (ItemNameLabel != null)
        {
            ItemNameLabel.Content = $"اسم {singular}: *";
        }

        UpdateEmptyStateCopy(hasSearchFilter: false);
        UpdateActionButtonsState();
    }

    public async Task LoadItemsAsync()
    {
        if (_lookupService == null)
        {
            return;
        }

        using var _ = BusyScope.Enter(AddButton, EditButton, ToggleActiveButton, RefreshButton);
        try
        {
            _allItems = await _lookupService.GetLookupItemsAsync(_entityKind, includeInactive: true);
            await Dispatcher.InvokeAsync(ApplySearchFilter);
        }
        catch (Exception ex)
        {
            _notificationService?.ShowNotification(
                $"تعذر تحميل قائمة {LookupEntityMetadata.GetPluralArabicTitle(_entityKind)}: {ex.Message}",
                NotificationType.Error);
        }
    }

    public void CloseInlineForm()
    {
        HideForm();
    }

    private void ApplySearchFilter()
    {
        if (!_isUiReady)
        {
            return;
        }

        var normalized = ArabicTextNormalizer.Normalize(SearchTextBox?.Text);
        bool hasSearch = !string.IsNullOrEmpty(normalized);
        var filtered = !hasSearch
            ? new List<LookupItemSummary>(_allItems)
            : _allItems.Where(i =>
                ArabicTextNormalizer.ContainsPreNormalized(i.Name, normalized) ||
                ArabicTextNormalizer.ContainsPreNormalized(i.StatusDisplay, normalized)).ToList();

        ItemsDataGrid.ItemsSource = null;
        ItemsDataGrid.ItemsSource = filtered;
        EmptyStatePanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateEmptyStateCopy(hasSearch);

        int activeCount = _allItems.Count(i => i.IsActive);
        int inactiveCount = _allItems.Count - activeCount;
        SummaryTextBlock.Text =
            $"إجمالي {LookupEntityMetadata.GetPluralArabicTitle(_entityKind)}: {_allItems.Count} (نشط: {activeCount} | غير نشط: {inactiveCount}) — المعروض: {filtered.Count}";
        UpdateActionButtonsState();
    }

    private void UpdateEmptyStateCopy(bool hasSearchFilter)
    {
        if (EmptyStateTitleTextBlock == null || EmptyStateHintTextBlock == null)
        {
            return;
        }

        var plural = LookupEntityMetadata.GetPluralArabicTitle(_entityKind);
        var singular = LookupEntityMetadata.GetSingularArabicTitle(_entityKind);

        if (hasSearchFilter)
        {
            EmptyStateTitleTextBlock.Text = "لا توجد نتائج مطابقة لنص البحث";
            EmptyStateHintTextBlock.Text = "جرّب تعديل كلمة البحث أو مسحها لعرض جميع العناصر.";
        }
        else
        {
            EmptyStateTitleTextBlock.Text = $"لا توجد عناصر مسجلة في قائمة {plural} بعد";
            EmptyStateHintTextBlock.Text = $"اضغط على «إضافة عنصر» بالأعلى لإضافة {singular} جديد ليظهر للمستخدمين عند تسجيل الشكاوى.";
        }
    }

    private void UpdateActionButtonsState()
    {
        if (!_isUiReady)
        {
            return;
        }

        var selected = ItemsDataGrid?.SelectedItem as LookupItemSummary;
        bool hasSelection = selected != null;
        var singular = LookupEntityMetadata.GetSingularArabicTitle(_entityKind);

        if (EditButton != null)
        {
            EditButton.IsEnabled = hasSelection;
            EditButton.ToolTip = hasSelection
                ? $"تعديل اسم {singular} «{selected!.Name}»"
                : $"اختر {singular} من الجدول لتعديل اسمه";
        }

        if (ToggleActiveButton != null)
        {
            ToggleActiveButton.IsEnabled = hasSelection;
            bool willActivate = selected is { IsActive: false };

            if (ToggleActiveButtonText != null)
            {
                ToggleActiveButtonText.Text = willActivate ? "إعادة تفعيل" : "تعطيل";
            }

            if (ToggleActiveIconPath != null)
            {
                var iconKey = willActivate ? "IconToggleActivateGeometry" : "IconTogglePauseGeometry";
                if (TryFindResource(iconKey) is Geometry geometry)
                {
                    ToggleActiveIconPath.Data = geometry;
                }
            }

            ToggleActiveButton.ToolTip = !hasSelection
                ? $"اختر {singular} من الجدول لتعطيله أو إعادة تفعيله"
                : willActivate
                    ? $"إعادة تفعيل «{selected!.Name}» ليظهر في القوائم المنسدلة للشكاوى الجديدة"
                    : $"تعطيل «{selected!.Name}» (غير تدميري — تظل الشكاوى السابقة محفوظة)";
        }
    }

    private void ShowForm(LookupItemSummary? itemToEdit)
    {
        _editingItem = itemToEdit;
        var singular = LookupEntityMetadata.GetSingularArabicTitle(_entityKind);

        if (itemToEdit == null)
        {
            FormTitleTextBlock.Text = $"إضافة {singular} جديد";
            ItemNameTextBox.Text = string.Empty;
            SaveButtonText.Text = "إضافة";
        }
        else
        {
            FormTitleTextBlock.Text = $"تعديل {singular}: {itemToEdit.Name}";
            ItemNameTextBox.Text = itemToEdit.Name;
            SaveButtonText.Text = "تحديث";
        }

        ValidationHelper.ClearValidationError(ItemNameTextBox);
        EditorFormPanel.Visibility = Visibility.Visible;
        ItemNameTextBox.Focus();
        ItemNameTextBox.SelectAll();
    }

    private void HideForm()
    {
        _editingItem = null;
        if (EditorFormPanel != null)
        {
            EditorFormPanel.Visibility = Visibility.Collapsed;
        }

        if (ItemNameTextBox != null)
        {
            ValidationHelper.ClearValidationError(ItemNameTextBox);
        }
    }

    private bool EnsureAdminOrWarn()
    {
        if (_currentUserSession?.IsAdmin == true)
        {
            return true;
        }

        WpfMessageBox.Show(
            CurrentUserSession.AdminOnlyErrorMessage,
            "صلاحيات غير كافية",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        return false;
    }

    private void AddButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrWarn())
        {
            return;
        }

        ShowForm(null);
    }

    private void EditButton_Click(object sender, RoutedEventArgs e)
    {
        if (!EnsureAdminOrWarn())
        {
            return;
        }

        if (ItemsDataGrid.SelectedItem is not LookupItemSummary selected)
        {
            WpfMessageBox.Show("يرجى اختيار عنصر للتعديل أولاً.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ShowForm(selected);
    }

    private void ItemsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsDataGrid.SelectedItem is LookupItemSummary selected && _currentUserSession?.IsAdmin == true)
        {
            ShowForm(selected);
        }
    }

    private void ItemsDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isUiReady)
        {
            return;
        }

        UpdateActionButtonsState();
    }

    private void ItemNameTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUiReady)
        {
            return;
        }

        ValidationHelper.ClearValidationError(ItemNameTextBox);
    }

    private void ItemNameTextBox_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            SaveButton_Click(sender, e);
        }
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving || _lookupService == null)
        {
            return;
        }

        if (!EnsureAdminOrWarn())
        {
            return;
        }

        var singular = LookupEntityMetadata.GetSingularArabicTitle(_entityKind);
        var trimmedName = ItemNameTextBox.Text?.Trim() ?? string.Empty;
        if (!ValidationHelper.ValidateRequiredField(ItemNameTextBox, $"اسم {singular}"))
        {
            ValidationHelper.FocusFirstInvalidControl(ItemNameTextBox);
            return;
        }

        if (trimmedName.Length > LookupEntityMetadata.MaxNameLength)
        {
            ValidationHelper.SetFieldError(
                ItemNameTextBox,
                $"اسم {singular} لا يمكن أن يزيد عن {LookupEntityMetadata.MaxNameLength} حرفاً.");
            ValidationHelper.FocusFirstInvalidControl(ItemNameTextBox);
            return;
        }

        _isSaving = true;
        try
        {
            using (BusyScope.Enter(SaveButton, CancelFormButton))
            {
                var actorId = _currentUserSession?.CurrentUserId;
                if (_editingItem == null)
                {
                    await _lookupService.CreateAsync(_entityKind, trimmedName, actorId);
                    _notificationService?.ShowNotification(
                        $"تمت إضافة {singular} «{trimmedName}» بنجاح",
                        NotificationType.Success);
                }
                else
                {
                    await _lookupService.UpdateNameAsync(_entityKind, _editingItem.Id, trimmedName, actorId);
                    _notificationService?.ShowNotification(
                        $"تم تحديث {singular} إلى «{trimmedName}» بنجاح",
                        NotificationType.Success);
                }

                HideForm();
                await LoadItemsAsync();
                DataChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ValidationHelper.SetFieldError(ItemNameTextBox, ex.Message);
            ValidationHelper.FocusFirstInvalidControl(ItemNameTextBox);
        }
        catch (Exception ex)
        {
            _notificationService?.ShowNotification($"حدث خطأ أثناء حفظ البيانات: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            _isSaving = false;
        }
    }

    private void CancelFormButton_Click(object sender, RoutedEventArgs e)
    {
        HideForm();
    }

    private async void ToggleActiveButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSaving || _lookupService == null)
        {
            return;
        }

        if (!EnsureAdminOrWarn())
        {
            return;
        }

        if (ItemsDataGrid.SelectedItem is not LookupItemSummary selected)
        {
            WpfMessageBox.Show("يرجى اختيار عنصر لتغيير حالته أولاً.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var singular = LookupEntityMetadata.GetSingularArabicTitle(_entityKind);
        var targetActive = !selected.IsActive;
        var actionLabel = targetActive ? "إعادة تفعيل" : "تعطيل";
        var ownerWindow = Window.GetWindow(this);

        var confirmMessage = targetActive
            ? $"هل تريد إعادة تفعيل {singular} «{selected.Name}» ليظهر مجدداً في القوائم المنسدلة عند تسجيل الشكاوى الجديدة؟"
            : $"هل تريد تعطيل {singular} «{selected.Name}»؟\nلن يظهر عند تسجيل الشكاوى الجديدة، وستظل جميع السجلات المرتبطة به ({selected.UsageCount}) محفوظة وقابلة للتعديل دون أي فقدان.";

        var confirmed = ArabicConfirmDialog.Confirm(
            ownerWindow,
            $"تأكيد {actionLabel}",
            confirmMessage,
            confirmButtonText: targetActive ? "نعم، إعادة تفعيل" : "نعم، تعطيل",
            cancelButtonText: "إلغاء",
            tone: targetActive ? ArabicConfirmTone.Question : ArabicConfirmTone.Warning,
            isDestructive: false);

        if (!confirmed)
        {
            return;
        }

        _isSaving = true;
        try
        {
            using (BusyScope.Enter(ToggleActiveButton, EditButton, AddButton, RefreshButton))
            {
                await _lookupService.ToggleActiveAsync(_entityKind, selected.Id, targetActive, _currentUserSession?.CurrentUserId);
                _notificationService?.ShowNotification(
                    targetActive
                        ? $"تمت إعادة تفعيل {singular} «{selected.Name}» بنجاح"
                        : $"تم تعطيل {singular} «{selected.Name}» بنجاح",
                    NotificationType.Success);
                await LoadItemsAsync();
                DataChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر تغيير الحالة", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _notificationService?.ShowNotification($"خطأ أثناء تغيير الحالة: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            _isSaving = false;
        }
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUiReady)
        {
            return;
        }

        ApplySearchFilter();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadItemsAsync();
    }
}
