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
        private readonly IServiceProvider? _serviceProvider;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly NotificationService _notificationService;
        private bool _isBackupOrRestoreInProgress;
        private bool _isRefreshingMaintenanceStats;
        private bool _forceClose;
        private bool _isClosingDueToDemotion;

        public SettingsWindow(
            IBackupService backupService,
            IFileManagerService fileManagerService,
            ISettingsService settingsService,
            IDatabaseMaintenanceService databaseMaintenanceService,
            IServiceProvider? serviceProvider = null)
        {
            InitializeComponent();
            _backupService = backupService;
            _fileManagerService = fileManagerService;
            _settingsService = settingsService;
            _databaseMaintenanceService = databaseMaintenanceService;
            _serviceProvider = serviceProvider;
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
                // Display active resolved database path (read-only)
                DatabasePathTextBox.Text = DatabasePathResolver.ResolveDatabasePath(_settingsService.GetDatabasePath());
                
                // Load attachment settings
                string currentMode = _settingsService.GetAttachmentManagementMode();
                if (currentMode == "MoveToFolder")
                {
                    AttachmentManagementComboBox.SelectedIndex = 1;
                    CustomFolderPanel.Visibility = Visibility.Visible;
                }
                else
                {
                    AttachmentManagementComboBox.SelectedIndex = 0;
                }
                
                CustomAttachmentsFolderTextBox.Text = _settingsService.GetCustomAttachmentsFolder();
                if (string.IsNullOrWhiteSpace(CustomAttachmentsFolderTextBox.Text))
                {
                    CustomAttachmentsFolderTextBox.Text = _fileManagerService.GetManagedAttachmentsBasePath();
                }

                // Load UI settings
                ShowNotificationsCheckBox.IsChecked = _settingsService.GetShowNotifications();
                
                // Load backup settings
                AutoBackupCheckBox.IsChecked = _settingsService.GetAutoBackup();
                BackupCountTextBox.Text = _settingsService.GetBackupCount().ToString();
                BackupRetentionTextBox.Text = _settingsService.GetBackupRetention().ToString();
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في تحميل الإعدادات: {ex.Message}", NotificationType.Error);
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
                "MoveToFolder" => "نقل إلى مجلد مخصص",
                "KeepOriginal" => "الاحتفاظ بالملف الأصلي",
                var other => string.IsNullOrWhiteSpace(other) ? "الاحتفاظ بالملف الأصلي" : other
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

                var currentFolder = CustomAttachmentsFolderTextBox.Text?.Trim();
                if (!string.IsNullOrWhiteSpace(currentFolder) && Directory.Exists(currentFolder))
                {
                    folderDialog.InitialDirectory = currentFolder;
                }

                if (folderDialog.ShowDialog(this) == true)
                {
                    CustomAttachmentsFolderTextBox.Text = folderDialog.FolderName;
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في اختيار مجلد المرفقات: {ex.Message}", NotificationType.Error);
            }
        }

        private void SetActionButtonsEnabled(bool enabled)
        {
            CreateBackupButton.IsEnabled = enabled;
            RestoreBackupButton.IsEnabled = enabled;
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

            if (backupException != null)
            {
                WpfMessageBox.Show(
                    $"فشل إنشاء النسخة الاحتياطية:\n{backupException.Message}",
                    "خطأ في النسخ الاحتياطي",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            _notificationService.ShowNotification("تم إنشاء النسخة الاحتياطية بنجاح", NotificationType.Success);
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
                Filter = "ملفات قاعدة البيانات|*.db|جميع الملفات|*.*",
                InitialDirectory = Directory.Exists(backupsDir) ? backupsDir : AppContext.BaseDirectory
            };

            if (openFileDialog.ShowDialog(this) != true)
                return;

            var selectedFilePath = openFileDialog.FileName;

            // Step 1: Validate the selected file before asking for confirmation
            BackupValidationResult? validationResult = null;
            Exception? validationException = null;
            _isBackupOrRestoreInProgress = true;
            SetActionButtonsEnabled(false);

            try
            {
                using (BusyScope.Enter())
                {
                    validationResult = await _backupService.ValidateBackupFileAsync(selectedFilePath);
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
                    $"حصل خطأ أثناء فحص ملف النسخة الاحتياطية:\n{validationException.Message}",
                    "خطأ في فحص النسخة الاحتياطية",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            if (validationResult == null || !validationResult.IsValid)
            {
                WpfMessageBox.Show(
                    validationResult?.ErrorMessage ?? "الملف المختار مش ملف قاعدة بيانات SQLite سليم ولا يمكن استعادته.",
                    "ملف نسخة احتياطية غير صالح",
                    WpfMessageBoxButton.OK,
                    WpfMessageBoxImage.Error);
                return;
            }

            // Step 2: Explicit Egyptian Arabic confirmation warning that post-backup work will be lost
            var fileName = Path.GetFileName(selectedFilePath);
            var confirmResult = WpfMessageBox.Show(
                $"تحذير هام!\n\n" +
                $"استعادة النسخة الاحتياطية ({fileName}) هتمسح قاعدة البيانات الحالية وتستبدلها بالنسخة المختارة.\n" +
                $"أي شغل أو تعديلات اتعملت بعد تاريخ النسخة دي هتضيع تماماً.\n\n" +
                $"ملحوظة: البرنامج هياخد نسخة احتياطية أمان لقاعدة البيانات الحالية تلقائياً في مجلد Backups قبل الاستعادة.\n\n" +
                $"هل أنت متأكد إنك عايز تكمل عملية الاستعادة؟",
                "تأكيد استعادة النسخة الاحتياطية",
                WpfMessageBoxButton.YesNo,
                WpfMessageBoxImage.Warning,
                WpfMessageBoxResult.No);

            if (confirmResult != WpfMessageBoxResult.Yes)
                return;

            // Step 3: Execute transaction-safe restore + live EF/UI reload without restarting
            BackupRestoreResult? restoreResult = null;
            Exception? restoreException = null;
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

            if (!IsLoaded)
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
                ? $"\n\nتم حفظ نسخة أمان من قاعدة البيانات السابقة في مجلد Backups باسم:\n{Path.GetFileName(restoreResult.SafetyBackupPath)}"
                : string.Empty;

            WpfMessageBox.Show(
                $"تمت استعادة النسخة الاحتياطية ({fileName}) وتحديث البيانات بنجاح بدون الحاجة لإعادة تشغيل البرنامج.{safetyBackupNote}",
                "تمت الاستعادة بنجاح",
                WpfMessageBoxButton.OK,
                WpfMessageBoxImage.Information);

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

            var confirmResult = WpfMessageBox.Show(
                confirmMessage,
                "تأكيد صيانة قاعدة البيانات",
                WpfMessageBoxButton.YesNo,
                WpfMessageBoxImage.Question,
                WpfMessageBoxResult.No);

            if (confirmResult != WpfMessageBoxResult.Yes)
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

            var result = WpfMessageBox.Show(
                $"هل أنت متأكد من تنظيف النسخ الاحتياطية القديمة والملفات التالفة؟\n\n" +
                $"سيتم تطبيق إعدادات الاحتفاظ الحالية (الحد الأقصى: {_settingsService.GetBackupCount()} نسخة، فترة الاحتفاظ: {_settingsService.GetBackupRetention()} يوم) " +
                $"مع الحفاظ الدائم على أحدث نسخة صالحة ونسخ الأمان (قبل التحديث/الاستعادة/الصيانة).",
                "تأكيد التنظيف",
                WpfMessageBoxButton.YesNo,
                WpfMessageBoxImage.Question);

            if (result != WpfMessageBoxResult.Yes)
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

        private void SaveSettings_Click(object sender, RoutedEventArgs e)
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

                string attachmentMode = AttachmentManagementComboBox.SelectedIndex == 1 ? "MoveToFolder" : "KeepOriginal";
                string customAttachmentsFolder = CustomAttachmentsFolderTextBox.Text?.Trim() ?? string.Empty;
                if (attachmentMode == "MoveToFolder" && string.IsNullOrWhiteSpace(customAttachmentsFolder))
                {
                    validationErrors.Add("• مسار المرفقات المخصص مطلوب عند اختيار وضع النقل إلى مجلد.");
                }

                if (!TryParseStrictInt(BackupCountTextBox.Text, out int backupCount) || backupCount < 1 || backupCount > 100)
                {
                    validationErrors.Add("• عدد النسخ الاحتياطية لازم يكون رقم صحيح بين 1 و 100.");
                }

                if (!TryParseStrictInt(BackupRetentionTextBox.Text, out int backupRetention) || backupRetention < 1 || backupRetention > 365)
                {
                    validationErrors.Add("• فترة الاحتفاظ بالنسخ الاحتياطية لازم تكون رقم صحيح بين 1 و 365 يوم.");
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

                // Persist validated settings
                SaveAllSettings(
                    attachmentMode,
                    customAttachmentsFolder,
                    ShowNotificationsCheckBox.IsChecked ?? true,
                    AutoBackupCheckBox.IsChecked ?? true,
                    backupCount,
                    backupRetention);

                // Validate persisted settings state via ISettingsService
                if (!_settingsService.ValidateSettings())
                {
                    var errors = _settingsService.GetValidationErrors();
                    var errorMessage = "أخطاء في الإعدادات:\n\n" + string.Join("\n", errors);
                    _notificationService.ShowNotification(errorMessage, NotificationType.Error);
                    return;
                }

                _notificationService.ShowNotification("تم حفظ الإعدادات بنجاح", NotificationType.Success);
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في حفظ الإعدادات: {ex.Message}", NotificationType.Error);
            }
        }

        private void SaveAllSettings(
            string attachmentMode,
            string customAttachmentsFolder,
            bool showNotifications,
            bool autoBackup,
            int backupCount,
            int backupRetention)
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
        }

        private void ResetSettings_Click(object sender, RoutedEventArgs e)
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
                var result = WpfMessageBox.Show(
                    "هل أنت متأكد إنك عايز ترجّع كل الإعدادات للقيم الافتراضية؟\n\nسيتم استعادة الإعدادات الافتراضية للنسخ الاحتياطي والمرفقات والإشعارات مع الحفاظ على مسار قاعدة البيانات النشط.",
                    "تأكيد استعادة الإعدادات الافتراضية",
                    WpfMessageBoxButton.YesNo,
                    WpfMessageBoxImage.Question,
                    WpfMessageBoxResult.No);

                if (result == WpfMessageBoxResult.Yes)
                {
                    _settingsService.ResetToDefaults();
                    LoadCurrentSettings();
                    _notificationService.ShowNotification("تمت استعادة الإعدادات الافتراضية بنجاح", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في إعادة تعيين الإعدادات: {ex.Message}", NotificationType.Error);
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            this.Close();
        }

        private void AttachmentManagementComboBox_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (AttachmentManagementComboBox.SelectedIndex == 1) // MoveToFolder
            {
                CustomFolderPanel.Visibility = Visibility.Visible;
            }
            else
            {
                CustomFolderPanel.Visibility = Visibility.Collapsed;
            }
        }
    }
}
