using CustomerIssuesManager.Core.Data;
using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace CustomerIssuesManager.Core.Services
{
    public class LoggingService : ILoggingService
    {
        public const int DefaultRetentionDays = 30;
        private const string LogFilePrefix = "app-";
        private const string LogFileExtension = ".log";

        private readonly string _logDirectory;
        private readonly int _retentionDays;
        private readonly Func<DateTime> _nowProvider;
        private readonly object _lockObject = new();

        public LoggingService()
            : this(DatabasePathResolver.LogsPath, DefaultRetentionDays, null)
        {
        }

        public LoggingService(
            string logDirectory,
            int retentionDays = DefaultRetentionDays,
            Func<DateTime>? nowProvider = null)
        {
            _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
                ? DatabasePathResolver.LogsPath
                : Path.GetFullPath(logDirectory);
            _retentionDays = retentionDays > 0 ? retentionDays : DefaultRetentionDays;
            _nowProvider = nowProvider ?? (() => DateTime.Now);

            try
            {
                Directory.CreateDirectory(_logDirectory);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to create log directory '{_logDirectory}': {ex.Message}");
            }

            // Automatic safe startup rotation (never blocks startup on error)
            try
            {
                CleanupOldLogs(_retentionDays);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to run startup log rotation: {ex.Message}");
            }
        }

        public string LogDirectory => _logDirectory;

        public string GetCurrentLogFilePath()
        {
            var now = _nowProvider();
            return Path.Combine(_logDirectory, $"{LogFilePrefix}{now:yyyy-MM-dd}{LogFileExtension}");
        }

        public int CleanupOldLogs(int retentionDays = DefaultRetentionDays)
        {
            var effectiveRetention = retentionDays > 0 ? retentionDays : DefaultRetentionDays;
            int deletedCount = 0;

            try
            {
                if (!Directory.Exists(_logDirectory))
                {
                    return 0;
                }

                var now = _nowProvider();
                var cutoffDate = now.Date.AddDays(-effectiveRetention);
                var cutoffUtc = now.ToUniversalTime().AddDays(-effectiveRetention);

                foreach (var file in new DirectoryInfo(_logDirectory).EnumerateFiles($"{LogFilePrefix}*{LogFileExtension}"))
                {
                    try
                    {
                        bool isExpired = false;
                        var stem = Path.GetFileNameWithoutExtension(file.Name);
                        if (stem.StartsWith(LogFilePrefix, StringComparison.OrdinalIgnoreCase))
                        {
                            var datePart = stem[LogFilePrefix.Length..];
                            if (DateTime.TryParseExact(
                                    datePart,
                                    "yyyy-MM-dd",
                                    CultureInfo.InvariantCulture,
                                    DateTimeStyles.None,
                                    out var fileDate))
                            {
                                isExpired = fileDate.Date < cutoffDate;
                            }
                        }

                        if (!isExpired && file.LastWriteTimeUtc < cutoffUtc)
                        {
                            isExpired = true;
                        }

                        if (isExpired)
                        {
                            file.Delete();
                            deletedCount++;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Failed to delete expired log file '{file.Name}': {ex.Message}");
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Log rotation failed for '{_logDirectory}': {ex.Message}");
            }

            return deletedCount;
        }

        public void LogDebug(string message) => Log(LogLevel.Debug, message);
        public void LogInformation(string message) => Log(LogLevel.Information, message);
        public void LogWarning(string message) => Log(LogLevel.Warning, message);
        public void LogError(string message, Exception? exception = null) => Log(LogLevel.Error, message, exception);
        public void LogCritical(string message, Exception? exception = null) => Log(LogLevel.Critical, message, exception);

        public void Log(LogLevel level, string message, Exception? exception = null)
        {
            var now = _nowProvider();
            var logEntry = new StringBuilder();
            logEntry.AppendLine($"[{now:yyyy-MM-dd HH:mm:ss}] [{level}] {message}");

            if (exception != null)
            {
                // Full exception.ToString() preserves exception type, complete stack trace, and entire InnerException chain
                logEntry.AppendLine(exception.ToString());
            }

            var logMessage = logEntry.ToString();
            System.Diagnostics.Debug.WriteLine(logMessage);

            try
            {
                var logFilePath = Path.Combine(_logDirectory, $"{LogFilePrefix}{now:yyyy-MM-dd}{LogFileExtension}");
                lock (_lockObject)
                {
                    Directory.CreateDirectory(_logDirectory);
                    File.AppendAllText(logFilePath, logMessage, Encoding.UTF8);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to write to log file: {ex.Message}");
            }
        }
    }
}
