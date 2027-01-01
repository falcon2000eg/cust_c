using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.ViewModels;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CustomerIssuesManager.Controls;

public partial class CaseAuditLogPanel : System.Windows.Controls.UserControl
{
    public CaseAuditLogPanel()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
    }

    internal CaseAuditLogPanel(ResourceDictionary resources)
    {
        Resources.MergedDictionaries.Add(resources);
        InitializeComponent();
    }

    public event EventHandler? ViewDetailsRequested;
    public event EventHandler? AuditLogSelectionChanged;
    public event EventHandler? AuditLogDoubleClicked;

    public AuditLog? SelectedAuditLog => AuditLogDataGrid.SelectedItem as AuditLog;

    public void BindAuditLogs(IReadOnlyList<AuditLog> auditLogs, string emptyTitle, string emptyHint)
    {
        AuditLogDataGrid.ItemsSource = null;
        AuditLogDataGrid.ItemsSource = auditLogs;
        UpdateEmptyState(auditLogs.Count, emptyTitle, emptyHint);
    }

    public void ClearItems(string emptyTitle, string emptyHint)
    {
        AuditLogDataGrid.ItemsSource = null;
        UpdateEmptyState(0, emptyTitle, emptyHint);
    }

    public void UpdateEmptyState(int count, string emptyTitle, string emptyHint)
    {
        if (count > 0)
        {
            AuditLogEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        AuditLogEmptyStateTitleTextBlock.Text = emptyTitle;
        AuditLogEmptyStateHintTextBlock.Text = emptyHint;
        AuditLogEmptyStatePanel.Visibility = Visibility.Visible;
    }

    public void ApplyActionState(CaseActionControlState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        ViewCaseAuditDetailsButton.IsEnabled = state.HasAuditSelection;
        ViewCaseAuditDetailsButton.ToolTip = state.ViewCaseAuditDetailsButtonToolTip;
    }

    private void ViewCaseAuditDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        ViewDetailsRequested?.Invoke(this, EventArgs.Empty);
    }

    private void AuditLogDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        AuditLogSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AuditLogDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        AuditLogDoubleClicked?.Invoke(this, EventArgs.Empty);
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
