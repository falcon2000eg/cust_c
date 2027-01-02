using CustomerIssuesManager.Converters;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class MainWindow
    {
        // ============================================================
        // Correspondences Panel & Pending Correspondences Handlers
        // ============================================================
        private async void CorrespondenceButton_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى لإضافة مراسلة");
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

            try
            {
                var correspondenceDialog = _serviceProvider.GetRequiredService<CorrespondenceDialog>();
                correspondenceDialog.ConfigureAttachmentSupport(
                    _editorViewModel.SelectedCase.Id,
                    _caseService,
                    _attachmentsViewModel.FileManager,
                    currentUserId,
                    _attachmentsViewModel.Attachments);
                correspondenceDialog.Owner = this;
                if (correspondenceDialog.ShowDialog() == true)
                {
                    CorrespondenceAttachmentSyncResult? attachmentSyncResult = null;
                    using (BusyScope.Enter(
                        CorrespondencesPanel.AddActionButton,
                        CorrespondencesPanel.EditActionButton,
                        CorrespondencesPanel.OpenPaperOriginalActionButton,
                        CorrespondencesPanel.DeleteActionButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        var correspondenceAdded = false;
                        SetStatus(StatusSaving);
                        try
                        {
                            var correspondence = new Correspondence
                            {
                                CaseId = _editorViewModel.SelectedCase.Id,
                                ManualReferenceNumber = correspondenceDialog.ManualReferenceNumber,
                                Sender = correspondenceDialog.Sender,
                                Receiver = correspondenceDialog.Receiver,
                                Subject = correspondenceDialog.Subject,
                                MessageContent = correspondenceDialog.MessageContent,
                                SentDate = correspondenceDialog.SentDate,
                                DateReceived = correspondenceDialog.DateReceived,
                                ResponseContent = correspondenceDialog.ResponseContent,
                                ResponseDate = correspondenceDialog.ResponseDate,
                                RequiresReply = correspondenceDialog.RequiresReply,
                                ExpectedReplyDate = correspondenceDialog.ExpectedReplyDate,
                                CreatedById = correspondenceDialog.SelectedAuthorEmployeeId
                            };

                            var savedCorrespondence = await _correspondencesViewModel.AddCorrespondenceAsync(
                                correspondence,
                                currentUserId,
                                correspondenceDialog.SelectedAuthorEmployeeId);

                            if (correspondenceDialog.HasPendingAttachmentChanges)
                            {
                                attachmentSyncResult = await CorrespondenceAttachmentSyncHelper.ApplyPendingChangesAsync(
                                    _editorViewModel.SelectedCase.Id,
                                    savedCorrespondence.Id,
                                    currentUserId,
                                    correspondenceDialog.PendingUnlinkAttachmentIds,
                                    correspondenceDialog.PendingLinkAttachmentIds,
                                    correspondenceDialog.PendingNewAttachments,
                                    _caseService,
                                    _attachmentsViewModel.FileManager,
                                    _serviceProvider.GetService<TimeProvider>());
                            }

                            await RefreshCaseDataAsync();
                            await LoadPendingCorrespondencesCountAsync();
                            correspondenceAdded = true;
                        }
                        finally
                        {
                            SetStatus(correspondenceAdded ? StatusAdded : StatusReady);
                        }
                    }, "جاري إضافة المراسلة...");

                    if (attachmentSyncResult?.HasFailures == true)
                    {
                        var summary = attachmentSyncResult.BuildArabicSummaryMessage();
                        _notificationService.ShowWarning(summary);
                        WpfMessageBox.Show(
                            $"{summary}\n\nتعذر تنفيذ بعض عمليات الأصل الورقي:\n{attachmentSyncResult.BuildFailureDetailsMessage()}",
                            "حفظ جزئي للأصل الورقي",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    else
                    {
                        _notificationService.ShowSuccess(
                            attachmentSyncResult?.HasAnyChange == true
                                ? attachmentSyncResult.BuildArabicSummaryMessage()
                                : "تم إضافة المراسلة بنجاح");
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowDatabaseError("إضافة المراسلة", ex);
            }
        }

        private async void EditCorrespondenceButton_Click(object? sender, EventArgs e)
        {
            await EditSelectedCorrespondenceAsync(showSelectionWarning: true);
        }

        private async Task EditSelectedCorrespondenceAsync(bool showSelectionWarning)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                if (showSelectionWarning)
                {
                    WpfMessageBox.Show("يرجى اختيار شكوى أولاً قبل تعديل المراسلة.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }

            if (CorrespondencesPanel.SelectedCorrespondence is not Correspondence selectedCorrespondence)
            {
                if (showSelectionWarning)
                {
                    WpfMessageBox.Show("يرجى اختيار مراسلة من الجدول للتعديل.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

            try
            {
                var correspondenceDialog = _serviceProvider.GetRequiredService<CorrespondenceDialog>();
                correspondenceDialog.ConfigureAttachmentSupport(
                    selectedCorrespondence.CaseId,
                    _caseService,
                    _attachmentsViewModel.FileManager,
                    currentUserId,
                    _attachmentsViewModel.Attachments);
                correspondenceDialog.LoadForEdit(selectedCorrespondence);
                correspondenceDialog.Owner = this;

                if (correspondenceDialog.ShowDialog() == true)
                {
                    var updatedPayload = new Correspondence
                    {
                        Id = selectedCorrespondence.Id,
                        CaseId = selectedCorrespondence.CaseId,
                        ManualReferenceNumber = correspondenceDialog.ManualReferenceNumber,
                        Sender = correspondenceDialog.Sender,
                        Receiver = correspondenceDialog.Receiver,
                        Subject = correspondenceDialog.Subject,
                        MessageContent = correspondenceDialog.MessageContent,
                        DateReceived = correspondenceDialog.DateReceived,
                        ResponseContent = correspondenceDialog.ResponseContent,
                        ResponseDate = correspondenceDialog.ResponseDate,
                        RequiresReply = correspondenceDialog.RequiresReply,
                        ExpectedReplyDate = correspondenceDialog.ExpectedReplyDate
                    };

                    CorrespondenceAttachmentSyncResult? attachmentSyncResult = null;
                    using (BusyScope.Enter(
                        CorrespondencesPanel.AddActionButton,
                        CorrespondencesPanel.EditActionButton,
                        CorrespondencesPanel.OpenPaperOriginalActionButton,
                        CorrespondencesPanel.DeleteActionButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        var correspondenceSaved = false;
                        SetStatus(StatusSaving);
                        try
                        {
                            await _correspondencesViewModel.UpdateCorrespondenceAsync(
                                updatedPayload,
                                currentUserId,
                                correspondenceDialog.SelectedAuthorEmployeeId);

                            if (correspondenceDialog.HasPendingAttachmentChanges)
                            {
                                attachmentSyncResult = await CorrespondenceAttachmentSyncHelper.ApplyPendingChangesAsync(
                                    selectedCorrespondence.CaseId,
                                    selectedCorrespondence.Id,
                                    currentUserId,
                                    correspondenceDialog.PendingUnlinkAttachmentIds,
                                    correspondenceDialog.PendingLinkAttachmentIds,
                                    correspondenceDialog.PendingNewAttachments,
                                    _caseService,
                                    _attachmentsViewModel.FileManager,
                                    _serviceProvider.GetService<TimeProvider>());
                            }

                            await RefreshCaseDataAsync();
                            await LoadPendingCorrespondencesCountAsync();
                            correspondenceSaved = true;
                        }
                        finally
                        {
                            SetStatus(correspondenceSaved ? StatusSaved : StatusReady);
                        }
                    }, "جاري حفظ تعديلات المراسلة...");

                    if (attachmentSyncResult?.HasFailures == true)
                    {
                        var summary = attachmentSyncResult.BuildArabicSummaryMessage();
                        _notificationService.ShowWarning(summary);
                        WpfMessageBox.Show(
                            $"{summary}\n\nتعذر تنفيذ بعض عمليات الأصل الورقي:\n{attachmentSyncResult.BuildFailureDetailsMessage()}",
                            "حفظ جزئي للأصل الورقي",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                    }
                    else
                    {
                        _notificationService.ShowSuccess(
                            attachmentSyncResult?.HasAnyChange == true
                                ? attachmentSyncResult.BuildArabicSummaryMessage()
                                : "تم تعديل المراسلة بنجاح");
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowDatabaseError("تعديل المراسلة", ex);
            }
        }

        private async void CorrespondencesPanel_OpenPaperOriginalRequested(object? sender, Correspondence correspondence)
        {
            if (correspondence == null || correspondence.Id <= 0 || _isRestoringDatabase)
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
                    CorrespondencesPanel,
                    attachments,
                    _attachmentsViewModel.FileManager,
                    () =>
                    {
                        CorrespondencesPanel.SelectAndScrollTo(correspondence.Id);
                        _ = EditSelectedCorrespondenceAsync(showSelectionWarning: false);
                    });
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("تعذر فتح الأصل الورقي للمراسلة", ex.Message);
            }
        }

        private async void DeleteCorrespondenceButton_Click(object? sender, EventArgs e)
        {
            if (_isDeletingCorrespondence) return;

            if (CorrespondencesPanel.SelectedCorrespondence is not Correspondence correspondence)
            {
                _notificationService.ShowWarning("يرجى اختيار مراسلة للحذف");
                return;
            }

            _isDeletingCorrespondence = true;
            try
            {
                if (ArabicConfirmDialog.Confirm(
                    this,
                    "تأكيد نقل المراسلة إلى سلة المحذوفات",
                    $"هل أنت متأكد من نقل المراسلة رقم '{correspondence.YearlySequenceNumber}' إلى سلة المحذوفات؟\n\nيمكن لمدير النظام استرجاعها لاحقاً، ولن يُعاد استخدام الرقم السنوي للمراسلة.",
                    confirmButtonText: "نعم، نقل لسلة المحذوفات",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Warning,
                    isDestructive: true))
                {
                    using (BusyScope.Enter(
                        CorrespondencesPanel.AddActionButton,
                        CorrespondencesPanel.EditActionButton,
                        CorrespondencesPanel.DeleteActionButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        var correspondenceDeleted = false;
                        SetStatus(StatusDeleting);
                        try
                        {
                            await _correspondencesViewModel.DeleteCorrespondenceAsync(correspondence.Id, App.CurrentUser?.Id);
                            await RefreshCaseDataAsync();
                            await LoadPendingCorrespondencesCountAsync();
                            correspondenceDeleted = true;
                            _notificationService.ShowSuccess("تم نقل المراسلة إلى سلة المحذوفات بنجاح");
                        }
                        finally
                        {
                            SetStatus(correspondenceDeleted ? StatusDeleted : StatusReady);
                        }
                    }, "جاري نقل المراسلة إلى سلة المحذوفات...");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowDatabaseError("حذف المراسلة", ex);
            }
            finally
            {
                _isDeletingCorrespondence = false;
            }
        }

        private async void ShowAllCases_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var allCasesWindow = _serviceProvider.GetRequiredService<AllCasesWindow>();
                allCasesWindow.Owner = this;
                allCasesWindow.ShowDialog();
                if (allCasesWindow.HasChanges)
                {
                    await LoadInitialDataAsync(StatusSaved);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة جميع الشكاوى", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private void MonthlyReportMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var reportDialog = _serviceProvider.GetRequiredService<MonthlyReportDialog>();
                reportDialog.Owner = this;
                reportDialog.ShowDialog();
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open MonthlyReportDialog from MainWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService.ShowError(
                    "فشل في فتح نافذة التقرير الإداري الشهري",
                    detail,
                    "حاول مرة أخرى أو راجع سجل النظام");
            }
        }

        private void FlexibleReportBuilderMenuItem_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var builderWindow = _serviceProvider.GetRequiredService<FlexibleReportBuilderWindow>();
                builderWindow.Owner = this;
                builderWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open FlexibleReportBuilderWindow from MainWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService.ShowError(
                    "فشل في فتح منشئ تقارير Excel المرنة",
                    detail,
                    "حاول مرة أخرى أو راجع سجل النظام");
            }
        }

        private async void ImportExcelMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var importWindow = _serviceProvider.GetRequiredService<ExcelImportWindow>();
                importWindow.Owner = this;
                importWindow.ShowDialog();
                if (importWindow.HasImportedCases)
                {
                    await LoadInitialDataAsync(StatusSaved);
                }
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open ExcelImportWindow from MainWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService.ShowError("فشل في فتح نافذة الاستيراد من Excel", detail, "تأكد من صلاحيات المدير وحاول مرة أخرى");
            }
        }

        private async Task LoadPendingCorrespondencesCountAsync()
        {
            try
            {
                await _correspondencesViewModel.RefreshPendingCountAsync();
                await Dispatcher.InvokeAsync(() =>
                {
                    if (PendingCorrespondencesTextBlock != null)
                    {
                        PendingCorrespondencesTextBlock.Text = _correspondencesViewModel.PendingButtonLabel;
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"LoadPendingCorrespondencesCountAsync error: {ex.Message}");
            }
        }

        private async void MyWorkButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase) return;

            try
            {
                var myWorkWindow = _serviceProvider.GetRequiredService<MyWorkWindow>();
                myWorkWindow.Owner = this;
                var dialogResult = myWorkWindow.ShowDialog();

                if (dialogResult == true && myWorkWindow.SelectedCaseIdToOpen is int targetCaseId && targetCaseId > 0)
                {
                    if (myWorkWindow.SelectedCorrespondenceIdToOpen is int corrId && corrId > 0)
                    {
                        await NavigateToCaseCorrespondenceAsync(targetCaseId, corrId);
                    }
                    else
                    {
                        await SwitchToCaseAsync(targetCaseId);
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("تعذر فتح قائمة «المطلوب مني»", ex.Message);
            }
        }

        private async void PendingCorrespondencesButton_Click(object sender, RoutedEventArgs e)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase) return;

            try
            {
                var pendingWindow = _serviceProvider.GetRequiredService<PendingCorrespondencesWindow>();
                pendingWindow.Owner = this;
                var dialogResult = pendingWindow.ShowDialog();

                if (pendingWindow.HasChanges && _editorViewModel.SelectedCase != null)
                {
                    await RefreshCaseDataAsync();
                }

                await LoadPendingCorrespondencesCountAsync();

                if (dialogResult == true && pendingWindow.SelectedCorrespondenceToOpen != null)
                {
                    await NavigateToCaseCorrespondenceAsync(
                        pendingWindow.SelectedCorrespondenceToOpen.CaseId,
                        pendingWindow.SelectedCorrespondenceToOpen.CorrespondenceId);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة المراسلات بانتظار الرد", ex.Message);
            }
        }

        private async Task NavigateToCaseCorrespondenceAsync(int caseId, int correspondenceId)
        {
            if (_isRestoringDatabase) return;

            if (_editorViewModel.SelectedCase?.Id != caseId && !await ConfirmUnsavedChangesBeforeNavigationAsync())
            {
                return;
            }

            if (_listFilterViewModel.AllCaseItems.All(c => c.Id != caseId))
            {
                var freshItems = await _caseService.GetCaseListItemsAsync(includeSummaryDetails: false);
                var sqlCounts = await _listFilterViewModel.LoadQuickFilterChipCountsAsync();
                SyncViewModelFromSidebarControls();
                _listFilterViewModel.AllCaseItems = _listFilterViewModel.IsMonthlyGroupingEnabled
                    ? CaseListFilterViewModel.SortCaseListItemsForMonthlyGrouping(freshItems, _listFilterViewModel.SortBy)
                    : CaseListFilterViewModel.SortCaseListItems(freshItems, _listFilterViewModel.SortBy);
                RefreshResponsibleEmployeeFilterOptions();
                ApplyQuickFilterChipCounts(sqlCounts);
                UpdateCasesList();
            }

            if (_listFilterViewModel.AllCaseItems.All(c => c.Id != caseId))
            {
                WpfMessageBox.Show(
                    "الشكوى المرتبطة بهذه المراسلة غير موجودة حالياً في قاعدة البيانات.",
                    "الشكوى غير موجودة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            bool isVisibleInSidebar = CasesListBox.Items.OfType<CaseListItem>().Any(c => c.Id == caseId);
            if (!isVisibleInSidebar)
            {
                _quickSearchDebounceTimer.Stop();
                _listFilterViewModel.ClearAllFilters();
                SyncSidebarControlsFromViewModel();
                UpdateQuickFilterChipStyles();
                UpdateCasesList();
                UpdateFilterIndicators();
            }

            await SwitchToCaseAsync(caseId);
            if (_editorViewModel.SelectedCase?.Id != caseId) return;

            if (CasesListBox.Items.OfType<CaseListItem>().FirstOrDefault(c => c.Id == caseId) is CaseListItem visibleCase)
            {
                CasesListBox.ScrollIntoView(visibleCase);
            }

            if (CaseDetailsTabControl != null && CorrespondencesTabItem != null)
            {
                CaseDetailsTabControl.SelectedItem = CorrespondencesTabItem;
            }

            CorrespondencesPanel.SelectAndScrollTo(correspondenceId);
        }

        private async void AdvancedSearchButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var advancedSearchWindow = _serviceProvider.GetRequiredService<AdvancedSearchWindow>();
                advancedSearchWindow.Owner = this;
                if (advancedSearchWindow.ShowDialog() == true)
                {
                    var results = advancedSearchWindow.SearchResults ?? new List<Case>();
                    SyncViewModelFromSidebarControls();
                    _listFilterViewModel.AdvancedSearchResults = CaseListFilterViewModel.SortCaseList(results, _listFilterViewModel.SortBy);
                    UpdateCasesList();

                    if (advancedSearchWindow.SelectedCase != null)
                    {
                        await SwitchToCaseAsync(advancedSearchWindow.SelectedCase.Id);
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة البحث المتقدم", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private async void BackupButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;

            await _loadingService.ExecuteWithLoadingAsync(async () =>
            {
                try
                {
                    var backupService = _serviceProvider.GetRequiredService<IBackupService>();
                    await backupService.CreateBackupAsync();
                    RefreshExternalBackupReminder();
                    _notificationService.ShowSuccess("تم إنشاء نسخة قاعدة البيانات الاحتياطية بنجاح");
                }
                catch (UnauthorizedAccessException ex)
                {
                    WpfMessageBox.Show(ex.Message, "صلاحيات غير كافية", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                catch (Exception ex)
                {
                    _notificationService.ShowFileError("إنشاء النسخة الاحتياطية", ex);
                }
            }, "جاري إنشاء النسخة الاحتياطية...");
        }

    }
}
