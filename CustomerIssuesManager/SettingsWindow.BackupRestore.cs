using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using WpfApplication = System.Windows.Application;
using WpfCursors = System.Windows.Input.Cursors;
using WpfMessageBox = System.Windows.MessageBox;
using WpfMessageBoxButton = System.Windows.MessageBoxButton;
using WpfMessageBoxImage = System.Windows.MessageBoxImage;
using WpfMessageBoxResult = System.Windows.MessageBoxResult;

namespace CustomerIssuesManager
{
    public partial class SettingsWindow
    {
        #region Import/Export Settings
        private async void ExportSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "تصدير الإعدادات",
                    Filter = "ملفات JSON|*.json|جميع الملفات|*.*",
                    FileName = $"settings_{DateTime.Now:yyyyMMdd_HHmmss}.json"
                };

                if (saveFileDialog.ShowDialog(this) == true)
                {
                    bool success;
                    using (BusyScope.Enter(ExportSettingsButton, ImportSettingsButton))
                    {
                        success = await _settingsService.ExportSettingsAsync(saveFileDialog.FileName);
                    }
                    if (success)
                    {
                        _notificationService.ShowNotification("تم تصدير الإعدادات بنجاح", NotificationType.Success);
                    }
                    else
                    {
                        _notificationService.ShowNotification("فشل في تصدير الإعدادات", NotificationType.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في تصدير الإعدادات: {ex.Message}", NotificationType.Error);
            }
        }

        private async void ImportSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var openFileDialog = new Microsoft.Win32.OpenFileDialog
                {
                    Title = "استيراد الإعدادات",
                    Filter = "ملفات JSON|*.json|جميع الملفات|*.*"
                };

                if (openFileDialog.ShowDialog(this) == true)
                {
                    bool success;
                    using (BusyScope.Enter(ExportSettingsButton, ImportSettingsButton))
                    {
                        success = await _settingsService.ImportSettingsAsync(openFileDialog.FileName);
                    }
                    if (success)
                    {
                        _notificationService.ShowNotification("تم استيراد الإعدادات بنجاح", NotificationType.Success);
                        LoadCurrentSettings(); // Reload settings after import
                    }
                    else
                    {
                        _notificationService.ShowNotification("فشل في استيراد الإعدادات", NotificationType.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في استيراد الإعدادات: {ex.Message}", NotificationType.Error);
            }
        }
        #endregion

        private void SelectSecondaryBackupFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!IsCurrentUserAdmin())
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", WpfMessageBoxButton.OK, WpfMessageBoxImage.Warning);
                return;
            }

            try
            {
                var folderDialog = new Microsoft.Win32.OpenFolderDialog
                {
                    Title = "اختر مجلد النسخ الاحتياطي الثاني (هارد خارجي أو شبكة)"
                };

                var current = SecondaryBackupFolderTextBox.Text?.Trim();
                if (!string.IsNullOrWhiteSpace(current) && Directory.Exists(current))
                {
                    folderDialog.InitialDirectory = current;
                }

                if (folderDialog.ShowDialog(this) == true)
                {
                    SecondaryBackupFolderTextBox.Text = folderDialog.FolderName;
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في اختيار مجلد النسخ الاحتياطي الثاني: {ex.Message}", NotificationType.Error);
            }
        }

