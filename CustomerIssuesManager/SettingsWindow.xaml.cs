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
    public partial class SettingsWindow : Window
    {
        private readonly IBackupService _backupService;
        private readonly IFileManagerService _fileManagerService;
        private readonly ISettingsService _settingsService;
        private readonly IDatabaseMaintenanceService _databaseMaintenanceService;
        private readonly IAttachmentsHealthService? _attachmentsHealthService;
        private readonly ISupportBundleService? _supportBundleService;
        private readonly IServiceProvider? _serviceProvider;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly NotificationService _notificationService;
        private AttachmentsHealthReport? _lastAttachmentsHealthReport;
        private bool _isBackupOrRestoreInProgress;
        private bool _isRefreshingMaintenanceStats;
        private bool _forceClose;
        private bool _isClosingDueToDemotion;

        public SettingsWindow(
            IBackupService backupService,
            IFileManagerService fileManagerService,
            ISettingsService settingsService,
            IDatabaseMaintenanceService databaseMaintenanceService,
            IServiceProvider? serviceProvider = null,
            IAttachmentsHealthService? attachmentsHealthService = null,
            ISupportBundleService? supportBundleService = null)
        {
            InitializeComponent();
            _backupService = backupService;
            _fileManagerService = fileManagerService;
            _settingsService = settingsService;
            _databaseMaintenanceService = databaseMaintenanceService;
            _serviceProvider = serviceProvider;
            _attachmentsHealthService = attachmentsHealthService ?? serviceProvider?.GetService<IAttachmentsHealthService>();
            _supportBundleService = supportBundleService ?? serviceProvider?.GetService<ISupportBundleService>();
            _currentUserSession = serviceProvider?.GetService<ICurrentUserSession>();
            _notificationService = new NotificationService(this);
            
            // Subscribe to settings changes for notifications
            _settingsService.SettingsChanged += SettingsService_SettingsChanged;
            if (_currentUserSession != null)
            {
                _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
            }

            this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            this.Loaded += SettingsWindow_Loaded;
            this.Closing += SettingsWindow_Closing;
            this.Closed += SettingsWindow_Closed;
        }

        private void SettingsWindow_Closed(object? sender, EventArgs e)
        {
            _settingsService.SettingsChanged -= SettingsService_SettingsChanged;
            if (_currentUserSession != null)
            {
                _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
            }
        }

        private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
        {
            if (IsCurrentUserAdmin())
            {
                return;
            }

            void CloseOnDemotion()
            {
                if (_isClosingDueToDemotion || !IsLoaded)
                {
                    return;
                }

                _isClosingDueToDemotion = true;
                PrepareForForceCloseWithoutShutdown();
                Close();
            }

            if (Dispatcher.CheckAccess())
            {
                CloseOnDemotion();
            }
            else
            {
                Dispatcher.BeginInvoke((Action)CloseOnDemotion);
            }
        }

        public void PrepareForForceCloseWithoutShutdown()
        {
            _forceClose = true;
            _isBackupOrRestoreInProgress = false;
        }

        private bool IsCurrentUserAdmin()
        {
            if (_currentUserSession != null)
            {
                return _currentUserSession.IsAdmin;
            }

            return EmployeeRoles.IsAdmin(App.CurrentUser?.Role);
        }

        private void SettingsWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_forceClose && _isBackupOrRestoreInProgress)
            {
                e.Cancel = true;
                WpfMessageBox.Show(
                    "لا يمكن إغلاق نافذة الإعدادات أثناء تنفيذ عملية النسخ الاحتياطي أو الاستعادة أو صيانة قاعدة البيانات. يرجى الانتظار حتى انتهاء العملية.",
                    "عملية قيد التنفيذ",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Warning);
            }
        }

        private async void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!IsCurrentUserAdmin())
            {
                WpfMessageBox.Show(
                    CurrentUserSession.AdminOnlyErrorMessage,
                    "صلاحيات غير كافية",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Warning);
                Close();
                return;
            }

            WindowBoundsHelper.ClampToWorkArea(this);
            LoadCurrentSettings();
            await RefreshMaintenanceStatsAsync(showErrorNotification: false);
        }

        private void LoadCurrentSettings()
        {
            try
            {
                // Display active storage mode & resolved runtime data paths (read-only)
                RefreshStorageModeAndPathsDisplay();

                // Display active resolved database path (read-only)
                DatabasePathTextBox.Text = DatabasePathResolver.ResolveDatabasePath(_settingsService.GetDatabasePath());

                // Load attachment folder (blank means default relative Attachments — preserves Portable Mode)
                var configuredAttachments = _settingsService.GetCustomAttachmentsFolder();
                CustomAttachmentsFolderTextBox.Text = string.IsNullOrWhiteSpace(configuredAttachments)
                    ? string.Empty
                    : configuredAttachments;

                // Load UI settings
                ShowNotificationsCheckBox.IsChecked = _settingsService.GetShowNotifications();

                // Load backup settings
                AutoBackupCheckBox.IsChecked = _settingsService.GetAutoBackup();
                BackupCountTextBox.Text = _settingsService.GetBackupCount().ToString();
                BackupRetentionTextBox.Text = _settingsService.GetBackupRetention().ToString();
                WeeklyBackupRetentionTextBox.Text = _settingsService.GetWeeklyBackupRetentionWeeks().ToString();
                SecondaryBackupFolderTextBox.Text = _settingsService.GetSecondaryBackupFolder();

                RefreshBackupHealthSummary();
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في تحميل الإعدادات: {ex.Message}", NotificationType.Error);
            }
        }

        private void RefreshStorageModeAndPathsDisplay()
        {
            StorageModeTextBox.Text = DatabasePathResolver.StorageModeDisplayName;
            DataRootPathTextBox.Text = DatabasePathResolver.DataRootPath;
            StorageDatabasePathTextBox.Text = DatabasePathResolver.ResolveDatabasePath(_settingsService.GetDatabasePath());
            StorageAttachmentsPathTextBox.Text = _fileManagerService.GetManagedAttachmentsBasePath();
            StorageBackupsPathTextBox.Text = _backupService.GetBackupDirectory();
            StorageLogsPathTextBox.Text = _serviceProvider?.GetService<ILoggingService>()?.LogDirectory
                ?? DatabasePathResolver.LogsPath;
        }

        private void OpenDataRootFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dataRoot = DatabasePathResolver.DataRootPath;
                Directory.CreateDirectory(dataRoot);
                Process.Start(new ProcessStartInfo
                {
                    FileName = dataRoot,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر فتح مجلد البيانات في مستكشف الملفات:\n{ex.Message}",
                    "خطأ في فتح المجلد",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Warning);
            }
        }

        private void RefreshBackupHealthSummary()
        {
            try
            {
                var health = _backupService.GetBackupHealthStatus();
                if (health.HasWarning && !string.IsNullOrWhiteSpace(health.WarningMessage))
                {
                    BackupHealthSummaryTextBlock.Text = $"⚠ تنبيه النسخ الاحتياطي:\n{health.WarningMessage}";
                    BackupHealthSummaryTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(
                        (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#B45309"));
                    return;
                }

                var lastLocalText = health.LastSuccessfulBackupUtc.HasValue
                    ? DateDisplayFormatter.FormatDateTime(health.LastSuccessfulBackupUtc.Value.ToLocalTime())
                    : "غير متوفر";
                var secondaryPart = health.SecondaryFolderConfigured
                    ? (health.LastSecondaryBackupUtc.HasValue
                        ? $"  |  النسخة الثانية: {DateDisplayFormatter.FormatDateTime(health.LastSecondaryBackupUtc.Value.ToLocalTime())}"
                        : "  |  النسخة الثانية: مفعّلة")
                    : string.Empty;

                BackupHealthSummaryTextBlock.Text = $"✅ حالة النسخ الاحتياطي سليمة — آخر نسخة ناجحة: {lastLocalText}{secondaryPart}";
                BackupHealthSummaryTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#15803D"));
            }
            catch
            {
                BackupHealthSummaryTextBlock.Text = "تعذر فحص حالة النسخ الاحتياطي حالياً.";
            }
        }

        private void SettingsService_SettingsChanged(object? sender, SettingsChangedEventArgs e)
        {
            // Show notifications for attachment settings changes
            if (e.Category == "Attachment" && _settingsService.GetShowNotifications())
            {
                string message = GetSettingsChangeMessage(e.SettingName, e.OldValue, e.NewValue);
                _notificationService.ShowNotification(message, NotificationType.Info);
            }
        }

        private static string LocalizeAttachmentMode(object? mode)
        {
            return mode?.ToString() switch
            {
                "CopyToFolder" => "نسخ لمجلد البرنامج",
                "MoveToFolder" => "نقل إلى مجلد مخصص",
                "KeepOriginal" => "الاحتفاظ بالملف الأصلي (قديم)",
                var other => string.IsNullOrWhiteSpace(other) ? "نسخ لمجلد البرنامج" : other
            };
        }

        private string GetSettingsChangeMessage(string settingName, object? oldValue, object? newValue)
        {
            return settingName switch
            {
                "AttachmentManagementMode" => $"تم تغيير وضع إدارة المرفقات من '{LocalizeAttachmentMode(oldValue)}' إلى '{LocalizeAttachmentMode(newValue)}'",
                "CustomAttachmentsFolder" => $"تم تغيير مجلد المرفقات المخصص إلى: {newValue}",
                _ => $"تم تغيير إعداد: {settingName}"
            };
        }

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

        private void OpenDatabaseFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var activeDbPath = DatabasePathResolver.ResolveDatabasePath(_settingsService.GetDatabasePath());
                var dbDirectory = Path.GetDirectoryName(activeDbPath);

                if (File.Exists(activeDbPath))
                {
                    Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{activeDbPath}\"")
                    {
                        UseShellExecute = true
                    });
                    return;
                }

                if (!string.IsNullOrWhiteSpace(dbDirectory) && Directory.Exists(dbDirectory))
                {
                    Process.Start(new ProcessStartInfo(dbDirectory)
                    {
                        UseShellExecute = true
                    });
                    return;
                }

                WpfMessageBox.Show(
                    "مجلد قاعدة البيانات غير موجود حالياً على الجهاز.",
                    "المجلد غير موجود",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Warning);
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"تعذر فتح مجلد قاعدة البيانات: {ex.Message}", NotificationType.Error);
            }
        }

        private void SelectCustomFolder_Click(object sender, RoutedEventArgs e)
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
                    Title = "اختر مجلد المرفقات المخصص"
                };

                var currentFolder = _fileManagerService.GetManagedAttachmentsBasePath();
                if (!string.IsNullOrWhiteSpace(currentFolder) && Directory.Exists(currentFolder))
                {
                    folderDialog.InitialDirectory = currentFolder;
                }

                if (folderDialog.ShowDialog(this) == true)
                {
                    if (!SettingsService.TryValidateCustomAttachmentsFolder(
                            folderDialog.FolderName,
                            DatabasePathResolver.DataRootPath,
                            _settingsService.GetDatabasePath(),
                            DatabasePathResolver.BackupsPath,
                            DatabasePathResolver.AppBaseDirectory,
                            out var pathError))
                    {
                        WpfMessageBox.Show(
                            pathError ?? "مسار مجلد المرفقات المخصص غير صالح.",
                            "مسار غير صالح",
                            WpfMessageBoxButton.OK,
                            WpfMessageBoxImage.Warning);
                        return;
                    }

                    CustomAttachmentsFolderTextBox.Text = folderDialog.FolderName;
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في اختيار مجلد المرفقات: {ex.Message}", NotificationType.Error);
            }
        }

        private void ResetAttachmentsFolder_Click(object sender, RoutedEventArgs e)
        {
            if (!IsCurrentUserAdmin())
            {
                WpfMessageBox.Show(CurrentUserSession.AdminOnlyErrorMessage, "صلاحيات غير كافية", WpfMessageBoxButton.OK, WpfMessageBoxImage.Warning);
                return;
            }

            CustomAttachmentsFolderTextBox.Text = string.Empty;
        }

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
                    "🗜 إنشاء نسخة كاملة تشمل المرفقات (ZIP)",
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
                    message += $"\n\n⚠ تنبيه: يوجد {fullResult.MissingAttachmentFiles.Count} مرفق مسجّل غير موجود على الجهاز:\n{preview}";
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
                    $"✅ ملف النسخة الاحتياطية سليم وجاهز للاستعادة.\n\n" +
                    $"• الملف: {Path.GetFileName(openFileDialog.FileName)}\n" +
                    $"• التفاصيل: {validationResult.SummaryDetails ?? "اجتاز فحص السلامة بنجاح."}",
                    "نتيجة فحص النسخة الاحتياطية",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Information);
            }
            else
            {
                WpfMessageBox.Show(
                    $"❌ ملف النسخة الاحتياطية غير صالح أو تالف:\n\n{validationResult?.ErrorMessage}",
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

        private static bool TryParseStrictInt(string? rawText, out int parsedValue)
        {
            parsedValue = 0;
            if (string.IsNullOrWhiteSpace(rawText))
            {
                return false;
            }

            var trimmed = rawText.Trim();
            var asciiChars = new char[trimmed.Length];
            for (int i = 0; i < trimmed.Length; i++)
            {
                if (SubscriberNumberFormatter.TryNormalizeDigit(trimmed[i], out char digit))
                {
                    asciiChars[i] = digit;
                }
                else
                {
                    return false;
                }
            }

            return int.TryParse(new string(asciiChars), NumberStyles.None, CultureInfo.InvariantCulture, out parsedValue);
        }

        private async void SaveSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!IsCurrentUserAdmin())
            {
                WpfMessageBox.Show(
                    CurrentUserSession.AdminOnlyErrorMessage,
                    "صلاحيات غير كافية",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Warning);
                return;
            }

            try
            {
                // Parse and validate ALL form inputs BEFORE mutating ISettingsService
                var validationErrors = new List<string>();

                string customAttachmentsFolder = CustomAttachmentsFolderTextBox.Text?.Trim() ?? string.Empty;
                string secondaryBackupFolder = SecondaryBackupFolderTextBox.Text?.Trim() ?? string.Empty;

                if (!SettingsService.TryValidateCustomAttachmentsFolder(
                        customAttachmentsFolder,
                        DatabasePathResolver.DataRootPath,
                        _settingsService.GetDatabasePath(),
                        DatabasePathResolver.BackupsPath,
                        DatabasePathResolver.AppBaseDirectory,
                        out var customAttachmentsError) &&
                    !string.IsNullOrWhiteSpace(customAttachmentsError))
                {
                    validationErrors.Add($"• {customAttachmentsError}");
                }

                if (!TryParseStrictInt(BackupCountTextBox.Text, out int backupCount) || backupCount < 1 || backupCount > 100)
                {
                    validationErrors.Add("• يجب أن يكون الحد الأقصى للنسخ السريعة عدداً صحيحاً بين 1 و 100.");
                }

                if (!TryParseStrictInt(BackupRetentionTextBox.Text, out int backupRetention) || backupRetention < 1 || backupRetention > 365)
                {
                    validationErrors.Add("• يجب أن تكون فترة الاحتفاظ اليومي بالنسخ الاحتياطية عدداً صحيحاً بين 1 و 365 يوماً.");
                }

                if (!TryParseStrictInt(WeeklyBackupRetentionTextBox.Text, out int weeklyRetentionWeeks) || weeklyRetentionWeeks < 0 || weeklyRetentionWeeks > 104)
                {
                    validationErrors.Add("• يجب أن تكون فترة الاحتفاظ الأسبوعي عدداً صحيحاً بين 0 و 104 أسابيع.");
                }

                if (validationErrors.Count > 0)
                {
                    var errorMessage = "يرجى تصحيح أخطاء الإعدادات قبل الحفظ:\n\n" + string.Join("\n", validationErrors);
                    WpfMessageBox.Show(
                        errorMessage,
                        "أخطاء في الإعدادات",
                        WpfMessageBoxButton.OK,
                        WpfMessageBoxImage.Warning);
                    return;
                }

                var previousManagedAttachmentsPath = _fileManagerService.GetManagedAttachmentsBasePath();
                var targetManagedAttachmentsPath = DatabasePathResolver.ResolveAttachmentsDirectory(customAttachmentsFolder);
                bool attachmentsFolderChanged = !string.Equals(
                    previousManagedAttachmentsPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    targetManagedAttachmentsPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);

                // Snapshot previous settings so invalid candidate values are never left persisted
                var prevMode = _settingsService.GetAttachmentManagementMode();
                var prevCustomAttachments = _settingsService.GetCustomAttachmentsFolder();
                var prevShowNotifications = _settingsService.GetShowNotifications();
                var prevAutoBackup = _settingsService.GetAutoBackup();
                var prevBackupCount = _settingsService.GetBackupCount();
                var prevBackupRetention = _settingsService.GetBackupRetention();
                var prevWeeklyRetention = _settingsService.GetWeeklyBackupRetentionWeeks();
                var prevSecondaryBackup = _settingsService.GetSecondaryBackupFolder();

                // Persist candidate settings
                SaveAllSettings(
                    SettingsService.DefaultAttachmentMode,
                    customAttachmentsFolder,
                    ShowNotificationsCheckBox.IsChecked ?? true,
                    AutoBackupCheckBox.IsChecked ?? true,
                    backupCount,
                    backupRetention,
                    weeklyRetentionWeeks,
                    secondaryBackupFolder);

                // Validate persisted settings state via ISettingsService; roll back on failure
                if (!_settingsService.ValidateSettings())
                {
                    var errors = _settingsService.GetValidationErrors().ToList();
                    SaveAllSettings(
                        prevMode,
                        prevCustomAttachments,
                        prevShowNotifications,
                        prevAutoBackup,
                        prevBackupCount,
                        prevBackupRetention,
                        prevWeeklyRetention,
                        prevSecondaryBackup);
                    var errorMessage = "أخطاء في الإعدادات (لم يتم حفظ التعديلات):\n\n" + string.Join("\n", errors);
                    _notificationService.ShowNotification(errorMessage, NotificationType.Error);
                    return;
                }

                // Offer to move existing managed Case_* folders automatically when the managed attachments directory changes
                if (attachmentsFolderChanged &&
                    Directory.Exists(previousManagedAttachmentsPath) &&
                    Directory.EnumerateDirectories(previousManagedAttachmentsPath, "Case_*").Any())
                {
                    var moveConfirmed = ArabicConfirmDialog.Confirm(
                        this,
                        "نقل المرفقات الحالية",
                        $"تم تغيير مجلد المرفقات المخصص إلى:\n{targetManagedAttachmentsPath}\n\n" +
                        "هل تريد نقل مجلدات المرفقات الحالية (Case_*) تلقائياً إلى المجلد الجديد الآن حتى تظل جميع المرفقات تعمل دون انقطاع؟",
                        confirmButtonText: "نعم، نقل المرفقات",
                        cancelButtonText: "لاحقاً",
                        tone: ArabicConfirmTone.Question,
                        isDestructive: false);

                    if (moveConfirmed)
                    {
                        _isBackupOrRestoreInProgress = true;
                        SetActionButtonsEnabled(false);
                        ManagedAttachmentsFolderMoveResult? moveResult = null;
                        Exception? moveEx = null;
                        try
                        {
                            using (BusyScope.Enter())
                            {
                                moveResult = await _fileManagerService.MigrateManagedAttachmentsDirectoryAsync(
                                    previousManagedAttachmentsPath,
                                    targetManagedAttachmentsPath);
                            }
                        }
                        catch (Exception ex)
                        {
                            moveEx = ex;
                        }
                        finally
                        {
                            if (IsLoaded)
                            {
                                SetActionButtonsEnabled(true);
                            }
                            _isBackupOrRestoreInProgress = false;
                        }

                        if (moveEx != null)
                        {
                            WpfMessageBox.Show(
                                $"تعذر نقل بعض المرفقات للمجلد الجديد:\n{moveEx.Message}",
                                "تنبيه نقل المرفقات",
                                WpfMessageBoxButton.OK,
                                WpfMessageBoxImage.Warning);
                        }
                        else if (moveResult != null)
                        {
                            var moveSummary = $"تم نقل {moveResult.MovedFilesCount} ملف مرفق إلى المجلد الجديد بنجاح.";
                            if (moveResult.SkippedExistingCount > 0)
                            {
                                moveSummary += $"\nتم تخطي {moveResult.SkippedExistingCount} ملف موجود مسبقاً.";
                            }

                            if (moveResult.FailedFiles.Count > 0)
                            {
                                moveSummary += $"\n\n⚠ تعذر نقل {moveResult.FailedFiles.Count} ملف:\n" +
                                    string.Join("\n", moveResult.FailedFiles.Take(8).Select(f => $"• {f}"));
                            }

                            WpfMessageBox.Show(
                                moveSummary,
                                "نتيجة نقل المرفقات",
                                WpfMessageBoxButton.OK,
                                moveResult.FailedFiles.Count > 0 ? WpfMessageBoxImage.Warning : WpfMessageBoxImage.Information);
                        }
                    }
                }

                RefreshStorageModeAndPathsDisplay();
                RefreshBackupHealthSummary();
                _notificationService.ShowNotification("تم حفظ الإعدادات بنجاح", NotificationType.Success);
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"فشل حفظ الإعدادات:\n\n{ex.Message}",
                    "خطأ في حفظ الإعدادات",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
            }
        }

        private void SaveAllSettings(
            string attachmentMode,
            string customAttachmentsFolder,
            bool showNotifications,
            bool autoBackup,
            int backupCount,
            int backupRetention,
            int weeklyRetentionWeeks,
            string secondaryBackupFolder)
        {
            // Save attachment settings
            _settingsService.SetAttachmentManagementMode(attachmentMode);
            _settingsService.SetCustomAttachmentsFolder(customAttachmentsFolder);

            // Save UI settings
            _settingsService.SetShowNotifications(showNotifications);

            // Save backup settings
            _settingsService.SetAutoBackup(autoBackup);
            _settingsService.SetBackupCount(backupCount);
            _settingsService.SetBackupRetention(backupRetention);
            _settingsService.SetWeeklyBackupRetentionWeeks(weeklyRetentionWeeks);
            _settingsService.SetSecondaryBackupFolder(secondaryBackupFolder);
        }

        private void ResetSettings_Click(object sender, RoutedEventArgs e)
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

            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);
            try
            {
                var confirmed = ArabicConfirmDialog.Confirm(
                    this,
                    "تأكيد إعادة تعيين الإعدادات الافتراضية",
                    "هل أنت متأكد من إعادة تعيين إعدادات النظام إلى القيم الافتراضية؟\n\n" +
                    "• الإعدادات التي ستُعاد للافتراضي: النسخ الاحتياطي التلقائي، سياسة الاحتفاظ اليومي والأسبوعي، مجلد النسخ الاحتياطي الثاني، مجلد المرفقات المخصص، وإعدادات الإشعارات.\n" +
                    "• ضمان سلامة البيانات: لن يتم المساس بقاعدة البيانات أو النسخ الاحتياطية المحفوظة أو ملفات المرفقات إطلاقاً.",
                    confirmButtonText: "نعم، إعادة التعيين",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Warning,
                    isDestructive: true);

                if (confirmed)
                {
                    _settingsService.ResetToDefaults();
                    LoadCurrentSettings();
                    _notificationService.ShowNotification("تمت استعادة الإعدادات الافتراضية بنجاح", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"فشل إعادة تعيين الإعدادات:\n\n{ex.Message}",
                    "خطأ في الإعدادات",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
            }
            finally
            {
                _isBackupOrRestoreInProgress = false;
                SetActionButtonsEnabled(true);
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }
    }
}
