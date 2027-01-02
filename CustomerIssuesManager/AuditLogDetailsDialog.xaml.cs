using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Text;
using System.Windows;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class AuditLogDetailsDialog : Window
{
    private readonly AuditLog _auditLog;
    private readonly string? _caseDisplayLabel;
    private AuditDiffResult _currentDiff = new();

    public AuditLogDetailsDialog(AuditLog auditLog, string? caseDisplayLabel = null)
        : this(auditLog, caseDisplayLabel, testResources: null)
    {
    }

    internal AuditLogDetailsDialog(AuditLog auditLog, string? caseDisplayLabel, ResourceDictionary? testResources)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        using (StaTestResourceContext.Push(testResources))
        {
            InitializeComponent();
        }

        _auditLog = auditLog ?? throw new ArgumentNullException(nameof(auditLog));
        _caseDisplayLabel = caseDisplayLabel;

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += AuditLogDetailsDialog_Loaded;
        PreviewKeyDown += AuditLogDetailsDialog_PreviewKeyDown;
    }

    private void AuditLogDetailsDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        PopulateMetadata();
        RefreshDiffView();
    }

    private void AuditLogDetailsDialog_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void PopulateMetadata()
    {
        ActionTypeTextBlock.Text = AuditLogDiffHelper.GetArabicActionTypeLabel(_auditLog.ActionType);
        TimestampTextBlock.Text = DateDisplayFormatter.FormatDateTimeWithSeconds(_auditLog.Timestamp, "—");

        var performer = !string.IsNullOrWhiteSpace(_auditLog.PerformedByName)
            ? _auditLog.PerformedByName.Trim()
            : (!string.IsNullOrWhiteSpace(_auditLog.PerformedBy?.Name) ? _auditLog.PerformedBy.Name.Trim() : "غير محدد");
        PerformedByTextBlock.Text = performer;

        if (!string.IsNullOrWhiteSpace(_caseDisplayLabel))
        {
            CaseScopeTextBlock.Text = _caseDisplayLabel;
        }
        else if (_auditLog.CaseId.HasValue)
        {
            CaseScopeTextBlock.Text = $"شكوى رقم #{_auditLog.CaseId.Value}";
        }
        else
        {
            CaseScopeTextBlock.Text = "نظام عام (غير مرتبط بشكوى محددة)";
        }

        DescriptionTextBlock.Text = string.IsNullOrWhiteSpace(_auditLog.ActionDescription)
            ? "—"
            : _auditLog.ActionDescription.Trim();

        bool hasBothSides = !string.IsNullOrWhiteSpace(_auditLog.OldValues) &&
                            !string.IsNullOrWhiteSpace(_auditLog.NewValues);
        IncludeUnchangedCheckBox.Visibility = hasBothSides ? Visibility.Visible : Visibility.Collapsed;
    }

    private void RefreshDiffView()
    {
        bool includeUnchanged = IncludeUnchangedCheckBox.IsChecked == true;
        _currentDiff = AuditLogDiffHelper.ComputeDiff(_auditLog.OldValues, _auditLog.NewValues, includeUnchanged);

        if (_currentDiff.IsLegacyNonJson)
        {
            DiffDataGrid.Visibility = Visibility.Collapsed;
            NoDiffDataPanel.Visibility = Visibility.Collapsed;
            LegacyFallbackPanel.Visibility = Visibility.Visible;
            IncludeUnchangedCheckBox.Visibility = Visibility.Collapsed;

            DiffSummaryNoteTextBlock.Text = _currentDiff.SummaryNote ?? "بيانات نصية قديمة";
            RawOldValuesTextBox.Text = string.IsNullOrWhiteSpace(_currentDiff.RawOldValues)
                ? "(لا يوجد)"
                : _currentDiff.RawOldValues;
            RawNewValuesTextBox.Text = string.IsNullOrWhiteSpace(_currentDiff.RawNewValues)
                ? "(لا يوجد)"
                : _currentDiff.RawNewValues;
            return;
        }

        LegacyFallbackPanel.Visibility = Visibility.Collapsed;

        if (_currentDiff.Rows.Count == 0)
        {
            DiffDataGrid.Visibility = Visibility.Collapsed;
            NoDiffDataPanel.Visibility = Visibility.Visible;
            NoDiffDataMessageTextBlock.Text = _currentDiff.SummaryNote ?? "لا توجد بيانات تفصيلية مسجلة لهذه الحركة.";
            DiffSummaryNoteTextBlock.Text = "جدول الفروق التفصيلي";
            return;
        }

        NoDiffDataPanel.Visibility = Visibility.Collapsed;
        DiffDataGrid.Visibility = Visibility.Visible;
        DiffDataGrid.ItemsSource = null;
        DiffDataGrid.ItemsSource = _currentDiff.Rows;

        DiffSummaryNoteTextBlock.Text = !string.IsNullOrWhiteSpace(_currentDiff.SummaryNote)
            ? _currentDiff.SummaryNote
            : $"تفاصيل التغييرات ({_currentDiff.Rows.Count} حقل)";
    }

    private void IncludeUnchangedCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            RefreshDiffView();
        }
    }

    private void CopyDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"نوع الإجراء: {ActionTypeTextBlock.Text}");
            sb.AppendLine($"التاريخ والوقت: {TimestampTextBlock.Text}");
            sb.AppendLine($"نُفذ بواسطة: {PerformedByTextBlock.Text}");
            sb.AppendLine($"النطاق / الشكوى: {CaseScopeTextBlock.Text}");
            sb.AppendLine($"الوصف: {DescriptionTextBlock.Text}");
            sb.AppendLine();

            if (_currentDiff.IsLegacyNonJson)
            {
                sb.AppendLine("القيم القديمة:");
                sb.AppendLine(RawOldValuesTextBox.Text);
                sb.AppendLine();
                sb.AppendLine("القيم الجديدة:");
                sb.AppendLine(RawNewValuesTextBox.Text);
            }
            else if (_currentDiff.Rows.Count > 0)
            {
                sb.AppendLine("التفاصيل:");
                foreach (var row in _currentDiff.Rows)
                {
                    sb.AppendLine($"- {row.FieldLabel} [{row.ChangeTypeArabic}]: {row.OldValue} -> {row.NewValue}");
                }
            }

            if (Services.ClipboardHelper.TrySetText(sb.ToString(), out var clipboardError))
            {
                WpfMessageBox.Show("تم نسخ تفاصيل حركة سجل التدقيق إلى الحافظة.", "تم النسخ", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                WpfMessageBox.Show(clipboardError ?? "تعذر النسخ إلى الحافظة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"تعذر نسخ التفاصيل:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
