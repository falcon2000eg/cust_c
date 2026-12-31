using System;

namespace CustomerIssuesManager.Core.Services
{
    public enum LogLevel
    {
        Debug,
        Information,
        Warning,
        Error,
        Critical
    }

    public interface ILoggingService
    {
        string LogDirectory { get; }
        int StartupRotatedLogFilesCount => 0;
        string GetCurrentLogFilePath();
        int CleanupOldLogs(int retentionDays = LoggingService.DefaultRetentionDays);
        int CleanupOldLogs(int retentionDays, int extendedRetentionDays) => CleanupOldLogs(retentionDays);
        void LogDebug(string message);
        void LogInformation(string message);
        void LogWarning(string message);
        void LogError(string message, Exception? exception = null);
        void LogCritical(string message, Exception? exception = null);
        void Log(LogLevel level, string message, Exception? exception = null);
    }
}
