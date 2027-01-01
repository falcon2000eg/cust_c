using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.ViewModels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CustomerIssuesManager.Controls;

public partial class CaseCorrespondencesPanel : System.Windows.Controls.UserControl
{
    public CaseCorrespondencesPanel()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
    }

    internal CaseCorrespondencesPanel(ResourceDictionary resources)
    {
        Resources.MergedDictionaries.Add(resources);
        InitializeComponent();
    }

    public event EventHandler? AddRequested;
    public event EventHandler? EditRequested;
    public event EventHandler? DeleteRequested;
    public event EventHandler? ExportPdfRequested;
    public event EventHandler? CorrespondenceSelectionChanged;
    public event EventHandler? CorrespondenceDoubleClicked;

    public Correspondence? SelectedCorrespondence => CorrespondencesDataGrid.SelectedItem as Correspondence;

    internal System.Windows.Controls.Button AddActionButton => AddCorrespondenceButton;
    internal System.Windows.Controls.Button EditActionButton => EditCorrespondenceButton;
    internal System.Windows.Controls.Button DeleteActionButton => DeleteCorrespondenceButton;
    internal System.Windows.Controls.Button ExportPdfActionButton => ExportCaseCorrespondencesPdfButton;

    public void BindCorrespondences(IReadOnlyList<Correspondence> correspondences, string emptyTitle, string emptyHint)
    {
        CorrespondencesDataGrid.ItemsSource = null;
        CorrespondencesDataGrid.ItemsSource = correspondences;
        UpdateEmptyState(correspondences.Count, emptyTitle, emptyHint);
    }

    public void ClearItems(string emptyTitle, string emptyHint)
    {
        CorrespondencesDataGrid.ItemsSource = null;
        UpdateEmptyState(0, emptyTitle, emptyHint);
    }

    public void UpdateEmptyState(int count, string emptyTitle, string emptyHint)
    {
        if (count > 0)
        {
            CorrespondencesEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        CorrespondencesEmptyStateTitleTextBlock.Text = emptyTitle;
        CorrespondencesEmptyStateHintTextBlock.Text = emptyHint;
        CorrespondencesEmptyStatePanel.Visibility = Visibility.Visible;
    }

    public void ApplyActionState(CaseActionControlState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        AddCorrespondenceButton.IsEnabled = state.HasSavedCase;
        AddCorrespondenceButton.ToolTip = state.AddCorrespondenceButtonToolTip;

        EditCorrespondenceButton.IsEnabled = state.HasCorrespondenceSelection;
        EditCorrespondenceButton.ToolTip = state.EditCorrespondenceButtonToolTip;

        DeleteCorrespondenceButton.IsEnabled = state.HasCorrespondenceSelection;
        DeleteCorrespondenceButton.ToolTip = state.DeleteCorrespondenceButtonToolTip;

        ExportCaseCorrespondencesPdfButton.IsEnabled = state.HasSavedCase;
        ExportCaseCorrespondencesPdfButton.ToolTip = state.ExportCaseCorrespondencesPdfButtonToolTip;
    }

    public bool SelectAndScrollTo(int correspondenceId)
    {
        var match = CorrespondencesDataGrid.Items
            .OfType<Correspondence>()
            .FirstOrDefault(c => c.Id == correspondenceId);

        if (match == null)
        {
            return false;
        }

        CorrespondencesDataGrid.SelectedItem = match;
        CorrespondencesDataGrid.ScrollIntoView(match);
        CorrespondencesDataGrid.Focus();
        return true;
    }

    private void AddCorrespondenceButton_Click(object sender, RoutedEventArgs e) => AddRequested?.Invoke(this, EventArgs.Empty);
    private void EditCorrespondenceButton_Click(object sender, RoutedEventArgs e) => EditRequested?.Invoke(this, EventArgs.Empty);
    private void DeleteCorrespondenceButton_Click(object sender, RoutedEventArgs e) => DeleteRequested?.Invoke(this, EventArgs.Empty);
    private void ExportCaseCorrespondencesPdfButton_Click(object sender, RoutedEventArgs e) => ExportPdfRequested?.Invoke(this, EventArgs.Empty);

    private void CorrespondencesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        CorrespondenceSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CorrespondencesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        CorrespondenceDoubleClicked?.Invoke(this, EventArgs.Empty);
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
