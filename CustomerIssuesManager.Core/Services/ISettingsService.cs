using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public interface ISettingsService
    {
        // Attachment Settings
        string GetAttachmentManagementMode();
        void SetAttachmentManagementMode(string mode);
        string GetCustomAttachmentsFolder();
        void SetCustomAttachmentsFolder(string folderPath);
        bool GetOrganizeByDate();
        void SetOrganizeByDate(bool organizeByDate);
        
        // UI Settings
        bool GetShowNotifications();
        void SetShowNotifications(bool showNotifications);
        string GetLanguage();
        void SetLanguage(string language);
        
        // Backup Settings
        bool GetAutoBackup();
        void SetAutoBackup(bool autoBackup);
        int GetBackupCount();
        void SetBackupCount(int count);
        int GetBackupRetention();
        void SetBackupRetention(int days);
        int GetWeeklyBackupRetentionWeeks() => 0;
        void SetWeeklyBackupRetentionWeeks(int weeks) { }
        string GetSecondaryBackupFolder() => string.Empty;
        void SetSecondaryBackupFolder(string folderPath) { }
        DateTime? GetLastSuccessfulBackupUtc() => null;
        DateTime? GetLastSecondaryBackupUtc() => null;
        DateTime? GetSecondaryBackupFolderConfiguredAtUtc() => null;
        string? GetLastVerifiedBackupDbFingerprint() => null;
        string? GetLastBackupFailureMessage() => null;
        string? GetLastSecondaryBackupFailureMessage() => null;
        void RecordBackupOutcome(
            bool primarySucceeded,
            string? primaryError = null,
            bool secondaryAttempted = false,
            bool secondarySucceeded = false,
            string? secondaryError = null,
            string? verifiedDatabaseFingerprint = null)
        {
        }
        string? GetLastLoadWarning() => null;
        
        // Database Settings
        string GetDatabasePath();
        void SetDatabasePath(string path);
        
        // Import/Export
        Task<bool> ExportSettingsAsync(string filePath);
        Task<bool> ImportSettingsAsync(string filePath);
        Task<string> GetSettingsAsJsonAsync();
        Task<bool> LoadSettingsFromJsonAsync(string json);
        
        // Validation & Reset
        bool ValidateSettings();
        List<string> GetValidationErrors();
        void ResetToDefaults();
        
        // Events
        event EventHandler<SettingsChangedEventArgs> SettingsChanged;
    }

    public class SettingsChangedEventArgs : EventArgs
    {
        public string SettingName { get; set; } = string.Empty;
        public object? OldValue { get; set; }
        public object? NewValue { get; set; }
        public string Category { get; set; } = string.Empty;
    }
} 