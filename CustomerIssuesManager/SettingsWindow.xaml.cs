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
            : this(
                backupService,
                fileManagerService,
                settingsService,
                databaseMaintenanceService,
                serviceProvider,
                attachmentsHealthService,
                supportBundleService,
                appResources: null)
        {
        }

        internal SettingsWindow(
            IBackupService backupService,
            IFileManagerService fileManagerService,
            ISettingsService settingsService,
            IDatabaseMaintenanceService databaseMaintenanceService,
            IServiceProvider? serviceProvider,
            IAttachmentsHealthService? attachmentsHealthService,
            ISupportBundleService? supportBundleService,
            ResourceDictionary? appResources)
        {
            if (appResources != null)
            {
                Resources.MergedDictionaries.Add(appResources);
            }

            using (StaTestResourceContext.Push(appResources))
            {
                InitializeComponent();
            }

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
                    BackupHealthSummaryTextBlock.Text = $"[تنبيه] النسخ الاحتياطي:\n{health.WarningMessage}";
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

                BackupHealthSummaryTextBlock.Text = $"[نجاح] حالة النسخ الاحتياطي سليمة — آخر نسخة ناجحة: {lastLocalText}{secondaryPart}";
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
                                moveSummary += $"\n\n[تنبيه] تعذر نقل {moveResult.FailedFiles.Count} ملف:\n" +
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
