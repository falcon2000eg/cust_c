using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.ViewModels;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace CustomerIssuesManager.Controls;

public partial class CaseAttachmentsPanel : System.Windows.Controls.UserControl
{
    public CaseAttachmentsPanel()
    {
        if (StaTestResourceContext.Current is { } testResources)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        InitializeComponent();
    }

    internal CaseAttachmentsPanel(ResourceDictionary resources)
    {
        Resources.MergedDictionaries.Add(resources);
        InitializeComponent();
    }

    public Func<bool>? CanAcceptFileDrop { get; set; }
    public Func<IReadOnlyList<Correspondence>>? GetAvailableCorrespondences { get; set; }

    public event EventHandler? AttachRequested;
    public event EventHandler? PasteClipboardImageRequested;
    public event EventHandler? OpenFileRequested;
    public event EventHandler? OpenLocationRequested;
    public event EventHandler? DetailsRequested;
    public event EventHandler? EditDescriptionRequested;
    public event EventHandler? MoveRequested;
    public event EventHandler? OpenCaseFolderRequested;
    public event EventHandler? BackupZipRequested;
    public event EventHandler? DeleteRequested;
    public event EventHandler<(Attachment Attachment, Correspondence TargetCorrespondence)>? LinkToCorrespondenceRequested;
    public event EventHandler<Attachment>? UnlinkFromCorrespondenceRequested;
    public event EventHandler? AttachmentSelectionChanged;
    public event EventHandler? AttachmentDoubleClicked;
    public event EventHandler<Attachment>? EnterKeyOpenRequested;
    public event EventHandler<System.Windows.DragEventArgs>? FilesDropped;

    public Attachment? SelectedAttachment => AttachmentsDataGrid.SelectedItem as Attachment;

    internal System.Windows.Controls.Button AttachActionButton => AttachButton;
    internal System.Windows.Controls.Button PasteImageActionButton => PasteClipboardImageButton;
    internal System.Windows.Controls.Button MoveActionButton => MoveAttachmentButton;
    internal System.Windows.Controls.Button BackupZipActionButton => BackupAttachmentsZipButton;
    internal System.Windows.Controls.Button DeleteActionButton => DeleteAttachmentButton;

    public void BindAttachments(IReadOnlyList<Attachment> attachments, string emptyTitle, string emptyHint)
    {
        AttachmentsDataGrid.ItemsSource = null;
        AttachmentsDataGrid.ItemsSource = attachments;
        UpdateEmptyState(attachments.Count, emptyTitle, emptyHint);
    }

    public void ClearItems(string emptyTitle, string emptyHint)
    {
        AttachmentsDataGrid.ItemsSource = null;
        UpdateEmptyState(0, emptyTitle, emptyHint);
    }

