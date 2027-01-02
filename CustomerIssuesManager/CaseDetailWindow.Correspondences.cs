using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfControl = System.Windows.Controls.Control;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class CaseDetailWindow
{
    private async void AddCorrespondenceButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditMode || _isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        if (App.CurrentUser?.Id == null)
        {
            WpfMessageBox.Show(
                "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                "خطأ في المستخدم",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            var dialog = new CorrespondenceDialog(_caseService, _employeeService)
            {
                Owner = this
            };
            dialog.ConfigureAttachmentSupport(
                _currentCase!.Id,
                _caseService,
                _fileManagerService,
                App.CurrentUser.Id,
                _currentCase.Attachments?.ToList());

            if (dialog.ShowDialog() == true)
            {
                var correspondence = new Correspondence
                {
                    CaseId = _currentCase!.Id,
                    ManualReferenceNumber = dialog.ManualReferenceNumber,
                    Sender = dialog.Sender,
                    Receiver = dialog.Receiver,
                    Subject = dialog.Subject,
                    MessageContent = dialog.MessageContent,
                    SentDate = dialog.SentDate,
                    DateReceived = dialog.DateReceived,
                    ResponseContent = dialog.ResponseContent,
                    ResponseDate = dialog.ResponseDate,
                    RequiresReply = dialog.RequiresReply,
                    ExpectedReplyDate = dialog.ExpectedReplyDate,
                    CreatedById = dialog.SelectedAuthorEmployeeId,
                    CreatedDate = DateTime.Now
                };

                CorrespondenceAttachmentSyncResult? syncResult = null;
                using (BusyScope.Enter(AddCorrespondenceButton, EditCorrespondenceButton, OpenPaperOriginalButton, SaveButton))
                {
                    var savedCorr = await _caseService.AddCorrespondenceAsync(
                        correspondence,
                        App.CurrentUser.Id,
                        dialog.SelectedAuthorEmployeeId);

                    if (dialog.HasPendingAttachmentChanges)
                    {
                        syncResult = await CorrespondenceAttachmentSyncHelper.ApplyPendingChangesAsync(
                            _currentCase.Id,
                            savedCorr.Id,
                            App.CurrentUser.Id,
                            dialog.PendingUnlinkAttachmentIds,
                            dialog.PendingLinkAttachmentIds,
                            dialog.PendingNewAttachments,
                            _caseService,
                            _fileManagerService,
                            _timeProvider);
                    }

                    HasChildChanges = true;
                    await ReloadSavedChildCollectionsAsync();
                }

                if (syncResult?.HasFailures == true)
                {
                    WpfMessageBox.Show(
                        $"{syncResult.BuildArabicSummaryMessage()}\n\nتعذر تنفيذ بعض عمليات الأصل الورقي:\n{syncResult.BuildFailureDetailsMessage()}",
                        "حفظ جزئي للأصل الورقي",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else if (syncResult?.HasAnyChange == true)
                {
                    _notificationService.ShowSuccess(syncResult.BuildArabicSummaryMessage());
                }
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء إضافة المراسلة:\n{ex.Message}",
                "خطأ في إضافة المراسلة",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
        }
    }

    private async void EditCorrespondenceButton_Click(object sender, RoutedEventArgs e)
    {
        await EditSelectedCorrespondenceAsync(showSelectionWarning: true);
    }

    private async void CorrespondencesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WpfVisualTreeHelper.FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        await EditSelectedCorrespondenceAsync(showSelectionWarning: false);
    }

    private async Task EditSelectedCorrespondenceAsync(bool showSelectionWarning)
    {
        if (!IsEditMode || _isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        if (CorrespondencesDataGrid.SelectedItem is not Correspondence selected)
        {
            if (showSelectionWarning)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار مراسلة من الجدول للتعديل.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return;
        }

        if (App.CurrentUser?.Id == null)
        {
            WpfMessageBox.Show(
                "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                "خطأ في المستخدم",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            var dialog = new CorrespondenceDialog(_caseService, _employeeService);
            dialog.ConfigureAttachmentSupport(
                selected.CaseId,
                _caseService,
                _fileManagerService,
                App.CurrentUser.Id,
                _currentCase?.Attachments?.ToList());
            dialog.LoadForEdit(selected);
            dialog.Owner = this;

            if (dialog.ShowDialog() == true)
            {
                var payload = new Correspondence
                {
                    Id = selected.Id,
                    CaseId = selected.CaseId,
                    ManualReferenceNumber = dialog.ManualReferenceNumber,
                    Sender = dialog.Sender,
                    Receiver = dialog.Receiver,
                    Subject = dialog.Subject,
                    MessageContent = dialog.MessageContent,
                    DateReceived = dialog.DateReceived,
                    ResponseContent = dialog.ResponseContent,
                    ResponseDate = dialog.ResponseDate,
                    RequiresReply = dialog.RequiresReply,
                    ExpectedReplyDate = dialog.ExpectedReplyDate
                };

                CorrespondenceAttachmentSyncResult? syncResult = null;
                using (BusyScope.Enter(AddCorrespondenceButton, EditCorrespondenceButton, OpenPaperOriginalButton, SaveButton))
                {
                    await _caseService.UpdateCorrespondenceAsync(
                        payload,
                        App.CurrentUser.Id,
                        dialog.SelectedAuthorEmployeeId);

                    if (dialog.HasPendingAttachmentChanges)
                    {
                        syncResult = await CorrespondenceAttachmentSyncHelper.ApplyPendingChangesAsync(
                            selected.CaseId,
                            selected.Id,
                            App.CurrentUser.Id,
                            dialog.PendingUnlinkAttachmentIds,
                            dialog.PendingLinkAttachmentIds,
                            dialog.PendingNewAttachments,
                            _caseService,
                            _fileManagerService,
                            _timeProvider);
                    }

                    HasChildChanges = true;
                    await ReloadSavedChildCollectionsAsync();
                }

                if (syncResult?.HasFailures == true)
                {
                    WpfMessageBox.Show(
                        $"{syncResult.BuildArabicSummaryMessage()}\n\nتعذر تنفيذ بعض عمليات الأصل الورقي:\n{syncResult.BuildFailureDetailsMessage()}",
                        "حفظ جزئي للأصل الورقي",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else if (syncResult?.HasAnyChange == true)
                {
                    _notificationService.ShowSuccess(syncResult.BuildArabicSummaryMessage());
                }
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء تعديل المراسلة:\n{ex.Message}",
                "خطأ في تعديل المراسلة",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
        }
    }

    private async void OpenPaperOriginalButton_Click(object sender, RoutedEventArgs e)
    {
        if (CorrespondencesDataGrid.SelectedItem is Correspondence selected && selected.HasAttachments)
        {
            await OpenPaperOriginalsForCorrespondenceAsync(selected);
        }
    }

    private async void RowOpenPaperOriginalButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is System.Windows.Controls.Button { Tag: Correspondence row } && row.HasAttachments)
        {
            CorrespondencesDataGrid.SelectedItem = row;
            await OpenPaperOriginalsForCorrespondenceAsync(row);
        }
    }

    private async Task OpenPaperOriginalsForCorrespondenceAsync(Correspondence correspondence)
    {
        if (!IsEditMode || _isProcessingChildAction)
        {
            return;
        }

        try
        {
            var attachments = await _caseService.GetCorrespondenceAttachmentsAsync(correspondence.Id);
            if (attachments.Count == 0 && correspondence.Attachments != null && correspondence.Attachments.Count > 0)
            {
                attachments = correspondence.Attachments.ToList();
            }

            if (attachments.Count == 0)
            {
                _notificationService.ShowWarning("لا يوجد أصل ورقي مرتبط بهذه المراسلة حالياً.");
                return;
            }

            CorrespondenceAttachmentSyncHelper.OpenPaperOriginals(
                CorrespondencesDataGrid,
                attachments,
                _fileManagerService,
                () =>
                {
                    CorrespondencesDataGrid.SelectedItem = correspondence;
                    _ = EditSelectedCorrespondenceAsync(showSelectionWarning: false);
                });
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح الأصل الورقي للمراسلة:\n{ex.Message}",
                "خطأ في فتح الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void UpdateCorrespondencesEmptyState(bool isNewCase, int correspondenceCount)
    {
        if (CorrespondencesEmptyStatePanel == null)
        {
            return;
        }

        if (correspondenceCount > 0)
        {
            CorrespondencesEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        if (isNewCase)
        {
            CorrespondencesEmptyStateTitleTextBlock.Text = "لا توجد مراسلات بعد";
            CorrespondencesEmptyStateHintTextBlock.Text = "احفظ الشكوى أولاً ثم أضف المراسلات.";
        }
        else
        {
            CorrespondencesEmptyStateTitleTextBlock.Text = "لا توجد مراسلات مسجلة لهذه الشكوى";
            CorrespondencesEmptyStateHintTextBlock.Text = "يمكنك إضافة مراسلة جديدة من زر «إضافة مراسلة» بالأعلى.";
        }

        CorrespondencesEmptyStatePanel.Visibility = Visibility.Visible;
    }

}
