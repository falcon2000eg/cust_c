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
        // Attachments Panel Handlers
        // ============================================================
        private async void AttachButton_Click(object? sender, EventArgs e)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase) return;

            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى لإضافة مرفق");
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

                if (openFileDialog.ShowDialog(this) != true) return;

                var selectedPaths = openFileDialog.FileNames
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                await AttachFilesToSelectedCaseAsync(selectedPaths, skippedDirectories: 0);
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"حدث خطأ أثناء إضافة المرفقات:\n{ex.Message}", "خطأ في إضافة المرفقات", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void AttachmentsPanel_FilesDropped(object? sender, System.Windows.DragEventArgs e)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase) return;

            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى من القائمة أولاً قبل إفلات المرفقات");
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

                if (skippedDirectories > 0)
                {
                    _notificationService.ShowWarning(
                        $"تم تخطي {skippedDirectories} مجلد وسيتم إرفاق الملفات الصالحة فقط ({validFiles.Count} ملف).");
                }

                await AttachFilesToSelectedCaseAsync(validFiles, skippedDirectories);
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"حدث خطأ أثناء معالجة الملفات المسحوبة:\n{ex.Message}", "خطأ في إضافة المرفقات", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CopySummaryButton_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لنسخ ملخصها");
                return;
            }

            try
            {
                var summaryText = ComplaintSummaryFormatter.Format(_editorViewModel.SelectedCase);
                if (ClipboardHelper.TrySetText(summaryText, out var errorMessage))
                {
                    _notificationService.ShowSuccess("تم نسخ ملخص الشكوى إلى الحافظة بنجاح");
                }
                else
                {
                    _notificationService.ShowWarning(errorMessage ?? "تعذر النسخ إلى الحافظة حالياً");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("تعذر نسخ ملخص الشكوى", ex.Message);
            }
        }

        private async void RelatedCasesPanel_RelatedCaseActivated(object? sender, RelatedCaseItem item)
        {
            if (item == null || item.CaseId <= 0 || _isRestoringDatabase || _loadingService.IsLoading)
            {
                return;
            }

            try
            {
                await SwitchToCaseAsync(item.CaseId);
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("تعذر فتح الشكوى المرتبطة", ex.Message);
            }
        }

        private bool TryHandleClipboardPasteShortcut()
        {
            try
            {
                if (System.Windows.Clipboard.ContainsImage())
                {
                    _ = PasteClipboardImageToSelectedCaseAsync(silentIfEmpty: true);
                    return true;
                }

                if (System.Windows.Clipboard.ContainsFileDropList())
                {
                    var dropList = System.Windows.Clipboard.GetFileDropList();
                    var paths = dropList.Cast<string>()
                        .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToList();
                    if (paths.Count > 0)
                    {
                        _ = AttachFilesToSelectedCaseAsync(paths, skippedDirectories: 0);
                        return true;
                    }
                }
            }
            catch
            {
                // Ignore transient clipboard access errors during passive shortcut checks
            }

            return false;
        }

        private async void PasteClipboardImageButton_Click(object? sender, EventArgs e)
        {
            await PasteClipboardImageToSelectedCaseAsync(silentIfEmpty: false);
        }

        private async Task PasteClipboardImageToSelectedCaseAsync(bool silentIfEmpty)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase)
            {
                return;
            }

            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً للصق صورة من الحافظة");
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
                    _notificationService.ShowWarning("لا توجد صورة محفوظة في الحافظة حالياً. التقط لقطة شاشة أو انسخ صورة ثم أعد المحاولة.");
                }
                return;
            }

            string? tempPngPath = null;
            try
            {
                var timeProvider = _serviceProvider.GetService<TimeProvider>();
                tempPngPath = AttachmentImageHelper.SaveClipboardImageToTempPng(image, timeProvider);
                await AttachFilesToSelectedCaseAsync(
                    new[] { tempPngPath },
                    skippedDirectories: 0,
                    extraTempFilesToCleanup: new[] { tempPngPath });
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"حدث خطأ أثناء لصق الصورة من الحافظة:\n{ex.Message}", "خطأ في لصق الصورة", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                AttachmentImageHelper.TryDeleteStagingFile(tempPngPath);
            }
        }

        private async Task AttachFilesToSelectedCaseAsync(
            IReadOnlyList<string> rawPaths,
            int skippedDirectories,
            IEnumerable<string>? extraTempFilesToCleanup = null)
        {
            if (_editorViewModel.SelectedCase == null || _loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase)
            {
                AttachmentQuickActionHelper.CleanupTempStagingFiles(extraTempFilesToCleanup);
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId))
            {
                AttachmentQuickActionHelper.CleanupTempStagingFiles(extraTempFilesToCleanup);
                return;
            }

            var tempFilesToCleanup = new List<string>();
            if (extraTempFilesToCleanup != null)
            {
                tempFilesToCleanup.AddRange(extraTempFilesToCleanup);
            }

            try
            {
                var existingFiles = rawPaths
                    .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();

                if (existingFiles.Count == 0)
                {
                    WpfMessageBox.Show(
                        "الملفات المختارة غير موجودة أو تعذر الوصول إليها حالياً.",
                        "الملفات غير موجودة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }

                // > 25 MB warning & optional WPF image compression guard
                var timeProvider = _serviceProvider.GetService<TimeProvider>();
                var prepared = AttachmentQuickActionHelper.PrepareFilesWithLargeFileGuard(this, existingFiles, timeProvider);
                tempFilesToCleanup.AddRange(prepared.TempStagingFilesToCleanup);

                if (prepared.FilesToAttach.Count == 0)
                {
                    if (prepared.SkippedByUserCount > 0)
                    {
                        _notificationService.ShowWarning("تم إلغاء إرفاق الملفات الكبيرة.");
                    }
                    return;
                }

                var fileManager = _attachmentsViewModel.FileManager;
                var modeDialog = new AttachmentModeDialog(prepared.FilesToAttach, _attachmentsViewModel.GetDefaultCopyMode(), fileManager)
                {
                    Owner = this
                };
                if (modeDialog.ShowDialog() != true)
                {
                    return;
                }

                bool useCopyMode = modeDialog.CopyToCaseFolder;
                string description = modeDialog.AttachmentDescription;
                int selectedCaseId = _editorViewModel.SelectedCase.Id;
                AttachmentBatchResult? batchResult = null;
                bool wasCancelled = false;
                Exception? copyException = null;

                string dialogTitle = prepared.FilesToAttach.Count == 1
                    ? "جاري نسخ وإرفاق الملف..."
                    : $"جاري نسخ وإرفاق {prepared.FilesToAttach.Count} ملفات...";

                using (BusyScope.Enter(AttachmentsPanel.AttachActionButton, AttachmentsPanel.PasteImageActionButton, AttachmentsPanel.DeleteActionButton))
                {
                    SetStatus(StatusSaving);
                    try
                    {
                        var progressDialog = new AttachmentCopyProgressDialog(
                            dialogTitle,
                            (progress, ct) => AttachmentQuickActionHelper.AddFilesToCaseAsync(
                                selectedCaseId,
                                currentUserId,
                                prepared.FilesToAttach,
                                useCopyMode,
                                description,
                                _caseService,
                                fileManager,
                                progress,
                                ct))
                        {
                            Owner = this
                        };

                        progressDialog.ShowDialog();
                        batchResult = progressDialog.Result;
                        wasCancelled = progressDialog.WasCancelled;
                        copyException = progressDialog.CopyException;

                        if (batchResult?.SucceededCount > 0)
                        {
                            await RefreshCaseDataAsync();
                        }
                    }
                    finally
                    {
                        SetStatus(batchResult?.SucceededCount > 0 ? StatusAdded : StatusReady);
                    }
                }

                UpdateCaseActionControlsState();

                if (copyException != null)
                {
                    WpfMessageBox.Show(
                        $"حدث خطأ أثناء نسخ المرفقات:\n{copyException.Message}",
                        "خطأ في إضافة المرفقات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    return;
                }

                if (wasCancelled)
                {
                    var cancelMsg = batchResult?.SucceededCount > 0
                        ? $"تم إيقاف نسخ باقي الملفات وتنظيف الملفات المؤقتة (تم إرفاق {batchResult.SucceededCount} ملف قبل الإلغاء)."
                        : "تم إلغاء عملية نسخ المرفقات وتنظيف الملفات المؤقتة بأمان.";
                    _notificationService.ShowWarning(cancelMsg);
                    return;
                }

                if (batchResult == null) return;

                var summary = AttachmentQuickActionHelper.BuildBatchSummaryMessage(batchResult, useCopyMode, skippedDirectories);
                if (prepared.CompressedCount > 0)
                {
                    summary += $" (تم ضغط {prepared.CompressedCount} صورة تلقائياً)";
                }

                if (batchResult.Failures.Count == 0)
                {
                    _notificationService.ShowSuccess(summary);
                }
                else if (batchResult.SucceededCount > 0)
                {
                    _notificationService.ShowWarning(summary);
                    WpfMessageBox.Show(
                        $"{summary}\n\nتفاصيل الملفات التي تعذر إضافتها:\n{AttachmentQuickActionHelper.BuildFailureDetailsMessage(batchResult.Failures)}",
                        "إضافة جزئية للمرفقات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                else
                {
                    WpfMessageBox.Show(
                        $"تعذر إضافة المرفقات المحددة:\n\n{AttachmentQuickActionHelper.BuildFailureDetailsMessage(batchResult.Failures)}",
                        "خطأ في إضافة المرفقات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            finally
            {
                AttachmentQuickActionHelper.CleanupTempStagingFiles(tempFilesToCleanup);
            }
        }

        private void OpenAttachmentFileButton_Click(object? sender, EventArgs e)
        {
            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                WpfMessageBox.Show("يرجى اختيار مرفق من الجدول أولاً لفتحه.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AttachmentQuickActionHelper.OpenFile(attachment.FilePath, attachment.FileName, _attachmentsViewModel.FileManager);
        }

        private void OpenAttachmentLocationButton_Click(object? sender, EventArgs e)
        {
            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                WpfMessageBox.Show("يرجى اختيار مرفق من الجدول أولاً لفتح موقعه.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            AttachmentQuickActionHelper.OpenFileLocation(attachment.FilePath, _attachmentsViewModel.FileManager);
        }

        private async void AttachmentsPanel_LinkToCorrespondenceRequested(
            object? sender,
            (Attachment Attachment, Correspondence TargetCorrespondence) args)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase)
            {
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

            try
            {
                using (BusyScope.Enter(AttachmentsPanel.AttachActionButton, AttachmentsPanel.DeleteActionButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus(StatusSaving);
                    try
                    {
                        await _caseService.LinkAttachmentToCorrespondenceAsync(
                            args.Attachment.Id,
                            args.TargetCorrespondence.Id,
                            currentUserId);
                        await RefreshCaseDataAsync();
                    }
                    finally
                    {
                        SetStatus(StatusSaved);
                    }
                }, "جاري ربط المرفق بالمراسلة...");

                UpdateCaseActionControlsState();
                _notificationService.ShowSuccess(
                    $"تم ربط المرفق '{args.Attachment.FileName}' بالمراسلة {args.TargetCorrespondence.YearlySequenceNumber}.");
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowDatabaseError("ربط المرفق بالمراسلة", ex);
            }
        }

        private async void AttachmentsPanel_UnlinkFromCorrespondenceRequested(
            object? sender,
            Attachment attachment)
        {
            if (_loadingService.IsLoading || _editorViewModel.IsSaving || _isRestoringDatabase)
            {
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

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

            try
            {
                using (BusyScope.Enter(AttachmentsPanel.AttachActionButton, AttachmentsPanel.DeleteActionButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus(StatusSaving);
                    try
                    {
                        await _caseService.UnlinkAttachmentFromCorrespondenceAsync(
                            attachment.Id,
                            currentUserId);
                        await RefreshCaseDataAsync();
                    }
                    finally
                    {
                        SetStatus(StatusSaved);
                    }
                }, "جاري فك ارتباط المرفق عن المراسلة...");

                UpdateCaseActionControlsState();
                _notificationService.ShowSuccess($"تم فك ارتباط المرفق '{attachment.FileName}' عن المراسلة.");
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowDatabaseError("فك ارتباط المرفق", ex);
            }
        }

        private async void DeleteAttachmentButton_Click(object? sender, EventArgs e)
        {
            if (_isDeletingAttachment) return;

            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                _notificationService.ShowWarning("يرجى اختيار مرفق للحذف");
                return;
            }

            _isDeletingAttachment = true;
            try
            {
                if (ArabicConfirmDialog.Confirm(
                    this,
                    "تأكيد حذف المرفق",
                    _attachmentsViewModel.BuildDeleteConfirmationMessage(attachment),
                    confirmButtonText: "نعم، حذف المرفق",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Danger,
                    isDestructive: true))
                {
                    AttachmentDeleteOutcome? outcome = null;

                    using (BusyScope.Enter(AttachmentsPanel.AttachActionButton, AttachmentsPanel.DeleteActionButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        SetStatus(StatusDeleting);
                        try
                        {
                            outcome = await _attachmentsViewModel.DeleteAttachmentAsync(attachment, App.CurrentUser?.Id);
                            await RefreshCaseDataAsync();
                        }
                        finally
                        {
                            SetStatus(outcome?.Deleted == true ? StatusDeleted : StatusReady);
                        }
                    }, "جاري حذف المرفق...");

                    UpdateCaseActionControlsState();

                    if (!string.IsNullOrEmpty(outcome?.ManagedFileDeleteWarning))
                    {
                        WpfMessageBox.Show(outcome.ManagedFileDeleteWarning, "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }

                    if (outcome?.Deleted == true)
                    {
                        _notificationService.ShowSuccess("تم حذف المرفق بنجاح");
                    }
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"حدث خطأ أثناء حذف المرفق:\n{ex.Message}", "خطأ في حذف المرفق", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isDeletingAttachment = false;
            }
        }

        private void OpenCaseFolderButton_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null || _editorViewModel.SelectedCase.Id <= 0)
            {
                WpfMessageBox.Show("يرجى اختيار شكوى محفوظة أولاً لفتح مجلد المرفقات الخاص بها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                if (!_attachmentsViewModel.TryOpenCaseFolder(_editorViewModel.SelectedCase.Id, out var errorMessage))
                {
                    WpfMessageBox.Show(
                        errorMessage ?? "مجلد مرفقات الشكوى غير موجود حالياً على الجهاز.",
                        "مجلد الشكوى غير موجود",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر فتح مجلد الشكوى:\n{ex.Message}", "خطأ في فتح المجلد", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void MoveAttachmentButton_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null || _editorViewModel.SelectedCase.Id <= 0)
            {
                WpfMessageBox.Show("يرجى اختيار شكوى محفوظة أولاً لنقل أحد مرفقاتها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                WpfMessageBox.Show("يرجى اختيار مرفق من الجدول أولاً لنقله إلى شكوى أخرى.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

            try
            {
                var moveDialog = new MoveAttachmentDialog(
                    attachment,
                    _editorViewModel.SelectedCase.Id,
                    _editorViewModel.SelectedCase.CustomerName,
                    _caseService,
                    _attachmentsViewModel.FileManager,
                    currentUserId)
                {
                    Owner = this
                };

                if (moveDialog.ShowDialog() == true && moveDialog.SelectedTargetCase != null)
                {
                    var targetCase = moveDialog.SelectedTargetCase;
                    await RefreshCaseDataAsync();
                    UpdateCaseActionControlsState();
                    SetStatus($"تم نقل المرفق إلى الشكوى رقم {targetCase.Id}");
                    _notificationService.ShowSuccess(
                        "تم نقل المرفق بنجاح",
                        $"تم نقل المرفق '{attachment.FileName}' إلى الشكوى رقم {targetCase.Id} ({targetCase.CustomerName}).");
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر نقل المرفق '{attachment.FileName}':\n{ex.Message}", "خطأ في نقل المرفق", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void BackupAttachmentsZipButton_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null || _editorViewModel.SelectedCase.Id <= 0)
            {
                WpfMessageBox.Show("يرجى اختيار شكوى محفوظة أولاً لعمل نسخة مضغوطة لمرفقاتها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            try
            {
                var result = await AttachmentZipBackupHelper.BackupCaseAttachmentsToZipAsync(
                    this,
                    _editorViewModel.SelectedCase.Id,
                    _caseService,
                    _attachmentsViewModel.FileManager,
                    SetStatus,
                    AttachmentsPanel.AttachActionButton,
                    AttachmentsPanel.MoveActionButton,
                    AttachmentsPanel.BackupZipActionButton,
                    AttachmentsPanel.DeleteActionButton);

                if (result?.Success == true)
                {
                    _notificationService.ShowSuccess(
                        "تم نسخ المرفقات بنجاح",
                        $"تم ضغط {result.ArchivedCount} مرفق في ملف ZIP بنجاح.");
                }
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                WpfMessageBox.Show($"حدث خطأ أثناء عمل نسخة مضغوطة للمرفقات:\n{ex.Message}", "خطأ في النسخ الاحتياطي للمرفقات", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void AttachmentDetailsButton_Click(object? sender, EventArgs e)
        {
            _ = OpenSelectedAttachmentDetailsAsync(showSelectionWarning: true, focusDescriptionOnOpen: false);
        }

        private void EditAttachmentDescriptionButton_Click(object? sender, EventArgs e)
        {
            _ = OpenSelectedAttachmentDetailsAsync(showSelectionWarning: true, focusDescriptionOnOpen: true);
        }

        private async Task OpenSelectedAttachmentDetailsAsync(bool showSelectionWarning, bool focusDescriptionOnOpen = false)
        {
            if (_isOpeningAttachmentDetails) return;

            if (AttachmentsPanel.SelectedAttachment is not Attachment attachment)
            {
                if (showSelectionWarning)
                {
                    WpfMessageBox.Show("يرجى اختيار مرفق من الجدول أولاً لعرض تفاصيله.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                return;
            }

            _isOpeningAttachmentDetails = true;
            try
            {
                var detailsWindow = new AttachmentDetailsWindow(
                    attachment,
                    _attachmentsViewModel.FileManager,
                    _caseService,
                    _editorViewModel.SelectedCase?.CustomerName,
                    actorId: App.CurrentUser?.Id,
                    focusDescriptionOnOpen: focusDescriptionOnOpen)
                {
                    Owner = this
                };
                detailsWindow.ShowDialog();

                if (detailsWindow.AttachmentMoved && detailsWindow.MovedToCase != null)
                {
                    var targetCase = detailsWindow.MovedToCase;
                    await RefreshCaseDataAsync();
                    UpdateCaseActionControlsState();
                    SetStatus($"تم نقل المرفق إلى الشكوى رقم {targetCase.Id}");
                    _notificationService.ShowSuccess(
                        "تم نقل المرفق بنجاح",
                        $"تم نقل المرفق '{attachment.FileName}' إلى الشكوى رقم {targetCase.Id} ({targetCase.CustomerName}).");
                }
                else if (detailsWindow.HasChanges)
                {
                    await RefreshCaseDataAsync();
                    UpdateCaseActionControlsState();
                    SetStatus(StatusSaved);
                    _notificationService.ShowSuccess("تم تحديث وصف المرفق بنجاح.");
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر فتح تفاصيل المرفق '{attachment.FileName}'.\n\nالتفاصيل: {ex.Message}", "خطأ في عرض تفاصيل المرفق", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                _isOpeningAttachmentDetails = false;
            }
        }

    }
}