    public void UpdateEmptyState(int count, string emptyTitle, string emptyHint)
    {
        if (count > 0)
        {
            AttachmentsEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        AttachmentsEmptyStateTitleTextBlock.Text = emptyTitle;
        AttachmentsEmptyStateHintTextBlock.Text = emptyHint;
        AttachmentsEmptyStatePanel.Visibility = Visibility.Visible;
    }

    public void ApplyActionState(CaseActionControlState state)
    {
        ArgumentNullException.ThrowIfNull(state);

        AttachButton.IsEnabled = state.HasSavedCase;
        AttachButton.ToolTip = state.AttachButtonToolTip;

        PasteClipboardImageButton.IsEnabled = state.HasSavedCase;
        PasteClipboardImageButton.ToolTip = state.HasSavedCase
            ? "لصق صورة محفوظة في الحافظة كمرفق لهذه الشكوى (Ctrl+V)"
            : "اختر شكوى من القائمة أولاً للصق صورة من الحافظة";

        OpenCaseFolderButton.IsEnabled = state.HasSavedCase;
        OpenCaseFolderButton.ToolTip = state.OpenCaseFolderButtonToolTip;

        BackupAttachmentsZipButton.IsEnabled = state.HasSavedCase;
        BackupAttachmentsZipButton.ToolTip = state.BackupAttachmentsZipButtonToolTip;

        OpenAttachmentFileButton.IsEnabled = state.HasAttachmentSelection;
        OpenAttachmentFileButton.ToolTip = state.OpenAttachmentFileButtonToolTip;

        OpenAttachmentLocationButton.IsEnabled = state.HasAttachmentSelection;
        OpenAttachmentLocationButton.ToolTip = state.OpenAttachmentLocationButtonToolTip;

        AttachmentDetailsButton.IsEnabled = state.HasAttachmentSelection;
        AttachmentDetailsButton.ToolTip = state.AttachmentDetailsButtonToolTip;

        MoveAttachmentButton.IsEnabled = state.HasAttachmentSelection;
        MoveAttachmentButton.ToolTip = state.MoveAttachmentButtonToolTip;

        DeleteAttachmentButton.IsEnabled = state.HasAttachmentSelection;
        DeleteAttachmentButton.ToolTip = state.DeleteAttachmentButtonToolTip;
    }

    private void AttachButton_Click(object sender, RoutedEventArgs e) => AttachRequested?.Invoke(this, EventArgs.Empty);
    private void PasteClipboardImageButton_Click(object sender, RoutedEventArgs e) => PasteClipboardImageRequested?.Invoke(this, EventArgs.Empty);
    private void OpenAttachmentFileButton_Click(object sender, RoutedEventArgs e) => OpenFileRequested?.Invoke(this, EventArgs.Empty);
    private void OpenAttachmentLocationButton_Click(object sender, RoutedEventArgs e) => OpenLocationRequested?.Invoke(this, EventArgs.Empty);
    private void AttachmentDetailsButton_Click(object sender, RoutedEventArgs e) => DetailsRequested?.Invoke(this, EventArgs.Empty);
    private void EditDescriptionMenuItem_Click(object sender, RoutedEventArgs e) => EditDescriptionRequested?.Invoke(this, EventArgs.Empty);
    private void MoveAttachmentButton_Click(object sender, RoutedEventArgs e) => MoveRequested?.Invoke(this, EventArgs.Empty);
    private void OpenCaseFolderButton_Click(object sender, RoutedEventArgs e) => OpenCaseFolderRequested?.Invoke(this, EventArgs.Empty);
    private void BackupAttachmentsZipButton_Click(object sender, RoutedEventArgs e) => BackupZipRequested?.Invoke(this, EventArgs.Empty);
    private void DeleteAttachmentButton_Click(object sender, RoutedEventArgs e) => DeleteRequested?.Invoke(this, EventArgs.Empty);

    private void AttachmentsDataGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var selected = SelectedAttachment;
        if (EditDescriptionMenuItem != null)
        {
            EditDescriptionMenuItem.IsEnabled = selected != null;
        }
        if (UnlinkFromCorrespondenceMenuItem != null)
        {
            UnlinkFromCorrespondenceMenuItem.IsEnabled = selected?.IsLinkedToCorrespondence == true;
        }

        if (LinkToCorrespondenceMenuItem == null)
        {
            return;
        }

        LinkToCorrespondenceMenuItem.Items.Clear();
        if (selected == null)
        {
            LinkToCorrespondenceMenuItem.IsEnabled = false;
            return;
        }

        var correspondences = GetAvailableCorrespondences?.Invoke() ?? Array.Empty<Correspondence>();
        var candidates = correspondences
            .Where(c => c.Id > 0 && c.Id != selected.CorrespondenceId)
            .OrderBy(c => c.YearlySequenceNumber, StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0)
        {
            LinkToCorrespondenceMenuItem.IsEnabled = false;
            return;
        }

        LinkToCorrespondenceMenuItem.IsEnabled = true;
        foreach (var corr in candidates)
        {
            var label = !string.IsNullOrWhiteSpace(corr.ManualReferenceNumber)
                ? $"{corr.YearlySequenceNumber} ({corr.ManualReferenceNumber})"
                : corr.YearlySequenceNumber;
            if (!string.IsNullOrWhiteSpace(corr.Subject))
            {
                label += $" — {corr.Subject}";
            }

            var subItem = new MenuItem
            {
                Header = label,
                ToolTip = "ربط هذا المرفق بهذه المراسلة"
            };
            subItem.Click += (_, _) => LinkToCorrespondenceRequested?.Invoke(this, (selected, corr));
            LinkToCorrespondenceMenuItem.Items.Add(subItem);
        }
    }

    private void UnlinkFromCorrespondenceMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (SelectedAttachment is Attachment attachment && attachment.IsLinkedToCorrespondence)
        {
            UnlinkFromCorrespondenceRequested?.Invoke(this, attachment);
        }
    }

    private void AttachmentsDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        AttachmentSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void AttachmentsDataGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        // Only intercept Enter on a selected attachment row; allow all window shortcuts (Ctrl+S, F5, Esc, etc.) to bubble
        if (e.Key == Key.Enter && AttachmentsDataGrid.SelectedItem is Attachment attachment)
        {
            e.Handled = true;
            EnterKeyOpenRequested?.Invoke(this, attachment);
        }
    }

    private void AttachmentsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WpfVisualTreeHelper.FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        AttachmentDoubleClicked?.Invoke(this, EventArgs.Empty);
    }

    private void AttachmentsDropTarget_PreviewDragEnter(object sender, System.Windows.DragEventArgs e)
    {
        bool canAccept = (CanAcceptFileDrop?.Invoke() ?? false) &&
                         e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop);
        SetDropHighlight(canAccept);
    }

    private void AttachmentsDropTarget_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        bool canAccept = (CanAcceptFileDrop?.Invoke() ?? false) &&
                         e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop);
        SetDropHighlight(canAccept);
        e.Effects = canAccept ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private void AttachmentsDropTarget_DragLeave(object sender, System.Windows.DragEventArgs e)
    {
        SetDropHighlight(false);
    }

    private void AttachmentsDropTarget_Drop(object sender, System.Windows.DragEventArgs e)
    {
        SetDropHighlight(false);
        e.Handled = true;
        FilesDropped?.Invoke(this, e);
    }

    private void SetDropHighlight(bool active)
    {
        if (AttachmentsDropBorder == null)
        {
            return;
        }

        AttachmentsDropBorder.BorderBrush = active
            ? (TryFindResource("PrimaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.DodgerBlue)
            : System.Windows.Media.Brushes.Transparent;
    }

}
