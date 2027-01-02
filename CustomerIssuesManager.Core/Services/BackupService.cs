using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public partial class BackupService : IBackupService
{
    public const string ManifestEntryName = "manifest.json";
    public const string ZipDatabaseEntryPrefix = "database/";
    public const string ZipAttachmentsEntryPrefix = "attachments/";
    public const string ArchivedRestoreFolderPrefix = "Archived_Restore_";
    public const int CurrentManifestFormatVersion = 1;
    public const int StaleBackupWarningDays = 2;
    public const int ExternalBackupReminderDays = 7;
    public static readonly TimeSpan StartupBackupSkipWindow = TimeSpan.FromHours(6);

    internal static string GetCurrentAppVersion()
    {
        var assembly = typeof(BackupService).Assembly;

        var infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIndex = infoVersion.IndexOf('+');
            var cleanVersion = (plusIndex >= 0 ? infoVersion[..plusIndex] : infoVersion).Trim();
            if (!string.IsNullOrEmpty(cleanVersion))
            {
                return cleanVersion;
            }
        }

        var assemblyVersion = assembly.GetName().Version;
        if (assemblyVersion != null)
        {
            int build = assemblyVersion.Build >= 0 ? assemblyVersion.Build : 0;
            return $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{build}";
        }

        return "2.0.0";
    }

    private const int DefaultMaxBackupsToKeep = 10;
    private const int MinimumSqliteFileSizeBytes = 100;
    private const int MaxFileOperationRetries = 6;
    private const int FileRetryDelayStepMs = 100;
    private const int BackupConnectionDefaultTimeoutSeconds = 15;
    private const int BackupBusyTimeoutMilliseconds = 3000;
    private const int CancellableBackupBusyTimeoutMilliseconds = 500;
    private const int MaxBackupLockRetries = 6;
    private const int InitialBackupLockRetryDelayMs = 100;
    private const int DaysPerWeek = 7;
    private const int MaxPreviewUnmatchedFolders = 5;
    private const int UniqueSuffixLength = 6;
    private const int ZipCopyBufferSize = 81920;
    private static readonly byte[] SqliteHeaderMagic = Encoding.ASCII.GetBytes("SQLite format 3\0");
    private static readonly byte[] ZipHeaderMagic = { (byte)'P', (byte)'K', 0x03, 0x04 };
    private static readonly string[] RequiredCoreTables = { "Cases", "Employees", "IssueCategories" };
    private static readonly string[] SidecarSuffixes = { "-journal", "-wal", "-shm" };
    private static readonly Lazy<HashSet<string>> KnownMigrationIds = new(() =>
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite("Data Source=:memory:")
            .Options;
        using var context = new AppDbContext(options);
        return new HashSet<string>(context.Database.GetMigrations(), StringComparer.OrdinalIgnoreCase);
    });
    private static readonly HashSet<string> ExcludedSensitiveFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "settings.json",
        "appsettings.json",
        "portable.mode",
        ".env"
    };
    private static readonly HashSet<string> ExcludedSensitiveExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".key",
        ".pem",
        ".pfx",
        ".p12"
    };

    private static readonly JsonSerializerOptions ReadableAuditJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonSerializerOptions ManifestJsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true
    };

    private readonly ISettingsService? _settingsService;
    private readonly ILoggingService? _loggingService;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly IFileManagerService? _fileManagerService;
    private readonly TimeProvider _timeProvider;
    private readonly string? _explicitDatabasePath;
    private readonly string? _explicitAttachmentsDirectory;
    private readonly string _backupDirectory;
    private string? _lastVerifiedBackupDbFingerprint;

    [ActivatorUtilitiesConstructor]
    public BackupService(
        ICurrentUserSession currentUserSession,
        ISettingsService? settingsService = null,
        ILoggingService? loggingService = null,
        IDbContextFactory<AppDbContext>? contextFactory = null,
        IFileManagerService? fileManagerService = null,
        TimeProvider? timeProvider = null)
    {
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _settingsService = settingsService;
        _loggingService = loggingService;
        _contextFactory = contextFactory;
        _fileManagerService = fileManagerService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _backupDirectory = DatabasePathResolver.ResolveBackupsDirectory();
    }

    public BackupService(
        string databasePath,
        string backupDirectory,
        ILoggingService? loggingService = null,
        ICurrentUserSession? currentUserSession = null,
        ISettingsService? settingsService = null,
        IDbContextFactory<AppDbContext>? contextFactory = null,
        IFileManagerService? fileManagerService = null,
        string? attachmentsDirectory = null,
        TimeProvider? timeProvider = null)
    {
        _explicitDatabasePath = databasePath;
        _backupDirectory = DatabasePathResolver.ResolveBackupsDirectory(backupDirectory);
        _loggingService = loggingService;
        _currentUserSession = currentUserSession;
        _settingsService = settingsService;
        _contextFactory = contextFactory;
        _fileManagerService = fileManagerService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _explicitAttachmentsDirectory = string.IsNullOrWhiteSpace(attachmentsDirectory)
            ? null
            : Path.GetFullPath(attachmentsDirectory.Trim());
    }

    public string GetBackupDirectory() => _backupDirectory;



    public IReadOnlyList<BackupFileInfo> GetAvailableBackups()
    {
        if (!Directory.Exists(_backupDirectory))
        {
            return Array.Empty<BackupFileInfo>();
        }

        var protectedPaths = BuildProtectedActiveDatabasePaths(ResolveDatabasePath());
        var results = new List<BackupFileInfo>();

        try
        {
            foreach (var file in new DirectoryInfo(_backupDirectory).EnumerateFiles())
            {
                try
                {
                    var isDb = string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase);
                    var isZip = string.Equals(file.Extension, ".zip", StringComparison.OrdinalIgnoreCase);
                    if (!isDb && !isZip)
                    {
                        continue;
                    }

                    var fullPath = Path.GetFullPath(file.FullName);
                    if (protectedPaths.Contains(fullPath))
                    {
                        continue;
                    }

                    if (file.Length <= 0)
                    {
                        continue;
                    }

                    results.Add(new BackupFileInfo
                    {
                        FileName = file.Name,
                        FullPath = fullPath,
                        SizeBytes = file.Length,
                        CreatedAtUtc = file.CreationTimeUtc,
                        LastWriteTimeUtc = file.LastWriteTimeUtc,
                        IsSafetyBackup = IsSafetyBackupFileName(file.Name),
                        IsFullZipBackup = isZip
                    });
                }
                catch
                {
                    // Skip files that vanish or cannot be inspected concurrently
                }
            }
        }
        catch
        {
            return Array.Empty<BackupFileInfo>();
        }

        return results
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public BackupHealthStatus GetBackupHealthStatus()
    {
        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var lastSuccessUtc = _settingsService?.GetLastSuccessfulBackupUtc();
        var lastSecondaryUtc = _settingsService?.GetLastSecondaryBackupUtc();
        var secondaryConfiguredAtUtc = _settingsService?.GetSecondaryBackupFolderConfiguredAtUtc();
        var primaryError = _settingsService?.GetLastBackupFailureMessage();
        var secondaryError = _settingsService?.GetLastSecondaryBackupFailureMessage();
        var secondaryFolder = _settingsService?.GetSecondaryBackupFolder()?.Trim() ?? string.Empty;
        var secondaryConfigured = !string.IsNullOrWhiteSpace(secondaryFolder);

        // If telemetry has not been recorded yet, check newest valid backup file on disk
        if (!lastSuccessUtc.HasValue)
        {
            var newest = GetAvailableBackups().FirstOrDefault(b => !b.IsSafetyBackup);
            if (newest != null)
            {
                lastSuccessUtc = GetEffectiveBackupTimestampUtc(newest);
            }
        }

        var hasPrimaryFailure = !string.IsNullOrWhiteSpace(primaryError);
        var hasSecondaryFailure = secondaryConfigured && !string.IsNullOrWhiteSpace(secondaryError);
        var isStale = !lastSuccessUtc.HasValue || (nowUtc - lastSuccessUtc.Value) > TimeSpan.FromDays(StaleBackupWarningDays);

        bool isSecondaryStale = false;
        int? daysSinceLastSecondary = null;
        string? externalReminderMessage = null;

        if (secondaryConfigured)
        {
            if (lastSecondaryUtc.HasValue)
            {
                var secondaryAge = nowUtc - lastSecondaryUtc.Value;
                if (secondaryAge > TimeSpan.FromDays(ExternalBackupReminderDays))
                {
                    isSecondaryStale = true;
                    daysSinceLastSecondary = Math.Max(ExternalBackupReminderDays, (int)Math.Floor(secondaryAge.TotalDays));
                    externalReminderMessage = $"تذكير: مضى {daysSinceLastSecondary.Value} يوماً دون نسخة احتياطية ناجحة على المسار الخارجي.";
                }
            }
            else if (!secondaryConfiguredAtUtc.HasValue ||
                     (nowUtc - secondaryConfiguredAtUtc.Value) > TimeSpan.FromDays(ExternalBackupReminderDays))
            {
                isSecondaryStale = true;
                if (secondaryConfiguredAtUtc.HasValue)
                {
                    daysSinceLastSecondary = Math.Max(
                        ExternalBackupReminderDays,
                        (int)Math.Floor((nowUtc - secondaryConfiguredAtUtc.Value).TotalDays));
                    externalReminderMessage = $"تذكير: مضى {daysSinceLastSecondary.Value} يوماً دون حفظ نسخة احتياطية على المسار الخارجي.";
                }
                else
                {
                    externalReminderMessage = "تذكير: لم يتم حفظ أي نسخة احتياطية ناجحة على المسار الخارجي المحدد بعد.";
                }
            }
        }

        var warningParts = new List<string>();
        if (hasPrimaryFailure)
        {
            warningParts.Add($"فشل آخر نسخ احتياطي: {primaryError}");
        }

        if (hasSecondaryFailure)
        {
            warningParts.Add($"تعذر النسخ إلى مسار النسخ الاحتياطي الخارجي ({secondaryFolder}): {secondaryError}");
        }

        if (isSecondaryStale && !string.IsNullOrWhiteSpace(externalReminderMessage))
        {
            warningParts.Add(externalReminderMessage);
        }

        if (isStale)
        {
            if (!lastSuccessUtc.HasValue)
            {
                warningParts.Add("لم يتم تسجيل أي نسخة احتياطية ناجحة حتى الآن. يُنصح بإنشاء نسخة احتياطية كاملة (ZIP) فوراً.");
            }
            else
            {
                var daysAgo = (int)Math.Floor((nowUtc - lastSuccessUtc.Value).TotalDays);
                warningParts.Add($"آخر نسخة احتياطية ناجحة كانت منذ {daysAgo} يوم (أكثر من يومين). يُنصح بإنشاء نسخة احتياطية الآن.");
            }
        }

        return new BackupHealthStatus
        {
            HasWarning = warningParts.Count > 0,
            IsStale = isStale,
            IsSecondaryStale = isSecondaryStale,
            HasPrimaryFailure = hasPrimaryFailure,
            HasSecondaryFailure = hasSecondaryFailure,
            SecondaryFolderConfigured = secondaryConfigured,
            LastSuccessfulBackupUtc = lastSuccessUtc,
            LastSecondaryBackupUtc = lastSecondaryUtc,
            DaysSinceLastSecondaryBackup = daysSinceLastSecondary,
            LastPrimaryError = primaryError,
            LastSecondaryError = secondaryError,
            ExternalBackupReminderMessage = externalReminderMessage,
            WarningMessage = warningParts.Count > 0 ? string.Join("\n", warningParts) : null
        };
    }


    private string ResolveDatabasePath()
    {
        return DatabasePathResolver.ResolveDatabasePath(
            _explicitDatabasePath ?? _settingsService?.GetDatabasePath());
    }

    private string ResolveManagedAttachmentsDirectory()
    {
        if (!string.IsNullOrWhiteSpace(_explicitAttachmentsDirectory))
        {
            return _explicitAttachmentsDirectory;
        }

        if (_fileManagerService != null)
        {
            return _fileManagerService.GetManagedAttachmentsBasePath();
        }

        return DatabasePathResolver.ResolveAttachmentsDirectory(_settingsService?.GetCustomAttachmentsFolder());
    }

    private static async Task CreateSqliteBackupFileAsync(
        string sourceDatabasePath,
        string destinationBackupPath,
        SqliteOpenMode sourceOpenMode,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var destinationDirectory = Path.GetDirectoryName(destinationBackupPath);
        if (!string.IsNullOrWhiteSpace(destinationDirectory))
        {
            Directory.CreateDirectory(destinationDirectory);
        }

        // Write to a temporary file inside the target directory first so failed/interrupted backups
        // can NEVER leave 0-byte .db files, partial files, or stray journals behind.
        var tempBackupPath = $"{destinationBackupPath}.{Guid.NewGuid():N}.tmp";
        string? isolatedSourceTempDir = null;
        var effectiveSourcePath = sourceDatabasePath;

        try
        {
            // If reading a WAL-flagged backup in ReadOnly mode (e.g. restoring from a read-only share/USB),
            // stage an isolated copy in %TEMP% so SQLite never tries to create -shm in the read-only source folder.
            if (sourceOpenMode == SqliteOpenMode.ReadOnly && HasWalHeaderFlag(sourceDatabasePath))
            {
                (isolatedSourceTempDir, effectiveSourcePath) = CreateIsolatedSqliteInspectionCopy(sourceDatabasePath, cancellationToken);
            }

            var sourceConnectionString = new SqliteConnectionStringBuilder
            {
                DataSource = effectiveSourcePath,
                Mode = sourceOpenMode,
                DefaultTimeout = BackupConnectionDefaultTimeoutSeconds,
                Pooling = false
            }.ToString();

            var destinationConnectionString = new SqliteConnectionStringBuilder
            {
                DataSource = tempBackupPath,
                Mode = SqliteOpenMode.ReadWriteCreate,
                DefaultTimeout = BackupConnectionDefaultTimeoutSeconds,
                Pooling = false
            }.ToString();

            for (var attempt = 1; attempt <= MaxBackupLockRetries; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    using var sourceConnection = new SqliteConnection(sourceConnectionString);
                    using var destinationConnection = new SqliteConnection(destinationConnectionString);

                    var busyTimeoutMs = cancellationToken.CanBeCanceled
                        ? CancellableBackupBusyTimeoutMilliseconds
                        : BackupBusyTimeoutMilliseconds;
                    sourceConnection.Open();
                    destinationConnection.Open();
                    ConfigureBusyTimeout(sourceConnection, busyTimeoutMs);
                    ConfigureBusyTimeout(destinationConnection, busyTimeoutMs);

                    cancellationToken.ThrowIfCancellationRequested();
                    sourceConnection.BackupDatabase(destinationConnection);

                    // AUD-012: Finalize standalone backup in non-WAL rollback journal mode (header bytes 18 & 19 = 1)
                    // so validating/inspecting backups never spawns stray -wal/-shm sidecars or fails on read-only media.
                    using (var finalizeCmd = destinationConnection.CreateCommand())
                    {
                        finalizeCmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); PRAGMA journal_mode=DELETE;";
                        finalizeCmd.ExecuteNonQuery();
                    }

                    break;
                }
                catch (SqliteException ex) when (IsTransientSqliteLockError(ex) && attempt < MaxBackupLockRetries)
                {
                    await TryDeleteFileWithRetryQuietlyAsync(tempBackupPath);
                    await TryDeleteSidecarFilesWithRetryQuietlyAsync(tempBackupPath);

                    var delayMs = InitialBackupLockRetryDelayMs * (1 << (attempt - 1));
                    await Task.Delay(delayMs, cancellationToken);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            VerifyTempSqliteBackupHeader(tempBackupPath);
            VerifyTempSqliteBackupIntegrity(tempBackupPath, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            // Delete any companion files generated next to the temp file (or existing destination)
            await DeleteSidecarFilesWithRetryAsync(tempBackupPath, cancellationToken);
            await DeleteSidecarFilesWithRetryAsync(destinationBackupPath, cancellationToken);

            // Atomic move into the final backup path
            await MoveFileWithRetryAsync(tempBackupPath, destinationBackupPath, cancellationToken);
        }
        catch
        {
            await TryDeleteFileWithRetryQuietlyAsync(tempBackupPath);
            await TryDeleteSidecarFilesWithRetryQuietlyAsync(tempBackupPath);
            throw;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(isolatedSourceTempDir))
            {
                DeleteTempInspectionDirectoryQuietly(isolatedSourceTempDir);
            }
        }
    }

    private static bool HasWalHeaderFlag(string sqliteFilePath)
    {
        try
        {
            if (!File.Exists(sqliteFilePath))
            {
                return false;
            }

            var header = new byte[20];
            using var fs = new FileStream(sqliteFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bytesRead = fs.Read(header, 0, header.Length);
            return bytesRead >= 20 && (header[18] == 2 || header[19] == 2);
        }
        catch
        {
            return false;
        }
    }

    private static (string TempDirectory, string TempDbPath) CreateIsolatedSqliteInspectionCopy(
        string sourceSqlitePath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var tempDir = Path.Combine(Path.GetTempPath(), $"cim_ro_inspect_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var tempDbPath = Path.Combine(tempDir, "inspect.db");
            File.Copy(sourceSqlitePath, tempDbPath, overwrite: true);
            File.SetAttributes(tempDbPath, FileAttributes.Normal);

            var sourceWalPath = sourceSqlitePath + "-wal";
            if (File.Exists(sourceWalPath))
            {
                var tempWalPath = tempDbPath + "-wal";
                File.Copy(sourceWalPath, tempWalPath, overwrite: true);
                File.SetAttributes(tempWalPath, FileAttributes.Normal);
            }

            return (tempDir, tempDbPath);
        }
        catch
        {
            DeleteTempInspectionDirectoryQuietly(tempDir);
            throw;
        }
    }

    private static T ExecuteWithReadOnlySqliteInspection<T>(
        string sqliteFilePath,
        CancellationToken cancellationToken,
        Func<SqliteConnection, T> action)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!HasWalHeaderFlag(sqliteFilePath))
        {
            try
            {
                var directCs = new SqliteConnectionStringBuilder
                {
                    DataSource = sqliteFilePath,
                    Mode = SqliteOpenMode.ReadOnly,
                    DefaultTimeout = BackupConnectionDefaultTimeoutSeconds,
                    Pooling = false
                }.ToString();

                using var directConnection = new SqliteConnection(directCs);
                directConnection.Open();
                ConfigureBusyTimeout(directConnection);
                return action(directConnection);
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode is 8 or 14)
            {
                // Fall back to isolated temp copy when read-only media/permissions block direct open
            }
            catch (UnauthorizedAccessException)
            {
                // Fall back to isolated temp copy
            }
        }

        string? tempDir = null;
        try
        {
            (tempDir, var tempDbPath) = CreateIsolatedSqliteInspectionCopy(sqliteFilePath, cancellationToken);

            var isolatedCs = new SqliteConnectionStringBuilder
            {
                DataSource = tempDbPath,
                Mode = SqliteOpenMode.ReadOnly,
                DefaultTimeout = BackupConnectionDefaultTimeoutSeconds,
                Pooling = false
            }.ToString();

            using var isolatedConnection = new SqliteConnection(isolatedCs);
            isolatedConnection.Open();
            ConfigureBusyTimeout(isolatedConnection);
            return action(isolatedConnection);
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(tempDir))
            {
                DeleteTempInspectionDirectoryQuietly(tempDir);
            }
        }
    }

    private static void DeleteTempInspectionDirectoryQuietly(string tempDir)
    {
        if (string.IsNullOrWhiteSpace(tempDir) || !Directory.Exists(tempDir))
        {
            return;
        }

        for (var attempt = 1; attempt <= MaxFileOperationRetries; attempt++)
        {
            try
            {
                if (!Directory.Exists(tempDir))
                {
                    return;
                }

                foreach (var file in Directory.EnumerateFiles(tempDir, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        File.SetAttributes(file, FileAttributes.Normal);
                    }
                    catch
                    {
                        // Best effort
                    }
                }

                Directory.Delete(tempDir, recursive: true);
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt == MaxFileOperationRetries)
                {
                    return;
                }

                Thread.Yield();
            }
        }
    }

    private static bool IsTransientSqliteLockError(SqliteException ex) =>
        ex.SqliteErrorCode is 5 or 6;

    private static void ConfigureBusyTimeout(
        SqliteConnection connection,
        int busyTimeoutMilliseconds = BackupBusyTimeoutMilliseconds)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA busy_timeout = {busyTimeoutMilliseconds};";
        cmd.ExecuteNonQuery();
    }

    private static void VerifyTempSqliteBackupIntegrity(
        string tempBackupPath,
        CancellationToken cancellationToken = default)
    {
        const string checkPragma = "PRAGMA integrity_check;";
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = tempBackupPath,
            Mode = SqliteOpenMode.ReadOnly,
            DefaultTimeout = BackupConnectionDefaultTimeoutSeconds,
            Pooling = false
        }.ToString();

        using var conn = new SqliteConnection(cs);
        conn.Open();
        ConfigureBusyTimeout(conn);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = checkPragma;

        var results = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!reader.IsDBNull(0))
            {
                results.Add(reader.GetString(0));
            }
        }

        if (results.Count != 1 || !string.Equals(results[0], "ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                $"النسخة الاحتياطية المنشأة لم تجتز فحص السلامة ({checkPragma}) وتم رفضها لحماية النسخ الاحتياطية السليمة.");
        }
    }

    private static (long SizeBytes, string Sha256) AddFileToZipArchiveAndComputeSha256(
        ZipArchive archive,
        string sourceFilePath,
        string entryName,
        CancellationToken cancellationToken)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        try
        {
            var lastWrite = File.GetLastWriteTime(sourceFilePath);
            if (lastWrite.Year >= 1980 && lastWrite.Year <= 2107)
            {
                entry.LastWriteTime = lastWrite;
            }
        }
        catch
        {
            // Keep default timestamp if metadata cannot be read
        }

        long totalBytes = 0;
        var buffer = new byte[ZipCopyBufferSize];
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var sourceStream = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ZipCopyBufferSize);
        using var entryStream = entry.Open();

        int bytesRead;
        while ((bytesRead = sourceStream.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            hasher.AppendData(buffer, 0, bytesRead);
            entryStream.Write(buffer, 0, bytesRead);
            totalBytes += bytesRead;
        }

        var sha256 = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        return (totalBytes, sha256);
    }

    internal static string ComputeFileSha256(string filePath, CancellationToken cancellationToken = default)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ZipCopyBufferSize);
        return ComputeStreamSha256(stream, cancellationToken);
    }

    private static async Task TryDeleteSidecarFilesWithRetryQuietlyAsync(string databasePath)
    {
        foreach (var suffix in SidecarSuffixes)
        {
            await TryDeleteFileWithRetryQuietlyAsync(databasePath + suffix);
        }
    }

    private static void VerifyTempSqliteBackupHeader(string tempBackupPath)
    {
        if (!File.Exists(tempBackupPath))
        {
            throw new IOException("تعذر العثور على ملف النسخة الاحتياطية المؤقت بعد انتهاء النسخ.");
        }

        var fileInfo = new FileInfo(tempBackupPath);
        if (fileInfo.Length < SqliteHeaderMagic.Length)
        {
            throw new IOException("ملف النسخة الاحتياطية المؤقت فارغ أو غير مكتمل.");
        }

        var headerBuffer = new byte[SqliteHeaderMagic.Length];
        using (var stream = new FileStream(tempBackupPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            var totalRead = 0;
            while (totalRead < headerBuffer.Length)
            {
                var bytesRead = stream.Read(headerBuffer, totalRead, headerBuffer.Length - totalRead);
                if (bytesRead == 0)
                {
                    break;
                }

                totalRead += bytesRead;
            }

            if (totalRead < SqliteHeaderMagic.Length || !headerBuffer.SequenceEqual(SqliteHeaderMagic))
            {
                throw new IOException("ملف النسخة الاحتياطية المؤقت لا يحتوي على ترويسة SQLite صالحة.");
            }
        }
    }

    private static async Task TryDeleteFileWithRetryQuietlyAsync(string filePath)
    {
        try
        {
            await DeleteFileWithRetryAsync(filePath, CancellationToken.None);
        }
        catch
        {
            TryDeleteFileQuietly(filePath);
        }
    }

    private static async Task DeleteSidecarFilesWithRetryAsync(string databasePath, CancellationToken cancellationToken = default)
    {
        await DeleteFileWithRetryAsync(databasePath + "-wal", cancellationToken);
        await DeleteFileWithRetryAsync(databasePath + "-shm", cancellationToken);
        await DeleteFileWithRetryAsync(databasePath + "-journal", cancellationToken);
    }

    private static async Task DeleteFileWithRetryAsync(string filePath, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; attempt <= MaxFileOperationRetries; attempt++)
        {
            if (!File.Exists(filePath))
            {
                return;
            }

            try
            {
                File.Delete(filePath);
                return;
            }
            catch (IOException) when (attempt < MaxFileOperationRetries)
            {
                await ReleasePendingSqliteHandlesAsync(attempt, cancellationToken);
            }
            catch (UnauthorizedAccessException) when (attempt < MaxFileOperationRetries)
            {
                await ReleasePendingSqliteHandlesAsync(attempt, cancellationToken);
            }
        }
    }

    private static async Task MoveFileWithRetryAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; attempt <= MaxFileOperationRetries; attempt++)
        {
            try
            {
                File.Move(sourcePath, destinationPath, overwrite: true);
                return;
            }
            catch (IOException) when (attempt < MaxFileOperationRetries)
            {
                await ReleasePendingSqliteHandlesAsync(attempt, cancellationToken);
            }
            catch (UnauthorizedAccessException) when (attempt < MaxFileOperationRetries)
            {
                await ReleasePendingSqliteHandlesAsync(attempt, cancellationToken);
            }
        }
    }

    private static bool IsProtectedSystemDirectory(
        string candidateDirectory,
        string targetDbPath,
        string backupDirectory,
        string dataRootPath)
    {
        if (string.IsNullOrWhiteSpace(candidateDirectory))
        {
            return true;
        }

        var targetDbDirectory = Path.GetDirectoryName(targetDbPath);
        return SettingsService.IsSameOrAncestorPath(candidateDirectory, dataRootPath)
               || (!string.IsNullOrWhiteSpace(targetDbDirectory) && SettingsService.IsSameOrAncestorPath(candidateDirectory, targetDbDirectory))
               || SettingsService.IsSameOrAncestorPath(candidateDirectory, backupDirectory)
               || SettingsService.IsSameOrAncestorPath(candidateDirectory, DatabasePathResolver.AppBaseDirectory);
    }

    private const int ErrorNotSameDeviceHResult = unchecked((int)0x80070011);

    private static async Task MoveDirectoryWithRetryAsync(string sourceDir, string destinationDir, CancellationToken cancellationToken = default)
    {
        var fullSource = Path.GetFullPath(sourceDir);
        var fullDestination = Path.GetFullPath(destinationDir);
        var sourceRoot = Path.GetPathRoot(fullSource);
        var destinationRoot = Path.GetPathRoot(fullDestination);

        if (!string.Equals(sourceRoot, destinationRoot, StringComparison.OrdinalIgnoreCase))
        {
            await MoveDirectoryAcrossVolumesSafeAsync(fullSource, fullDestination, cancellationToken);
            return;
        }

        for (var attempt = 1; attempt <= MaxFileOperationRetries; attempt++)
        {
            try
            {
                Directory.Move(fullSource, fullDestination);
                return;
            }
            catch (IOException ex) when (ex.HResult == ErrorNotSameDeviceHResult)
            {
                await MoveDirectoryAcrossVolumesSafeAsync(fullSource, fullDestination, cancellationToken);
                return;
            }
            catch (IOException) when (attempt < MaxFileOperationRetries)
            {
                await Task.Delay(attempt * FileRetryDelayStepMs, cancellationToken);
            }
            catch (UnauthorizedAccessException) when (attempt < MaxFileOperationRetries)
            {
                await Task.Delay(attempt * FileRetryDelayStepMs, cancellationToken);
            }
        }
    }

    internal static async Task MoveDirectoryAcrossVolumesSafeAsync(
        string sourceDir,
        string destinationDir,
        CancellationToken cancellationToken = default,
        Action<string>? beforeFileCopyHook = null)
    {
        var fullSource = Path.GetFullPath(sourceDir);
        var fullDestination = Path.GetFullPath(destinationDir);

        if (!Directory.Exists(fullSource))
        {
            throw new DirectoryNotFoundException($"المجلد المصدر غير موجود: {fullSource}");
        }

        if (Directory.Exists(fullDestination))
        {
            throw new IOException($"المجلد الوجهة موجود بالفعل: {fullDestination}");
        }

        var expectedFiles = new List<(string RelativePath, long Length)>();

        try
        {
            Directory.CreateDirectory(fullDestination);

            foreach (var subDir in Directory.EnumerateDirectories(fullSource, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relDir = Path.GetRelativePath(fullSource, subDir);
                Directory.CreateDirectory(Path.Combine(fullDestination, relDir));
            }

            foreach (var sourceFile in Directory.EnumerateFiles(fullSource, "*", SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relFile = Path.GetRelativePath(fullSource, sourceFile);
                beforeFileCopyHook?.Invoke(relFile);

                var destFile = Path.Combine(fullDestination, relFile);
                var destParent = Path.GetDirectoryName(destFile);
                if (!string.IsNullOrWhiteSpace(destParent))
                {
                    Directory.CreateDirectory(destParent);
                }

                await using (var srcStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, ZipCopyBufferSize, useAsync: true))
                await using (var dstStream = new FileStream(destFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, ZipCopyBufferSize, useAsync: true))
                {
                    await srcStream.CopyToAsync(dstStream, ZipCopyBufferSize, cancellationToken);
                    await dstStream.FlushAsync(cancellationToken);
                }

                expectedFiles.Add((relFile, new FileInfo(sourceFile).Length));
            }

            // Verify every copied file exists in destination with exact byte length BEFORE deleting source
            foreach (var (relPath, expectedLength) in expectedFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var destFile = Path.Combine(fullDestination, relPath);
                if (!File.Exists(destFile))
                {
                    throw new IOException($"فشل التحقق من نسخ الملف عبر الأقراص: الملف المفقود '{relPath}'.");
                }

                var actualLength = new FileInfo(destFile).Length;
                if (actualLength != expectedLength)
                {
                    throw new IOException(
                        $"فشل التحقق من حجم الملف المنسوخ '{relPath}' (المتوقع {expectedLength} بايت، الفعلي {actualLength} بايت).");
                }
            }
        }
        catch
        {
            TryDeleteDirectoryQuietly(fullDestination);
            throw;
        }

        // Verification succeeded — now safely remove source directory
        await DeleteDirectoryWithRetryAsync(fullSource, cancellationToken);
    }

    private static async Task DeleteDirectoryWithRetryAsync(string dirPath, CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; attempt <= MaxFileOperationRetries; attempt++)
        {
            if (!Directory.Exists(dirPath))
            {
                return;
            }

            try
            {
                Directory.Delete(dirPath, recursive: true);
                return;
            }
            catch (IOException) when (attempt < MaxFileOperationRetries)
            {
                await Task.Delay(attempt * FileRetryDelayStepMs, cancellationToken);
            }
            catch (UnauthorizedAccessException) when (attempt < MaxFileOperationRetries)
            {
                await Task.Delay(attempt * FileRetryDelayStepMs, cancellationToken);
            }
        }
    }

    internal async Task<bool> TryRollbackFromSafetyBackupAsync(string safetyBackupPath, string targetDbPath)
    {
        string? rollbackTempPath = null;
        try
        {
            if (string.IsNullOrWhiteSpace(safetyBackupPath) || !File.Exists(safetyBackupPath))
            {
                var missingMessage = $"ملف النسخة الاحتياطية الآمنة غير موجود لإجراء التراجع الذرّي: '{safetyBackupPath}'.";
                _loggingService?.LogError(missingMessage, new FileNotFoundException(missingMessage, safetyBackupPath));
                return false;
            }

            SqliteConnection.ClearAllPools();
            await DeleteSidecarFilesWithRetryAsync(targetDbPath, CancellationToken.None);

            var targetDirectory = Path.GetDirectoryName(targetDbPath);
            if (string.IsNullOrWhiteSpace(targetDirectory))
            {
                targetDirectory = DatabasePathResolver.DataRootPath;
            }

            Directory.CreateDirectory(targetDirectory);
            var targetFileName = Path.GetFileName(targetDbPath);
            rollbackTempPath = Path.Combine(
                targetDirectory,
                $".{targetFileName}.rollback.{Guid.NewGuid():N}.tmp");

            // Copy safety backup to a same-directory temp file and flush to disk before atomic replacement
            await using (var sourceStream = new FileStream(
                safetyBackupPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: ZipCopyBufferSize,
                useAsync: true))
            await using (var tempStream = new FileStream(
                rollbackTempPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: ZipCopyBufferSize,
                useAsync: true))
            {
                await sourceStream.CopyToAsync(tempStream, ZipCopyBufferSize, CancellationToken.None);
                await tempStream.FlushAsync(CancellationToken.None);
                tempStream.Flush(flushToDisk: true);
            }

            await MoveFileWithRetryAsync(rollbackTempPath, targetDbPath, CancellationToken.None);
            rollbackTempPath = null;

            await DeleteSidecarFilesWithRetryAsync(targetDbPath, CancellationToken.None);
            _loggingService?.LogInformation($"Atomically rolled back database from safety backup '{safetyBackupPath}'.");
            return true;
        }
        catch (Exception rollbackEx)
        {
            _loggingService?.LogError(
                $"Failed to atomically roll back database '{targetDbPath}' from safety backup '{safetyBackupPath}'.",
                rollbackEx);
            return false;
        }
        finally
        {
            if (!string.IsNullOrWhiteSpace(rollbackTempPath))
            {
                TryDeleteFileQuietly(rollbackTempPath);
            }
            SqliteConnection.ClearAllPools();
        }
    }

    private static async Task ReleasePendingSqliteHandlesAsync(int attempt, CancellationToken cancellationToken)
    {
        // Audited GC.Collect justification (Sprint 29A):
        // Executed ONLY inside the IOException/UnauthorizedAccessException retry path (never on the happy path)
        // when Windows still holds a native SQLite SafeHandle for .db/-wal/-shm after ClearAllPools().
        // Finalizing uncollected SQLite handles is required before Windows permits atomic file move/delete.
        SqliteConnection.ClearAllPools();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        SqliteConnection.ClearAllPools();
        await Task.Delay(attempt * FileRetryDelayStepMs, cancellationToken);
    }

    private static void TryDeleteSidecarFilesQuietly(string databasePath)
    {
        TryDeleteFileQuietly(databasePath + "-wal");
        TryDeleteFileQuietly(databasePath + "-shm");
        TryDeleteFileQuietly(databasePath + "-journal");
    }

    private async Task TryWriteBackupAuditAsync(
        string databasePath,
        string backupFilePath,
        string mode,
        int? attachmentCount = null,
        int? missingAttachmentsCount = null)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
            {
                return;
            }

            long sizeBytes = File.Exists(backupFilePath) ? new FileInfo(backupFilePath).Length : 0;
            var backupFileName = Path.GetFileName(backupFilePath);

            await using var context = CreateAuditContext(databasePath);
            var actor = await ResolveAuditActorAsync(context);
            if (actor == null)
            {
                return;
            }

            object newValuesPayload = attachmentCount.HasValue
                ? new
                {
                    BackupFileName = backupFileName,
                    FileSizeBytes = sizeBytes,
                    Mode = mode,
                    AttachmentCount = attachmentCount.Value,
                    MissingAttachmentsCount = missingAttachmentsCount ?? 0
                }
                : new
                {
                    BackupFileName = backupFileName,
                    FileSizeBytes = sizeBytes,
                    Mode = mode
                };

            context.AuditLogs.Add(new AuditLog
            {
                CaseId = null,
                ActionType = "نسخ احتياطي",
                ActionDescription = $"تم إنشاء نسخة احتياطية ({mode}): {backupFileName}",
                PerformedById = actor.Id,
                PerformedBy = null!,
                PerformedByName = actor.Name,
                Timestamp = _timeProvider.GetLocalNow().DateTime,
                OldValues = null,
                NewValues = JsonSerializer.Serialize(newValuesPayload, ReadableAuditJsonOptions)
            });

            await context.SaveChangesAsync();
            await context.Database.CloseConnectionAsync();
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Failed to write backup audit entry: {ex.Message}");
        }
    }

    private async Task TryWriteRestoreAuditIntoRestoredDbAsync(
        string restoredDbPath,
        string sourceBackupPath,
        string? safetyBackupPath,
        DatabaseMigrationResult migrationResult,
        bool isFullZipRestore,
        int restoredAttachmentsCount,
        int archivedUnmatchedFoldersCount,
        string? archivedUnmatchedFoldersDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(restoredDbPath) || !File.Exists(restoredDbPath))
            {
                return;
            }

            await using var context = CreateAuditContext(restoredDbPath);
            var actor = await ResolveAuditActorAsync(context, cancellationToken);
            if (actor == null)
            {
                _loggingService?.LogWarning("Skipped restore audit entry because no employee record exists in the restored database.");
                return;
            }

            var sourceFileName = Path.GetFileName(sourceBackupPath);
            var safetyFileName = !string.IsNullOrWhiteSpace(safetyBackupPath)
                ? Path.GetFileName(safetyBackupPath)
                : null;
            var archivedDirName = !string.IsNullOrWhiteSpace(archivedUnmatchedFoldersDirectory)
                ? Path.GetFileName(archivedUnmatchedFoldersDirectory)
                : null;

            var archivedSuffix = archivedUnmatchedFoldersCount > 0
                ? $" — تم أرشفة {archivedUnmatchedFoldersCount} مجلد مرفقات زائد"
                : string.Empty;

            context.AuditLogs.Add(new AuditLog
            {
                CaseId = null,
                ActionType = "استعادة نسخة احتياطية",
                ActionDescription = isFullZipRestore
                    ? $"تمت استعادة نسخة احتياطية كاملة (ZIP) من '{sourceFileName}' ({restoredAttachmentsCount} مرفق){archivedSuffix}"
                    : $"تمت استعادة قاعدة البيانات من النسخة الاحتياطية '{sourceFileName}'{archivedSuffix}",
                PerformedById = actor.Id,
                PerformedBy = null!,
                PerformedByName = actor.Name,
                Timestamp = _timeProvider.GetLocalNow().DateTime,
                OldValues = null,
                NewValues = JsonSerializer.Serialize(new
                {
                    RestoredFromFileName = sourceFileName,
                    SafetyBackupFileName = safetyFileName,
                    MigrationsApplied = migrationResult?.AppliedMigrations?.Count ?? 0,
                    IsFullZipRestore = isFullZipRestore,
                    RestoredAttachmentsCount = restoredAttachmentsCount,
                    ArchivedUnmatchedFoldersCount = archivedUnmatchedFoldersCount,
                    ArchivedUnmatchedFoldersDirectory = archivedDirName
                }, ReadableAuditJsonOptions)
            });

            await context.SaveChangesAsync(cancellationToken);
            await context.Database.CloseConnectionAsync();
        }
        catch (Exception ex)
        {
            // Non-fatal: a legacy restored DB schema edge case must never fail an already-completed valid restore
            _loggingService?.LogError("Failed to write post-restore audit entry into restored database.", ex);
        }
    }

}
