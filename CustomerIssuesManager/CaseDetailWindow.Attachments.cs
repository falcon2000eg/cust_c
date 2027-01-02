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
    private void UpdateAttachmentsEmptyState(bool isNewCase, int attachmentCount)
    {
        if (AttachmentsEmptyStatePanel == null)
        {
            return;
        }

        if (attachmentCount > 0)
        {
            AttachmentsEmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        if (isNewCase)
        {
            AttachmentsEmptyStateTitleTextBlock.Text = "لا توجد مرفقات مجهزة بعد";
            AttachmentsEmptyStateHintTextBlock.Text = "اضغط «إضافة مرفق» أو اسحب الملفات وأفلتها هنا لتجهيزها وإضافتها تلقائياً عند حفظ الشكوى.";
        }
        else
        {
            AttachmentsEmptyStateTitleTextBlock.Text = "لا توجد مرفقات مسجلة لهذه الشكوى";
            AttachmentsEmptyStateHintTextBlock.Text = "يمكنك إضافة ملفات من زر «إضافة مرفق» بالأعلى أو سحبها وإفلاتها هنا مباشرة.";
        }

        AttachmentsEmptyStatePanel.Visibility = Visibility.Visible;
    }

    private bool GetDefaultIsCopyMode()
    {
        var configuredMode = _settingsService?.GetAttachmentManagementMode()
            ?? _fileManagerService.GetAttachmentManagementMode();
        return _fileManagerService.IsCopyMode(configuredMode);
    }

    private async void AddAttachmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        try
        {
            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "اختر ملفاً أو عدة ملفات للمرفقات",
                Filter = "جميع الملفات|*.*|مستندات|*.pdf;*.doc;*.docx|صور|*.jpg;*.jpeg;*.png;*.gif",
                Multiselect = true
            };

            if (openFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var selectedPaths = openFileDialog.FileNames
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            await HandleIncomingAttachmentsAsync(selectedPaths, skippedDirectories: 0);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء إضافة المرفقات:\n{ex.Message}",
                "خطأ في إضافة المرفقات",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void AttachmentsDropTarget_PreviewDragOver(object sender, System.Windows.DragEventArgs e)
    {
        bool canAccept = !_isLoading &&
                         !_isSaving &&
                         !_isProcessingChildAction &&
                         e.Data.GetDataPresent(System.Windows.DataFormats.FileDrop);

        e.Effects = canAccept ? System.Windows.DragDropEffects.Copy : System.Windows.DragDropEffects.None;
        e.Handled = true;
    }

    private async void AttachmentsDropTarget_Drop(object sender, System.Windows.DragEventArgs e)
    {
        e.Handled = true;
        if (_isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        try
        {
            var validFiles = AttachmentQuickActionHelper.ExtractDroppedFiles(e.Data, out int skippedDirectories);
            if (validFiles.Count == 0)
            {
                if (skippedDirectories > 0)
                {
                    WpfMessageBox.Show(
                        "لا يمكن إرفاق مجلدات مباشرة. يرجى سحب ملفات فقط وإفلاتها هنا.",
                        "تم تخطي المجلدات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                return;
            }

            await HandleIncomingAttachmentsAsync(validFiles, skippedDirectories);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء معالجة الملفات المسحوبة:\n{ex.Message}",
                "خطأ في إضافة المرفقات",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }


    private bool TryHandleClipboardImagePasteShortcut()
    {
        try
        {
            if (System.Windows.Clipboard.ContainsImage())
            {
                _ = PasteClipboardImageAsync(silentIfEmpty: true);
                return true;
            }
        }
        catch
        {
            // Ignore transient clipboard lock on passive shortcut check
        }

        return false;
    }

    private async void PasteClipboardImageButton_Click(object sender, RoutedEventArgs e)
    {
        await PasteClipboardImageAsync(silentIfEmpty: false);
    }

    private async Task PasteClipboardImageAsync(bool silentIfEmpty)
    {
        if (_isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        if (!AttachmentImageHelper.TryGetClipboardImage(out var image, out var errorMessage) || image == null)
        {
            if (!string.IsNullOrWhiteSpace(errorMessage))
            {
                _notificationService.ShowWarning(errorMessage);
            }
            else if (!silentIfEmpty)
            {
                _notificationService.ShowWarning("لا توجد صورة محفوظة في الحافظة حالياً. انسخ صورة أو التقط لقطة شاشة ثم أعد المحاولة.");
            }
            return;
        }

        string? tempPngPath = null;
        try
        {
            tempPngPath = AttachmentImageHelper.SaveClipboardImageToTempPng(image, _timeProvider);
            await HandleIncomingAttachmentsAsync(
                new[] { tempPngPath },
                skippedDirectories: 0,
                extraTempFilesToCleanup: new[] { tempPngPath });
        }
        catch (Exception ex)
        {
            AttachmentImageHelper.TryDeleteStagingFile(tempPngPath);
            WpfMessageBox.Show($"تعذر لصق الصورة من الحافظة:\n{ex.Message}", "خطأ في لصق الصورة", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task HandleIncomingAttachmentsAsync(
        IReadOnlyList<string> rawPaths,
        int skippedDirectories,
        IEnumerable<string>? extraTempFilesToCleanup = null)
    {
        var tempFiles = new List<string>();
        if (extraTempFilesToCleanup != null)
        {
            tempFiles.AddRange(extraTempFilesToCleanup);
        }

        bool ownershipTransferredToDrafts = false;
        try
        {
            var existingFiles = rawPaths
                .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (existingFiles.Count == 0)
            {
                WpfMessageBox.Show(
                    "الملفات المختارة غير موجودة أو يتعذر الوصول إليها حالياً.",
                    "الملفات غير موجودة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            // > 25 MB warning & optional WPF image compression guard
            var prepared = AttachmentQuickActionHelper.PrepareFilesWithLargeFileGuard(this, existingFiles, _timeProvider);
            tempFiles.AddRange(prepared.TempStagingFilesToCleanup);

            if (prepared.FilesToAttach.Count == 0)
            {
                if (prepared.SkippedByUserCount > 0)
                {
                    _notificationService.ShowWarning("تم إلغاء إرفاق الملفات الكبيرة.");
                }
                return;
            }

            bool defaultIsCopy = GetDefaultIsCopyMode();
            var modeDialog = new AttachmentModeDialog(prepared.FilesToAttach, defaultIsCopy, _fileManagerService)
            {
                Owner = this
            };

            if (modeDialog.ShowDialog() != true)
            {
                return;
            }

            bool useCopyMode = modeDialog.CopyToCaseFolder;
            string description = string.IsNullOrWhiteSpace(modeDialog.AttachmentDescription)
                ? $"مرفق تم إضافته في {DateDisplayFormatter.FormatDateTime(DateTime.Now)}"
                : modeDialog.AttachmentDescription;

            if (!IsEditMode)
            {
                // Create mode: queue files into in-memory draft list to process right after CreateCaseAsync
                var existingDraftPaths = new HashSet<string>(
                    _draftAttachments.Select(d => d.SourceFilePath),
                    StringComparer.OrdinalIgnoreCase);

                int addedCount = 0;
                foreach (var path in prepared.FilesToAttach)
                {
                    var fullPath = Path.GetFullPath(path);
                    if (!existingDraftPaths.Add(fullPath))
                    {
                        continue;
                    }

                    var fileInfo = _fileManagerService.GetFileInfo(fullPath);
                    _draftAttachments.Add(new DraftAttachmentItem
                    {
                        SourceFilePath = fullPath,
                        FileName = Path.GetFileName(fullPath),
                        FileType = Path.GetExtension(fullPath),
                        FileSize = fileInfo?.Length,
                        Description = description,
                        UploadDate = DateTime.Now,
                        UploadedBy = App.CurrentUser,
                        CopyToCaseFolder = useCopyMode
                    });
                    addedCount++;
                }

                // Keep any temp staging files alive until the draft case is saved or the window closes
                foreach (var tmp in tempFiles)
                {
                    if (_draftAttachments.Any(d => string.Equals(d.SourceFilePath, Path.GetFullPath(tmp), StringComparison.OrdinalIgnoreCase)))
                    {
                        _draftTempStagingFiles.Add(tmp);
                    }
                    else
                    {
                        AttachmentImageHelper.TryDeleteStagingFile(tmp);
                    }
                }
                ownershipTransferredToDrafts = true;

                RefreshDraftAttachmentsGrid();
                if (addedCount > 0)
                {
                    MarkDirty();
                }
                UpdateActionButtonsForMode();

                if (skippedDirectories > 0)
                {
                    WpfMessageBox.Show(
                        $"تم تجهيز {addedCount} ملف للإرفاق عند حفظ الشكوى، وتم تخطي {skippedDirectories} مجلد.",
                        "تم تجهيز المرفقات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else if (addedCount > 0)
                {
                    _notificationService.ShowSuccess($"تم تجهيز {addedCount} مرفق للإرفاق عند حفظ الشكوى");
                }
                return;
            }

            // Edit mode: add directly to saved case with modal progress & cancellation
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
                AttachmentBatchResult? result = null;
                bool wasCancelled = false;
                Exception? copyException = null;

                string dialogTitle = prepared.FilesToAttach.Count == 1
                    ? "جاري نسخ وإرفاق الملف..."
                    : $"جاري نسخ وإرفاق {prepared.FilesToAttach.Count} ملفات...";

                using (BusyScope.Enter(AddAttachmentButton, PasteClipboardImageButton, RemoveAttachmentButton, SaveButton))
                {
                    var progressDialog = new AttachmentCopyProgressDialog(
                        dialogTitle,
                        (progress, ct) => AttachmentQuickActionHelper.AddFilesToCaseAsync(
                            _currentCase!.Id,
                            App.CurrentUser.Id,
                            prepared.FilesToAttach,
                            useCopyMode,
                            description,
                            _caseService,
                            _fileManagerService,
                            progress,
                            ct))
                    {
                        Owner = this
                    };

                    progressDialog.ShowDialog();
                    result = progressDialog.Result;
                    wasCancelled = progressDialog.WasCancelled;
                    copyException = progressDialog.CopyException;

                    if (result?.SucceededCount > 0)
                    {
                        HasChildChanges = true;
                        await ReloadSavedChildCollectionsAsync();
                    }
                }

                if (copyException != null)
                {
                    WpfMessageBox.Show($"حدث خطأ أثناء نسخ المرفقات:\n{copyException.Message}", "خطأ في إضافة المرفقات", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                if (wasCancelled)
                {
                    _notificationService.ShowWarning("تم إلغاء عملية نسخ المرفقات وتنظيف الملفات المؤقتة بأمان.");
                    return;
                }

                if (result == null) return;

                var summary = AttachmentQuickActionHelper.BuildBatchSummaryMessage(result, useCopyMode, skippedDirectories);
                if (prepared.CompressedCount > 0)
                {
                    summary += $" (تم ضغط {prepared.CompressedCount} صورة تلقائياً)";
                }

                if (result.Failures.Count > 0)
                {
                    WpfMessageBox.Show(
                        $"{summary}\n\nتفاصيل الملفات التي تعذر إضافتها:\n{AttachmentQuickActionHelper.BuildFailureDetailsMessage(result.Failures)}",
                        result.SucceededCount > 0 ? "إضافة جزئية للمرفقات" : "خطأ في إضافة المرفقات",
                        MessageBoxButton.OK,
                        result.SucceededCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Error);
                }
                else
                {
                    _notificationService.ShowSuccess(summary);
                }
            }
            finally
            {
                _isProcessingChildAction = false;
            }
        }
        finally
        {
            if (!ownershipTransferredToDrafts)
            {
                AttachmentQuickActionHelper.CleanupTempStagingFiles(tempFiles);
            }
        }
    }

    private static (string? FilePath, string? FileName) ExtractAttachmentPathAndName(object? selectedItem)
    {
        return selectedItem switch
        {
            Attachment att => (att.FilePath, att.FileName),
            DraftAttachmentItem draft => (draft.SourceFilePath, draft.FileName),
            _ => (null, null)
        };
    }

    private void OpenAttachmentFileButton_Click(object sender, RoutedEventArgs e)
    {
        var (filePath, fileName) = ExtractAttachmentPathAndName(AttachmentsDataGrid.SelectedItem);
        if (filePath == null && fileName == null)
        {
            WpfMessageBox.Show(
                "يرجى اختيار مرفق من الجدول أولاً لفتحه.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        AttachmentQuickActionHelper.OpenFile(filePath, fileName, _fileManagerService);
    }

    private void OpenAttachmentLocationButton_Click(object sender, RoutedEventArgs e)
    {
        var (filePath, fileName) = ExtractAttachmentPathAndName(AttachmentsDataGrid.SelectedItem);
        if (filePath == null && fileName == null)
        {
            WpfMessageBox.Show(
                "يرجى اختيار مرفق من الجدول أولاً لفتح موقعه.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        AttachmentQuickActionHelper.OpenFileLocation(filePath, _fileManagerService);
    }

    private void AttachmentsDataGrid_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            var (filePath, fileName) = ExtractAttachmentPathAndName(AttachmentsDataGrid.SelectedItem);
            if (filePath != null || fileName != null)
            {
                e.Handled = true;
                AttachmentQuickActionHelper.OpenFile(filePath, fileName, _fileManagerService);
            }
        }
    }

    private async void AttachmentsDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WpfVisualTreeHelper.FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        if (!IsEditMode)
        {
            if (AttachmentsDataGrid.SelectedItem is DraftAttachmentItem draft)
            {
                AttachmentQuickActionHelper.OpenFile(draft.SourceFilePath, draft.FileName, _fileManagerService);
            }
            return;
        }

        await OpenSelectedAttachmentDetailsAsync(showSelectionWarning: false);
    }

    private async void AttachmentDetailsButton_Click(object sender, RoutedEventArgs e)
    {
        await OpenSelectedAttachmentDetailsAsync(showSelectionWarning: true, focusDescriptionOnOpen: false);
    }

    private async void EditAttachmentDescriptionContextMenuItem_Click(object sender, RoutedEventArgs e)
    {
        await OpenSelectedAttachmentDetailsAsync(showSelectionWarning: true, focusDescriptionOnOpen: true);
    }

    private async Task OpenSelectedAttachmentDetailsAsync(bool showSelectionWarning, bool focusDescriptionOnOpen = false)
    {
        if (!IsEditMode || _isProcessingChildAction)
        {
            return;
        }

        if (AttachmentsDataGrid.SelectedItem is not Attachment attachment)
        {
            if (showSelectionWarning)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار مرفق من الجدول أولاً لعرض تفاصيله.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            var detailsWindow = new AttachmentDetailsWindow(
                attachment,
                _fileManagerService,
                _caseService,
                _currentCase?.CustomerName,
                actorId: App.CurrentUser?.Id,
                focusDescriptionOnOpen: focusDescriptionOnOpen)
            {
                Owner = this
            };
            detailsWindow.ShowDialog();

            if (detailsWindow.AttachmentMoved || detailsWindow.HasChanges)
            {
                HasChildChanges = true;
                await ReloadSavedChildCollectionsAsync();

                if (!detailsWindow.AttachmentMoved && detailsWindow.HasChanges)
                {
                    _notificationService.ShowSuccess("تم تحديث وصف المرفق بنجاح.");
                }
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح تفاصيل المرفق '{attachment.FileName}':\n{ex.Message}",
                "خطأ في عرض تفاصيل المرفق",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
        }
    }

    private void AttachmentsDataGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var savedAttachment = IsEditMode ? AttachmentsDataGrid.SelectedItem as Attachment : null;
        if (UnlinkFromCorrespondenceMenuItem != null)
        {
            UnlinkFromCorrespondenceMenuItem.IsEnabled = savedAttachment?.IsLinkedToCorrespondence == true;
        }

        if (LinkToCorrespondenceMenuItem == null)
        {
            return;
        }

        LinkToCorrespondenceMenuItem.Items.Clear();
        if (savedAttachment == null || _currentCase?.Correspondences == null)
        {
            LinkToCorrespondenceMenuItem.IsEnabled = false;
            return;
        }

        var candidates = _currentCase.Correspondences
            .Where(c => c.Id > 0 && c.Id != savedAttachment.CorrespondenceId)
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
            subItem.Click += async (_, _) => await LinkAttachmentToCorrespondenceFromDetailAsync(savedAttachment, corr);
            LinkToCorrespondenceMenuItem.Items.Add(subItem);
        }
    }

    private async Task LinkAttachmentToCorrespondenceFromDetailAsync(Attachment attachment, Correspondence targetCorr)
    {
        if (!IsEditMode || _isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            using (BusyScope.Enter(AddAttachmentButton, RemoveAttachmentButton, SaveButton))
            {
                await _caseService.LinkAttachmentToCorrespondenceAsync(
                    attachment.Id,
                    targetCorr.Id,
                    App.CurrentUser?.Id);
                HasChildChanges = true;
                await ReloadSavedChildCollectionsAsync();
            }

            _notificationService.ShowSuccess(
                $"تم ربط المرفق '{attachment.FileName}' بالمراسلة {targetCorr.YearlySequenceNumber}.");
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر ربط المرفق بالمراسلة:\n{ex.Message}",
                "خطأ في ربط المرفق",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
        }
    }

    private async void UnlinkFromCorrespondenceMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditMode || _isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        if (AttachmentsDataGrid.SelectedItem is not Attachment attachment || !attachment.IsLinkedToCorrespondence)
        {
            return;
        }

        if (!ArabicConfirmDialog.Confirm(
            this,
            "تأكيد فك ارتباط المرفق",
            $"هل تريد فك ارتباط المرفق '{attachment.FileName}' عن المراسلة ({attachment.LinkedCorrespondenceDisplay})؟\n\nسيبقى الملف محفوظاً داخل مرفقات الشكوى ولن يُحذف.",
            confirmButtonText: "نعم، فك الارتباط",
            cancelButtonText: "إلغاء",
            tone: ArabicConfirmTone.Question,
            isDestructive: false))
        {
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            using (BusyScope.Enter(AddAttachmentButton, RemoveAttachmentButton, SaveButton))
            {
                await _caseService.UnlinkAttachmentFromCorrespondenceAsync(
                    attachment.Id,
                    App.CurrentUser?.Id);
                HasChildChanges = true;
                await ReloadSavedChildCollectionsAsync();
            }

            _notificationService.ShowSuccess($"تم فك ارتباط المرفق '{attachment.FileName}' عن المراسلة.");
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فك ارتباط المرفق عن المراسلة:\n{ex.Message}",
                "خطأ في فك الارتباط",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
        }
    }

    private async void RemoveAttachmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        if (!IsEditMode)
        {
            if (AttachmentsDataGrid.SelectedItem is not DraftAttachmentItem draft)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار ملف من القائمة لإزالته.",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            _draftAttachments.Remove(draft);
            RefreshDraftAttachmentsGrid();
            MarkDirty();
            UpdateActionButtonsForMode();
            return;
        }

        if (AttachmentsDataGrid.SelectedItem is not Attachment attachment)
        {
            WpfMessageBox.Show(
                "يرجى اختيار مرفق من الجدول لحذفه.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        _isProcessingChildAction = true;
        try
        {
            bool isManagedCopy = _fileManagerService.IsManagedAttachmentPath(attachment.FilePath);
            string confirmMessage = isManagedCopy
                ? $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل وحذف النسخة المحفوظة داخل مجلد مرفقات البرنامج."
                : $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل من البرنامج فقط، وسيبقى الملف الأصلي في مكانه دون حذف.";

            if (!ArabicConfirmDialog.Confirm(
                this,
                "تأكيد حذف المرفق",
                confirmMessage,
                confirmButtonText: "نعم، حذف المرفق",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Danger,
                isDestructive: true))
            {
                return;
            }

            string? managedDeleteWarning = null;
            using (BusyScope.Enter(AddAttachmentButton, RemoveAttachmentButton, SaveButton))
            {
                await _caseService.DeleteAttachmentAsync(attachment.Id, App.CurrentUser?.Id);
                if (isManagedCopy)
                {
                    try
                    {
                        _fileManagerService.DeleteManagedFile(attachment.FilePath);
                    }
                    catch (Exception fileEx)
                    {
                        managedDeleteWarning = $"تم حذف المرفق من سجل الشكوى، لكن تعذر حذف نسخة الملف من المجلد.\n\nالتفاصيل: {fileEx.Message}";
                    }
                }

                HasChildChanges = true;
                await ReloadSavedChildCollectionsAsync();
            }

            if (!string.IsNullOrEmpty(managedDeleteWarning))
            {
                WpfMessageBox.Show(managedDeleteWarning, "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء حذف المرفق:\n{ex.Message}",
                "خطأ في حذف المرفق",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isProcessingChildAction = false;
        }
    }

    private async void BackupAttachmentsZipButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0)
        {
            WpfMessageBox.Show(
                "لا يمكن عمل نسخة مضغوطة لمرفقات شكوى جديدة قبل حفظها أولاً.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            await AttachmentZipBackupHelper.BackupCaseAttachmentsToZipAsync(
                this,
                _currentCase.Id,
                _caseService,
                _fileManagerService,
                setStatus: null,
                BackupAttachmentsZipButton,
                SaveButton);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء عمل نسخة مضغوطة للمرفقات:\n{ex.Message}",
                "خطأ في النسخ الاحتياطي للمرفقات",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

}
