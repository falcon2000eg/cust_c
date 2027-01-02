using CustomerIssuesManager.Core.Data;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public class SettingsService : ISettingsService
    {
        public const string DefaultAttachmentMode = "CopyToFolder";
        public const int DefaultBackupCount = 10;
        public const int MinBackupCount = 1;
        public const int MaxBackupCount = 100;
        public const int DefaultBackupRetentionDays = 30;
        public const int MinBackupRetentionDays = 1;
        public const int MaxBackupRetentionDays = 365;
        public const int DefaultWeeklyBackupRetentionWeeks = 8;
        public const int MinWeeklyBackupRetentionWeeks = 0;
        public const int MaxWeeklyBackupRetentionWeeks = 104;

        private const int MaxSaveRetries = 4;
        private const int SaveRetryDelayStepMs = 50;
        private const int AtomicWriteBufferSizeBytes = 4096;
        private static readonly JsonSerializerOptions WriteJsonOptions = new() { WriteIndented = true };

        private readonly string _settingsFilePath;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly ILoggingService? _loggingService;
        private readonly TimeProvider _timeProvider;
        private readonly object _fileLock = new();
        private AppSettings _settings;
        private readonly List<string> _validationErrors;
        private string? _lastLoadWarning;

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged;

        [ActivatorUtilitiesConstructor]
        public SettingsService(
            ICurrentUserSession currentUserSession,
            ILoggingService? loggingService = null,
            TimeProvider? timeProvider = null)
            : this(
                DatabasePathResolver.SettingsFilePath,
                currentUserSession,
                loggingService,
                requireSession: true,
                timeProvider)
        {
        }

        public SettingsService()
            : this(
                DatabasePathResolver.SettingsFilePath,
                currentUserSession: null,
                loggingService: null,
                requireSession: false,
                timeProvider: null)
        {
        }

        public SettingsService(
            string settingsFilePath,
            ICurrentUserSession? currentUserSession = null,
            ILoggingService? loggingService = null,
            TimeProvider? timeProvider = null)
            : this(
                string.IsNullOrWhiteSpace(settingsFilePath)
                    ? DatabasePathResolver.SettingsFilePath
                    : Path.GetFullPath(settingsFilePath.Trim()),
                currentUserSession,
                loggingService,
                requireSession: false,
                timeProvider)
        {
        }

        private SettingsService(
            string settingsFilePath,
            ICurrentUserSession? currentUserSession,
            ILoggingService? loggingService,
            bool requireSession,
            TimeProvider? timeProvider)
        {
            if (requireSession && currentUserSession == null)
            {
                throw new ArgumentNullException(nameof(currentUserSession));
            }

            _currentUserSession = currentUserSession;
            _loggingService = loggingService;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _settingsFilePath = settingsFilePath;
            _validationErrors = new List<string>();
            _settings = CreateDefaultSettings(DatabasePathResolver.DefaultDatabaseFileName);
            LoadSettings();
        }

        public string SettingsFilePath => _settingsFilePath;
        public string? GetLastLoadWarning()
        {
            lock (_fileLock)
            {
                return _lastLoadWarning;
            }
        }

        #region Attachment Settings
        public string GetAttachmentManagementMode()
        {
            lock (_fileLock)
            {
                return _settings.AttachmentManagementMode;
            }
        }

        public void SetAttachmentManagementMode(string mode)
        {
            _currentUserSession?.EnsureAdmin();
            string oldValue;
            lock (_fileLock)
            {
                oldValue = _settings.AttachmentManagementMode;
                _settings.AttachmentManagementMode = mode;
                SaveSettingsWithRollback(() => _settings.AttachmentManagementMode = oldValue);
            }
            OnSettingsChanged("AttachmentManagementMode", oldValue, mode, "Attachment");
        }

        public string GetCustomAttachmentsFolder()
        {
            lock (_fileLock)
            {
                return _settings.CustomAttachmentsFolder;
            }
        }

        public void SetCustomAttachmentsFolder(string folderPath)
        {
            _currentUserSession?.EnsureAdmin();
            string oldValue;
            string normalized;
            lock (_fileLock)
            {
                oldValue = _settings.CustomAttachmentsFolder;
                normalized = NormalizeConfiguredAttachmentsFolder(folderPath);
                if (!TryValidateCustomAttachmentsFolder(
                        normalized,
                        GetSettingsBaseDirectory(),
                        _settings.DatabasePath,
                        DatabasePathResolver.BackupsPath,
                        DatabasePathResolver.AppBaseDirectory,
                        out var pathError))
                {
                    throw new ArgumentException(pathError, nameof(folderPath));
                }

                _settings.CustomAttachmentsFolder = normalized;
                SaveSettingsWithRollback(() => _settings.CustomAttachmentsFolder = oldValue);
            }
            OnSettingsChanged("CustomAttachmentsFolder", oldValue, normalized, "Attachment");
        }

        public bool GetOrganizeByDate()
        {
            lock (_fileLock)
            {
                return _settings.OrganizeByDate;
            }
        }

        public void SetOrganizeByDate(bool organizeByDate)
        {
            _currentUserSession?.EnsureAdmin();
            bool oldValue;
            lock (_fileLock)
            {
                oldValue = _settings.OrganizeByDate;
                _settings.OrganizeByDate = organizeByDate;
                SaveSettingsWithRollback(() => _settings.OrganizeByDate = oldValue);
            }
            OnSettingsChanged("OrganizeByDate", oldValue, organizeByDate, "Attachment");
        }
        #endregion

        #region UI Settings
        public bool GetShowNotifications()
        {
            lock (_fileLock)
            {
                return _settings.ShowNotifications;
            }
        }

        public void SetShowNotifications(bool showNotifications)
        {
            _currentUserSession?.EnsureAdmin();
            bool oldValue;
            lock (_fileLock)
            {
                oldValue = _settings.ShowNotifications;
                _settings.ShowNotifications = showNotifications;
                SaveSettingsWithRollback(() => _settings.ShowNotifications = oldValue);
            }
            OnSettingsChanged("ShowNotifications", oldValue, showNotifications, "UI");
        }

        public string GetLanguage()
        {
            lock (_fileLock)
            {
                return _settings.Language;
            }
        }

        public void SetLanguage(string language)
        {
            _currentUserSession?.EnsureAdmin();
            string oldValue;
            lock (_fileLock)
            {
                oldValue = _settings.Language;
                _settings.Language = language;
                SaveSettingsWithRollback(() => _settings.Language = oldValue);
            }
            OnSettingsChanged("Language", oldValue, language, "UI");
        }
        #endregion

        #region Backup Settings
        public bool GetAutoBackup()
        {
            lock (_fileLock)
            {
                return _settings.AutoBackup;
            }
        }

        public void SetAutoBackup(bool autoBackup)
        {
            _currentUserSession?.EnsureAdmin();
            bool oldValue;
            lock (_fileLock)
            {
                oldValue = _settings.AutoBackup;
                _settings.AutoBackup = autoBackup;
                SaveSettingsWithRollback(() => _settings.AutoBackup = oldValue);
            }
            OnSettingsChanged("AutoBackup", oldValue, autoBackup, "Backup");
        }

        public int GetBackupCount()
        {
            lock (_fileLock)
            {
                return _settings.BackupCount;
            }
        }

        public void SetBackupCount(int count)
        {
            _currentUserSession?.EnsureAdmin();
            int oldValue;
            lock (_fileLock)
            {
                oldValue = _settings.BackupCount;
                _settings.BackupCount = count;
                SaveSettingsWithRollback(() => _settings.BackupCount = oldValue);
            }
            OnSettingsChanged("BackupCount", oldValue, count, "Backup");
        }

        public int GetBackupRetention()
        {
            lock (_fileLock)
            {
                return _settings.BackupRetention;
            }
        }

        public void SetBackupRetention(int days)
        {
            _currentUserSession?.EnsureAdmin();
            int oldValue;
            lock (_fileLock)
            {
                oldValue = _settings.BackupRetention;
                _settings.BackupRetention = days;
                SaveSettingsWithRollback(() => _settings.BackupRetention = oldValue);
            }
            OnSettingsChanged("BackupRetention", oldValue, days, "Backup");
        }

        public int GetWeeklyBackupRetentionWeeks()
        {
            lock (_fileLock)
            {
                return _settings.WeeklyBackupRetentionWeeks;
            }
        }

        public void SetWeeklyBackupRetentionWeeks(int weeks)
        {
            _currentUserSession?.EnsureAdmin();
            int oldValue;
            lock (_fileLock)
            {
                oldValue = _settings.WeeklyBackupRetentionWeeks;
                _settings.WeeklyBackupRetentionWeeks = weeks;
                SaveSettingsWithRollback(() => _settings.WeeklyBackupRetentionWeeks = oldValue);
            }
            OnSettingsChanged("WeeklyBackupRetentionWeeks", oldValue, weeks, "Backup");
        }

        public string GetSecondaryBackupFolder()
        {
            lock (_fileLock)
            {
                return _settings.SecondaryBackupFolder;
            }
        }

        public void SetSecondaryBackupFolder(string folderPath)
        {
            _currentUserSession?.EnsureAdmin();
            string oldValue;
            string normalized;
            lock (_fileLock)
            {
                oldValue = _settings.SecondaryBackupFolder;
                var oldConfiguredAt = _settings.SecondaryBackupFolderConfiguredAtUtc;
                var oldSecondaryError = _settings.LastSecondaryBackupFailureMessage;
                normalized = string.IsNullOrWhiteSpace(folderPath) ? string.Empty : folderPath.Trim();

                _settings.SecondaryBackupFolder = normalized;
                if (string.IsNullOrWhiteSpace(normalized))
                {
                    _settings.SecondaryBackupFolderConfiguredAtUtc = null;
                    _settings.LastSecondaryBackupFailureMessage = null;
                }
                else if (!string.Equals(oldValue, normalized, StringComparison.OrdinalIgnoreCase) ||
                         !_settings.SecondaryBackupFolderConfiguredAtUtc.HasValue)
                {
                    _settings.SecondaryBackupFolderConfiguredAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
                    _settings.LastSecondaryBackupFailureMessage = null;
                }

                SaveSettingsWithRollback(() =>
                {
                    _settings.SecondaryBackupFolder = oldValue;
                    _settings.SecondaryBackupFolderConfiguredAtUtc = oldConfiguredAt;
                    _settings.LastSecondaryBackupFailureMessage = oldSecondaryError;
                });
            }
            OnSettingsChanged("SecondaryBackupFolder", oldValue, normalized, "Backup");
        }

        public DateTime? GetLastSuccessfulBackupUtc()
        {
            lock (_fileLock)
            {
                return _settings.LastSuccessfulBackupUtc;
            }
        }

        public DateTime? GetLastSecondaryBackupUtc()
        {
            lock (_fileLock)
            {
                return _settings.LastSecondaryBackupUtc;
            }
        }

        public DateTime? GetSecondaryBackupFolderConfiguredAtUtc()
        {
            lock (_fileLock)
            {
                return _settings.SecondaryBackupFolderConfiguredAtUtc;
            }
        }

        public string? GetLastVerifiedBackupDbFingerprint()
        {
            lock (_fileLock)
            {
                return _settings.LastVerifiedBackupDbFingerprint;
            }
        }

        public string? GetLastBackupFailureMessage()
        {
            lock (_fileLock)
            {
                return _settings.LastBackupFailureMessage;
            }
        }

        public string? GetLastSecondaryBackupFailureMessage()
        {
            lock (_fileLock)
            {
                return _settings.LastSecondaryBackupFailureMessage;
            }
        }

        public void RecordBackupOutcome(
            bool primarySucceeded,
            string? primaryError = null,
            bool secondaryAttempted = false,
            bool secondarySucceeded = false,
            string? secondaryError = null,
            string? verifiedDatabaseFingerprint = null)
        {
            // System telemetry update; may run during startup/exit auto-backup without an authenticated Admin session.
            lock (_fileLock)
            {
                var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
                if (primarySucceeded)
                {
                    _settings.LastSuccessfulBackupUtc = nowUtc;
                    _settings.LastBackupFailureMessage = null;
                    if (!string.IsNullOrWhiteSpace(verifiedDatabaseFingerprint))
                    {
                        _settings.LastVerifiedBackupDbFingerprint = verifiedDatabaseFingerprint.Trim();
                    }
                }
                else if (!string.IsNullOrWhiteSpace(primaryError))
                {
                    _settings.LastBackupFailureMessage = primaryError.Trim();
                }

                if (secondaryAttempted)
                {
                    if (secondarySucceeded)
                    {
                        _settings.LastSecondaryBackupUtc = nowUtc;
                        _settings.LastSecondaryBackupFailureMessage = null;
                    }
                    else
                    {
                        _settings.LastSecondaryBackupFailureMessage = string.IsNullOrWhiteSpace(secondaryError)
                            ? "تعذر نسخ النسخة الاحتياطية إلى مجلد النسخ الاحتياطي الثاني."
                            : secondaryError.Trim();
                    }
                }

                SaveSettings(throwOnError: false);
            }
        }
        #endregion

        #region Database Settings
        public string GetDatabasePath()
        {
            lock (_fileLock)
            {
                return _settings.DatabasePath;
            }
        }

        public void SetDatabasePath(string path)
        {
            _currentUserSession?.EnsureAdmin();
            string oldValue;
            string normalized;
            lock (_fileLock)
            {
                oldValue = _settings.DatabasePath;
                normalized = NormalizeConfiguredDatabasePath(path);
                _settings.DatabasePath = normalized;
                SaveSettingsWithRollback(() => _settings.DatabasePath = oldValue);
            }
            OnSettingsChanged("DatabasePath", oldValue, normalized, "Database");
        }
        #endregion

        #region Import/Export
        public async Task<bool> ExportSettingsAsync(string filePath)
        {
            _currentUserSession?.EnsureAdmin();

            try
            {
                var json = await GetSettingsAsJsonAsync();
                await WriteFileAtomicallyAsync(filePath, json);
                return true;
            }
            catch (Exception ex)
            {
                _loggingService?.LogError($"Failed to export settings to '{filePath}'.", ex);
                return false;
            }
        }

        public async Task<bool> ImportSettingsAsync(string filePath)
        {
            _currentUserSession?.EnsureAdmin();

            try
            {
                if (!File.Exists(filePath))
                    return false;

                var json = await File.ReadAllTextAsync(filePath);
                return await LoadSettingsFromJsonAsync(json);
            }
            catch (Exception ex)
            {
                _loggingService?.LogError($"Failed to import settings from '{filePath}'.", ex);
                return false;
            }
        }

        public async Task<string> GetSettingsAsJsonAsync()
        {
            _currentUserSession?.EnsureAdmin();

            return await Task.Run(() =>
            {
                lock (_fileLock)
                {
                    return JsonSerializer.Serialize(_settings, WriteJsonOptions);
                }
            });
        }

        public async Task<bool> LoadSettingsFromJsonAsync(string json)
        {
            _currentUserSession?.EnsureAdmin();

            try
            {
                var importedSettings = await Task.Run(() => JsonSerializer.Deserialize<AppSettings>(json));
                if (importedSettings == null)
                {
                    return false;
                }

                // Normalize, clamp, and validate on the candidate copy BEFORE mutating live _settings (AUD-013)
                var candidate = NormalizeAndClampImportedSettings(importedSettings);
                var candidateErrors = CollectValidationErrors(candidate);
                if (candidateErrors.Count > 0)
                {
                    lock (_fileLock)
                    {
                        _validationErrors.Clear();
                        _validationErrors.AddRange(candidateErrors);
                    }

                    _loggingService?.LogWarning(
                        $"Rejected imported settings JSON due to validation errors: {string.Join(" | ", candidateErrors)}");
                    return false;
                }

                AppSettings previous;
                lock (_fileLock)
                {
                    previous = _settings;
                    _settings = candidate;
                    SaveSettingsWithRollback(() => _settings = previous);
                    _validationErrors.Clear();
                }

                OnSettingsChanged("ImportSettings", previous, candidate, "General");
                return true;
            }
            catch (Exception ex)
            {
                _loggingService?.LogError("Failed to load settings from JSON.", ex);
                return false;
            }
        }
        #endregion

        #region Validation
        public bool ValidateSettings()
        {
            lock (_fileLock)
            {
                var errors = CollectValidationErrors(_settings);
                _validationErrors.Clear();
                _validationErrors.AddRange(errors);
                return _validationErrors.Count == 0;
            }
        }

        private List<string> CollectValidationErrors(AppSettings candidate)
        {
            var errors = new List<string>();

            if (string.IsNullOrWhiteSpace(candidate.AttachmentManagementMode))
                errors.Add("وضع إدارة المرفقات مطلوب");

            if (candidate.BackupCount < MinBackupCount || candidate.BackupCount > MaxBackupCount)
                errors.Add($"عدد النسخ الاحتياطية يجب أن يكون بين {MinBackupCount} و {MaxBackupCount}");

            if (candidate.BackupRetention < MinBackupRetentionDays || candidate.BackupRetention > MaxBackupRetentionDays)
                errors.Add($"فترة الاحتفاظ اليومي بالنسخ الاحتياطية يجب أن تكون بين {MinBackupRetentionDays} و {MaxBackupRetentionDays} يوم");

            if (candidate.WeeklyBackupRetentionWeeks < MinWeeklyBackupRetentionWeeks || candidate.WeeklyBackupRetentionWeeks > MaxWeeklyBackupRetentionWeeks)
                errors.Add($"فترة الاحتفاظ الأسبوعي يجب أن تكون بين {MinWeeklyBackupRetentionWeeks} و {MaxWeeklyBackupRetentionWeeks} أسبوع");

            if (!TryValidateCustomAttachmentsFolder(
                    candidate.CustomAttachmentsFolder,
                    GetSettingsBaseDirectory(),
                    candidate.DatabasePath,
                    DatabasePathResolver.BackupsPath,
                    DatabasePathResolver.AppBaseDirectory,
                    out var attachmentsFolderError) &&
                !string.IsNullOrWhiteSpace(attachmentsFolderError))
            {
                errors.Add(attachmentsFolderError);
            }

            return errors;
        }

        private AppSettings NormalizeAndClampImportedSettings(AppSettings raw)
        {
            return new AppSettings
            {
                AttachmentManagementMode = string.IsNullOrWhiteSpace(raw.AttachmentManagementMode)
                    ? DefaultAttachmentMode
                    : raw.AttachmentManagementMode.Trim(),
                CustomAttachmentsFolder = NormalizeConfiguredAttachmentsFolder(raw.CustomAttachmentsFolder),
                OrganizeByDate = raw.OrganizeByDate,
                ShowNotifications = raw.ShowNotifications,
                Language = string.IsNullOrWhiteSpace(raw.Language) ? "ar" : raw.Language.Trim(),
                AutoBackup = raw.AutoBackup,
                BackupCount = Math.Clamp(raw.BackupCount, MinBackupCount, MaxBackupCount),
                BackupRetention = Math.Clamp(raw.BackupRetention, MinBackupRetentionDays, MaxBackupRetentionDays),
                WeeklyBackupRetentionWeeks = Math.Clamp(raw.WeeklyBackupRetentionWeeks, MinWeeklyBackupRetentionWeeks, MaxWeeklyBackupRetentionWeeks),
                SecondaryBackupFolder = string.IsNullOrWhiteSpace(raw.SecondaryBackupFolder)
                    ? string.Empty
                    : raw.SecondaryBackupFolder.Trim(),
                SecondaryBackupFolderConfiguredAtUtc = raw.SecondaryBackupFolderConfiguredAtUtc,
                LastSuccessfulBackupUtc = raw.LastSuccessfulBackupUtc,
                LastSecondaryBackupUtc = raw.LastSecondaryBackupUtc,
                LastVerifiedBackupDbFingerprint = raw.LastVerifiedBackupDbFingerprint,
                LastBackupFailureMessage = raw.LastBackupFailureMessage,
                LastSecondaryBackupFailureMessage = raw.LastSecondaryBackupFailureMessage,
                DatabasePath = NormalizeConfiguredDatabasePath(raw.DatabasePath)
            };
        }

        public static bool TryValidateCustomAttachmentsFolder(
            string? customAttachmentsFolder,
            string? dataRootPath,
            string? databasePath,
            string? backupsDirectory,
            string? appBaseDirectory,
            out string? errorMessage)
        {
            errorMessage = null;
            if (string.IsNullOrWhiteSpace(customAttachmentsFolder))
            {
                return true;
            }

            var resolvedDataRoot = string.IsNullOrWhiteSpace(dataRootPath)
                ? DatabasePathResolver.DataRootPath
                : dataRootPath;

            string candidateFullPath;
            try
            {
                var trimmed = customAttachmentsFolder.Trim();
                candidateFullPath = Path.IsPathFullyQualified(trimmed)
                    ? Path.GetFullPath(trimmed)
                    : Path.GetFullPath(DatabasePathResolver.ResolveAttachmentsDirectory(trimmed, resolvedDataRoot));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                errorMessage = "مسار مجلد المرفقات المخصص غير صالح. يرجى اختيار مسار مجلد صحيح.";
                return false;
            }

            if (IsDriveOrFilesystemRoot(candidateFullPath))
            {
                errorMessage = "لا يمكن اختيار جذر القرص كمجلد مرفقات مخصص. يرجى اختيار مجلد فرعي مخصص للمرفقات فقط.";
                return false;
            }

            if (TryNormalizeDirectoryPath(resolvedDataRoot, out var normalizedDataRoot) &&
                IsSameOrAncestorPath(candidateFullPath, normalizedDataRoot))
            {
                errorMessage = "لا يمكن اختيار مجلد بيانات البرنامج الرئيسي أو أي مجلد أب له كمجلد مرفقات مخصص لحماية قاعدة البيانات والنسخ الاحتياطية.";
                return false;
            }

            if (TryNormalizeDirectoryPath(DatabasePathResolver.DataRootPath, out var normalizedGlobalDataRoot) &&
                IsSameOrAncestorPath(candidateFullPath, normalizedGlobalDataRoot))
            {
                errorMessage = "لا يمكن اختيار مجلد بيانات البرنامج الرئيسي أو أي مجلد أب له كمجلد مرفقات مخصص لحماية قاعدة البيانات والنسخ الاحتياطية.";
                return false;
            }

            var resolvedDbPath = string.IsNullOrWhiteSpace(databasePath)
                ? DatabasePathResolver.GetDefaultDatabasePath(resolvedDataRoot)
                : DatabasePathResolver.ResolveDatabasePath(databasePath, resolvedDataRoot);
            var activeDbDirectory = Path.GetDirectoryName(resolvedDbPath);
            if (TryNormalizeDirectoryPath(activeDbDirectory, out var normalizedDbDir) &&
                IsSameOrAncestorPath(candidateFullPath, normalizedDbDir))
            {
                errorMessage = "لا يمكن اختيار مجلد قاعدة البيانات النشطة أو أي مجلد أب له كمجلد مرفقات مخصص لحماية قاعدة البيانات.";
                return false;
            }

            if (TryNormalizeDirectoryPath(appBaseDirectory, out var normalizedAppBase) &&
                IsSameOrAncestorPath(candidateFullPath, normalizedAppBase))
            {
                errorMessage = "لا يمكن اختيار مجلد تشغيل البرنامج أو أي مجلد أب له كمجلد مرفقات مخصص.";
                return false;
            }

            var effectiveBackupsDir = string.IsNullOrWhiteSpace(backupsDirectory)
                ? DatabasePathResolver.GetDefaultBackupsDirectory(resolvedDataRoot)
                : backupsDirectory;
            if (TryNormalizeDirectoryPath(effectiveBackupsDir, out var normalizedBackupsDir) &&
                (IsSameOrAncestorPath(candidateFullPath, normalizedBackupsDir) ||
                 IsSameOrAncestorPath(normalizedBackupsDir, candidateFullPath)))
            {
                errorMessage = "لا يمكن اختيار مجلد النسخ الاحتياطية أو أي مجلد متداخل معه كمجلد مرفقات مخصص لحماية النسخ الاحتياطية.";
                return false;
            }

            return true;
        }

        internal static bool IsSameOrAncestorPath(string potentialAncestorOrSame, string targetPath)
        {
            if (!TryNormalizeDirectoryPath(potentialAncestorOrSame, out var ancestor) ||
                !TryNormalizeDirectoryPath(targetPath, out var target))
            {
                return false;
            }

            if (string.Equals(ancestor, target, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            var ancestorPrefix = ancestor.EndsWith(Path.DirectorySeparatorChar)
                ? ancestor
                : ancestor + Path.DirectorySeparatorChar;
            return target.StartsWith(ancestorPrefix, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsDriveOrFilesystemRoot(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                return true;
            }

            if (Path.GetDirectoryName(fullPath) == null)
            {
                return true;
            }

            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrWhiteSpace(root))
            {
                return false;
            }

            return string.Equals(
                fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                StringComparison.OrdinalIgnoreCase);
        }

        private static bool TryNormalizeDirectoryPath(string? path, out string normalized)
        {
            normalized = string.Empty;
            if (string.IsNullOrWhiteSpace(path))
            {
                return false;
            }

            try
            {
                var full = Path.GetFullPath(path.Trim());
                var root = Path.GetPathRoot(full);
                if (!string.IsNullOrWhiteSpace(root) && full.Length > root.Length)
                {
                    full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                }

                normalized = full;
                return true;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        public List<string> GetValidationErrors()
        {
            lock (_fileLock)
            {
                return new List<string>(_validationErrors);
            }
        }

        public void ResetToDefaults()
        {
            _currentUserSession?.EnsureAdmin();

            lock (_fileLock)
            {
                var preservedDatabasePath = !string.IsNullOrWhiteSpace(_settings.DatabasePath)
                    ? NormalizeConfiguredDatabasePath(_settings.DatabasePath)
                    : DatabasePathResolver.DefaultDatabaseFileName;

                var previous = _settings;
                _settings = CreateDefaultSettings(preservedDatabasePath);
                SaveSettingsWithRollback(() => _settings = previous);
                _validationErrors.Clear();
            }

            OnSettingsChanged("ResetToDefaults", null, null, "General");
        }
        #endregion

        #region Private Methods
        private AppSettings CreateDefaultSettings(string databasePath)
        {
            return new AppSettings
            {
                AttachmentManagementMode = DefaultAttachmentMode,
                CustomAttachmentsFolder = string.Empty,
                OrganizeByDate = true,
                ShowNotifications = true,
                Language = "ar",
                AutoBackup = true,
                BackupCount = DefaultBackupCount,
                BackupRetention = DefaultBackupRetentionDays,
                WeeklyBackupRetentionWeeks = DefaultWeeklyBackupRetentionWeeks,
                SecondaryBackupFolder = string.Empty,
                DatabasePath = NormalizeConfiguredDatabasePath(databasePath)
            };
        }

        private string GetSettingsBaseDirectory()
        {
            var dir = Path.GetDirectoryName(_settingsFilePath);
            return string.IsNullOrWhiteSpace(dir) ? DatabasePathResolver.DataRootPath : dir;
        }

        private string NormalizeConfiguredDatabasePath(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return DatabasePathResolver.DefaultDatabaseFileName;
            }

            return DatabasePathResolver.ToPortableRelativePathIfUnderBase(path, GetSettingsBaseDirectory());
        }

        private string NormalizeConfiguredAttachmentsFolder(string? folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                return string.Empty;
            }

            var portable = DatabasePathResolver.ToPortableRelativePathIfUnderBase(folderPath, GetSettingsBaseDirectory());
            if (string.Equals(portable, DatabasePathResolver.DefaultAttachmentsFolderName, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            return portable;
        }

        private void LoadSettings()
        {
            lock (_fileLock)
            {
                if (!File.Exists(_settingsFilePath))
                {
                    // Do not write on constructor load so read-only startup probe runs before any disk writes.
                    _settings = CreateDefaultSettings(DatabasePathResolver.DefaultDatabaseFileName);
                    return;
                }

                try
                {
                    var json = File.ReadAllText(_settingsFilePath, Encoding.UTF8);
                    if (string.IsNullOrWhiteSpace(json))
                    {
                        HandleCorruptSettingsFile("ملف الإعدادات (settings.json) فارغ أو غير مكتمل.", exception: null);
                        return;
                    }

                    var deserialized = JsonSerializer.Deserialize<AppSettings>(json);
                    if (deserialized == null)
                    {
                        HandleCorruptSettingsFile("تعذر قراءة بيانات ملف الإعدادات (settings.json).", exception: null);
                        return;
                    }

                    if (deserialized.WeeklyBackupRetentionWeeks < 0)
                    {
                        deserialized.WeeklyBackupRetentionWeeks = DefaultWeeklyBackupRetentionWeeks;
                    }

                    _settings = deserialized;
                }
                catch (Exception ex) when (ex is JsonException or FormatException)
                {
                    HandleCorruptSettingsFile("ملف الإعدادات (settings.json) تالف أو غير صالح وتمت استعادة الإعدادات الافتراضية.", ex);
                }
                catch (Exception ex)
                {
                    _loggingService?.LogError($"Failed to read settings file '{_settingsFilePath}'.", ex);
                    _lastLoadWarning = $"تعذر قراءة ملف الإعدادات: {ex.Message}";
                    _settings = CreateDefaultSettings(DatabasePathResolver.DefaultDatabaseFileName);
                }
            }
        }

        private void HandleCorruptSettingsFile(string arabicReason, Exception? exception)
        {
            string? backupPath = null;
            try
            {
                if (File.Exists(_settingsFilePath))
                {
                    var dir = GetSettingsBaseDirectory();
                    var baseName = Path.GetFileName(_settingsFilePath);
                    var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyyMMdd-HHmmss");
                    backupPath = Path.Combine(dir, $"{baseName}.corrupt-{timestamp}");
                    var counter = 1;
                    while (File.Exists(backupPath))
                    {
                        backupPath = Path.Combine(dir, $"{baseName}.corrupt-{timestamp}-{counter}");
                        counter++;
                    }

                    File.Copy(_settingsFilePath, backupPath, overwrite: false);
                }
            }
            catch (Exception backupEx)
            {
                backupPath = null;
                _loggingService?.LogError("Failed to create backup copy of corrupt settings.json.", backupEx);
            }

            if (exception != null)
            {
                _loggingService?.LogError(
                    $"Corrupt settings.json detected at '{_settingsFilePath}'. Preserved backup: '{backupPath ?? "none"}'. Falling back to defaults.",
                    exception);
            }
            else
            {
                _loggingService?.LogWarning(
                    $"Corrupt or empty settings.json detected at '{_settingsFilePath}'. Preserved backup: '{backupPath ?? "none"}'. Falling back to defaults.");
            }

            _lastLoadWarning = backupPath != null
                ? $"{arabicReason} تم حفظ نسخة من الملف التالف باسم: {Path.GetFileName(backupPath)}"
                : arabicReason;

            _settings = CreateDefaultSettings(DatabasePathResolver.DefaultDatabaseFileName);
        }

        private void SaveSettingsWithRollback(Action rollbackAction)
        {
            try
            {
                SaveSettings(throwOnError: true);
            }
            catch
            {
                rollbackAction();
                throw;
            }
        }

        private void SaveSettings(bool throwOnError)
        {
            lock (_fileLock)
            {
                try
                {
                    var json = JsonSerializer.Serialize(_settings, WriteJsonOptions);
                    WriteFileAtomically(_settingsFilePath, json);
                }
                catch (Exception ex)
                {
                    _loggingService?.LogError($"Failed to atomically save settings to '{_settingsFilePath}'.", ex);
                    if (throwOnError)
                    {
                        throw new IOException(
                            $"تعذر حفظ ملف الإعدادات (settings.json). تأكد من وجود صلاحية كتابة ومساحة كافية على القرص.\nالتفاصيل: {ex.Message}",
                            ex);
                    }
                }
            }
        }

        internal static async Task WriteFileAtomicallyAsync(
            string destinationPath,
            string content,
            CancellationToken cancellationToken = default)
        {
            var fullPath = Path.GetFullPath(destinationPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var fileName = Path.GetFileName(fullPath);
            var tempPath = Path.Combine(directory ?? DatabasePathResolver.DataRootPath, $"{fileName}.{Guid.NewGuid():N}.tmp");

            try
            {
                var utf8Bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
                await using (var fs = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: AtomicWriteBufferSizeBytes,
                    FileOptions.WriteThrough | FileOptions.Asynchronous))
                {
                    await fs.WriteAsync(utf8Bytes, cancellationToken);
                    await fs.FlushAsync(cancellationToken);
                }

                for (var attempt = 1; attempt <= MaxSaveRetries; attempt++)
                {
                    try
                    {
                        if (File.Exists(fullPath))
                        {
                            File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                        }
                        else
                        {
                            File.Move(tempPath, fullPath, overwrite: true);
                        }

                        return;
                    }
                    catch (IOException) when (attempt < MaxSaveRetries)
                    {
                        await Task.Delay(attempt * SaveRetryDelayStepMs, cancellationToken);
                    }
                    catch (UnauthorizedAccessException) when (attempt < MaxSaveRetries)
                    {
                        await Task.Delay(attempt * SaveRetryDelayStepMs, cancellationToken);
                    }
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch
                    {
                        // Best-effort cleanup of temp file
                    }
                }
            }
        }

        /// <summary>
        /// Synchronous atomic write required by synchronous <see cref="ISettingsService"/> setters
        /// executed under <c>lock (_fileLock)</c>. Uses bounded <see cref="Thread.Sleep(int)"/>
        /// backoff ONLY on transient file-replace contention to avoid sync-over-async deadlocks inside a lock.
        /// Async callers (such as <see cref="ExportSettingsAsync"/>) use <see cref="WriteFileAtomicallyAsync"/>.
        /// </summary>
        internal static void WriteFileAtomically(string destinationPath, string content)
        {
            var fullPath = Path.GetFullPath(destinationPath);
            var directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var fileName = Path.GetFileName(fullPath);
            var tempPath = Path.Combine(directory ?? DatabasePathResolver.DataRootPath, $"{fileName}.{Guid.NewGuid():N}.tmp");

            try
            {
                var utf8Bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
                using (var fs = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: AtomicWriteBufferSizeBytes,
                    FileOptions.WriteThrough))
                {
                    fs.Write(utf8Bytes, 0, utf8Bytes.Length);
                    fs.Flush(flushToDisk: true);
                }

                for (var attempt = 1; attempt <= MaxSaveRetries; attempt++)
                {
                    try
                    {
                        if (File.Exists(fullPath))
                        {
                            File.Replace(tempPath, fullPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                        }
                        else
                        {
                            File.Move(tempPath, fullPath, overwrite: true);
                        }

                        return;
                    }
                    catch (IOException) when (attempt < MaxSaveRetries)
                    {
                        // Documented synchronous constraint: called under lock(_fileLock) from synchronous ISettingsService setters.
                        Thread.Sleep(attempt * SaveRetryDelayStepMs);
                    }
                    catch (UnauthorizedAccessException) when (attempt < MaxSaveRetries)
                    {
                        // Documented synchronous constraint: called under lock(_fileLock) from synchronous ISettingsService setters.
                        Thread.Sleep(attempt * SaveRetryDelayStepMs);
                    }
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    try
                    {
                        File.Delete(tempPath);
                    }
                    catch
                    {
                        // Best-effort cleanup of temp file
                    }
                }
            }
        }

        private void OnSettingsChanged(string settingName, object? oldValue, object? newValue, string category)
        {
            SettingsChanged?.Invoke(this, new SettingsChangedEventArgs
            {
                SettingName = settingName,
                OldValue = oldValue,
                NewValue = newValue,
                Category = category
            });
        }
        #endregion

        #region Settings Model
        private class AppSettings
        {
            // Attachment Settings
            public string AttachmentManagementMode { get; set; } = DefaultAttachmentMode;
            public string CustomAttachmentsFolder { get; set; } = "";
            public bool OrganizeByDate { get; set; } = true;

            // UI Settings
            public bool ShowNotifications { get; set; } = true;
            public string Language { get; set; } = "ar";

            // Backup Settings
            public bool AutoBackup { get; set; } = true;
            public int BackupCount { get; set; } = DefaultBackupCount;
            public int BackupRetention { get; set; } = DefaultBackupRetentionDays;
            public int WeeklyBackupRetentionWeeks { get; set; } = DefaultWeeklyBackupRetentionWeeks;
            public string SecondaryBackupFolder { get; set; } = "";
            public DateTime? SecondaryBackupFolderConfiguredAtUtc { get; set; }
            public DateTime? LastSuccessfulBackupUtc { get; set; }
            public DateTime? LastSecondaryBackupUtc { get; set; }
            public string? LastVerifiedBackupDbFingerprint { get; set; }
            public string? LastBackupFailureMessage { get; set; }
            public string? LastSecondaryBackupFailureMessage { get; set; }

            // Database Settings
            public string DatabasePath { get; set; } = DatabasePathResolver.DefaultDatabaseFileName;
        }
        #endregion
    }
}
