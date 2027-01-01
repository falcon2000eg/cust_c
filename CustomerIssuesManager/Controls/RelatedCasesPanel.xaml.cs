using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CustomerIssuesManager.Controls;

public partial class RelatedCasesPanel : System.Windows.Controls.UserControl
{
    public RelatedCasesPanel()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
    }

    internal RelatedCasesPanel(ResourceDictionary resources)
    {
        Resources.MergedDictionaries.Add(resources);
        InitializeComponent();
    }

    public event EventHandler<RelatedCaseItem>? RelatedCaseActivated;

    public RelatedCaseItem? SelectedRelatedCase => RelatedCasesDataGrid.SelectedItem as RelatedCaseItem;

    public bool IsExpanded
    {
        get => RelatedCasesExpander.IsExpanded;
        set => RelatedCasesExpander.IsExpanded = value;
    }

    public void BindRelatedCases(IReadOnlyList<RelatedCaseItem> items)
    {
        var list = items ?? Array.Empty<RelatedCaseItem>();
        RelatedCasesDataGrid.ItemsSource = null;
        RelatedCasesDataGrid.ItemsSource = list;

        int count = list.Count;
        CountBadgeTextBlock.Text = count.ToString(CultureInfo.InvariantCulture);

        if (count > 0)
        {
            CountBadgeBorder.Background = TryFindResource("PrimaryBrush") as System.Windows.Media.Brush
                ?? CountBadgeBorder.Background;
            SummaryHintTextBlock.Text = "انقر مرتين على أي شكوى للانتقال إليها";
            RelatedCasesDataGrid.Visibility = Visibility.Visible;
            EmptyStateTextBlock.Visibility = Visibility.Collapsed;
        }
        else
        {
            CountBadgeBorder.Background = TryFindResource("SecondaryBrush") as System.Windows.Media.Brush
                ?? CountBadgeBorder.Background;
            SummaryHintTextBlock.Text = "لا توجد شكاوى مرتبطة";
            RelatedCasesDataGrid.Visibility = Visibility.Collapsed;
            EmptyStateTextBlock.Visibility = Visibility.Visible;
        }
    }

    public void Clear()
    {
        RelatedCasesDataGrid.ItemsSource = null;
        CountBadgeTextBlock.Text = "0";
        CountBadgeBorder.Background = TryFindResource("SecondaryBrush") as System.Windows.Media.Brush
            ?? CountBadgeBorder.Background;
        SummaryHintTextBlock.Text = string.Empty;
        RelatedCasesDataGrid.Visibility = Visibility.Collapsed;
        EmptyStateTextBlock.Visibility = Visibility.Visible;
        RelatedCasesExpander.IsExpanded = false;
    }

    private void RelatedCasesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        if (RelatedCasesDataGrid.SelectedItem is RelatedCaseItem item)
        {
            RelatedCaseActivated?.Invoke(this, item);
        }
    }

    private void RelatedCasesDataGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RelatedCasesDataGrid.SelectedItem is RelatedCaseItem item)
        {
            e.Handled = true;
            RelatedCaseActivated?.Invoke(this, item);
        }
    }

    private void OpenRelatedCaseMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (RelatedCasesDataGrid.SelectedItem is RelatedCaseItem item)
        {
            RelatedCaseActivated?.Invoke(this, item);
        }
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
