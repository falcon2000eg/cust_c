using CustomerIssuesManager.Core.Data;
using System;
using System.IO;
using System.Text.Json;

namespace CustomerIssuesManager.Core.Services
{
    public class ConfigurationService : IConfigurationService
    {
        private readonly string _configFilePath;
        private AppConfiguration _configuration;

        public ConfigurationService()
        {
            _configFilePath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
            _configuration = new AppConfiguration();
            LoadConfiguration();
        }

        public string GetConnectionString() =>
            DatabasePathResolver.BuildConnectionString(
                DatabasePathResolver.ResolveDatabasePath(_configuration.ConnectionString));

        public string GetBackupPath() =>
            DatabasePathResolver.ResolveBackupsDirectory(_configuration.BackupPath);

        public int GetMaxBackupsToKeep() => _configuration.MaxBackupsToKeep;
        public string GetLogPath() => _configuration.LogPath;
        public bool GetEnableLogging() => _configuration.EnableLogging;

        public void SetConnectionString(string connectionString) => _configuration.ConnectionString = connectionString;
        public void SetBackupPath(string backupPath) => _configuration.BackupPath = backupPath;
        public void SetMaxBackupsToKeep(int maxBackups) => _configuration.MaxBackupsToKeep = maxBackups;
        public void SetLogPath(string logPath) => _configuration.LogPath = logPath;
        public void SetEnableLogging(bool enableLogging) => _configuration.EnableLogging = enableLogging;

        public void SaveConfiguration()
        {
            try
            {
                var json = JsonSerializer.Serialize(_configuration, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_configFilePath, json);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to save configuration: {ex.Message}");
            }
        }

        public void LoadConfiguration()
        {
            try
            {
                if (File.Exists(_configFilePath))
                {
                    var json = File.ReadAllText(_configFilePath);
                    _configuration = JsonSerializer.Deserialize<AppConfiguration>(json) ?? CreateDefaultConfiguration();
                }
                else
                {
                    _configuration = CreateDefaultConfiguration();
                    SaveConfiguration();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to load configuration: {ex.Message}");
                _configuration = CreateDefaultConfiguration();
            }
        }

        private static AppConfiguration CreateDefaultConfiguration()
        {
            return new AppConfiguration
            {
                ConnectionString = DatabasePathResolver.BuildConnectionString(DatabasePathResolver.GetDefaultDatabasePath()),
                BackupPath = DatabasePathResolver.GetDefaultBackupsDirectory(),
                MaxBackupsToKeep = 10,
                LogPath = Path.Combine(AppContext.BaseDirectory, "logs"),
                EnableLogging = true
            };
        }

        private class AppConfiguration
        {
            public string ConnectionString { get; set; } = $"Data Source={DatabasePathResolver.DefaultDatabaseFileName}";
            public string BackupPath { get; set; } = DatabasePathResolver.DefaultBackupsFolderName;
            public int MaxBackupsToKeep { get; set; } = 10;
            public string LogPath { get; set; } = "logs";
            public bool EnableLogging { get; set; } = true;
        }
    }
}