using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class AuditLogWindow : Window
{
    private sealed class ActionFilterOption
    {
        public string? RawActionType { get; init; }
        public string DisplayName { get; init; } = string.Empty;
        public override string ToString() => DisplayName;
    }

    private sealed class UserFilterOption
    {
        public int? EmployeeId { get; init; }
        public string DisplayName { get; init; } = string.Empty;
        public override string ToString() => DisplayName;
    }

    private sealed class AuditLogRowView
    {
        public required AuditLog Source { get; init; }
        public string TimestampDisplay => DateDisplayFormatter.FormatDateTimeWithSeconds(Source.Timestamp, "—");
        public string ActionDisplay => AuditLogDiffHelper.GetArabicActionTypeLabel(Source.ActionType);
        public string ScopeDisplay => Source.CaseId.HasValue ? $"شكوى #{Source.CaseId.Value}" : "نظام عام";
        public string PerformerDisplay => !string.IsNullOrWhiteSpace(Source.PerformedByName)
            ? Source.PerformedByName.Trim()
            : (!string.IsNullOrWhiteSpace(Source.PerformedBy?.Name) ? Source.PerformedBy.Name.Trim() : "غير محدد");
        public string DescriptionDisplay => string.IsNullOrWhiteSpace(Source.ActionDescription)
            ? "—"
            : Source.ActionDescription.Trim();
    }

    private readonly ICaseService _caseService;
    private readonly IEmployeeService _employeeService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly NotificationService _notificationService;
    private List<AuditLogRowView> _currentRows = new();
    private bool _isClosingDueToDemotion;

    public AuditLogWindow(
        ICaseService caseService,
        IEmployeeService employeeService,
        ICurrentUserSession currentUserSession)
    {
        InitializeComponent();
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _notificationService = new NotificationService(this);

        _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += AuditLogWindow_Loaded;
        Closed += AuditLogWindow_Closed;
        PreviewKeyDown += AuditLogWindow_PreviewKeyDown;
    }

    private void AuditLogWindow_Closed(object? sender, EventArgs e)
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

    private async void AuditLogWindow_Loaded(object sender, RoutedEventArgs e)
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
        await LoadFilterOptionsAsync();
        await LoadAuditLogsAsync();
    }

    private void AuditLogWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if ((ActionTypeComboBox?.IsDropDownOpen ?? false) ||
                (EmployeeComboBox?.IsDropDownOpen ?? false))
            {
                return;
            }

            e.Handled = true;
            Close();
        }
    }

    public async Task ReloadAfterDatabaseRestoreAsync()
    {
        await LoadFilterOptionsAsync();
        await LoadAuditLogsAsync();
    }

    public Task RefreshEmployeesAsync() => LoadFilterOptionsAsync();

    private async Task LoadFilterOptionsAsync()
    {
        try
        {
            var actionTypes = await _caseService.GetDistinctAuditActionTypesAsync();
            var employees = (await _employeeService.GetAllEmployeesAsync()).ToList();

            var previousAction = (ActionTypeComboBox.SelectedItem as ActionFilterOption)?.RawActionType;
            var previousEmployeeId = (EmployeeComboBox.SelectedItem as UserFilterOption)?.EmployeeId;

            var actionOptions = new List<ActionFilterOption>
            {
                new() { RawActionType = null, DisplayName = "الكل" }
            };
            foreach (var raw in actionTypes)
            {
                actionOptions.Add(new ActionFilterOption
                {
                    RawActionType = raw,
                    DisplayName = AuditLogDiffHelper.GetArabicActionTypeLabel(raw)
                });
            }

            var userOptions = new List<UserFilterOption>
            {
                new() { EmployeeId = null, DisplayName = "الكل" }
            };
            foreach (var emp in employees.OrderBy(e => e.Name, StringComparer.CurrentCulture))
            {
                userOptions.Add(new UserFilterOption
                {
                    EmployeeId = emp.Id,
                    DisplayName = emp.IsActive ? emp.Name : $"{emp.Name} (غير نشط)"
                });
            }

            ActionTypeComboBox.ItemsSource = actionOptions;
            ActionTypeComboBox.SelectedItem = actionOptions.FirstOrDefault(a =>
                string.Equals(a.RawActionType, previousAction, StringComparison.Ordinal)) ?? actionOptions[0];

            EmployeeComboBox.ItemsSource = userOptions;
            EmployeeComboBox.SelectedItem = userOptions.FirstOrDefault(u => u.EmployeeId == previousEmployeeId) ?? userOptions[0];
        }
        catch (Exception ex)
        {
            _notificationService.ShowNotification($"تعذر تحميل خيارات الفلترة: {ex.Message}", NotificationType.Error);
        }
    }

    private AuditLogQuery BuildCurrentQuery()
    {
        var selectedAction = ActionTypeComboBox.SelectedItem as ActionFilterOption;
        var selectedUser = EmployeeComboBox.SelectedItem as UserFilterOption;

        return new AuditLogQuery
        {
            SearchText = SearchTextBox.Text?.Trim(),
            ActionType = selectedAction?.RawActionType,
            PerformedById = selectedUser?.EmployeeId,
            FromDate = FromDatePicker.SelectedDate,
            ToDate = ToDatePicker.SelectedDate,
            MaxRows = AuditLogQuery.DefaultMaxRows
        };
    }

    private async Task LoadAuditLogsAsync()
    {
        if (FromDatePicker.SelectedDate.HasValue &&
            ToDatePicker.SelectedDate.HasValue &&
            FromDatePicker.SelectedDate.Value.Date > ToDatePicker.SelectedDate.Value.Date)
        {
            WpfMessageBox.Show(
                "تاريخ البداية (من تاريخ) يجب أن يكون أقدم من أو يساوي تاريخ النهاية (إلى تاريخ).",
                "نطاق تاريخ غير صالح",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        using var _ = BusyScope.Enter(SearchButton, ClearFiltersButton, RefreshButton, ExportCsvButton, ViewDetailsButton);
        try
        {
            var query = BuildCurrentQuery();
            var result = await _caseService.GetAuditLogsAsync(query);

            _currentRows = result.Logs
                .Select(l => new AuditLogRowView { Source = l })
                .ToList();

            await Dispatcher.InvokeAsync(() =>
            {
                AuditLogsDataGrid.ItemsSource = null;
                AuditLogsDataGrid.ItemsSource = _currentRows;
                AuditLogsEmptyStatePanel.Visibility = _currentRows.Count == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                if (result.IsTruncated)
                {
                    TruncationBannerTextBlock.Text =
                        $"تم عرض أحدث {_currentRows.Count} سجل فقط من إجمالي {result.TotalMatchingCount} سجل مطابق حفاظاً على الأداء. استخدم فلاتر التاريخ أو نوع الإجراء لتضييق النتائج.";
                    TruncationBanner.Visibility = Visibility.Visible;
                    SummaryTextBlock.Text = $"المعروض: {_currentRows.Count} من {result.TotalMatchingCount} سجل مطابق (انقر مرتين على أي سجل لعرض الفروق)";
                }
                else
                {
                    TruncationBanner.Visibility = Visibility.Collapsed;
                    SummaryTextBlock.Text = $"عدد السجلات المعروضة: {_currentRows.Count} (انقر مرتين على أي سجل لعرض الفروق)";
                }
            });
        }
        catch (Exception ex)
        {
            _notificationService.ShowNotification($"تعذر تحميل سجل التدقيق: {ex.Message}", NotificationType.Error);
        }
    }

    private void OpenSelectedDetails()
    {
        if (AuditLogsDataGrid.SelectedItem is not AuditLogRowView selectedRow)
        {
            WpfMessageBox.Show("يرجى اختيار سجل من الجدول أولاً لعرض تفاصيله.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var dialog = new AuditLogDetailsDialog(selectedRow.Source, selectedRow.ScopeDisplay)
        {
            Owner = this
        };
        dialog.ShowDialog();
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

    private void AuditLogsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        if (AuditLogsDataGrid.SelectedItem is AuditLogRowView)
        {
            OpenSelectedDetails();
        }
    }

    private void ViewDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        OpenSelectedDetails();
    }

    private async void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadAuditLogsAsync();
    }

    private async void SearchTextBox_KeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await LoadAuditLogsAsync();
        }
    }

    private async void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
    {
        SearchTextBox.Text = string.Empty;
        if (ActionTypeComboBox.Items.Count > 0) ActionTypeComboBox.SelectedIndex = 0;
        if (EmployeeComboBox.Items.Count > 0) EmployeeComboBox.SelectedIndex = 0;
        FromDatePicker.SelectedDate = null;
        ToDatePicker.SelectedDate = null;
        await LoadAuditLogsAsync();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await LoadFilterOptionsAsync();
        await LoadAuditLogsAsync();
    }

    private async void ExportCsvButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_currentUserSession.IsAdmin)
        {
            WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (_currentRows.Count == 0)
        {
            WpfMessageBox.Show("لا توجد سجلات معروضة حالياً للتصدير.", "لا توجد بيانات", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var saveDialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "تصدير سجل التدقيق (CSV)",
            Filter = "ملف CSV (*.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            FileName = $"audit_logs_{DateTime.Now:yyyyMMdd_HHmmss}.csv"
        };

        if (saveDialog.ShowDialog(this) != true)
        {
            return;
        }

        var filePath = saveDialog.FileName;
        var logsToExport = _currentRows.Select(r => r.Source).ToList();

        try
        {
            using (BusyScope.Enter(ExportCsvButton, RefreshButton, SearchButton))
            {
                await AuditLogDiffHelper.ExportAuditLogsToCsvAsync(logsToExport, filePath);

                await _caseService.LogSystemAuditAsync(
                    actionType: "تصدير بيانات",
                    actionDescription: $"تم تصدير {logsToExport.Count} سجل من سجل التدقيق بصيغة CSV",
                    oldValues: null,
                    newValues: new
                    {
                        ExportType = "AuditLog CSV",
                        RowCount = logsToExport.Count,
                        Scope = "سجل التدقيق المفلتر",
                        FileName = Path.GetFileName(filePath)
                    },
                    actorId: _currentUserSession.CurrentUserId);
            }

            WpfMessageBox.Show(
                $"تم تصدير {logsToExport.Count} سجل تدقيق بنجاح إلى:\n{filePath}",
                "تم التصدير بنجاح",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }
        catch (IOException)
        {
            WpfMessageBox.Show(
                "تعذر حفظ ملف التصدير لأن الملف مفتوح حالياً في برنامج آخر (مثل Excel). يرجى إغلاقه والمحاولة مرة أخرى.",
                "تعذر حفظ الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"حصل خطأ أثناء تصدير سجل التدقيق:\n{ex.Message}", "خطأ في التصدير", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
