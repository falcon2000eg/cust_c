using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Forms;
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
        private readonly IServiceProvider? _serviceProvider;
        private readonly NotificationService _notificationService;
        private bool _isBackupOrRestoreInProgress;
        private bool _forceClose;

        public SettingsWindow(
            IBackupService backupService,
            IFileManagerService fileManagerService,
            ISettingsService settingsService,
            IServiceProvider? serviceProvider = null)
        {
            InitializeComponent();
            _backupService = backupService;
            _fileManagerService = fileManagerService;
            _settingsService = settingsService;
            _serviceProvider = serviceProvider;
            _notificationService = new NotificationService(this);
            
            // Subscribe to settings changes for notifications
            _settingsService.SettingsChanged += SettingsService_SettingsChanged;

            this.SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            this.Loaded += SettingsWindow_Loaded;
            this.Closing += SettingsWindow_Closing;
            this.Closed += (_, _) => _settingsService.SettingsChanged -= SettingsService_SettingsChanged;
        }

        public void PrepareForForceCloseWithoutShutdown()
        {
            _forceClose = true;
            _isBackupOrRestoreInProgress = false;
        }

        private bool IsCurrentUserAdmin()
        {
            var session = _serviceProvider?.GetService<ICurrentUserSession>();
            if (session != null)
            {
                return session.IsAdmin;
            }

            return EmployeeRoles.IsAdmin(App.CurrentUser?.Role);
        }

        private void SettingsWindow_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_forceClose && _isBackupOrRestoreInProgress)
            {
                e.Cancel = true;
            }
        }

        private void SettingsWindow_Loaded(object sender, RoutedEventArgs e)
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
                
                OrganizeByDateCheckBox.IsChecked = _settingsService.GetOrganizeByDate();
                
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

        private string GetSettingsChangeMessage(string settingName, object? oldValue, object? newValue)
        {
            return settingName switch
            {
                "AttachmentManagementMode" => $"تم تغيير وضع إدارة المرفقات من '{oldValue}' إلى '{newValue}'",
                "CustomAttachmentsFolder" => $"تم تغيير مجلد المرفقات المخصص إلى: {newValue}",
                "OrganizeByDate" => $"تم {((bool)newValue! ? "تفعيل" : "إلغاء")} تنظيم المرفقات حسب التاريخ",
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

                if (saveFileDialog.ShowDialog() == true)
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

                if (openFileDialog.ShowDialog() == true)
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
            try
            {
                var folderDialog = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "اختر مجلد المرفقات المخصص"
                };

                if (folderDialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    CustomAttachmentsFolderTextBox.Text = folderDialog.SelectedPath;
                    _settingsService.SetCustomAttachmentsFolder(folderDialog.SelectedPath);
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
        }

        private void CleanupFiles_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var result = WpfMessageBox.Show(
                    "هل أنت متأكد من تنظيف الملفات القديمة؟",
                    "تأكيد التنظيف",
                    WpfMessageBoxButton.YesNo,
                    WpfMessageBoxImage.Question);

                if (result == WpfMessageBoxResult.Yes)
                {
                    using (BusyScope.Enter(CleanupFilesButton))
                    {
                        _fileManagerService.CleanupOldBackups();
                    }
                    _notificationService.ShowNotification("تم تنظيف الملفات القديمة بنجاح", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في تنظيف الملفات: {ex.Message}", NotificationType.Error);
            }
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

        private void SaveSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // Validate settings before saving
                if (!_settingsService.ValidateSettings())
                {
                    var errors = _settingsService.GetValidationErrors();
                    var errorMessage = "أخطاء في الإعدادات:\n\n" + string.Join("\n", errors);
                    _notificationService.ShowNotification(errorMessage, NotificationType.Error);
                    return;
                }

                // Save all settings
                SaveAllSettings();
                
                _notificationService.ShowNotification("تم حفظ الإعدادات بنجاح", NotificationType.Success);
            }
            catch (Exception ex)
            {
                _notificationService.ShowNotification($"خطأ في حفظ الإعدادات: {ex.Message}", NotificationType.Error);
            }
        }

        private void SaveAllSettings()
        {
            // Save attachment settings
            _settingsService.SetAttachmentManagementMode(
                AttachmentManagementComboBox.SelectedIndex == 1 ? "MoveToFolder" : "KeepOriginal");
            _settingsService.SetCustomAttachmentsFolder(CustomAttachmentsFolderTextBox.Text);
            _settingsService.SetOrganizeByDate(OrganizeByDateCheckBox.IsChecked ?? false);

            // Save UI settings
            _settingsService.SetShowNotifications(ShowNotificationsCheckBox.IsChecked ?? true);

            // Save backup settings
            _settingsService.SetAutoBackup(AutoBackupCheckBox.IsChecked ?? true);
            
            if (int.TryParse(BackupCountTextBox.Text, out int backupCount))
                _settingsService.SetBackupCount(backupCount);
            
            if (int.TryParse(BackupRetentionTextBox.Text, out int backupRetention))
                _settingsService.SetBackupRetention(backupRetention);
        }

        private void ResetSettings_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var result = WpfMessageBox.Show(
                    "هل أنت متأكد من إعادة تعيين جميع الإعدادات؟",
                    "تأكيد إعادة التعيين",
                    WpfMessageBoxButton.YesNo,
                    WpfMessageBoxImage.Question);

                if (result == WpfMessageBoxResult.Yes)
                {
                    LoadCurrentSettings(); // Reload original settings
                    _notificationService.ShowNotification("تم إعادة تعيين الإعدادات", NotificationType.Info);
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
