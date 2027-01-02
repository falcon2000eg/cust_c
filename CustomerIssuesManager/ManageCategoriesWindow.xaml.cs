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
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfColorConverter = System.Windows.Media.ColorConverter;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class ManageCategoriesWindow : Window
{
    private readonly ICaseService _caseService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly NotificationService _notificationService;
    private List<CategorySummary> _allCategories = new();
    private CategorySummary? _editingCategory;
    private bool _isClosingDueToDemotion;
    private bool _isActionInProgress;

    public bool HasChanges { get; private set; }

    public ManageCategoriesWindow(
        ICaseService caseService,
        ICurrentUserSession currentUserSession)
        : this(caseService, currentUserSession, appResources: null)
    {
    }

    internal ManageCategoriesWindow(
        ICaseService caseService,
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

        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _notificationService = new NotificationService(this);

        _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += ManageCategoriesWindow_Loaded;
        Closed += ManageCategoriesWindow_Closed;
        PreviewKeyDown += ManageCategoriesWindow_PreviewKeyDown;
    }

    private void ManageCategoriesWindow_Closed(object? sender, EventArgs e)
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

            if (_isActionInProgress)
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

    private async void ManageCategoriesWindow_Loaded(object sender, RoutedEventArgs e)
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
        await LoadCategoriesAsync();
    }

    private void ManageCategoriesWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape && !_isActionInProgress)
        {
            if (CategoryFormPanel.Visibility == Visibility.Visible)
            {
                HideForm();
                e.Handled = true;
                return;
            }

            e.Handled = true;
            Close();
        }
    }

    private bool _pendingDemotionClose;

    public async Task ReloadAfterDatabaseRestoreAsync()
    {
        await LoadCategoriesAsync();
    }

    private async Task LoadCategoriesAsync()
    {
        using var _ = BusyScope.Enter(AddCategoryButton, EditCategoryButton, ToggleActiveButton, DeleteCategoryButton, RefreshButton);
        try
        {
            _allCategories = await _caseService.GetCategorySummariesAsync();
            await Dispatcher.InvokeAsync(ApplySearchFilter);
        }
        catch (Exception ex)
        {
            _notificationService.ShowNotification($"تعذر تحميل التصنيفات: {ex.Message}", NotificationType.Error);
        }
    }

    private void ApplySearchFilter()
    {
        var normalized = ArabicTextNormalizer.Normalize(SearchTextBox?.Text);
        var filtered = string.IsNullOrEmpty(normalized)
            ? new List<CategorySummary>(_allCategories)
            : _allCategories.Where(c =>
                ArabicTextNormalizer.ContainsPreNormalized(c.CategoryName, normalized) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.Description, normalized) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.StatusDisplay, normalized)).ToList();

        CategoriesDataGrid.ItemsSource = null;
        CategoriesDataGrid.ItemsSource = filtered;
        CategoriesEmptyStatePanel.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        int activeCount = _allCategories.Count(c => c.IsActive);
        int inactiveCount = _allCategories.Count - activeCount;
        SummaryTextBlock.Text = $"إجمالي التصنيفات: {_allCategories.Count} (نشط: {activeCount} | غير نشط: {inactiveCount}) — المعروض: {filtered.Count}";
        UpdateActionButtonsState();
    }

    private void UpdateActionButtonsState()
    {
        var selected = CategoriesDataGrid?.SelectedItem as CategorySummary;
        bool hasSelection = selected != null;

        if (EditCategoryButton != null)
        {
            EditCategoryButton.IsEnabled = hasSelection;
            EditCategoryButton.ToolTip = hasSelection
                ? $"تعديل التصنيف '{selected!.CategoryName}'"
                : "اختر تصنيفاً من الجدول لتعديله";
        }

        if (ToggleActiveButton != null)
        {
            ToggleActiveButton.IsEnabled = hasSelection;
            if (ToggleActiveButtonTextBlock != null)
            {
                ToggleActiveButtonTextBlock.Text = selected is { IsActive: false }
                    ? "إعادة تفعيل"
                    : "تعطيل (أرشفة)";
            }
            ToggleActiveButton.ToolTip = !hasSelection
                ? "اختر تصنيفاً من الجدول لأرشفته أو إعادة تفعيله"
                : selected!.IsActive
                    ? $"تعطيل (أرشفة) التصنيف '{selected.CategoryName}'"
                    : $"إعادة تفعيل التصنيف '{selected.CategoryName}'";
        }

        if (DeleteCategoryButton != null)
        {
            bool canDelete = hasSelection && selected!.CaseCount == 0;
            DeleteCategoryButton.IsEnabled = canDelete;
            DeleteCategoryButton.ToolTip = !hasSelection
                ? "اختر تصنيفاً غير مرتبط بشكاوى لحذفه"
                : canDelete
                    ? $"حذف التصنيف '{selected!.CategoryName}' نهائياً"
                    : $"لا يمكن حذف التصنيف '{selected!.CategoryName}' لأنه مرتبط بـ {selected.CaseCount} شكوى — يمكنك تعطيله بدلاً من الحذف";
        }
    }

    private void UpdateColorPreview()
    {
        if (ColorPreviewBadge == null || ColorPreviewTextBlock == null)
        {
            return;
        }

        var nameText = CategoryNameTextBox?.Text?.Trim();
        ColorPreviewTextBlock.Text = string.IsNullOrWhiteSpace(nameText) ? "معاينة الشارة" : nameText;

        var rawColor = ColorCodeTextBox?.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(rawColor))
        {
            try
            {
                var candidate = rawColor.StartsWith('#') ? rawColor : "#" + rawColor;
                if (candidate.Length == 7 && WpfColorConverter.ConvertFromString(candidate) is WpfColor parsedColor)
                {
                    ColorPreviewBadge.Background = new SolidColorBrush(parsedColor);
                    return;
                }
            }
            catch
            {
                // Keep fallback color while user is typing
            }
        }

        if (TryFindResource("PrimaryBrush") is WpfBrush fallbackBrush)
        {
            ColorPreviewBadge.Background = fallbackBrush;
        }
    }

    private void ShowForm(CategorySummary? categoryToEdit)
    {
        _editingCategory = categoryToEdit;

        if (categoryToEdit == null)
        {
            FormTitleTextBlock.Text = "إضافة تصنيف جديد";
            CategoryNameTextBox.Text = string.Empty;
            DescriptionTextBox.Text = string.Empty;
            SlaTargetDaysTextBox.Text = string.Empty;
            ColorCodeTextBox.Text = CaseService.DefaultCategoryColorCode;
            IsActiveCheckBox.IsChecked = true;
            IsActiveCheckBox.IsEnabled = false;
            SaveCategoryButtonTextBlock.Text = "إضافة";
        }
        else
        {
            FormTitleTextBlock.Text = $"تعديل التصنيف: {categoryToEdit.CategoryName}";
            CategoryNameTextBox.Text = categoryToEdit.CategoryName;
            DescriptionTextBox.Text = categoryToEdit.Description ?? string.Empty;
            SlaTargetDaysTextBox.Text = categoryToEdit.SlaTargetDays.HasValue
                ? categoryToEdit.SlaTargetDays.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty;
            ColorCodeTextBox.Text = string.IsNullOrWhiteSpace(categoryToEdit.ColorCode)
                ? CaseService.DefaultCategoryColorCode
                : categoryToEdit.ColorCode;
            IsActiveCheckBox.IsChecked = categoryToEdit.IsActive;
            IsActiveCheckBox.IsEnabled = true;
            SaveCategoryButtonTextBlock.Text = "تحديث";
        }

        ValidationHelper.ClearValidationError(CategoryNameTextBox);
        ValidationHelper.ClearValidationError(SlaTargetDaysTextBox);
        CategoryFormPanel.Visibility = Visibility.Visible;
        UpdateColorPreview();
        CategoryNameTextBox.Focus();
    }

    private void HideForm()
    {
        _editingCategory = null;
        CategoryFormPanel.Visibility = Visibility.Collapsed;
    }

    private void AddCategoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_currentUserSession.IsAdmin)
        {
            WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ShowForm(null);
    }

    private void EditCategoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_currentUserSession.IsAdmin)
        {
            WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (CategoriesDataGrid.SelectedItem is not CategorySummary selected)
        {
            WpfMessageBox.Show("يرجى اختيار تصنيف للتعديل أولاً.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ShowForm(selected);
    }

    private void CategoriesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WpfVisualTreeHelper.FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        if (CategoriesDataGrid.SelectedItem is CategorySummary selected)
        {
            ShowForm(selected);
        }
    }


    private void CategoriesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateActionButtonsState();
    }

    private void ColorSwatch_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button button && button.Tag is string hex)
        {
            ColorCodeTextBox.Text = hex;
            UpdateColorPreview();
        }
    }

    private void FormField_Changed(object sender, TextChangedEventArgs e)
    {
        if (sender == CategoryNameTextBox)
        {
            ValidationHelper.ClearValidationError(CategoryNameTextBox);
        }
        else if (sender == SlaTargetDaysTextBox)
        {
            ValidationHelper.ClearValidationError(SlaTargetDaysTextBox);
        }

        UpdateColorPreview();
    }

    private async void SaveCategoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isActionInProgress)
        {
            return;
        }

        if (!_currentUserSession.IsAdmin)
        {
            WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var name = CategoryNameTextBox.Text?.Trim() ?? string.Empty;
        if (!ValidationHelper.ValidateRequiredField(CategoryNameTextBox, "اسم التصنيف"))
        {
            ValidationHelper.FocusFirstInvalidControl(CategoryNameTextBox);
            return;
        }

        int? slaTargetDays = null;
        var rawSlaText = SlaTargetDaysTextBox.Text?.Trim();
        if (!string.IsNullOrWhiteSpace(rawSlaText))
        {
            var normalizedDigits = CaseNumberHelper.NormalizeDigits(rawSlaText);
            if (!int.TryParse(normalizedDigits, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsedDays))
            {
                ValidationHelper.SetFieldError(SlaTargetDaysTextBox, "يرجى إدخال عدد أيام صحيح بين 1 و 365 أو ترك الحقل فارغاً.");
                ValidationHelper.FocusFirstInvalidControl(SlaTargetDaysTextBox);
                return;
            }

            var (slaValid, slaError) = CaseSlaHelper.ValidateSlaTargetDays(parsedDays);
            if (!slaValid)
            {
                ValidationHelper.SetFieldError(SlaTargetDaysTextBox, slaError ?? "قيمة SLA غير صالحة.");
                ValidationHelper.FocusFirstInvalidControl(SlaTargetDaysTextBox);
                return;
            }

            slaTargetDays = parsedDays;
        }

        var description = DescriptionTextBox.Text?.Trim();
        var colorCode = ColorCodeTextBox.Text?.Trim();
        var isActive = IsActiveCheckBox.IsChecked ?? true;
        var actorId = _currentUserSession.CurrentUserId;

        _isActionInProgress = true;
        try
        {
            using (BusyScope.Enter(SaveCategoryButton, CancelFormButton))
            {
                if (_editingCategory == null)
                {
                    await _caseService.CreateCategoryAsync(name, description, colorCode, actorId, slaTargetDays);
                    _notificationService.ShowNotification($"تمت إضافة التصنيف '{name}' بنجاح", NotificationType.Success);
                }
                else
                {
                    await _caseService.UpdateCategoryAsync(_editingCategory.Id, name, description, colorCode, isActive, actorId, slaTargetDays);
                    _notificationService.ShowNotification($"تم تحديث التصنيف '{name}' بنجاح", NotificationType.Success);
                }

                HasChanges = true;
                HideForm();
                await LoadCategoriesAsync();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر الحفظ", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _notificationService.ShowNotification($"خطأ أثناء حفظ التصنيف: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            _isActionInProgress = false;
            if (_pendingDemotionClose && !_currentUserSession.IsAdmin && !_isClosingDueToDemotion && IsLoaded)
            {
                _isClosingDueToDemotion = true;
                Close();
            }
        }
    }

    private void CancelFormButton_Click(object sender, RoutedEventArgs e)
    {
        HideForm();
    }

    private async void ToggleActiveButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_currentUserSession.IsAdmin)
        {
            WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (CategoriesDataGrid.SelectedItem is not CategorySummary selected)
        {
            WpfMessageBox.Show("يرجى اختيار تصنيف لتغيير حالته أولاً.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var targetActive = !selected.IsActive;
        var actionLabel = targetActive ? "إعادة تفعيل" : "تعطيل (أرشفة)";
        var confirmMsg = targetActive
            ? $"هل تريد إعادة تفعيل التصنيف '{selected.CategoryName}' ليظهر مجدداً عند إضافة الشكاوى الجديدة؟"
            : $"هل تريد تعطيل (أرشفة) التصنيف '{selected.CategoryName}'؟\nلن يظهر عند إضافة شكاوى جديدة، لكن ستظل جميع الشكاوى المرتبطة به ({selected.CaseCount} شكوى) محفوظة دون أي تغيير.";

        var confirmed = ArabicConfirmDialog.Confirm(
            this,
            $"تأكيد {actionLabel}",
            confirmMsg,
            confirmButtonText: targetActive ? "نعم، إعادة تفعيل" : "نعم، تعطيل",
            cancelButtonText: "إلغاء",
            tone: targetActive ? ArabicConfirmTone.Question : ArabicConfirmTone.Warning,
            isDestructive: !targetActive);

        if (!confirmed)
        {
            return;
        }

        try
        {
            using (BusyScope.Enter(ToggleActiveButton, DeleteCategoryButton, EditCategoryButton))
            {
                await _caseService.ToggleCategoryActiveAsync(selected.Id, targetActive, _currentUserSession.CurrentUserId);
                HasChanges = true;
                _notificationService.ShowNotification(
                    targetActive
                        ? $"تم إعادة تفعيل التصنيف '{selected.CategoryName}' بنجاح"
                        : $"تم تعطيل (أرشفة) التصنيف '{selected.CategoryName}' بنجاح",
                    NotificationType.Success);
                await LoadCategoriesAsync();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر تغيير حالة التصنيف", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _notificationService.ShowNotification($"خطأ أثناء تغيير حالة التصنيف: {ex.Message}", NotificationType.Error);
        }
    }

    private async void DeleteCategoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isActionInProgress)
        {
            return;
        }

        if (!_currentUserSession.IsAdmin)
        {
            WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (CategoriesDataGrid.SelectedItem is not CategorySummary selected)
        {
            WpfMessageBox.Show("يرجى اختيار تصنيف للحذف أولاً.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (selected.CaseCount > 0)
        {
            WpfMessageBox.Show(
                $"لا يمكن حذف التصنيف '{selected.CategoryName}' لأنه مرتبط بـ {selected.CaseCount} شكوى حالياً.\n\nيُنصح بتعطيله (أرشفته) بدلاً من الحذف للحفاظ على الشكاوى السابقة.",
                "لا يمكن الحذف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        _isActionInProgress = true;
        try
        {
            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد الحذف",
                $"هل أنت متأكد من حذف التصنيف '{selected.CategoryName}' نهائياً؟\n(لا توجد أي شكاوى مرتبطة به حالياً).",
                confirmButtonText: "نعم، حذف نهائي",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Danger,
                isDestructive: true);

            if (!confirmed)
            {
                return;
            }

            using (BusyScope.Enter(DeleteCategoryButton, ToggleActiveButton, EditCategoryButton))
            {
                await _caseService.DeleteCategoryAsync(selected.Id, _currentUserSession.CurrentUserId);
                HasChanges = true;
                if (_editingCategory?.Id == selected.Id)
                {
                    HideForm();
                }
                _notificationService.ShowNotification($"تم حذف التصنيف '{selected.CategoryName}' بنجاح", NotificationType.Success);
                await LoadCategoriesAsync();
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException)
        {
            WpfMessageBox.Show(ex.Message, "تعذر الحذف", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            _notificationService.ShowNotification($"خطأ أثناء حذف التصنيف: {ex.Message}", NotificationType.Error);
        }
        finally
        {
            _isActionInProgress = false;
        }
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplySearchFilter();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadCategoriesAsync();
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = HasChanges;
        Close();
    }
}
