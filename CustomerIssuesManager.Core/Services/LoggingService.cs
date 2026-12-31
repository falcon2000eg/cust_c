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
        public const int ExtendedRetentionDays = 60;
        private const string LogFilePrefix = "app-";
        private const string LogFileExtension = ".log";

        private readonly string _logDirectory;
        private readonly int _retentionDays;
        private readonly int _extendedRetentionDays;
        private readonly Func<DateTime> _nowProvider;
        private readonly object _lockObject = new();
        private readonly int _startupRotatedLogFilesCount;

        public LoggingService()
            : this(DatabasePathResolver.LogsPath, DefaultRetentionDays, (Func<DateTime>?)null, ExtendedRetentionDays)
        {
        }

        public LoggingService(
            string logDirectory,
            TimeProvider timeProvider,
            int retentionDays = DefaultRetentionDays,
            int extendedRetentionDays = ExtendedRetentionDays)
            : this(
                logDirectory,
                retentionDays,
                nowProvider: () => (timeProvider ?? TimeProvider.System).GetLocalNow().DateTime,
                extendedRetentionDays: extendedRetentionDays)
        {
        }

        public LoggingService(
            string logDirectory,
            int retentionDays = DefaultRetentionDays,
            Func<DateTime>? nowProvider = null,
            int extendedRetentionDays = ExtendedRetentionDays)
        {
            _logDirectory = string.IsNullOrWhiteSpace(logDirectory)
                ? DatabasePathResolver.LogsPath
                : Path.GetFullPath(logDirectory);
            _retentionDays = retentionDays > 0 ? retentionDays : DefaultRetentionDays;
            _extendedRetentionDays = extendedRetentionDays >= _retentionDays
                ? extendedRetentionDays
                : Math.Max(_retentionDays, ExtendedRetentionDays);
            _nowProvider = nowProvider ?? (() => TimeProvider.System.GetLocalNow().DateTime);

            try
            {
                Directory.CreateDirectory(_logDirectory);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to create log directory '{_logDirectory}': {ex.Message}");
            }

            // Automatic safe startup rotation (never blocks startup or crashes on locked log files)
            try
            {
                _startupRotatedLogFilesCount = CleanupOldLogs(_retentionDays, _extendedRetentionDays);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Failed to run startup log rotation: {ex.Message}");
            }
        }

        public string LogDirectory => _logDirectory;

        public int StartupRotatedLogFilesCount => _startupRotatedLogFilesCount;

        public string GetCurrentLogFilePath()
        {
            var now = _nowProvider();
            return Path.Combine(_logDirectory, $"{LogFilePrefix}{now:yyyy-MM-dd}{LogFileExtension}");
        }

        public int CleanupOldLogs(int retentionDays = DefaultRetentionDays)
        {
            var effectiveOperational = retentionDays > 0 ? retentionDays : DefaultRetentionDays;
            var effectiveExtended = Math.Max(effectiveOperational, _extendedRetentionDays);
            return CleanupOldLogs(effectiveOperational, effectiveExtended);
        }

        public int CleanupOldLogs(int retentionDays, int extendedRetentionDays)
        {
            var effectiveRetention = retentionDays > 0 ? retentionDays : DefaultRetentionDays;
            var effectiveExtendedRetention = extendedRetentionDays >= effectiveRetention
                ? extendedRetentionDays
                : Math.Max(effectiveRetention, ExtendedRetentionDays);

            int deletedCount = 0;

            try
            {
                if (!Directory.Exists(_logDirectory))
                {
                    return 0;
                }

                var now = _nowProvider();
                var operationalCutoffDate = now.Date.AddDays(-effectiveRetention);
                var operationalCutoffUtc = now.ToUniversalTime().AddDays(-effectiveRetention);
                var extendedCutoffDate = now.Date.AddDays(-effectiveExtendedRetention);
                var extendedCutoffUtc = now.ToUniversalTime().AddDays(-effectiveExtendedRetention);

                foreach (var file in new DirectoryInfo(_logDirectory).EnumerateFiles($"*{LogFileExtension}"))
                {
                    try
                    {
                        var stem = Path.GetFileNameWithoutExtension(file.Name);
                        var isOperationalAppLog = stem.StartsWith(LogFilePrefix, StringComparison.OrdinalIgnoreCase);

                        var cutoffDate = isOperationalAppLog ? operationalCutoffDate : extendedCutoffDate;
                        var cutoffUtc = isOperationalAppLog ? operationalCutoffUtc : extendedCutoffUtc;

                        bool isExpired = false;
                        if (TryExtractDateFromLogStem(stem, isOperationalAppLog, out var fileDate))
                        {
                            isExpired = fileDate.Date < cutoffDate;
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
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        // Locked or protected log file: skip safely without crashing startup
                        System.Diagnostics.Debug.WriteLine($"Skipped locked expired log file '{file.Name}': {ex.Message}");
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

        private static bool TryExtractDateFromLogStem(string stem, bool isOperationalAppLog, out DateTime parsedDate)
        {
            parsedDate = default;
            if (string.IsNullOrWhiteSpace(stem))
            {
                return false;
            }

            if (isOperationalAppLog && stem.Length > LogFilePrefix.Length)
            {
                var datePart = stem[LogFilePrefix.Length..];
                if (DateTime.TryParseExact(
                        datePart,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out parsedDate))
                {
                    return true;
                }
            }

            // Support trailing yyyy-MM-dd for extended diagnostic/crash logs (e.g., crash-2026-10-01.log)
            if (stem.Length >= 10)
            {
                var tail = stem[^10..];
                if (DateTime.TryParseExact(
                        tail,
                        "yyyy-MM-dd",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.None,
                        out parsedDate))
                {
                    return true;
                }
            }

            return false;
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
