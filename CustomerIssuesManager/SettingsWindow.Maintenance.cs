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
        private async void MigrateLinkedAttachments_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress)
                return;

            if (!IsCurrentUserAdmin())
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", WpfMessageBoxButton.OK, WpfMessageBoxImage.Warning);
                return;
            }

            var caseService = _serviceProvider?.GetService<ICaseService>();
            if (caseService == null)
            {
                WpfMessageBox.Show("تعذر الوصول لخدمة الشكاوى لتنفيذ الترحيل.", "خطأ", WpfMessageBoxButton.OK, WpfMessageBoxImage.Error);
                return;
            }

            var confirm = ArabicConfirmDialog.Confirm(
                this,
                "ترحيل المرفقات المربوطة القديمة",
                "سيتم فحص جميع المرفقات القديمة المربوطة بمسارات خارجية ونسخ المتاح منها إلى مجلد مرفقات البرنامج بمسارات نسبية محمولة (مع الاحتفاظ بالملفات الأصلية دون حذف).\n\nهل تريد البدء الآن؟",
                confirmButtonText: "نعم، بدء الترحيل",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Question,
                isDestructive: false);

            if (!confirm)
                return;

            LinkedAttachmentsMigrationResult? migrationResult = null;
            Exception? migrationError = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter())
                {
                    migrationResult = await caseService.MigrateLinkedAttachmentsAsync(_currentUserSession?.CurrentUserId);
                }
            }
            catch (Exception ex)
            {
                migrationError = ex;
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

            if (migrationError != null)
            {
                WpfMessageBox.Show(
                    $"فشل ترحيل المرفقات المربوطة:\n\n{migrationError.Message}",
                    "خطأ في الترحيل",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            if (migrationResult != null)
            {
                var summary =
                    $"نتيجة فحص وترحيل المرفقات:\n\n" +
                    $"• إجمالي المرفقات المفحوصة: {migrationResult.TotalScanned}\n" +
                    $"• مرفقات داخل مجلد البرنامج مسبقاً: {migrationResult.AlreadyManagedCount}\n" +
                    $"• مرفقات مربوطة تم نسخها وترحيلها بنجاح: {migrationResult.MigratedCount}\n" +
                    $"• ملفات مفقودة أو تعذر نسخها: {migrationResult.MissingOrFailedFiles.Count}";

                if (migrationResult.MissingOrFailedFiles.Count > 0)
                {
                    var preview = string.Join("\n", migrationResult.MissingOrFailedFiles.Take(10).Select(m => $"• {m}"));
                    var extra = migrationResult.MissingOrFailedFiles.Count > 10
                        ? $"\n... وعدد {migrationResult.MissingOrFailedFiles.Count - 10} ملفات أخرى"
                        : string.Empty;
                    summary += $"\n\nتفاصيل الملفات المفقودة/المتعذرة:\n{preview}{extra}";
                }

                WpfMessageBox.Show(
                    summary,
                    "نتيجة ترحيل المرفقات",
                    WpfMessageBoxButton.OK,
                    migrationResult.MissingOrFailedFiles.Count > 0 ? WpfMessageBoxImage.Warning : WpfMessageBoxImage.Information);
            }
        }


        #region Database Maintenance & Backup Artifact Hygiene
        private async Task RefreshMaintenanceStatsAsync(bool showErrorNotification = true)
        {
            if (_isRefreshingMaintenanceStats || !IsLoaded)
            {
                return;
            }

            _isRefreshingMaintenanceStats = true;
            try
            {
                var stats = await _databaseMaintenanceService.GetMaintenanceStatsAsync();
                if (!IsLoaded)
                {
                    return;
                }

                var dbSizeText = FileManagerService.FormatFileSizeBytes(stats.TotalDatabaseSizeBytes);
                if (stats.WalFileSizeBytes > 0)
                {
                    dbSizeText += $" (شامل ملف WAL بحجم {FileManagerService.FormatFileSizeBytes(stats.WalFileSizeBytes)})";
                }
                MaintenanceDbSizeTextBlock.Text = dbSizeText;

                MaintenanceBloatedAuditTextBlock.Text = stats.BloatedAuditLogCount == 0
                    ? "لا يوجد (سجلات التدقيق سليمة)"
                    : $"{stats.BloatedAuditLogCount} سجل (حوالي {FileManagerService.FormatFileSizeBytes(stats.BloatedAuditPayloadBytes)})";

                MaintenanceBackupArtifactsTextBlock.Text = stats.CorruptedOrOrphanedBackupArtifactsCount == 0
                    ? "لا يوجد"
                    : $"{stats.CorruptedOrOrphanedBackupArtifactsCount} ملف ({FileManagerService.FormatFileSizeBytes(stats.CorruptedOrOrphanedBackupArtifactsSizeBytes)})";

                var freeSpaceText = stats.AvailableDiskSpaceBytes >= 0
                    ? FileManagerService.FormatFileSizeBytes(stats.AvailableDiskSpaceBytes)
                    : "غير متاحة";
                MaintenanceDiskAndBackupsTextBlock.Text = $"{stats.ValidBackupsCount} نسخة سليمة  |  المساحة المتاحة: {freeSpaceText}";
            }
            catch (Exception ex)
            {
                if (IsLoaded)
                {
                    MaintenanceDbSizeTextBlock.Text = "تعذر قراءة الإحصائيات";
                    MaintenanceBloatedAuditTextBlock.Text = "—";
                    MaintenanceBackupArtifactsTextBlock.Text = "—";
                    MaintenanceDiskAndBackupsTextBlock.Text = "—";
                }

                if (showErrorNotification)
                {
                    _notificationService.ShowNotification($"تعذر تحديث إحصائيات الصيانة: {ex.Message}", NotificationType.Error);
                }
            }
            finally
            {
                _isRefreshingMaintenanceStats = false;
            }
        }

        private async void RefreshMaintenanceStats_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress)
            {
                return;
            }

            using (BusyScope.Enter(RefreshMaintenanceStatsButton))
            {
                await RefreshMaintenanceStatsAsync(showErrorNotification: true);
            }
        }

        private async void RunDatabaseMaintenance_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress)
            {
                return;
            }

            var sanitizeBloatedLogs = SanitizeBloatedAuditLogsCheckBox.IsChecked ?? true;
            var createBackup = PreMaintenanceBackupCheckBox.IsChecked ?? true;

            var confirmMessage =
                "هل أنت متأكد من بدء عملية صيانة وضغط قاعدة البيانات؟\n\n" +
                $"• تنظيف سجلات التدقيق المتضخمة (> 64 كيلوبايت مع الحفاظ على سجل العملية): {(sanitizeBloatedLogs ? "نعم" : "لا")}\n" +
                $"• إنشاء نسخة احتياطية قبل الصيانة: {(createBackup ? "نعم" : "لا")}\n" +
                "• ضغط قاعدة البيانات واستعادة المساحة (VACUUM): نعم\n\n" +
                "قد تستغرق العملية عدة ثوانٍ أو دقائق حسب حجم قاعدة البيانات. يرجى عدم إغلاق البرنامج أثناء التنفيذ.";

            var confirmedMaintenance = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد صيانة قاعدة البيانات",
                confirmMessage,
                confirmButtonText: "نعم، بدء الصيانة",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Warning,
                isDestructive: false);

            if (!confirmedMaintenance)
            {
                return;
            }

            DatabaseMaintenanceResult? result = null;
            Exception? maintenanceException = null;

            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter())
                {
                    var options = new DatabaseMaintenanceOptions
                    {
                        SanitizeBloatedAuditLogs = sanitizeBloatedLogs,
                        CompactDatabase = true,
                        CreatePreMaintenanceBackup = createBackup,
                        BloatThresholdBytes = DatabaseMaintenanceOptions.DefaultBloatThresholdBytes
                    };

                    result = await _databaseMaintenanceService.RunMaintenanceAsync(options);
                }
            }
            catch (Exception ex)
            {
                maintenanceException = ex;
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
            {
                return;
            }

            if (maintenanceException != null)
            {
                WpfMessageBox.Show(
                    $"فشلت عملية صيانة قاعدة البيانات:\n\n{maintenanceException.Message}",
                    "خطأ في الصيانة",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                await RefreshMaintenanceStatsAsync(showErrorNotification: false);
                return;
            }

            await RefreshMaintenanceStatsAsync(showErrorNotification: false);

            if (result != null)
            {
                var backupNameText = !string.IsNullOrWhiteSpace(result.PreMaintenanceBackupPath)
                    ? Path.GetFileName(result.PreMaintenanceBackupPath)
                    : "لم يتم إنشاؤها (غير مفعّل)";

                var summary =
                    "تمت صيانة وضغط قاعدة البيانات بنجاح!\n\n" +
                    $"• الحجم قبل الصيانة: {FileManagerService.FormatFileSizeBytes(result.SizeBeforeBytes)}\n" +
                    $"• الحجم بعد الصيانة: {FileManagerService.FormatFileSizeBytes(result.SizeAfterBytes)}\n" +
                    $"• المساحة الموفّرة: {FileManagerService.FormatFileSizeBytes(result.ReclaimedBytes)}\n" +
                    $"• عدد سجلات التدقيق المنظّفة: {result.SanitizedAuditRowsCount}\n" +
                    $"• النسخة الاحتياطية قبل الصيانة: {backupNameText}\n" +
                    $"• مدة التنفيذ: {result.Duration.TotalSeconds:F1} ثانية";

                WpfMessageBox.Show(
                    summary,
                    "نتيجة صيانة قاعدة البيانات",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Information);
            }
        }

        private async void CleanupBackupArtifacts_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress)
            {
                return;
            }

            BackupArtifactCleanupResult? cleanupResult = null;
            Exception? cleanupException = null;

            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter())
                {
                    cleanupResult = await _backupService.CleanupBackupArtifactsAsync();
                }
            }
            catch (Exception ex)
            {
                cleanupException = ex;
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
            {
                return;
            }

            if (cleanupException != null)
            {
                WpfMessageBox.Show(
                    $"فشل تنظيف ملفات النسخ الاحتياطي التالفة/اليتيمة:\n\n{cleanupException.Message}",
                    "خطأ في التنظيف",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            await RefreshMaintenanceStatsAsync(showErrorNotification: false);

            if (cleanupResult == null || (cleanupResult.TotalDeletedFilesCount == 0 && cleanupResult.SkippedLockedFilesCount == 0))
            {
                _notificationService.ShowNotification("لا توجد ملفات نسخ احتياطي تالفة أو يتيمة للتنظيف حالياً.", NotificationType.Info);
                return;
            }

            var skippedNote = cleanupResult.SkippedLockedFilesCount > 0
                ? $"\n• ملفات تم تخطيها لأنها مستخدمة حالياً: {cleanupResult.SkippedLockedFilesCount}"
                : string.Empty;

            WpfMessageBox.Show(
                $"تم تنظيف ملفات النسخ الاحتياطي التالفة واليتيمة بنجاح.\n\n" +
                $"• إجمالي الملفات المحذوفة: {cleanupResult.TotalDeletedFilesCount}\n" +
                $"• نسخ تالفة (0 بايت): {cleanupResult.DeletedZeroByteBackupsCount}\n" +
                $"• ملفات journal/wal/shm يتيمة: {cleanupResult.DeletedOrphanedCompanionsCount}\n" +
                $"• ملفات مؤقتة (.tmp): {cleanupResult.DeletedTempFilesCount}\n" +
                $"• المساحة الموفّرة: {FileManagerService.FormatFileSizeBytes(cleanupResult.ReclaimedBytes)}{skippedNote}",
                "نتيجة تنظيف ملفات النسخ الاحتياطي",
                WpfMessageBoxButton.OK,
                WpfMessageBoxImage.Information);
        }

        private async void RunWalCheckpoint_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress || !IsCurrentUserAdmin())
            {
                return;
            }

            SqliteWalCheckpointResult? result = null;
            Exception? error = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter(RunWalCheckpointButton))
                {
                    result = await _databaseMaintenanceService.RunWalCheckpointAsync();
                }
            }
            catch (Exception ex)
            {
                error = ex;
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
            {
                return;
            }

            await RefreshMaintenanceStatsAsync(showErrorNotification: false);

            if (error != null)
            {
                WpfMessageBox.Show(
                    $"تعذر تنفيذ دمج سجل WAL:\n\n{error.Message}",
                    "خطأ في الصيانة",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            if (result != null)
            {
                WpfMessageBox.Show(
                    "تم تنفيذ دمج سجل WAL (PRAGMA wal_checkpoint(TRUNCATE)) بنجاح.\n\n" +
                    $"• الإطارات المدمجة: {result.CheckpointedFrames:N0} من {result.LogFrames:N0} (مشغول: {result.BusyFrames:N0})\n" +
                    $"• حجم ملف WAL قبل الدمج: {FileManagerService.FormatFileSizeBytes(result.WalSizeBeforeBytes)}\n" +
                    $"• حجم ملف WAL بعد الدمج: {FileManagerService.FormatFileSizeBytes(result.WalSizeAfterBytes)}\n" +
                    $"• إجمالي الحجم قبل / بعد: {FileManagerService.FormatFileSizeBytes(result.SizeBeforeBytes)} → {FileManagerService.FormatFileSizeBytes(result.SizeAfterBytes)}\n" +
                    $"• المدة: {result.Duration.TotalMilliseconds:F0} مللي ثانية",
                    "نتيجة دمج سجل WAL",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Information);
            }
        }

        private async void RunVacuumOnly_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress || !IsCurrentUserAdmin())
            {
                return;
            }

            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد ضغط قاعدة البيانات (VACUUM)",
                "سيتم تنفيذ أمر ضغط قاعدة البيانات (SQLite VACUUM) لإعادة بناء ملف القاعدة واستعادة المساحة غير المستخدمة دون تعديل أي بيانات.\n\nهل ترغب في المتابعة الآن؟",
                confirmButtonText: "نعم، تنفيذ VACUUM",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Warning,
                isDestructive: false);

            if (!confirmed)
            {
                return;
            }

            SqliteVacuumResult? result = null;
            Exception? error = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter(RunVacuumOnlyButton))
                {
                    result = await _databaseMaintenanceService.RunVacuumAsync();
                }
            }
            catch (Exception ex)
            {
                error = ex;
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
            {
                return;
            }

            await RefreshMaintenanceStatsAsync(showErrorNotification: false);

            if (error != null)
            {
                WpfMessageBox.Show(
                    $"تعذر تنفيذ ضغط قاعدة البيانات (VACUUM):\n\n{error.Message}",
                    "خطأ في الصيانة",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            if (result != null)
            {
                WpfMessageBox.Show(
                    "تم تنفيذ ضغط قاعدة البيانات (VACUUM) بنجاح.\n\n" +
                    $"• الحجم قبل الضغط: {FileManagerService.FormatFileSizeBytes(result.SizeBeforeBytes)}\n" +
                    $"• الحجم بعد الضغط: {FileManagerService.FormatFileSizeBytes(result.SizeAfterBytes)}\n" +
                    $"• المساحة الموفّرة: {FileManagerService.FormatFileSizeBytes(result.ReclaimedBytes)}\n" +
                    $"• المدة: {result.Duration.TotalSeconds:F2} ثانية",
                    "نتيجة ضغط قاعدة البيانات",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Information);
            }
        }

        private async void RunOptimize_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress || !IsCurrentUserAdmin())
            {
                return;
            }

            SqliteOptimizeResult? result = null;
            Exception? error = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter(RunOptimizeButton))
                {
                    result = await _databaseMaintenanceService.RunOptimizeAsync();
                }
            }
            catch (Exception ex)
            {
                error = ex;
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
            {
                return;
            }

            if (error != null)
            {
                WpfMessageBox.Show(
                    $"تعذر تنفيذ تحسين الفهارس (PRAGMA optimize):\n\n{error.Message}",
                    "خطأ في الصيانة",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            if (result != null)
            {
                _notificationService.ShowNotification(
                    $"تم تنفيذ تحسين الفهارس (PRAGMA optimize) بنجاح خلال {result.Duration.TotalMilliseconds:F0} مللي ثانية.",
                    NotificationType.Success);
            }
        }

        private async void CheckAttachmentsHealth_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress || !IsCurrentUserAdmin())
            {
                return;
            }

            if (_attachmentsHealthService == null)
            {
                WpfMessageBox.Show("خدمة فحص سلامة المرفقات غير متوفرة حالياً.", "تنبيه", WpfMessageBoxButton.OK, WpfMessageBoxImage.Warning);
                return;
            }

            AttachmentsHealthReport? report = null;
            Exception? error = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter(CheckAttachmentsHealthButton))
                {
                    report = await _attachmentsHealthService.CheckHealthAsync();
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                _lastAttachmentsHealthReport = report;
                if (IsLoaded)
                {
                    SetActionButtonsEnabled(true);
                }
                _isBackupOrRestoreInProgress = false;
            }

            if (!IsLoaded)
            {
                return;
            }

            if (error != null)
            {
                AttachmentsHealthSummaryTextBlock.Text = $"تعذر إتمام فحص سلامة المرفقات: {error.Message}";
                WpfMessageBox.Show($"تعذر فحص سلامة المرفقات:\n\n{error.Message}", "خطأ في الفحص", WpfMessageBoxButton.OK, WpfMessageBoxImage.Error);
                return;
            }

            if (report != null)
            {
                UpdateAttachmentsHealthSummaryUi(report);
            }
        }

        private void UpdateAttachmentsHealthSummaryUi(AttachmentsHealthReport report)
        {
            var statusLine = report.MissingFiles.Count == 0 && report.OrphanedFiles.Count == 0
                ? "سلامة المرفقات ممتازة — لا توجد ملفات مفقودة أو يتيمة."
                : $"تم رصد {report.MissingFiles.Count:N0} ملف مفقود و {report.OrphanedFiles.Count:N0} ملف يتيم ({FileManagerService.FormatFileSizeBytes(report.TotalOrphanedBytes)}).";

            AttachmentsHealthSummaryTextBlock.Text =
                $"{statusLine}\n" +
                $"• إجمالي سجلات المرفقات في القاعدة: {report.TotalDbAttachments:N0} (نشطة: {report.ActiveCaseAttachmentsCount:N0}، سلة المحذوفات: {report.SoftDeletedCaseAttachmentsCount:N0})\n" +
                $"• مرفقات سليمة وموجودة على القرص: {report.ValidAttachmentsCount:N0}";

            AttachmentsHealthSummaryTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(
                    report.MissingFiles.Count == 0 && report.OrphanedFiles.Count == 0 ? "#15803D" : "#B45309"));
        }

        private void ShowAttachmentsHealthDetails_Click(object sender, RoutedEventArgs e)
        {
            if (_lastAttachmentsHealthReport == null)
            {
                return;
            }

            var report = _lastAttachmentsHealthReport;
            var lines = new List<string>();

            if (report.MissingFiles.Count > 0)
            {
                lines.Add($"الملفات المفقودة المسجلة في قاعدة البيانات ({report.MissingFiles.Count}):");
                foreach (var m in report.MissingFiles.Take(15))
                {
                    var deletedNote = m.IsCaseSoftDeleted ? " [في سلة المحذوفات]" : string.Empty;
                    lines.Add($"• شكوى {m.CaseNumber}{deletedNote} — {m.FileName} ({m.StoredPath})");
                }
                if (report.MissingFiles.Count > 15)
                {
                    lines.Add($"... وعدد {report.MissingFiles.Count - 15} ملفات مفقودة أخرى");
                }
                lines.Add(string.Empty);
            }

            if (report.OrphanedFiles.Count > 0)
            {
                lines.Add($"الملفات اليتيمة داخل مجلد المرفقات ({report.OrphanedFiles.Count} — {FileManagerService.FormatFileSizeBytes(report.TotalOrphanedBytes)}):");
                foreach (var o in report.OrphanedFiles.Take(15))
                {
                    lines.Add($"• {o.RelativePath} ({FileManagerService.FormatFileSizeBytes(o.SizeBytes)})");
                }
                if (report.OrphanedFiles.Count > 15)
                {
                    lines.Add($"... وعدد {report.OrphanedFiles.Count - 15} ملفات يتيمة أخرى");
                }
            }

            WpfMessageBox.Show(
                string.Join("\n", lines),
                "تفاصيل فحص سلامة المرفقات",
                WpfMessageBoxButton.OK,
                WpfMessageBoxImage.Information);
        }

        private async void QuarantineOrphanedAttachments_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress || !IsCurrentUserAdmin() || _attachmentsHealthService == null)
            {
                return;
            }

            if (_lastAttachmentsHealthReport == null || _lastAttachmentsHealthReport.OrphanedFiles.Count == 0)
            {
                return;
            }

            var orphanCount = _lastAttachmentsHealthReport.OrphanedFiles.Count;
            var orphanSize = FileManagerService.FormatFileSizeBytes(_lastAttachmentsHealthReport.TotalOrphanedBytes);

            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد أرشفة الملفات اليتيمة",
                $"سيتم إعادة التحقق من قاعدة البيانات ثم نقل {orphanCount:N0} ملف يتيم ({orphanSize}) إلى مجلد أرشيف آمن (Archived_Orphaned_*) داخل مجلد المرفقات.\n\n" +
                "لن يتم المساس بأي سجل في قاعدة البيانات أو أي ملف مرتبط بشكوى نشطة أو في سلة المحذوفات.\n\nهل ترغب في المتابعة؟",
                confirmButtonText: "نعم، أرشفة الملفات اليتيمة",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Warning,
                isDestructive: false);

            if (!confirmed)
            {
                return;
            }

            var candidatePaths = _lastAttachmentsHealthReport.OrphanedFiles.Select(o => o.FullPath).ToList();
            OrphanedFilesCleanupResult? cleanupResult = null;
            AttachmentsHealthReport? refreshedReport = null;
            Exception? error = null;

            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter(QuarantineOrphanedAttachmentsButton))
                {
                    cleanupResult = await _attachmentsHealthService.QuarantineOrphanedFilesAsync(candidatePaths);
                    refreshedReport = await _attachmentsHealthService.CheckHealthAsync();
                }
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                if (refreshedReport != null)
                {
                    _lastAttachmentsHealthReport = refreshedReport;
                }
                if (IsLoaded)
                {
                    SetActionButtonsEnabled(true);
                }
                _isBackupOrRestoreInProgress = false;
            }

            if (!IsLoaded)
            {
                return;
            }

            if (refreshedReport != null)
            {
                UpdateAttachmentsHealthSummaryUi(refreshedReport);
            }

            if (error != null)
            {
                WpfMessageBox.Show($"تعذر أرشفة الملفات اليتيمة:\n\n{error.Message}", "خطأ", WpfMessageBoxButton.OK, WpfMessageBoxImage.Error);
                return;
            }

            if (cleanupResult != null)
            {
                var folderNote = !string.IsNullOrWhiteSpace(cleanupResult.QuarantineDirectoryPath)
                    ? $"\n• مجلد الأرشيف الآمن: {Path.GetFileName(cleanupResult.QuarantineDirectoryPath)}"
                    : string.Empty;
                var errorsNote = cleanupResult.Errors.Count > 0
                    ? $"\n• تعذر نقل {cleanupResult.Errors.Count} ملفات (قد تكون مفتوحة حالياً)."
                    : string.Empty;

                WpfMessageBox.Show(
                    "اكتملت أرشفة الملفات اليتيمة بأمان.\n\n" +
                    $"• الملفات المؤرشفة: {cleanupResult.QuarantinedCount:N0} ({FileManagerService.FormatFileSizeBytes(cleanupResult.QuarantinedBytes)})\n" +
                    $"• ملفات تم تخطيها (مرتبطة أو غير متاحة): {cleanupResult.SkippedNowReferencedOrInvalidCount:N0}{folderNote}{errorsNote}",
                    "نتيجة أرشفة الملفات اليتيمة",
                    WpfMessageBoxButton.OK,
                    cleanupResult.Errors.Count > 0 ? WpfMessageBoxImage.Warning : WpfMessageBoxImage.Information);
            }
        }

        private async void GenerateSupportBundle_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress || !IsCurrentUserAdmin())
            {
                return;
            }

            if (_supportBundleService == null)
            {
                WpfMessageBox.Show("خدمة توليد حزمة الدعم الفني غير متوفرة حالياً.", "تنبيه", WpfMessageBoxButton.OK, WpfMessageBoxImage.Warning);
                return;
            }

            var saveDialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "حفظ حزمة الدعم الفني المنقّاة",
                Filter = "حزمة دعم فني مضغوطة (*.zip)|*.zip",
                FileName = $"support-bundle-{DateTime.Now:yyyyMMdd_HHmmss}.zip"
            };

            if (saveDialog.ShowDialog(this) != true)
            {
                return;
            }

            SupportBundleResult? bundleResult = null;
            Exception? error = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter(GenerateSupportBundleButton))
                {
                    bundleResult = await _supportBundleService.CreateSupportBundleAsync(
                        saveDialog.FileName,
                        AppVersionHelper.GetDisplayVersion());
                }
            }
            catch (Exception ex)
            {
                error = ex;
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
            {
                return;
            }

            if (error != null)
            {
                WpfMessageBox.Show($"تعذر توليد حزمة الدعم الفني المنقّاة:\n\n{error.Message}", "خطأ", WpfMessageBoxButton.OK, WpfMessageBoxImage.Error);
                return;
            }

            if (bundleResult != null)
            {
                _notificationService.ShowNotification(
                    $"تم إنشاء حزمة الدعم الفني المنقّاة بنجاح ({FileManagerService.FormatFileSizeBytes(bundleResult.SizeBytes)}).",
                    NotificationType.Success);

                var openFolder = ArabicConfirmDialog.Confirm(
                    this,
                    "تم إنشاء حزمة الدعم الفني بنجاح",
                    "تم توليد حزمة الدعم الفني المنقّاة والتحقق من خلوّها من قاعدة البيانات والمرفقات والأسرار.\n\n" +
                    $"• الملف: {Path.GetFileName(bundleResult.ZipFilePath)}\n" +
                    $"• الحجم: {FileManagerService.FormatFileSizeBytes(bundleResult.SizeBytes)}\n" +
                    $"• عدد الملفات المضمّنة: {bundleResult.TotalEntriesCount:N0} (تشمل {bundleResult.IncludedLogFilesCount:N0} ملف سجل منقّح)\n\n" +
                    "هل تريد فتح موقع الملف في مستكشف الملفات؟",
                    confirmButtonText: "فتح موقع الملف",
                    cancelButtonText: "إغلاق",
                    tone: ArabicConfirmTone.Info,
                    isDestructive: false);

                if (openFolder)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{bundleResult.ZipFilePath}\"")
                        {
                            UseShellExecute = true
                        });
                    }
                    catch
                    {
                        // Non-fatal
                    }
                }
            }
        }
        #endregion

        private async void CleanupFiles_Click(object sender, RoutedEventArgs e)
        {
            if (_isBackupOrRestoreInProgress)
            {
                return;
            }

            if (!IsCurrentUserAdmin())
            {
                WpfMessageBox.Show(
                    CurrentUserSession.AdminOnlyErrorMessage,
                    "صلاحيات غير كافية",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Warning);
                return;
            }

            var confirmedCleanup = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد تنظيف النسخ القديمة",
                $"هل أنت متأكد من تنظيف النسخ الاحتياطية القديمة والملفات التالفة؟\n\n" +
                $"سيتم تطبيق إعدادات الاحتفاظ الحالية (الحد الأقصى: {_settingsService.GetBackupCount()} نسخة، فترة الاحتفاظ اليومي: {_settingsService.GetBackupRetention()} يوماً) " +
                $"مع الحفاظ الدائم على أحدث نسخة صالحة ونسخ الأمان (قبل التحديث/الاستعادة/الصيانة).",
                confirmButtonText: "نعم، تنظيف القديم",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Danger,
                isDestructive: true);

            if (!confirmedCleanup)
            {
                return;
            }

            BackupArtifactCleanupResult? artifactResult = null;
            int deletedOldBackupsCount = 0;
            Exception? cleanupException = null;

            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter(CleanupFilesButton))
                {
                    artifactResult = await _backupService.CleanupBackupArtifactsAsync();
                    var regularBefore = _backupService.GetAvailableBackups().Count(b => !b.IsSafetyBackup);
                    await Task.Run(() => _backupService.CleanupOldBackups());
                    var regularAfter = _backupService.GetAvailableBackups().Count(b => !b.IsSafetyBackup);
                    deletedOldBackupsCount = Math.Max(0, regularBefore - regularAfter);
                }
            }
            catch (Exception ex)
            {
                cleanupException = ex;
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
            {
                return;
            }

            if (cleanupException != null)
            {
                _notificationService.ShowNotification($"خطأ في تنظيف الملفات: {cleanupException.Message}", NotificationType.Error);
                return;
            }

            await RefreshMaintenanceStatsAsync(showErrorNotification: false);

            var deletedArtifactsCount = artifactResult?.TotalDeletedFilesCount ?? 0;
            var reclaimedBytes = artifactResult?.ReclaimedBytes ?? 0;

            if (deletedOldBackupsCount == 0 && deletedArtifactsCount == 0)
            {
                _notificationService.ShowNotification(
                    "لا توجد نسخ احتياطية قديمة أو ملفات تالفة للتنظيف حالياً.",
                    NotificationType.Info);
                return;
            }

            var summary =
                "تم تنظيف الملفات القديمة بنجاح.\n\n" +
                $"• النسخ الاحتياطية القديمة المحذوفة: {deletedOldBackupsCount}\n" +
                $"• الملفات التالفة أو اليتيمة المحذوفة: {deletedArtifactsCount}\n" +
                $"• المساحة المستعادة من الملفات التالفة: {FileManagerService.FormatFileSizeBytes(reclaimedBytes)}\n\n" +
                "تم الحفاظ على أحدث نسخة صالحة وجميع نسخ الأمان.";

            WpfMessageBox.Show(
                summary,
                "نتيجة تنظيف الملفات القديمة",
                WpfMessageBoxButton.OK,
                WpfMessageBoxImage.Information);
        }

        private void ShowStorageInfo_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var storageInfo = _fileManagerService.GetStorageInfo();
                var message = $"معلومات التخزين:\n\n" +
                             $"عدد الملفات: {storageInfo.TotalFiles}\n" +
                             $"الحجم الإجمالي: {storageInfo.TotalSize}\n" +
                             $"المسار الأساسي: {storageInfo.BasePath}";

                WpfMessageBox.Show(message, "معلومات التخزين", WpfMessageBoxButton.OK, WpfMessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في عرض معلومات التخزين: {ex.Message}", NotificationType.Error);
            }
        }

    }
}