        private void ClearSecondaryBackupFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!IsCurrentUserAdmin())
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", WpfMessageBoxButton.OK, WpfMessageBoxImage.Warning);
                return;
            }

            SecondaryBackupFolderTextBox.Text = string.Empty;
        }


        private void SetActionButtonsEnabled(bool enabled)
        {
            CreateFullBackupButton.IsEnabled = enabled;
            CreateBackupButton.IsEnabled = enabled;
            RestoreBackupButton.IsEnabled = enabled;
            VerifyBackupButton.IsEnabled = enabled;
            MigrateLinkedAttachmentsButton.IsEnabled = enabled;
            SelectCustomFolderButton.IsEnabled = enabled;
            ResetAttachmentsFolderButton.IsEnabled = enabled;
            SelectSecondaryBackupFolderButton.IsEnabled = enabled;
            ClearSecondaryBackupFolderButton.IsEnabled = enabled;
            SaveSettingsButton.IsEnabled = enabled;
            ResetSettingsButton.IsEnabled = enabled;
            CancelButton.IsEnabled = enabled;
            OpenDatabaseFolderButton.IsEnabled = enabled;
            CleanupFilesButton.IsEnabled = enabled;
            ExportSettingsButton.IsEnabled = enabled;
            ImportSettingsButton.IsEnabled = enabled;
            RefreshMaintenanceStatsButton.IsEnabled = enabled;
            RunDatabaseMaintenanceButton.IsEnabled = enabled;
            CleanupBackupArtifactsButton.IsEnabled = enabled;
            SanitizeBloatedAuditLogsCheckBox.IsEnabled = enabled;
            PreMaintenanceBackupCheckBox.IsEnabled = enabled;
            RunWalCheckpointButton.IsEnabled = enabled;
            RunVacuumOnlyButton.IsEnabled = enabled;
            RunOptimizeButton.IsEnabled = enabled;
            CheckAttachmentsHealthButton.IsEnabled = enabled;
            ShowAttachmentsHealthDetailsButton.IsEnabled = enabled && _lastAttachmentsHealthReport != null &&
                (_lastAttachmentsHealthReport.MissingFiles.Count > 0 || _lastAttachmentsHealthReport.OrphanedFiles.Count > 0);
            QuarantineOrphanedAttachmentsButton.IsEnabled = enabled && _lastAttachmentsHealthReport != null &&
                _lastAttachmentsHealthReport.OrphanedFiles.Count > 0;
            GenerateSupportBundleButton.IsEnabled = enabled;
        }

        private async void CreateFullBackup_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress)
                return;

            // Step 1: Pre-flight size & file count estimation before zipping attachments
            FullBackupEstimate? estimate = null;
            Exception? estimateException = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter())
                {
                    estimate = await _backupService.EstimateFullBackupAsync();
                }
            }
            catch (Exception ex)
            {
                estimateException = ex;
            }
            finally
            {
                if (IsLoaded)
                {
                    SetActionButtonsEnabled(true);
                }
                _isBackupOrRestoreInProgress = false;
            }

            if (!IsLoaded)
                return;

            if (estimateException != null || estimate == null)
            {
                WpfMessageBox.Show(
                    $"تعذر حساب حجم النسخة الكاملة قبل البدء:\n{estimateException?.Message}",
                    "خطأ في النسخ الاحتياطي",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            var secondaryFolder = _settingsService.GetSecondaryBackupFolder()?.Trim();
            var secondaryNote = !string.IsNullOrWhiteSpace(secondaryFolder)
                ? $"\n• المسار الخارجي الثانوي: {secondaryFolder}"
                : string.Empty;

            var confirmMessage =
                "سيتم إنشاء «نسخة كاملة تشمل المرفقات (ZIP)» تضم قاعدة البيانات وجميع المرفقات المدارة (دون تضمين أي ملفات إعدادات أو أسرار).\n\n" +
                $"• حجم قاعدة البيانات: {FileManagerService.FormatFileSizeBytes(estimate.DatabaseSizeBytes)}\n" +
                $"• عدد ملفات المرفقات: {estimate.AttachmentFileCount:N0}\n" +
                $"• إجمالي حجم المرفقات: {FileManagerService.FormatFileSizeBytes(estimate.AttachmentsTotalSizeBytes)}\n" +
                $"• الحجم التقديري الإجمالي قبل الضغط: {FileManagerService.FormatFileSizeBytes(estimate.TotalEstimatedSizeBytes)}\n" +
                $"• مجلد الحفظ: {_backupService.GetBackupDirectory()}{secondaryNote}\n\n" +
                "هل ترغب في المتابعة الآن؟";

            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد إنشاء نسخة كاملة تشمل المرفقات",
                confirmMessage,
                confirmButtonText: "نعم، بدء النسخ الكامل",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Info,
                isDestructive: false);

            if (!confirmed)
                return;

            // Step 2: Run full backup inside modal progress dialog with safe cancellation
            FullBackupResult? fullResult = null;
            Exception? backupException = null;
            bool wasCancelled = false;

            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                var progressDialog = new BackupProgressDialog(
                    "إنشاء نسخة كاملة تشمل المرفقات (ZIP)",
                    (progress, token) => _backupService.CreateFullBackupAsync(destinationZipPath: null, progress, token))
                {
                    Owner = this
                };

                progressDialog.ShowDialog();
                wasCancelled = progressDialog.WasCancelled;
                fullResult = progressDialog.Result;
                backupException = progressDialog.BackupException;
            }
            catch (Exception ex)
            {
                backupException = ex;
            }
            finally
            {
                if (IsLoaded)
                {
                    SetActionButtonsEnabled(true);
                }
                _isBackupOrRestoreInProgress = false;
            }

            if (!IsLoaded)
                return;

            RefreshBackupHealthSummary();

            if (wasCancelled)
            {
                _notificationService.ShowNotification(
                    "تم إلغاء إنشاء النسخة الكاملة وحذف الملفات المؤقتة بأمان مع الإبقاء على النسخ السابقة سليمة.",
                    NotificationType.Warning);
                await RefreshMaintenanceStatsAsync(showErrorNotification: false);
                return;
            }

            if (backupException != null)
            {
                WpfMessageBox.Show(
                    $"فشل إنشاء النسخة الكاملة التي تشمل المرفقات (ZIP):\n{backupException.Message}",
                    "خطأ في النسخ الاحتياطي",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            await RefreshMaintenanceStatsAsync(showErrorNotification: false);

            if (fullResult != null)
            {
                var message =
                    "تم إنشاء «نسخة كاملة تشمل المرفقات (ZIP)» والتحقق من سلامتها بنجاح.\n\n" +
                    $"• اسم الملف: {Path.GetFileName(fullResult.ZipFilePath)}\n" +
                    $"• الحجم النهائي: {FileManagerService.FormatFileSizeBytes(fullResult.SizeBytes)}\n" +
                    $"• عدد المرفقات المضمّنة: {fullResult.AttachmentCount:N0}";

                if (fullResult.SecondaryCopyAttempted)
                {
                    message += fullResult.SecondaryCopySucceeded
                        ? $"\n• المسار الخارجي الثانوي: تم النسخ والتحقق بنجاح إلى ({Path.GetDirectoryName(fullResult.SecondaryCopyPath)})"
                        : $"\n• تنبيه المسار الخارجي الثانوي: {fullResult.SecondaryCopyError}";
                }

                if (fullResult.MissingAttachmentFiles.Count > 0)
                {
                    var preview = string.Join("\n", fullResult.MissingAttachmentFiles.Take(8).Select(m => $"• {m}"));
                    message += $"\n\n[تنبيه] يوجد {fullResult.MissingAttachmentFiles.Count} مرفق مسجّل غير موجود على الجهاز:\n{preview}";
                }

                WpfMessageBox.Show(
                    message,
                    fullResult.MissingAttachmentFiles.Count > 0 || (fullResult.SecondaryCopyAttempted && !fullResult.SecondaryCopySucceeded)
                        ? "تم إنشاء النسخة الكاملة مع تنبيهات"
                        : "تم إنشاء النسخة الكاملة بنجاح",
                    WpfMessageBoxButton.OK,
                    fullResult.MissingAttachmentFiles.Count > 0 || (fullResult.SecondaryCopyAttempted && !fullResult.SecondaryCopySucceeded)
                        ? WpfMessageBoxImage.Warning
                        : WpfMessageBoxImage.Information);
            }
        }

        private async void VerifyBackup_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress)
                return;

            var backupsDir = _backupService.GetBackupDirectory();
            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "اختر ملف نسخة احتياطية لفحص سلامته",
                Filter = "ملفات النسخ الاحتياطية|*.zip;*.db|نسخة كاملة (ZIP)|*.zip|قاعدة بيانات فقط (DB)|*.db|جميع الملفات|*.*",
                InitialDirectory = Directory.Exists(backupsDir) ? backupsDir : DatabasePathResolver.DataRootPath
            };

            if (openFileDialog.ShowDialog(this) != true)
                return;

            BackupValidationResult? validationResult = null;
            Exception? validationEx = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter())
                {
                    validationResult = await _backupService.ValidateBackupFileAsync(openFileDialog.FileName);
                }
            }
            catch (Exception ex)
            {
                validationEx = ex;
            }
            finally
            {
                if (IsLoaded)
                {
                    SetActionButtonsEnabled(true);
                }
                _isBackupOrRestoreInProgress = false;
            }

            if (!IsLoaded)
                return;

            if (validationEx != null)
            {
                WpfMessageBox.Show(
                    $"حدث خطأ أثناء فحص الملف:\n{validationEx.Message}",
                    "خطأ في الفحص",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            if (validationResult?.IsValid == true)
            {
                WpfMessageBox.Show(
                    $"[نجاح] ملف النسخة الاحتياطية سليم وجاهز للاستعادة.\n\n" +
                    $"• الملف: {Path.GetFileName(openFileDialog.FileName)}\n" +
                    $"• التفاصيل: {validationResult.SummaryDetails ?? "اجتاز فحص السلامة بنجاح."}",
                    "نتيجة فحص النسخة الاحتياطية",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Information);
            }
            else
            {
                WpfMessageBox.Show(
                    $"[خطأ] ملف النسخة الاحتياطية غير صالح أو تالف:\n\n{validationResult?.ErrorMessage}",
                    "فشل فحص النسخة الاحتياطية",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
            }
        }

        private async void CreateBackup_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress)
                return;

            Exception? backupException = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter())
                {
                    await _backupService.CreateBackupAsync();
                }
            }
            catch (Exception ex)
            {
                backupException = ex;
            }
            finally
            {
                SetActionButtonsEnabled(true);
                _isBackupOrRestoreInProgress = false;
            }

            RefreshBackupHealthSummary();

            if (backupException != null)
            {
                WpfMessageBox.Show(
                    $"فشل إنشاء النسخة الاحتياطية:\n{backupException.Message}",
                    "خطأ في النسخ الاحتياطي",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            _notificationService.ShowNotification("تم إنشاء نسخة قاعدة البيانات (.db) والتحقق من سلامتها بنجاح", NotificationType.Success);
            await RefreshMaintenanceStatsAsync(showErrorNotification: false);
        }

        private async void RestoreBackup_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress)
                return;

            var backupsDir = _backupService.GetBackupDirectory();
            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "اختر ملف النسخة الاحتياطية للاستعادة",
                Filter = "ملفات النسخ الاحتياطية|*.zip;*.db|نسخة كاملة (ZIP)|*.zip|قاعدة بيانات فقط (DB)|*.db|جميع الملفات|*.*",
                InitialDirectory = Directory.Exists(backupsDir) ? backupsDir : DatabasePathResolver.DataRootPath
            };

            if (openFileDialog.ShowDialog(this) != true)
                return;

            var selectedFilePath = openFileDialog.FileName;

            // Step 1: Validate the selected file & inspect live vs backup latest numbers / unmatched folders
            BackupRestorePreview? restorePreview = null;
            Exception? validationException = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter())
                {
                    restorePreview = await _backupService.InspectRestoreImpactAsync(selectedFilePath);
                }
            }
            catch (Exception ex)
            {
                validationException = ex;
            }
            finally
            {
                SetActionButtonsEnabled(true);
                _isBackupOrRestoreInProgress = false;
            }

            if (validationException != null)
            {
                WpfMessageBox.Show(
                    $"حدث خطأ أثناء فحص ملف النسخة الاحتياطية:\n{validationException.Message}",
                    "خطأ في فحص النسخة الاحتياطية",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            var validationResult = restorePreview?.Validation;
            if (restorePreview == null || validationResult == null || !validationResult.IsValid)
            {
                WpfMessageBox.Show(
                    validationResult?.ErrorMessage ?? "الملف المختار ليس ملف قاعدة بيانات SQLite سليماً ولا يمكن استعادته.",
                    "ملف نسخة احتياطية غير صالح",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            // Step 2: Explicit Egyptian Arabic confirmation warning with live vs backup latest Case/Correspondence numbers & unmatched folders notice
            var fileName = Path.GetFileName(selectedFilePath);
            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد استعادة النسخة الاحتياطية",
                restorePreview.FormattedArabicWarning,
                confirmButtonText: "نعم، استعادة النسخة",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Warning,
                isDestructive: true);

            if (!confirmed)
                return;

            // Step 3: Execute transaction-safe restore + live EF/UI reload without restarting
            BackupRestoreResult? restoreResult = null;
            Exception? restoreException = null;
            bool restoreCancelledByUser = false;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter())
                {
                    if (WpfApplication.Current is App currentApp)
                    {
                        restoreResult = await currentApp.RestoreDatabaseAndRefreshAsync(selectedFilePath);
                    }
                    else
                    {
                        restoreResult = await _backupService.RestoreBackupAsync(selectedFilePath);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                restoreCancelledByUser = true;
            }
            catch (Exception ex)
            {
                restoreException = ex;
            }
            finally
            {
                if (IsLoaded)
                {
                    SetActionButtonsEnabled(true);
                }
                _isBackupOrRestoreInProgress = false;
            }

            if (!IsLoaded || restoreCancelledByUser)
            {
                return;
            }

            if (restoreException != null)
            {
                WpfMessageBox.Show(
                    $"فشلت عملية استعادة النسخة الاحتياطية:\n\n{restoreException.Message}",
                    "خطأ في الاستعادة",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            if (restoreResult != null)
            {
                DatabasePathTextBox.Text = restoreResult.TargetDatabasePath;
            }

            var safetyBackupNote = !string.IsNullOrWhiteSpace(restoreResult?.SafetyBackupPath)
                ? $"\n\nتم حفظ نسخة أمان من بياناتك السابقة في مجلد Backups باسم:\n{Path.GetFileName(restoreResult.SafetyBackupPath)}"
                : string.Empty;

            var attachmentsNote = restoreResult?.IsFullZipRestore == true
                ? $"\nتمت استعادة {restoreResult.RestoredAttachmentsCount} مرفق بنجاح."
                : string.Empty;

            var archivedNote = restoreResult != null && restoreResult.ArchivedUnmatchedFoldersCount > 0
                ? $"\nتمت أرشفة {restoreResult.ArchivedUnmatchedFoldersCount} مجلد مرفقات زائد (غير موجود في النسخة المستعادة) داخل مجلد:\n{Path.GetFileName(restoreResult.ArchivedUnmatchedFoldersDirectory)}"
                : string.Empty;

            WpfMessageBox.Show(
                $"تمت استعادة النسخة الاحتياطية ({fileName}) وتحديث البيانات بنجاح بدون الحاجة لإعادة تشغيل البرنامج.{attachmentsNote}{archivedNote}{safetyBackupNote}",
                "تمت الاستعادة بنجاح",
                WpfMessageBoxButton.OK,
                WpfMessageBoxImage.Information);

            RefreshBackupHealthSummary();
            await RefreshMaintenanceStatsAsync(showErrorNotification: false);
        }

    }
}
