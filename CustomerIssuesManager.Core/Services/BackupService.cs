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

public class BackupService : IBackupService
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

        return "1.0.1";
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

    public async Task CreateBackupAsync()
    {
        _currentUserSession?.EnsureAdmin();
        try
        {
            var createdBackupPath = await CreateRegularBackupInternalAsync(CancellationToken.None);
            if (!string.IsNullOrWhiteSpace(createdBackupPath))
            {
                var (secAttempted, secSucceeded, _, secError) = await TryReplicateToSecondaryFolderAsync(createdBackupPath, CancellationToken.None);
                await TryWriteBackupAuditAsync(ResolveDatabasePath(), createdBackupPath, mode: "يدوي (.db)");

                var dbFingerprint = CaptureActiveDatabaseFingerprint();
                RecordVerifiedBackupOutcome(
                    dbFingerprint,
                    secondaryAttempted: secAttempted,
                    secondarySucceeded: secSucceeded,
                    secondaryError: secError);

                // Prune old backups ONLY after the new backup has been verified and committed
                CleanupOldBackupsInternal(_backupDirectory);
            }
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    public async Task CreateAutomaticBackupAsync()
    {
        // System startup/exit lifecycle backup; runs before login or on app exit and must not be blocked by RBAC.
        try
        {
            var createdBackupPath = await CreateRegularBackupInternalAsync(CancellationToken.None);
            if (!string.IsNullOrWhiteSpace(createdBackupPath))
            {
                var (secAttempted, secSucceeded, _, secError) = await TryReplicateToSecondaryFolderAsync(createdBackupPath, CancellationToken.None);
                var dbFingerprint = CaptureActiveDatabaseFingerprint();
                RecordVerifiedBackupOutcome(
                    dbFingerprint,
                    secondaryAttempted: secAttempted,
                    secondarySucceeded: secSucceeded,
                    secondaryError: secError);

                // Prune old backups ONLY after the new backup has been verified and committed
                CleanupOldBackupsInternal(_backupDirectory);
            }
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    public async Task<AutomaticBackupResult> CreateStartupBackupIfNeededAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dbPath = ResolveDatabasePath();
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            return AutomaticBackupResult.SkippedResult(null, "لا توجد قاعدة بيانات نشطة للنسخ الاحتياطي.");
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var recentCutoffUtc = nowUtc - StartupBackupSkipWindow;

        var recentCandidates = GetAvailableBackups()
            .Where(b => !b.IsSafetyBackup)
            .Where(b => GetEffectiveBackupTimestampUtc(b) >= recentCutoffUtc)
            .OrderByDescending(GetEffectiveBackupTimestampUtc)
            .ToList();

        foreach (var candidate in recentCandidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var validation = await ValidateBackupFileAsync(candidate.FullPath, cancellationToken);
            if (validation.IsValid)
            {
                // Guardrail: Do NOT overwrite LastVerifiedBackupDbFingerprint when skipping startup backup
                // so any edits made after that earlier backup are still detected on exit.
                _loggingService?.LogInformation(
                    $"Skipped automatic startup backup: verified valid backup '{candidate.FileName}' already exists within the last {StartupBackupSkipWindow.TotalHours:F0} hours.");
                return AutomaticBackupResult.SkippedResult(
                    candidate.FullPath,
                    $"توجد نسخة احتياطية سليمة حديثة ({candidate.FileName}) خلال آخر {StartupBackupSkipWindow.TotalHours:F0} ساعات.");
            }

            _loggingService?.LogWarning(
                $"Recent backup '{candidate.FileName}' failed integrity validation ({validation.ErrorMessage}); it will not satisfy the 6-hour startup skip window.");
        }

        try
        {
            var createdBackupPath = await CreateRegularBackupInternalAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(createdBackupPath))
            {
                return AutomaticBackupResult.SkippedResult(null, "لا توجد قاعدة بيانات نشطة للنسخ الاحتياطي.");
            }

            var (secAttempted, secSucceeded, secPath, secError) = await TryReplicateToSecondaryFolderAsync(createdBackupPath, cancellationToken);
            var dbFingerprint = CaptureActiveDatabaseFingerprint();
            RecordVerifiedBackupOutcome(
                dbFingerprint,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryError: secError);

            // Prune old backups ONLY after the new backup has been verified and committed
            CleanupOldBackupsInternal(_backupDirectory);

            return AutomaticBackupResult.CreatedResult(
                createdBackupPath,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryPath: secPath,
                secondaryError: secError);
        }
        catch (OperationCanceledException)
        {
            _loggingService?.LogWarning("Automatic startup backup was cancelled; temporary files cleaned up.");
            throw;
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    public bool HasDatabaseChangedSinceLastBackup()
    {
        var dbPath = ResolveDatabasePath();
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            return false;
        }

        var lastFingerprint = _settingsService?.GetLastVerifiedBackupDbFingerprint()
            ?? Volatile.Read(ref _lastVerifiedBackupDbFingerprint);

        if (string.IsNullOrWhiteSpace(lastFingerprint))
        {
            return true;
        }

        if (!GetAvailableBackups().Any(b => !b.IsSafetyBackup))
        {
            return true;
        }

        var currentFingerprint = ComputeDatabaseChangeFingerprint(dbPath);
        if (string.IsNullOrWhiteSpace(currentFingerprint))
        {
            return true;
        }

        return !string.Equals(currentFingerprint, lastFingerprint, StringComparison.Ordinal);
    }

    public async Task<AutomaticBackupResult> CreateExitBackupIfChangedAsync(
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!HasDatabaseChangedSinceLastBackup())
        {
            _loggingService?.LogInformation("Skipped automatic exit backup: no database changes detected since last verified backup.");
            return AutomaticBackupResult.SkippedResult(null, "لم تحدث تغييرات على البيانات منذ آخر نسخة احتياطية سليمة.");
        }

        try
        {
            progress?.Report("جاري إنشاء نسخة احتياطية لقاعدة البيانات والتحقق من سلامتها...");
            var createdBackupPath = await CreateRegularBackupInternalAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(createdBackupPath))
            {
                return AutomaticBackupResult.SkippedResult(null, "لا توجد قاعدة بيانات نشطة للنسخ الاحتياطي.");
            }

            if (!string.IsNullOrWhiteSpace(_settingsService?.GetSecondaryBackupFolder()))
            {
                progress?.Report("جاري نسخ النسخة الاحتياطية إلى المسار الخارجي...");
            }

            var (secAttempted, secSucceeded, secPath, secError) = await TryReplicateToSecondaryFolderAsync(createdBackupPath, cancellationToken);
            var dbFingerprint = CaptureActiveDatabaseFingerprint();
            RecordVerifiedBackupOutcome(
                dbFingerprint,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryError: secError);

            progress?.Report("جاري تطبيق سياسة الاحتفاظ بالنسخ الاحتياطية...");
            CleanupOldBackupsInternal(_backupDirectory);

            _loggingService?.LogInformation($"Automatic exit backup completed and verified at '{createdBackupPath}'.");
            return AutomaticBackupResult.CreatedResult(
                createdBackupPath,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryPath: secPath,
                secondaryError: secError);
        }
        catch (OperationCanceledException)
        {
            _loggingService?.LogWarning("Automatic exit backup was cancelled; temporary files cleaned up.");
            throw;
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    public Task<FullBackupEstimate> EstimateFullBackupAsync(CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dbPath = ResolveDatabasePath();
            long dbSizeBytes = 0;
            if (File.Exists(dbPath))
            {
                dbSizeBytes = new FileInfo(dbPath).Length;
                var walPath = dbPath + "-wal";
                if (File.Exists(walPath))
                {
                    try
                    {
                        dbSizeBytes += new FileInfo(walPath).Length;
                    }
                    catch
                    {
                        // Ignore transient WAL inspection error
                    }
                }
            }

            var attachmentsRoot = ResolveManagedAttachmentsDirectory();
            var (eligibleFiles, excludedCount) = EnumerateEligibleAttachmentFiles(
                attachmentsRoot,
                targetZipPath: null,
                tempZipPath: null,
                cancellationToken);

            long attachmentsTotalBytes = 0;
            foreach (var item in eligibleFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                attachmentsTotalBytes += item.SizeBytes;
            }

            return new FullBackupEstimate
            {
                DatabasePath = dbPath,
                DatabaseSizeBytes = dbSizeBytes,
                AttachmentsDirectory = attachmentsRoot,
                AttachmentFileCount = eligibleFiles.Count,
                AttachmentsTotalSizeBytes = attachmentsTotalBytes,
                ExcludedFilesCount = excludedCount
            };
        }, cancellationToken);
    }

    public Task<FullBackupResult> CreateFullBackupAsync(
        string? destinationZipPath = null,
        CancellationToken cancellationToken = default)
    {
        return CreateFullBackupAsync(destinationZipPath, progress: null, cancellationToken);
    }

    public async Task<FullBackupResult> CreateFullBackupAsync(
        string? destinationZipPath,
        IProgress<FullBackupProgressInfo>? progress,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        try
        {
            var result = await Task.Run(
                () => CreateFullZipBackupInternalAsync(destinationZipPath, isSafetyBackup: false, progress, cancellationToken),
                cancellationToken);

            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "جاري نسخ النسخة الكاملة إلى المسار الخارجي (إن وُجد)...",
                ProcessedFiles = result.AttachmentCount + 1,
                TotalFiles = result.AttachmentCount + 1,
                ProcessedBytes = result.SizeBytes,
                TotalBytes = Math.Max(1, result.SizeBytes),
                Percentage = 96,
                IsIndeterminate = false
            });

            var (secAttempted, secSucceeded, secPath, secError) = await TryReplicateToSecondaryFolderAsync(result.ZipFilePath, cancellationToken);

            await TryWriteBackupAuditAsync(
                ResolveDatabasePath(),
                result.ZipFilePath,
                mode: "نسخة كاملة تشمل المرفقات (ZIP)",
                attachmentCount: result.AttachmentCount,
                missingAttachmentsCount: result.MissingAttachmentFiles.Count);

            var dbFingerprint = CaptureActiveDatabaseFingerprint();
            RecordVerifiedBackupOutcome(
                dbFingerprint,
                secondaryAttempted: secAttempted,
                secondarySucceeded: secSucceeded,
                secondaryError: secError);

            // Prune old backups ONLY after the new backup has been verified and committed
            CleanupOldBackupsInternal(_backupDirectory);

            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "اكتمل إنشاء النسخة الكاملة والتحقق من سلامتها بنجاح.",
                ProcessedFiles = result.AttachmentCount + 1,
                TotalFiles = result.AttachmentCount + 1,
                ProcessedBytes = result.SizeBytes,
                TotalBytes = Math.Max(1, result.SizeBytes),
                Percentage = 100,
                IsIndeterminate = false
            });

            return new FullBackupResult
            {
                ZipFilePath = result.ZipFilePath,
                SizeBytes = result.SizeBytes,
                AttachmentCount = result.AttachmentCount,
                MissingAttachmentFiles = result.MissingAttachmentFiles,
                SecondaryCopyAttempted = secAttempted,
                SecondaryCopySucceeded = secSucceeded,
                SecondaryCopyPath = secPath,
                SecondaryCopyError = secError
            };
        }
        catch (OperationCanceledException)
        {
            _loggingService?.LogInformation("Full ZIP backup cancelled by user; temporary files cleaned up and existing backups preserved.");
            throw;
        }
        catch (Exception ex)
        {
            _settingsService?.RecordBackupOutcome(primarySucceeded: false, primaryError: ex.Message);
            throw;
        }
    }

    private Task<string?> CreateRegularBackupInternalAsync(CancellationToken cancellationToken)
    {
        return Task.Run<string?>(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dbPath = ResolveDatabasePath();
            if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
            {
                return null; // No database to backup
            }

            Directory.CreateDirectory(_backupDirectory);

            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var backupPath = Path.Combine(_backupDirectory, $"backup_{timestamp}.db");
            var counter = 1;
            while (File.Exists(backupPath))
            {
                backupPath = Path.Combine(_backupDirectory, $"backup_{timestamp}_{counter}.db");
                counter++;
            }

            // Always run full PRAGMA integrity_check on the .tmp file before atomic rename
            await CreateSqliteBackupFileAsync(dbPath, backupPath, SqliteOpenMode.ReadWrite, cancellationToken);
            return backupPath;
        }, cancellationToken);
    }

    private void RecordVerifiedBackupOutcome(
        string? dbFingerprint,
        bool secondaryAttempted,
        bool secondarySucceeded,
        string? secondaryError)
    {
        if (!string.IsNullOrWhiteSpace(dbFingerprint))
        {
            Volatile.Write(ref _lastVerifiedBackupDbFingerprint, dbFingerprint);
        }

        _settingsService?.RecordBackupOutcome(
            primarySucceeded: true,
            secondaryAttempted: secondaryAttempted,
            secondarySucceeded: secondarySucceeded,
            secondaryError: secondaryError,
            verifiedDatabaseFingerprint: dbFingerprint);
    }

    private string? CaptureActiveDatabaseFingerprint()
    {
        SqliteConnection.ClearAllPools();
        return ComputeDatabaseChangeFingerprint(ResolveDatabasePath());
    }

    internal static string? ComputeDatabaseChangeFingerprint(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath) || !File.Exists(databasePath))
        {
            return null;
        }

        try
        {
            var dbInfo = new FileInfo(databasePath);
            if (dbInfo.Length <= 0)
            {
                return null;
            }

            using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[ZipCopyBufferSize];

            // 1. Stream-hash the entire SQLite .db file so writes in both rollback-journal and
            //    post-checkpoint WAL mode (where header change_counter may stay unchanged) are always detected.
            hasher.AppendData(BitConverter.GetBytes(dbInfo.Length));
            using (var dbStream = new FileStream(databasePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ZipCopyBufferSize))
            {
                int bytesRead;
                while ((bytesRead = dbStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    hasher.AppendData(buffer, 0, bytesRead);
                }
            }

            // 2. Include WAL frames when present (> 32-byte WAL header means at least one committed frame exists).
            //    Treat missing or empty (<= 32 bytes) -wal files identically so read-only pooled connections never cause false positives.
            var walPath = databasePath + "-wal";
            long effectiveWalLength = 0;
            if (File.Exists(walPath))
            {
                var walInfo = new FileInfo(walPath);
                if (walInfo.Length > 32)
                {
                    effectiveWalLength = walInfo.Length;
                }
            }

            hasher.AppendData(BitConverter.GetBytes(effectiveWalLength));
            if (effectiveWalLength > 0)
            {
                using var walStream = new FileStream(walPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ZipCopyBufferSize);
                int bytesRead;
                while ((bytesRead = walStream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    hasher.AppendData(buffer, 0, bytesRead);
                }
            }

            return "v2:" + Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    private static DateTime GetEffectiveBackupTimestampUtc(BackupFileInfo backup)
    {
        return backup.LastWriteTimeUtc > backup.CreatedAtUtc
            ? backup.LastWriteTimeUtc
            : backup.CreatedAtUtc;
    }

    private sealed record EligibleAttachmentFile(string FullPath, string RelativePath, long SizeBytes);

    private static bool IsExcludedSensitiveOrSystemFile(string fileName, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(fileName) || string.IsNullOrWhiteSpace(relativePath))
        {
            return true;
        }

        if (relativePath.StartsWith("..", StringComparison.Ordinal))
        {
            return true;
        }

        var firstSegment = relativePath.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(firstSegment) &&
            firstSegment.StartsWith(ArchivedRestoreFolderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IsTempBackupArtifact(fileName))
        {
            return true;
        }

        if (ExcludedSensitiveFileNames.Contains(fileName))
        {
            return true;
        }

        if (fileName.StartsWith("settings.json.", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith("appsettings.", StringComparison.OrdinalIgnoreCase) ||
            fileName.StartsWith(".env.", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var ext = Path.GetExtension(fileName);
        if (!string.IsNullOrEmpty(ext) && ExcludedSensitiveExtensions.Contains(ext))
        {
            return true;
        }

        foreach (var suffix in SidecarSuffixes)
        {
            if (fileName.EndsWith(".db" + suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static (List<EligibleAttachmentFile> Files, int ExcludedCount) EnumerateEligibleAttachmentFiles(
        string attachmentsRoot,
        string? targetZipPath,
        string? tempZipPath,
        CancellationToken cancellationToken)
    {
        var files = new List<EligibleAttachmentFile>();
        int excludedCount = 0;

        if (string.IsNullOrWhiteSpace(attachmentsRoot) || !Directory.Exists(attachmentsRoot))
        {
            return (files, excludedCount);
        }

        var normalizedRoot = Path.GetFullPath(attachmentsRoot)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        foreach (var filePath in Directory.EnumerateFiles(normalizedRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullFilePath = Path.GetFullPath(filePath);
            if ((!string.IsNullOrWhiteSpace(targetZipPath) &&
                 string.Equals(fullFilePath, targetZipPath, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(tempZipPath) &&
                 string.Equals(fullFilePath, tempZipPath, StringComparison.OrdinalIgnoreCase)))
            {
                excludedCount++;
                continue;
            }

            var fileName = Path.GetFileName(fullFilePath);
            var relativePath = Path.GetRelativePath(normalizedRoot, fullFilePath).Replace('\\', '/');
            if (IsExcludedSensitiveOrSystemFile(fileName, relativePath))
            {
                excludedCount++;
                continue;
            }

            long sizeBytes = 0;
            try
            {
                sizeBytes = new FileInfo(fullFilePath).Length;
            }
            catch
            {
                // Keep 0 if size cannot be read momentarily
            }

            files.Add(new EligibleAttachmentFile(fullFilePath, relativePath, sizeBytes));
        }

        return (files, excludedCount);
    }

    private async Task<FullBackupResult> CreateFullZipBackupInternalAsync(
        string? explicitDestinationZipPath,
        bool isSafetyBackup,
        IProgress<FullBackupProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var dbPath = ResolveDatabasePath();
        if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
        {
            throw new FileNotFoundException("ملف قاعدة البيانات النشط غير موجود أو فارغ لإنشاء نسخة احتياطية كاملة.", dbPath);
        }

        string targetZipPath;
        if (!string.IsNullOrWhiteSpace(explicitDestinationZipPath))
        {
            targetZipPath = Path.GetFullPath(explicitDestinationZipPath.Trim());
            var parentDir = Path.GetDirectoryName(targetZipPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }
        }
        else
        {
            Directory.CreateDirectory(_backupDirectory);
            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var prefix = isSafetyBackup ? $"pre_restore_{timestamp}_{Guid.NewGuid():N}"[..39] : $"full_backup_{timestamp}";
            targetZipPath = Path.Combine(_backupDirectory, $"{prefix}.zip");
            var counter = 1;
            while (File.Exists(targetZipPath))
            {
                targetZipPath = Path.Combine(_backupDirectory, $"{prefix}_{counter}.zip");
                counter++;
            }
        }

        var stagingDir = Path.Combine(
            Path.GetDirectoryName(targetZipPath) ?? _backupDirectory,
            $".full_backup_stage_{Guid.NewGuid():N}");
        var tempZipPath = $"{targetZipPath}.{Guid.NewGuid():N}.tmp";

        try
        {
            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "جاري تجهيز نسخة قاعدة البيانات والتحقق من سلامتها...",
                ProcessedFiles = 0,
                TotalFiles = 1,
                Percentage = 5,
                IsIndeterminate = false
            });

            Directory.CreateDirectory(stagingDir);
            var dbFileName = Path.GetFileName(dbPath);
            if (string.IsNullOrWhiteSpace(dbFileName))
            {
                dbFileName = DatabasePathResolver.DefaultDatabaseFileName;
            }

            var stagedDbPath = Path.Combine(stagingDir, dbFileName);
            await CreateSqliteBackupFileAsync(dbPath, stagedDbPath, SqliteOpenMode.ReadWrite, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();

            var stagedDbSize = new FileInfo(stagedDbPath).Length;
            var dbSha256 = ComputeFileSha256(stagedDbPath, cancellationToken);
            var attachmentsRoot = ResolveManagedAttachmentsDirectory();
            var manifestAttachments = new List<BackupManifestAttachmentEntry>();
            var missingAttachments = InspectMissingAttachmentsFromDatabase(stagedDbPath, attachmentsRoot, cancellationToken);

            var (eligibleAttachments, _) = EnumerateEligibleAttachmentFiles(
                attachmentsRoot,
                targetZipPath,
                tempZipPath,
                cancellationToken);

            var totalFilesToPack = eligibleAttachments.Count + 1;
            var totalBytesToPack = stagedDbSize + eligibleAttachments.Sum(f => f.SizeBytes);
            long processedBytes = 0;
            int processedFiles = 0;

            var dbEntryName = ZipDatabaseEntryPrefix + dbFileName;

            using (var zipStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                progress?.Report(new FullBackupProgressInfo
                {
                    StageMessage = "جاري ضغط ملف قاعدة البيانات...",
                    ProcessedFiles = 0,
                    TotalFiles = totalFilesToPack,
                    ProcessedBytes = 0,
                    TotalBytes = Math.Max(1, totalBytesToPack),
                    Percentage = 15,
                    IsIndeterminate = false
                });

                // 1. Add consistent verified SQLite snapshot
                AddFileToZipArchiveAndComputeSha256(archive, stagedDbPath, dbEntryName, cancellationToken);
                processedFiles++;
                processedBytes += stagedDbSize;

                // 2. Add managed Attachments directory preserving relative folder structure (excluding secrets & temp artifacts)
                foreach (var item in eligibleAttachments)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var entryName = ZipAttachmentsEntryPrefix + item.RelativePath;
                    var (fileLength, fileSha256) = AddFileToZipArchiveAndComputeSha256(
                        archive,
                        item.FullPath,
                        entryName,
                        cancellationToken);

                    manifestAttachments.Add(new BackupManifestAttachmentEntry
                    {
                        RelativePath = item.RelativePath,
                        EntryName = entryName,
                        SizeBytes = fileLength,
                        Sha256 = fileSha256
                    });

                    processedFiles++;
                    processedBytes += fileLength;

                    var packRatio = totalBytesToPack > 0
                        ? Math.Min(1.0, (double)processedBytes / totalBytesToPack)
                        : (double)processedFiles / Math.Max(1, totalFilesToPack);
                    var pct = 15.0 + (packRatio * 65.0);

                    progress?.Report(new FullBackupProgressInfo
                    {
                        StageMessage = $"جاري ضغط المرفقات ({processedFiles - 1} من {eligibleAttachments.Count})...",
                        ProcessedFiles = processedFiles,
                        TotalFiles = totalFilesToPack,
                        ProcessedBytes = processedBytes,
                        TotalBytes = Math.Max(1, totalBytesToPack),
                        Percentage = Math.Min(80, pct),
                        IsIndeterminate = false
                    });
                }

                // 3. Write manifest.json with checksums & metadata
                var manifest = new BackupManifest
                {
                    FormatVersion = CurrentManifestFormatVersion,
                    CreatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime,
                    AppVersion = GetCurrentAppVersion(),
                    DatabaseFileName = dbFileName,
                    DatabaseEntryName = dbEntryName,
                    DatabaseSha256 = dbSha256,
                    AttachmentCount = manifestAttachments.Count,
                    Attachments = manifestAttachments,
                    MissingAttachments = missingAttachments
                };

                var manifestEntry = archive.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                using (var manifestStream = manifestEntry.Open())
                using (var writer = new StreamWriter(manifestStream, new UTF8Encoding(false)))
                {
                    writer.Write(JsonSerializer.Serialize(manifest, ManifestJsonOptions));
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 4. Verify the closed .tmp ZIP archive (Zip-Slip + Manifest + SHA-256 of DB & every attachment) BEFORE atomic rename
            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "جاري التحقق من سلامة الأرشيف وبصمات SHA-256 قبل الحفظ النهائي...",
                ProcessedFiles = totalFilesToPack,
                TotalFiles = totalFilesToPack,
                ProcessedBytes = processedBytes,
                TotalBytes = Math.Max(1, totalBytesToPack),
                Percentage = 85,
                IsIndeterminate = false
            });

            VerifyGeneratedFullZipTempFile(tempZipPath, stagingDir, cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            // 5. Atomic move into final ZIP destination only after verification passes
            progress?.Report(new FullBackupProgressInfo
            {
                StageMessage = "جاري حفظ ملف النسخة الكاملة نهائياً...",
                ProcessedFiles = totalFilesToPack,
                TotalFiles = totalFilesToPack,
                ProcessedBytes = processedBytes,
                TotalBytes = Math.Max(1, totalBytesToPack),
                Percentage = 92,
                IsIndeterminate = false
            });

            await MoveFileWithRetryAsync(tempZipPath, targetZipPath, cancellationToken);

            return new FullBackupResult
            {
                ZipFilePath = targetZipPath,
                SizeBytes = new FileInfo(targetZipPath).Length,
                AttachmentCount = manifestAttachments.Count,
                MissingAttachmentFiles = missingAttachments
            };
        }
        finally
        {
            await TryDeleteFileWithRetryQuietlyAsync(tempZipPath);
            TryDeleteDirectoryQuietly(stagingDir);
        }
    }

    private static void VerifyGeneratedFullZipTempFile(
        string tempZipPath,
        string validationRootDirectory,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(tempZipPath) || new FileInfo(tempZipPath).Length < 22)
        {
            throw new IOException("تعذر التحقق من سلامة ملف النسخة الاحتياطية المضغوط (ZIP).");
        }

        using var zipStream = new FileStream(tempZipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false);

        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryValidateZipEntryPath(entry.FullName, validationRootDirectory, out _, out var pathError))
            {
                throw new InvalidOperationException(pathError);
            }
        }

        var manifestEntry = archive.GetEntry(ManifestEntryName)
            ?? throw new IOException("تعذر العثور على ملف الفهرس (manifest.json) أثناء التحقق من النسخة الكاملة.");

        BackupManifest? manifest;
        using (var ms = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(ms, ManifestJsonOptions);
        }

        if (manifest == null ||
            manifest.FormatVersion < 1 ||
            string.IsNullOrWhiteSpace(manifest.DatabaseEntryName) ||
            string.IsNullOrWhiteSpace(manifest.DatabaseSha256))
        {
            throw new IOException("ملف الفهرس (manifest.json) غير مكتمل داخل ملف النسخة الكاملة المؤقت.");
        }

        var dbEntry = archive.GetEntry(manifest.DatabaseEntryName)
            ?? throw new IOException("ملف قاعدة البيانات مفقود داخل الأرشيف المؤقت.");

        var actualDbSha256 = ComputeStreamSha256(dbEntry.Open(), cancellationToken);
        if (!string.Equals(actualDbSha256, manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("فشل التحقق من بصمة SHA-256 لملف قاعدة البيانات داخل الأرشيف المؤقت.");
        }

        foreach (var att in manifest.Attachments ?? Enumerable.Empty<BackupManifestAttachmentEntry>())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var zipAttEntry = archive.GetEntry(att.EntryName)
                ?? throw new IOException($"المرفق '{att.RelativePath}' مفقود داخل الأرشيف المؤقت.");

            var actualAttSha256 = ComputeStreamSha256(zipAttEntry.Open(), cancellationToken);
            if (!string.Equals(actualAttSha256, att.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException($"فشل التحقق من بصمة SHA-256 للمرفق '{att.RelativePath}' داخل الأرشيف المؤقت.");
            }
        }
    }

    private static string ComputeStreamSha256(Stream stream, CancellationToken cancellationToken)
    {
        using (stream)
        using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buffer = new byte[ZipCopyBufferSize];
            int bytesRead;
            while ((bytesRead = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                hasher.AppendData(buffer, 0, bytesRead);
            }

            return Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
    }

    private List<string> InspectMissingAttachmentsFromDatabase(
        string sqliteDbPath,
        string attachmentsRoot,
        CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = sqliteDbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        try
        {
            using var conn = new SqliteConnection(cs);
            conn.Open();

            using (var checkCmd = conn.CreateCommand())
            {
                checkCmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 'Attachments' LIMIT 1;";
                if (checkCmd.ExecuteScalar() == null)
                {
                    return missing;
                }
            }

            using var cmd = conn.CreateCommand();
            cmd.CommandText = """SELECT "CaseId", "FileName", "FilePath" FROM "Attachments";""";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var caseId = reader.IsDBNull(0) ? 0 : reader.GetInt32(0);
                var fileName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                var storedPath = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);

                var resolvedPath = ResolveStoredAttachmentPathForInspection(storedPath, attachmentsRoot);
                if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
                {
                    var label = !string.IsNullOrWhiteSpace(fileName) ? fileName : storedPath;
                    missing.Add($"قضية #{caseId}: {label}");
                }
            }
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Unable to inspect missing attachments during full backup: {ex.Message}");
        }

        return missing;
    }

    private string ResolveStoredAttachmentPathForInspection(string? storedPath, string attachmentsRoot)
    {
        if (_fileManagerService != null)
        {
            return _fileManagerService.ResolveAttachmentPath(storedPath);
        }

        return FileManagerService.ResolveAttachmentPathStatic(storedPath, attachmentsRoot, attachmentsRoot);
    }

    public Task<string> CreatePreMigrationBackupAsync(string databasePath, string? backupDirectory = null)
    {
        return Task.Run(async () =>
        {
            var resolvedDbPath = DatabasePathResolver.ResolveDatabasePath(databasePath);
            if (!File.Exists(resolvedDbPath))
            {
                throw new FileNotFoundException("ملف قاعدة البيانات غير موجود لإنشاء نسخة احتياطية قبل التحديث.", resolvedDbPath);
            }

            var targetDirectory = string.IsNullOrWhiteSpace(backupDirectory)
                ? _backupDirectory
                : backupDirectory;

            Directory.CreateDirectory(targetDirectory);

            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var uniqueSuffix = Guid.NewGuid().ToString("N")[..UniqueSuffixLength];
            var backupFileName = $"pre_migration_{timestamp}_{uniqueSuffix}.db";
            var backupPath = Path.Combine(targetDirectory, backupFileName);

            await CreateSqliteBackupFileAsync(resolvedDbPath, backupPath, SqliteOpenMode.ReadWrite, CancellationToken.None);

            if (!File.Exists(backupPath) || new FileInfo(backupPath).Length == 0)
            {
                throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية المنشأة قبل تحديث قاعدة البيانات.");
            }

            return backupPath;
        });
    }

    public Task<string> CreatePreMaintenanceBackupAsync(
        string? databasePath = null,
        string? backupDirectory = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var resolvedDbPath = string.IsNullOrWhiteSpace(databasePath)
                ? ResolveDatabasePath()
                : DatabasePathResolver.ResolveDatabasePath(databasePath);

            if (!File.Exists(resolvedDbPath) || new FileInfo(resolvedDbPath).Length == 0)
            {
                throw new FileNotFoundException("ملف قاعدة البيانات غير موجود لإنشاء نسخة احتياطية قبل الصيانة.", resolvedDbPath);
            }

            var targetDirectory = string.IsNullOrWhiteSpace(backupDirectory)
                ? _backupDirectory
                : backupDirectory;

            Directory.CreateDirectory(targetDirectory);

            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var uniqueSuffix = Guid.NewGuid().ToString("N")[..UniqueSuffixLength];
            var backupFileName = $"pre_maintenance_{timestamp}_{uniqueSuffix}.db";
            var backupPath = Path.Combine(targetDirectory, backupFileName);

            await CreateSqliteBackupFileAsync(resolvedDbPath, backupPath, SqliteOpenMode.ReadWrite, cancellationToken);

            if (!File.Exists(backupPath) || new FileInfo(backupPath).Length < MinimumSqliteFileSizeBytes)
            {
                throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية المنشأة قبل الصيانة.");
            }

            return backupPath;
        }, cancellationToken);
    }

    public Task<string> CreatePreImportBackupAsync(
        string? databasePath = null,
        string? backupDirectory = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        return Task.Run(async () =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var resolvedDbPath = string.IsNullOrWhiteSpace(databasePath)
                ? ResolveDatabasePath()
                : DatabasePathResolver.ResolveDatabasePath(databasePath);

            if (!File.Exists(resolvedDbPath) || new FileInfo(resolvedDbPath).Length == 0)
            {
                throw new FileNotFoundException("ملف قاعدة البيانات غير موجود لإنشاء النسخة الاحتياطية الإلزامية قبل الاستيراد.", resolvedDbPath);
            }

            var targetDirectory = string.IsNullOrWhiteSpace(backupDirectory)
                ? _backupDirectory
                : backupDirectory;

            Directory.CreateDirectory(targetDirectory);

            var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var uniqueSuffix = Guid.NewGuid().ToString("N")[..UniqueSuffixLength];
            var backupFileName = $"pre_import_{timestamp}_{uniqueSuffix}.db";
            var backupPath = Path.Combine(targetDirectory, backupFileName);

            await CreateSqliteBackupFileAsync(resolvedDbPath, backupPath, SqliteOpenMode.ReadWrite, cancellationToken);

            if (!File.Exists(backupPath) || new FileInfo(backupPath).Length < MinimumSqliteFileSizeBytes)
            {
                throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية المنشأة قبل الاستيراد.");
            }

            return backupPath;
        }, cancellationToken);
    }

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

    public Task<BackupValidationResult> ValidateBackupFileAsync(
        string backupFilePath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ValidateBackupFileInternal(backupFilePath, cancellationToken), cancellationToken);
    }

    public Task<BackupRestorePreview> InspectRestoreImpactAsync(
        string backupFilePath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => InspectRestoreImpactInternal(backupFilePath, cancellationToken), cancellationToken);
    }

    public async Task<BackupRestoreResult> RestoreBackupAsync(
        string backupFilePath,
        Func<Task>? releaseConnectionsAsync = null,
        Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();

        var validation = await ValidateBackupFileAsync(backupFilePath, cancellationToken);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException(
                validation.ErrorMessage ?? "ملف النسخة الاحتياطية المختار غير صالح ولا يمكن استعادته.");
        }

        var fullBackupPath = Path.GetFullPath(backupFilePath.Trim());
        if (validation.IsFullZipBackup)
        {
            return await RestoreFullZipBackupAsync(
                fullBackupPath,
                releaseConnectionsAsync,
                runPostRestoreMigrationsAsync,
                cancellationToken);
        }

        return await RestoreLegacyDbBackupAsync(
            fullBackupPath,
            releaseConnectionsAsync,
            runPostRestoreMigrationsAsync,
            cancellationToken);
    }

    private async Task<BackupRestoreResult> RestoreLegacyDbBackupAsync(
        string fullBackupPath,
        Func<Task>? releaseConnectionsAsync,
        Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync,
        CancellationToken cancellationToken)
    {
        var targetDbPath = ResolveDatabasePath();
        DatabasePathResolver.EnsureDatabaseDirectoryExists(targetDbPath);

        string? safetyBackupPath = null;
        if (File.Exists(targetDbPath) && new FileInfo(targetDbPath).Length > 0)
        {
            try
            {
                safetyBackupPath = await Task.Run(() => CreatePreRestoreSafetyBackupAsync(targetDbPath), cancellationToken);
                _loggingService?.LogInformation($"Pre-restore safety backup created at: {safetyBackupPath}");
            }
            catch (Exception ex)
            {
                _loggingService?.LogError("Automatic pre-restore safety backup failed; aborting restore.", ex);
                throw new InvalidOperationException(
                    $"فشل إنشاء نسخة احتياطية أمان لقاعدة البيانات الحالية قبل الاستعادة. تم إلغاء العملية لحماية بياناتك.\nالتفاصيل: {ex.Message}",
                    ex);
            }
        }

        var targetDirectory = Path.GetDirectoryName(targetDbPath) ?? DatabasePathResolver.DataRootPath;
        var stagedDbPath = Path.Combine(targetDirectory, $".restore_staging_{Guid.NewGuid():N}.db");
        var targetReplaced = false;

        try
        {
            // Stage a clean standalone SQLite copy from the selected backup (strictly ReadOnly) before touching live connections
            await Task.Run(async () =>
            {
                await CreateSqliteBackupFileAsync(fullBackupPath, stagedDbPath, SqliteOpenMode.ReadOnly, cancellationToken);
                if (!File.Exists(stagedDbPath) || new FileInfo(stagedDbPath).Length < MinimumSqliteFileSizeBytes)
                {
                    throw new IOException("تعذر تجهيز ملف النسخة الاحتياطية للاستعادة.");
                }
            }, cancellationToken);

            // Release all active EF/SQLite handles before replacing the database file on Windows
            if (releaseConnectionsAsync != null)
            {
                await releaseConnectionsAsync();
            }

            SqliteConnection.ClearAllPools();

            await Task.Run(async () =>
            {
                await DeleteSidecarFilesWithRetryAsync(targetDbPath, cancellationToken);
                await MoveFileWithRetryAsync(stagedDbPath, targetDbPath, cancellationToken);
                targetReplaced = true;
                await DeleteSidecarFilesWithRetryAsync(targetDbPath, cancellationToken);
            }, cancellationToken);

            DatabaseMigrationResult migrationResult;
            if (runPostRestoreMigrationsAsync != null)
            {
                migrationResult = await runPostRestoreMigrationsAsync();
            }
            else
            {
                migrationResult = await RunStandalonePostRestoreMigrationsAsync(targetDbPath, cancellationToken);
            }

            SqliteConnection.ClearAllPools();

            // Archive any unmatched Case_{id} folders inside managed Attachments directory (never silently delete)
            var targetAttachmentsDir = ResolveManagedAttachmentsDirectory();
            var restoredCaseIds = ReadAllCaseIdsFromDatabase(targetDbPath, cancellationToken);
            var (archivedCount, archivedDir, archivedNames) = await ArchiveUnmatchedCaseFoldersAsync(
                new[] { targetAttachmentsDir },
                restoredCaseIds,
                targetAttachmentsDir,
                cancellationToken);

            await TryWriteRestoreAuditIntoRestoredDbAsync(
                targetDbPath,
                fullBackupPath,
                safetyBackupPath,
                migrationResult,
                isFullZipRestore: false,
                restoredAttachmentsCount: 0,
                archivedUnmatchedFoldersCount: archivedCount,
                archivedUnmatchedFoldersDirectory: archivedDir,
                cancellationToken);
            SqliteConnection.ClearAllPools();
            _loggingService?.LogInformation($"Database restored successfully from '{fullBackupPath}' to '{targetDbPath}' (archivedUnmatchedFolders={archivedCount}).");

            return new BackupRestoreResult
            {
                RestoredFromPath = fullBackupPath,
                TargetDatabasePath = targetDbPath,
                SafetyBackupPath = safetyBackupPath,
                MigrationResult = migrationResult,
                IsFullZipRestore = false,
                RestoredAttachmentsCount = 0,
                ArchivedUnmatchedFoldersCount = archivedCount,
                ArchivedUnmatchedFoldersDirectory = archivedDir,
                ArchivedUnmatchedFolderNames = archivedNames
            };
        }
        catch (Exception ex)
        {
            _loggingService?.LogError($"Database restore failed from '{fullBackupPath}'.", ex);

            var rollbackFailedNote = string.Empty;
            if (targetReplaced && !string.IsNullOrWhiteSpace(safetyBackupPath) && File.Exists(safetyBackupPath))
            {
                var rolledBack = await TryRollbackFromSafetyBackupAsync(safetyBackupPath, targetDbPath);
                if (!rolledBack)
                {
                    rollbackFailedNote = "\nتنبيه: تعذر التراجع التلقائي عن قاعدة البيانات. يرجى استعادة ملف نسخة الأمان يدوياً أو إعادة المحاولة بعد إغلاق البرامج المفتوحة.";
                }
            }

            if (ex is InvalidOperationException && string.IsNullOrEmpty(rollbackFailedNote))
            {
                throw;
            }

            var safetyHint = !string.IsNullOrWhiteSpace(safetyBackupPath)
                ? $"\nتم الاحتفاظ بنسخة أمان من قاعدة البيانات السابقة في:\n{safetyBackupPath}"
                : string.Empty;

            throw new InvalidOperationException(
                $"فشل استعادة النسخة الاحتياطية: {ex.Message}{rollbackFailedNote}{safetyHint}",
                ex);
        }
        finally
        {
            TryDeleteFileQuietly(stagedDbPath);
            TryDeleteSidecarFilesQuietly(stagedDbPath);
            SqliteConnection.ClearAllPools();
        }
    }

    private async Task<BackupRestoreResult> RestoreFullZipBackupAsync(
        string fullZipPath,
        Func<Task>? releaseConnectionsAsync,
        Func<Task<DatabaseMigrationResult>>? runPostRestoreMigrationsAsync,
        CancellationToken cancellationToken)
    {
        var targetDbPath = ResolveDatabasePath();
        DatabasePathResolver.EnsureDatabaseDirectoryExists(targetDbPath);
        var targetDbDirectory = Path.GetDirectoryName(targetDbPath) ?? DatabasePathResolver.DataRootPath;
        var targetAttachmentsDir = ResolveManagedAttachmentsDirectory();

        // Hard pre-restore safety guard (AUD-009): never allow full ZIP restore to move/delete DataRootPath, active DB, Backups/, AppBase, or a drive root.
        if (!SettingsService.TryValidateCustomAttachmentsFolder(
                targetAttachmentsDir,
                DatabasePathResolver.DataRootPath,
                targetDbPath,
                _backupDirectory,
                DatabasePathResolver.AppBaseDirectory,
                out var unsafeAttachmentsError))
        {
            _loggingService?.LogError(
                $"Aborted full ZIP restore because target attachments directory '{targetAttachmentsDir}' violates isolation rules: {unsafeAttachmentsError}");
            throw new InvalidOperationException(
                $"تعذر تنفيذ استعادة النسخة الاحتياطية الكاملة لحماية بيانات البرنامج: {unsafeAttachmentsError}");
        }

        var attachmentsParentDir = Path.GetDirectoryName(targetAttachmentsDir);
        if (string.IsNullOrWhiteSpace(attachmentsParentDir))
        {
            throw new InvalidOperationException(
                "تعذر تنفيذ استعادة النسخة الاحتياطية الكاملة لأن مسار مجلد المرفقات لا يحتوي على مجلد أب صالح.");
        }

        Directory.CreateDirectory(attachmentsParentDir);

        string? safetyZipPath = null;
        string? safetyRawDbRollbackPath = null;
        if (File.Exists(targetDbPath) && new FileInfo(targetDbPath).Length > 0)
        {
            try
            {
                var safetyResult = await Task.Run(
                    () => CreateFullZipBackupInternalAsync(explicitDestinationZipPath: null, isSafetyBackup: true, progress: null, cancellationToken),
                    cancellationToken);
                safetyZipPath = safetyResult.ZipFilePath;

                // Keep a quick local DB snapshot in staging for guaranteed fast rollback even if ZIP rollback were needed
                safetyRawDbRollbackPath = Path.Combine(targetDbDirectory, $".restore_db_rollback_{Guid.NewGuid():N}.db");
                await Task.Run(
                    () => CreateSqliteBackupFileAsync(targetDbPath, safetyRawDbRollbackPath, SqliteOpenMode.ReadWrite, cancellationToken),
                    cancellationToken);

                _loggingService?.LogInformation($"Pre-restore full ZIP safety backup created at: {safetyZipPath}");
            }
            catch (Exception ex)
            {
                TryDeleteFileQuietly(safetyRawDbRollbackPath ?? string.Empty);
                _loggingService?.LogError("Automatic pre-restore full ZIP safety backup failed; aborting restore.", ex);
                throw new InvalidOperationException(
                    $"فشل إنشاء نسخة احتياطية أمان كاملة لقاعدة البيانات والمرفقات قبل الاستعادة. تم إلغاء العملية لحماية بياناتك.\nالتفاصيل: {ex.Message}",
                    ex);
            }
        }

        var stagingRoot = Path.Combine(attachmentsParentDir, $".restore_zip_stage_{Guid.NewGuid():N}");
        var stagedDbPath = Path.Combine(targetDbDirectory, $".restore_zip_db_{Guid.NewGuid():N}.db");
        var stagedAttachmentsDir = Path.Combine(stagingRoot, "attachments");
        var previousAttachmentsRollbackDir = Path.Combine(attachmentsParentDir, $".attachments_rollback_{Guid.NewGuid():N}");

        var targetDbReplaced = false;
        var liveAttachmentsMovedToRollback = false;
        var attachmentsReplaced = false;
        var restoredAttachmentsCount = 0;

        try
        {
            // Step 1: Extract & re-verify entire ZIP (Zip Slip + SHA-256 + PRAGMA integrity_check) into staging BEFORE touching live state
            restoredAttachmentsCount = await Task.Run(async () =>
            {
                Directory.CreateDirectory(stagingRoot);
                Directory.CreateDirectory(stagedAttachmentsDir);
                var extracted = ExtractAndVerifyFullZipToStaging(fullZipPath, stagingRoot, stagedAttachmentsDir, cancellationToken);
                await CreateSqliteBackupFileAsync(extracted.ExtractedDbPath, stagedDbPath, SqliteOpenMode.ReadOnly, cancellationToken);
                return extracted.RestoredAttachmentsCount;
            }, cancellationToken);

            // Step 2: Release all active EF/SQLite connections & clear pools
            if (releaseConnectionsAsync != null)
            {
                await releaseConnectionsAsync();
            }

            SqliteConnection.ClearAllPools();

            // Step 3: Remove stale WAL/SHM sidecars, swap DB, then swap Attachments/ directory
            await Task.Run(async () =>
            {
                // Swap SQLite DB first (removing stale WAL/SHM before & after)
                await DeleteSidecarFilesWithRetryAsync(targetDbPath, cancellationToken);
                await MoveFileWithRetryAsync(stagedDbPath, targetDbPath, cancellationToken);
                targetDbReplaced = true;
                await DeleteSidecarFilesWithRetryAsync(targetDbPath, cancellationToken);

                // Swap managed Attachments/ folder safely (detecting locked files like open PDF/Word viewers)
                if (Directory.Exists(targetAttachmentsDir))
                {
                    try
                    {
                        await MoveDirectoryWithRetryAsync(targetAttachmentsDir, previousAttachmentsRollbackDir, cancellationToken);
                        liveAttachmentsMovedToRollback = true;
                    }
                    catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
                    {
                        throw new InvalidOperationException(
                            "تعذر استبدال مجلد المرفقات لأن أحد الملفات مفتوح حالياً في برنامج آخر (مثل قارئ PDF أو Word). تم التراجع عن الاستعادة بأمان وإبقاء بياناتك كما هي. يرجى إغلاق جميع المرفقات المفتوحة والمحاولة مرة أخرى.",
                            moveEx);
                    }
                }

                try
                {
                    await MoveDirectoryWithRetryAsync(stagedAttachmentsDir, targetAttachmentsDir, cancellationToken);
                    attachmentsReplaced = true;
                }
                catch (Exception moveEx) when (moveEx is IOException or UnauthorizedAccessException)
                {
                    throw new InvalidOperationException(
                        "تعذر نقل المرفقات المستعادة إلى مجلد المرفقات النشط. تم التراجع عن الاستعادة بأمان. يرجى إغلاق أي برامج تستخدم مجلد المرفقات والمحاولة مرة أخرى.",
                        moveEx);
                }
            }, cancellationToken);

            // Step 4: Run post-restore EF Core migrations (including MigrateAttachmentPathsToRelative on older schemas)
            DatabaseMigrationResult migrationResult;
            if (runPostRestoreMigrationsAsync != null)
            {
                migrationResult = await runPostRestoreMigrationsAsync();
            }
            else
            {
                migrationResult = await RunStandalonePostRestoreMigrationsAsync(targetDbPath, cancellationToken);
            }

            SqliteConnection.ClearAllPools();

            // Archive any unmatched Case_{id} folders from the previous live Attachments (and any stray unmatched in target)
            var restoredCaseIds = ReadAllCaseIdsFromDatabase(targetDbPath, cancellationToken);
            var scanSources = new List<string>();
            if (liveAttachmentsMovedToRollback && Directory.Exists(previousAttachmentsRollbackDir))
            {
                scanSources.Add(previousAttachmentsRollbackDir);
            }
            if (Directory.Exists(targetAttachmentsDir))
            {
                scanSources.Add(targetAttachmentsDir);
            }

            var (archivedCount, archivedDir, archivedNames) = await ArchiveUnmatchedCaseFoldersAsync(
                scanSources,
                restoredCaseIds,
                targetAttachmentsDir,
                cancellationToken);

            // Step 5: Write post-restore audit entry safely inside try/catch
            await TryWriteRestoreAuditIntoRestoredDbAsync(
                targetDbPath,
                fullZipPath,
                safetyZipPath,
                migrationResult,
                isFullZipRestore: true,
                restoredAttachmentsCount: restoredAttachmentsCount,
                archivedUnmatchedFoldersCount: archivedCount,
                archivedUnmatchedFoldersDirectory: archivedDir,
                cancellationToken);

            SqliteConnection.ClearAllPools();

            // Restore succeeded — remove temporary rollback directory AFTER preserving any unmatched folders
            if (liveAttachmentsMovedToRollback &&
                !IsProtectedSystemDirectory(previousAttachmentsRollbackDir, targetDbPath, _backupDirectory, DatabasePathResolver.DataRootPath))
            {
                TryDeleteDirectoryQuietly(previousAttachmentsRollbackDir);
            }

            _loggingService?.LogInformation(
                $"Full ZIP backup restored successfully from '{fullZipPath}' to '{targetDbPath}' ({restoredAttachmentsCount} attachments, archivedUnmatchedFolders={archivedCount}).");

            return new BackupRestoreResult
            {
                RestoredFromPath = fullZipPath,
                TargetDatabasePath = targetDbPath,
                SafetyBackupPath = safetyZipPath,
                MigrationResult = migrationResult,
                IsFullZipRestore = true,
                RestoredAttachmentsCount = restoredAttachmentsCount,
                ArchivedUnmatchedFoldersCount = archivedCount,
                ArchivedUnmatchedFoldersDirectory = archivedDir,
                ArchivedUnmatchedFolderNames = archivedNames
            };
        }
        catch (Exception ex)
        {
            _loggingService?.LogError($"Full ZIP restore failed from '{fullZipPath}'. Rolling back live DB and Attachments.", ex);

            // Guaranteed rollback of Attachments directory
            if (attachmentsReplaced || liveAttachmentsMovedToRollback)
            {
                await TryRollbackAttachmentsDirectoryAsync(
                    targetAttachmentsDir,
                    previousAttachmentsRollbackDir,
                    liveAttachmentsMovedToRollback);
            }

            // Guaranteed rollback of SQLite DB
            var rollbackFailedNote = string.Empty;
            if (targetDbReplaced && !string.IsNullOrWhiteSpace(safetyRawDbRollbackPath) && File.Exists(safetyRawDbRollbackPath))
            {
                var rolledBack = await TryRollbackFromSafetyBackupAsync(safetyRawDbRollbackPath, targetDbPath);
                if (!rolledBack)
                {
                    rollbackFailedNote = "\nتنبيه: تعذر التراجع التلقائي عن قاعدة البيانات. يرجى استعادة نسخة الأمان الكاملة يدوياً أو إعادة المحاولة بعد إغلاق البرامج المفتوحة.";
                }
            }

            if (ex is InvalidOperationException && string.IsNullOrEmpty(rollbackFailedNote))
            {
                throw;
            }

            var safetyHint = !string.IsNullOrWhiteSpace(safetyZipPath)
                ? $"\nتم الاحتفاظ بنسخة أمان كاملة من بياناتك السابقة في:\n{safetyZipPath}"
                : string.Empty;

            throw new InvalidOperationException(
                $"فشل استعادة النسخة الاحتياطية الكاملة: {ex.Message}{rollbackFailedNote}{safetyHint}",
                ex);
        }
        finally
        {
            TryDeleteFileQuietly(stagedDbPath);
            TryDeleteSidecarFilesQuietly(stagedDbPath);
            TryDeleteFileQuietly(safetyRawDbRollbackPath ?? string.Empty);
            TryDeleteSidecarFilesQuietly(safetyRawDbRollbackPath ?? string.Empty);
            TryDeleteDirectoryQuietly(stagingRoot);
            SqliteConnection.ClearAllPools();
        }
    }

    private async Task TryRollbackAttachmentsDirectoryAsync(
        string liveAttachmentsDir,
        string rollbackSourceDir,
        bool hadPreviousLiveDirectory)
    {
        try
        {
            if (Directory.Exists(liveAttachmentsDir))
            {
                await DeleteDirectoryWithRetryAsync(liveAttachmentsDir, CancellationToken.None);
            }

            if (hadPreviousLiveDirectory && Directory.Exists(rollbackSourceDir))
            {
                await MoveDirectoryWithRetryAsync(rollbackSourceDir, liveAttachmentsDir, CancellationToken.None);
                _loggingService?.LogInformation("Rolled back managed Attachments directory to pre-restore state.");
            }
        }
        catch (Exception rollbackEx)
        {
            _loggingService?.LogError("Failed to roll back Attachments directory after restore error.", rollbackEx);
        }
    }

    private (string ExtractedDbPath, int RestoredAttachmentsCount) ExtractAndVerifyFullZipToStaging(
        string zipFilePath,
        string stagingRoot,
        string stagedAttachmentsDir,
        CancellationToken cancellationToken)
    {
        using var zipStream = new FileStream(zipFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: false);

        // Enforce Zip Slip validation across ALL entries BEFORE extracting anything
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryValidateZipEntryPath(entry.FullName, stagingRoot, out _, out var pathError))
            {
                throw new InvalidOperationException(pathError);
            }
        }

        var manifestEntry = archive.GetEntry(ManifestEntryName)
            ?? throw new InvalidOperationException("ملف النسخة المضغوطة لا يحتوي على ملف الفهرس (manifest.json) المطلوب.");

        BackupManifest? manifest;
        using (var ms = manifestEntry.Open())
        {
            manifest = JsonSerializer.Deserialize<BackupManifest>(ms, ManifestJsonOptions);
        }

        if (manifest == null ||
            manifest.FormatVersion < 1 ||
            string.IsNullOrWhiteSpace(manifest.DatabaseEntryName) ||
            string.IsNullOrWhiteSpace(manifest.DatabaseSha256))
        {
            throw new InvalidOperationException("ملف الفهرس (manifest.json) داخل النسخة الاحتياطية غير مكتمل أو تالف.");
        }

        var dbEntry = archive.GetEntry(manifest.DatabaseEntryName)
            ?? throw new InvalidOperationException("ملف قاعدة البيانات غير موجود داخل الأرشيف المضغوط.");

        if (!TryValidateZipEntryPath(dbEntry.FullName, stagingRoot, out var extractedDbPath, out var dbPathErr))
        {
            throw new InvalidOperationException(dbPathErr);
        }

        var dbParent = Path.GetDirectoryName(extractedDbPath);
        if (!string.IsNullOrWhiteSpace(dbParent))
        {
            Directory.CreateDirectory(dbParent);
        }

        using (var src = dbEntry.Open())
        using (var dst = new FileStream(extractedDbPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            src.CopyTo(dst);
            dst.Flush(flushToDisk: true);
        }

        var actualDbHash = ComputeFileSha256(extractedDbPath);
        if (!string.Equals(actualDbHash, manifest.DatabaseSha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("فشل التحقق من بصمة الأمان (SHA-256) لملف قاعدة البيانات داخل النسخة المضغوطة.");
        }

        var dbValidation = ValidateSqliteFileInternal(extractedDbPath, checkSelfPath: false, cancellationToken);
        if (!dbValidation.IsValid)
        {
            throw new InvalidOperationException(dbValidation.ErrorMessage ?? "قاعدة البيانات داخل النسخة المضغوطة تالفة.");
        }

        // Extract and verify every attachment listed in manifest
        var extractedAttachmentCount = 0;
        var manifestEntries = manifest.Attachments ?? new List<BackupManifestAttachmentEntry>();
        foreach (var attEntryMeta in manifestEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrWhiteSpace(attEntryMeta.EntryName) ||
                string.IsNullOrWhiteSpace(attEntryMeta.RelativePath) ||
                string.IsNullOrWhiteSpace(attEntryMeta.Sha256))
            {
                throw new InvalidOperationException("بيانات أحد المرفقات في ملف الفهرس (manifest.json) غير صالحة.");
            }

            if (!TryValidateZipEntryPath(attEntryMeta.RelativePath, stagedAttachmentsDir, out var destAttachmentPath, out var attPathErr))
            {
                throw new InvalidOperationException(attPathErr);
            }

            var zipAttEntry = archive.GetEntry(attEntryMeta.EntryName)
                ?? throw new InvalidOperationException($"المرفق '{attEntryMeta.RelativePath}' مسجّل في الفهرس لكنه مفقود من الأرشيف المضغوط.");

            var attDir = Path.GetDirectoryName(destAttachmentPath);
            if (!string.IsNullOrWhiteSpace(attDir))
            {
                Directory.CreateDirectory(attDir);
            }

            using (var src = zipAttEntry.Open())
            using (var dst = new FileStream(destAttachmentPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                src.CopyTo(dst);
                dst.Flush(flushToDisk: true);
            }

            var actualAttHash = ComputeFileSha256(destAttachmentPath);
            if (!string.Equals(actualAttHash, attEntryMeta.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"فشل التحقق من سلامة المرفق '{attEntryMeta.RelativePath}' (بصمة SHA-256 غير مطابقة). تم إلغاء الاستعادة.");
            }

            extractedAttachmentCount++;
        }

        return (extractedDbPath, extractedAttachmentCount);
    }

    internal static bool TryValidateZipEntryPath(
        string? entryPath,
        string destinationRootDirectory,
        out string fullResolvedPath,
        out string errorMessage)
    {
        fullResolvedPath = string.Empty;
        errorMessage = string.Empty;

        if (string.IsNullOrWhiteSpace(entryPath))
        {
            errorMessage = "تم رفض الأرشيف المضغوط لاحتوائه على مسار فارغ غير صالح.";
            return false;
        }

        if (entryPath.IndexOf('\0') >= 0 || entryPath.Contains(':', StringComparison.Ordinal))
        {
            errorMessage = $"تم رفض الأرشيف المضغوط لأسباب أمنية (مسار غير مسموح به: '{entryPath}').";
            return false;
        }

        if (entryPath.StartsWith("/", StringComparison.Ordinal) ||
            entryPath.StartsWith("\\", StringComparison.Ordinal))
        {
            errorMessage = $"تم رفض الأرشيف المضغوط لأسباب أمنية (مسار مطلق غير مسموح به: '{entryPath}').";
            return false;
        }

        var normalized = entryPath.Replace('\\', '/');
        var segments = normalized.Split('/', StringSplitOptions.None);
        var isDirectoryEntry = normalized.EndsWith("/", StringComparison.Ordinal);
        var effectiveSegmentCount = isDirectoryEntry ? segments.Length - 1 : segments.Length;

        for (int i = 0; i < effectiveSegmentCount; i++)
        {
            var seg = segments[i];
            if (string.IsNullOrEmpty(seg) || seg == "." || seg == "..")
            {
                errorMessage = $"تم رفض الأرشيف المضغوط لأسباب أمنية (محاولة اختراق مسار Zip Slip: '{entryPath}').";
                return false;
            }
        }

        try
        {
            var normalizedRoot = Path.GetFullPath(destinationRootDirectory)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var rootPrefix = normalizedRoot + Path.DirectorySeparatorChar;

            var combined = Path.GetFullPath(Path.Combine(normalizedRoot, normalized.TrimEnd('/')));
            if (!combined.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
            {
                errorMessage = $"تم رفض الأرشيف المضغوط لأسباب أمنية (المسار يتجاوز مجلد الاستخراج المسموح: '{entryPath}').";
                return false;
            }

            fullResolvedPath = combined;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            errorMessage = $"تم رفض الأرشيف المضغوط لاحتوائه على مسار غير صالح: {ex.Message}";
            return false;
        }
    }

    public void CleanupOldBackups()
    {
        _currentUserSession?.EnsureAdmin();
        CleanupOldBackupsInternal(_backupDirectory);
    }

    public void CleanupOldBackupsOnStartup()
    {
        // System startup maintenance; runs before login and must not be blocked by RBAC.
        CleanupOldBackupsInternal(_backupDirectory);
    }

    public Task<BackupArtifactCleanupResult> CleanupBackupArtifactsAsync(CancellationToken cancellationToken = default)
    {
        _currentUserSession?.EnsureAdmin();
        return Task.Run(() => CleanupBackupArtifactsInternal(_backupDirectory, cancellationToken), cancellationToken);
    }

    internal static BackupArtifactsSummary InspectBackupArtifacts(string backupDirectory, string? activeDatabasePath)
    {
        if (string.IsNullOrWhiteSpace(backupDirectory) || !Directory.Exists(backupDirectory))
        {
            return new BackupArtifactsSummary();
        }

        var protectedPaths = BuildProtectedActiveDatabasePaths(activeDatabasePath);
        int zeroByteCount = 0;
        int orphanedCompanionsCount = 0;
        int tempFilesCount = 0;
        long totalSizeBytes = 0;

        try
        {
            var zeroByteDbPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new DirectoryInfo(backupDirectory).GetFiles();

            // Pass 1: Identify 0-byte .db/.zip files and leftover .tmp / .tmp-* files
            foreach (var file in files)
            {
                try
                {
                    var fullPath = Path.GetFullPath(file.FullName);
                    if (protectedPaths.Contains(fullPath))
                    {
                        continue;
                    }

                    if (IsTempBackupArtifact(file.Name))
                    {
                        tempFilesCount++;
                        totalSizeBytes += file.Length;
                        continue;
                    }

                    if ((string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(file.Extension, ".zip", StringComparison.OrdinalIgnoreCase)) &&
                        file.Length == 0)
                    {
                        if (string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase))
                        {
                            zeroByteDbPaths.Add(fullPath);
                        }
                        zeroByteCount++;
                        totalSizeBytes += file.Length;
                    }
                }
                catch
                {
                    // Skip files that cannot be inspected
                }
            }

            // Pass 2: Identify orphaned *.db-journal / *.db-wal / *.db-shm files
            foreach (var file in files)
            {
                try
                {
                    var fullPath = Path.GetFullPath(file.FullName);
                    if (protectedPaths.Contains(fullPath))
                    {
                        continue;
                    }

                    if (!TryGetParentDbPathForSidecar(fullPath, out var parentDbPath))
                    {
                        continue;
                    }

                    if (protectedPaths.Contains(parentDbPath))
                    {
                        continue;
                    }

                    if (!File.Exists(parentDbPath) || zeroByteDbPaths.Contains(parentDbPath))
                    {
                        orphanedCompanionsCount++;
                        totalSizeBytes += file.Length;
                    }
                }
                catch
                {
                    // Skip files that cannot be inspected
                }
            }
        }
        catch
        {
            return new BackupArtifactsSummary();
        }

        return new BackupArtifactsSummary
        {
            ZeroByteBackupsCount = zeroByteCount,
            OrphanedCompanionsCount = orphanedCompanionsCount,
            TempFilesCount = tempFilesCount,
            TotalArtifactsSizeBytes = totalSizeBytes
        };
    }

    private BackupArtifactCleanupResult CleanupBackupArtifactsInternal(
        string targetBackupDirectory,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(targetBackupDirectory) || !Directory.Exists(targetBackupDirectory))
        {
            return new BackupArtifactCleanupResult();
        }

        var protectedPaths = BuildProtectedActiveDatabasePaths(ResolveDatabasePath());
        var handledPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int deletedZeroByteCount = 0;
        int deletedOrphanedCompanionsCount = 0;
        int deletedTempFilesCount = 0;
        long reclaimedBytes = 0;
        int skippedLockedCount = 0;

        FileInfo[] files;
        try
        {
            files = new DirectoryInfo(targetBackupDirectory).GetFiles();
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Failed to enumerate backup directory '{targetBackupDirectory}' for artifact cleanup: {ex.Message}");
            return new BackupArtifactCleanupResult();
        }

        // Step 1: Delete corrupted 0-byte .db/.zip files and their companion sidecars
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fullPath;
            long fileLength;
            bool isDb;
            try
            {
                fullPath = Path.GetFullPath(file.FullName);
                if (protectedPaths.Contains(fullPath) || handledPaths.Contains(fullPath))
                {
                    continue;
                }

                isDb = string.Equals(file.Extension, ".db", StringComparison.OrdinalIgnoreCase);
                var isZip = string.Equals(file.Extension, ".zip", StringComparison.OrdinalIgnoreCase);
                if (!isDb && !isZip)
                {
                    continue;
                }

                fileLength = file.Length;
            }
            catch
            {
                continue;
            }

            if (fileLength != 0)
            {
                continue;
            }

            handledPaths.Add(fullPath);
            if (TryDeleteArtifactFile(fullPath, out var bytesFreed, out var wasLocked))
            {
                deletedZeroByteCount++;
                reclaimedBytes += bytesFreed;
            }
            else if (wasLocked)
            {
                skippedLockedCount++;
            }

            if (isDb)
            {
                foreach (var suffix in SidecarSuffixes)
                {
                    var companionPath = fullPath + suffix;
                    if (protectedPaths.Contains(companionPath) || !File.Exists(companionPath) || !handledPaths.Add(companionPath))
                    {
                        continue;
                    }

                    if (TryDeleteArtifactFile(companionPath, out var companionBytes, out var companionLocked))
                    {
                        deletedOrphanedCompanionsCount++;
                        reclaimedBytes += companionBytes;
                    }
                    else if (companionLocked)
                    {
                        skippedLockedCount++;
                    }
                }
            }
        }

        // Step 2: Delete leftover *.tmp files and their companion .tmp-journal / .tmp-wal / .tmp-shm files
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(file.FullName);
                if (protectedPaths.Contains(fullPath) || handledPaths.Contains(fullPath))
                {
                    continue;
                }

                if (!IsTempBackupArtifact(file.Name))
                {
                    continue;
                }
            }
            catch
            {
                continue;
            }

            handledPaths.Add(fullPath);
            if (TryDeleteArtifactFile(fullPath, out var bytesFreed, out var wasLocked))
            {
                deletedTempFilesCount++;
                reclaimedBytes += bytesFreed;
            }
            else if (wasLocked)
            {
                skippedLockedCount++;
            }

            if (file.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var suffix in SidecarSuffixes)
                {
                    var companionPath = fullPath + suffix;
                    if (protectedPaths.Contains(companionPath) || !File.Exists(companionPath) || !handledPaths.Add(companionPath))
                    {
                        continue;
                    }

                    if (TryDeleteArtifactFile(companionPath, out var companionBytes, out var companionLocked))
                    {
                        deletedTempFilesCount++;
                        reclaimedBytes += companionBytes;
                    }
                    else if (companionLocked)
                    {
                        skippedLockedCount++;
                    }
                }
            }
        }

        // Step 3: Delete orphaned *.db-journal / *.db-wal / *.db-shm files whose parent .db does not exist
        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(file.FullName);
                if (protectedPaths.Contains(fullPath) || handledPaths.Contains(fullPath))
                {
                    continue;
                }

                if (!TryGetParentDbPathForSidecar(fullPath, out var parentDbPath))
                {
                    continue;
                }

                if (protectedPaths.Contains(parentDbPath) || File.Exists(parentDbPath))
                {
                    continue;
                }
            }
            catch
            {
                continue;
            }

            handledPaths.Add(fullPath);
            if (TryDeleteArtifactFile(fullPath, out var bytesFreed, out var wasLocked))
            {
                deletedOrphanedCompanionsCount++;
                reclaimedBytes += bytesFreed;
            }
            else if (wasLocked)
            {
                skippedLockedCount++;
            }
        }

        return new BackupArtifactCleanupResult
        {
            DeletedZeroByteBackupsCount = deletedZeroByteCount,
            DeletedOrphanedCompanionsCount = deletedOrphanedCompanionsCount,
            DeletedTempFilesCount = deletedTempFilesCount,
            ReclaimedBytes = reclaimedBytes,
            SkippedLockedFilesCount = skippedLockedCount
        };
    }

    private void CleanupOldBackupsInternal(string targetBackupDirectory)
    {
        if (string.IsNullOrWhiteSpace(targetBackupDirectory) || !Directory.Exists(targetBackupDirectory))
        {
            return;
        }

        // First scrub corrupted 0-byte backup files, leftover .tmp files, and orphaned companion journals
        CleanupBackupArtifactsInternal(targetBackupDirectory);

        var maxBackupsToKeep = _settingsService?.GetBackupCount() is int configuredCount && configuredCount >= 1
            ? configuredCount
            : DefaultMaxBackupsToKeep;

        int? configuredDailyRetentionDays = _settingsService?.GetBackupRetention() is int configuredRetention && configuredRetention >= 1
            ? configuredRetention
            : null;

        int weeklyRetentionWeeks = _settingsService?.GetWeeklyBackupRetentionWeeks() is int configuredWeeks && configuredWeeks > 0
            ? configuredWeeks
            : 0;

        var protectedPaths = BuildProtectedActiveDatabasePaths(ResolveDatabasePath());
        var dirInfo = new DirectoryInfo(targetBackupDirectory);

        // Pool 1: Regular DB backups (strictly backup_*.db; NEVER safety pre_* or arbitrary user files)
        var regularDbBackups = dirInfo
            .GetFiles("backup_*.db")
            .Where(f =>
                string.Equals(f.Extension, ".db", StringComparison.OrdinalIgnoreCase) &&
                f.Length > 0 &&
                !protectedPaths.Contains(Path.GetFullPath(f.FullName)) &&
                f.Name.StartsWith("backup_", StringComparison.OrdinalIgnoreCase) &&
                !IsSafetyBackupFileName(f.Name))
            .OrderByDescending(f => f.CreationTimeUtc)
            .ThenByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        PruneRegularBackupPool(
            regularDbBackups,
            maxBackupsToKeep,
            configuredDailyRetentionDays,
            weeklyRetentionWeeks,
            protectedPaths,
            deleteSidecars: true);

        // Pool 2: Regular Full ZIP backups (strictly full_backup_*.zip; NEVER safety pre_* or arbitrary user files)
        var regularZipBackups = dirInfo
            .GetFiles("full_backup_*.zip")
            .Where(f =>
                string.Equals(f.Extension, ".zip", StringComparison.OrdinalIgnoreCase) &&
                f.Length > 0 &&
                !protectedPaths.Contains(Path.GetFullPath(f.FullName)) &&
                f.Name.StartsWith("full_backup_", StringComparison.OrdinalIgnoreCase) &&
                !IsSafetyBackupFileName(f.Name))
            .OrderByDescending(f => f.CreationTimeUtc)
            .ThenByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        PruneRegularBackupPool(
            regularZipBackups,
            maxBackupsToKeep,
            configuredDailyRetentionDays,
            weeklyRetentionWeeks,
            protectedPaths,
            deleteSidecars: false);
    }

    private void PruneRegularBackupPool(
        List<FileInfo> orderedNewestFirst,
        int maxBackupsToKeep,
        int? configuredDailyRetentionDays,
        int weeklyRetentionWeeks,
        HashSet<string> protectedPaths,
        bool deleteSidecars)
    {
        if (orderedNewestFirst.Count <= 1)
        {
            return; // Always protect the single newest valid backup
        }

        var nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var filesToKeep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Always keep the single newest valid regular backup regardless of age
        filesToKeep.Add(Path.GetFullPath(orderedNewestFirst[0].FullName));

        if (weeklyRetentionWeeks <= 0)
        {
            // Classic count + retention mode
            DateTime? retentionCutoffUtc = configuredDailyRetentionDays.HasValue
                ? nowUtc.AddDays(-configuredDailyRetentionDays.Value)
                : null;

            for (int i = 1; i < orderedNewestFirst.Count; i++)
            {
                var file = orderedNewestFirst[i];
                var withinCount = i < maxBackupsToKeep;
                var withinRetention = !retentionCutoffUtc.HasValue || file.CreationTimeUtc >= retentionCutoffUtc.Value;
                if (withinCount && withinRetention)
                {
                    filesToKeep.Add(Path.GetFullPath(file.FullName));
                }
            }
        }
        else
        {
            // GFS Retention Policy:
            // - Keep top maxBackupsToKeep newest backups within daily window
            // - Keep newest backup per calendar day within daily window (default 30 days)
            // - Keep newest backup per ISO calendar week beyond daily window up to weeklyRetentionWeeks (default 12 weeks)
            var dailyDays = configuredDailyRetentionDays ?? 30;
            var dailyCutoffUtc = nowUtc.AddDays(-dailyDays);
            var weeklyCutoffUtc = nowUtc.AddDays(-(weeklyRetentionWeeks * DaysPerWeek));

            var keptDays = new HashSet<DateTime>();
            var keptIsoWeeks = new HashSet<(int IsoYear, int IsoWeek)>();

            // Seed day bucket with index 0 if within daily window
            var newestTs = orderedNewestFirst[0].CreationTimeUtc;
            if (newestTs >= dailyCutoffUtc)
            {
                keptDays.Add(newestTs.Date);
            }
            else if (newestTs >= weeklyCutoffUtc)
            {
                keptIsoWeeks.Add((ISOWeek.GetYear(newestTs), ISOWeek.GetWeekOfYear(newestTs)));
            }

            for (int i = 1; i < orderedNewestFirst.Count; i++)
            {
                var file = orderedNewestFirst[i];
                var fullPath = Path.GetFullPath(file.FullName);
                var ts = file.CreationTimeUtc;

                if (ts >= dailyCutoffUtc)
                {
                    if (i < maxBackupsToKeep || keptDays.Add(ts.Date))
                    {
                        filesToKeep.Add(fullPath);
                        keptDays.Add(ts.Date);
                    }
                }
                else if (ts >= weeklyCutoffUtc)
                {
                    var weekKey = (ISOWeek.GetYear(ts), ISOWeek.GetWeekOfYear(ts));
                    if (keptIsoWeeks.Add(weekKey))
                    {
                        filesToKeep.Add(fullPath);
                    }
                }
            }
        }

        foreach (var file in orderedNewestFirst)
        {
            var fullPath = Path.GetFullPath(file.FullName);
            if (filesToKeep.Contains(fullPath))
            {
                continue;
            }

            try
            {
                file.Delete();

                if (deleteSidecars)
                {
                    foreach (var suffix in SidecarSuffixes)
                    {
                        var companionPath = fullPath + suffix;
                        if (!protectedPaths.Contains(companionPath))
                        {
                            TryDeleteFileQuietly(companionPath);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _loggingService?.LogWarning($"Failed to delete old backup file '{file.Name}': {ex.Message}");
            }
        }
    }

    private async Task<(bool Attempted, bool Succeeded, string? CopiedPath, string? ErrorMessage)> TryReplicateToSecondaryFolderAsync(
        string sourceBackupPath,
        CancellationToken cancellationToken = default)
    {
        var secondaryFolder = _settingsService?.GetSecondaryBackupFolder()?.Trim();
        if (string.IsNullOrWhiteSpace(secondaryFolder))
        {
            return (false, false, null, null);
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            var fullSecondaryDir = Path.GetFullPath(secondaryFolder);
            var fullSourceDir = Path.GetDirectoryName(Path.GetFullPath(sourceBackupPath));
            if (string.Equals(fullSecondaryDir.TrimEnd('\\', '/'), fullSourceDir?.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
            {
                return (true, true, sourceBackupPath, null);
            }

            Directory.CreateDirectory(fullSecondaryDir);

            var sourceSha256 = ComputeFileSha256(sourceBackupPath, cancellationToken);
            var fileName = Path.GetFileName(sourceBackupPath);
            var destPath = Path.Combine(fullSecondaryDir, fileName);
            var tempDestPath = $"{destPath}.{Guid.NewGuid():N}.tmp";

            try
            {
                using (var src = new FileStream(sourceBackupPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, ZipCopyBufferSize))
                using (var dst = new FileStream(tempDestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, ZipCopyBufferSize, FileOptions.WriteThrough))
                {
                    var buffer = new byte[ZipCopyBufferSize];
                    int read;
                    while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        dst.Write(buffer, 0, read);
                    }
                    dst.Flush(flushToDisk: true);
                }

                // Verify bit-for-bit SHA-256 parity on the secondary volume BEFORE atomic move
                var copiedSha256 = ComputeFileSha256(tempDestPath, cancellationToken);
                if (!string.Equals(copiedSha256, sourceSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new IOException("فشل التحقق من تطابق بصمة SHA-256 للنسخة الاحتياطية على المسار الخارجي.");
                }

                if (string.Equals(Path.GetExtension(sourceBackupPath), ".db", StringComparison.OrdinalIgnoreCase))
                {
                    VerifyTempSqliteBackupHeader(tempDestPath);
                    VerifyTempSqliteBackupIntegrity(tempDestPath);
                    await DeleteSidecarFilesWithRetryAsync(tempDestPath, cancellationToken);
                }

                await MoveFileWithRetryAsync(tempDestPath, destPath, cancellationToken);
            }
            finally
            {
                await TryDeleteFileWithRetryQuietlyAsync(tempDestPath);
                await TryDeleteSidecarFilesWithRetryQuietlyAsync(tempDestPath);
            }

            // Apply safe GFS cleanup inside secondary backup folder as well (best-effort)
            try
            {
                CleanupOldBackupsInternal(fullSecondaryDir);
            }
            catch (Exception cleanupEx)
            {
                _loggingService?.LogWarning($"Secondary backup cleanup skipped: {cleanupEx.Message}");
            }

            _loggingService?.LogInformation($"Replicated verified backup '{fileName}' to secondary folder '{fullSecondaryDir}'.");
            return (true, true, destPath, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            var message = $"تعذر نسخ النسخة الاحتياطية إلى المسار الخارجي ({secondaryFolder}): {ex.Message}";
            _loggingService?.LogWarning(message);
            return (true, false, null, message);
        }
    }

    private static bool IsSafetyBackupFileName(string fileName)
    {
        return fileName.StartsWith("pre_restore_", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("pre_migration_", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("pre_maintenance_", StringComparison.OrdinalIgnoreCase) ||
               fileName.StartsWith("pre_import_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsTempBackupArtifact(string fileName)
    {
        return fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".tmp-journal", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".tmp-wal", StringComparison.OrdinalIgnoreCase) ||
               fileName.EndsWith(".tmp-shm", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryGetParentDbPathForSidecar(string fullPath, out string parentDbPath)
    {
        foreach (var suffix in SidecarSuffixes)
        {
            var dbSidecarSuffix = ".db" + suffix;
            if (fullPath.EndsWith(dbSidecarSuffix, StringComparison.OrdinalIgnoreCase))
            {
                parentDbPath = fullPath[..^suffix.Length];
                return true;
            }
        }

        parentDbPath = string.Empty;
        return false;
    }

    private static HashSet<string> BuildProtectedActiveDatabasePaths(string? activeDatabasePath)
    {
        var protectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(activeDatabasePath))
        {
            return protectedPaths;
        }

        try
        {
            var fullActiveDbPath = Path.GetFullPath(activeDatabasePath);
            protectedPaths.Add(fullActiveDbPath);
            foreach (var suffix in SidecarSuffixes)
            {
                protectedPaths.Add(fullActiveDbPath + suffix);
            }
        }
        catch
        {
            // Ignore invalid path
        }

        return protectedPaths;
    }

    private static bool TryDeleteArtifactFile(string filePath, out long bytesFreed, out bool wasLocked)
    {
        bytesFreed = 0;
        wasLocked = false;

        try
        {
            if (!File.Exists(filePath))
            {
                return false;
            }

            long length = 0;
            try
            {
                length = new FileInfo(filePath).Length;
            }
            catch
            {
                // Keep 0 if size cannot be read
            }

            File.Delete(filePath);
            bytesFreed = length;
            return true;
        }
        catch (IOException)
        {
            wasLocked = true;
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            wasLocked = true;
            return false;
        }
        catch
        {
            return false;
        }
    }

    private BackupValidationResult ValidateBackupFileInternal(string backupFilePath, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(backupFilePath))
        {
            return BackupValidationResult.Invalid("يرجى اختيار ملف نسخة احتياطية صالح.");
        }

        string fullBackupPath;
        try
        {
            fullBackupPath = Path.GetFullPath(backupFilePath.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return BackupValidationResult.Invalid("مسار ملف النسخة الاحتياطية غير صالح.");
        }

        if (!File.Exists(fullBackupPath))
        {
            return BackupValidationResult.Invalid("ملف النسخة الاحتياطية المختار غير موجود.");
        }

        if (IsZipBackupFile(fullBackupPath))
        {
            return ValidateFullZipBackupInternal(fullBackupPath, cancellationToken);
        }

        return ValidateSqliteFileInternal(fullBackupPath, checkSelfPath: true, cancellationToken);
    }

    private static bool IsZipBackupFile(string fullPath)
    {
        if (string.Equals(Path.GetExtension(fullPath), ".zip", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            var magic = new byte[4];
            using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return fs.Read(magic, 0, 4) == 4 && magic.SequenceEqual(ZipHeaderMagic);
        }
        catch
        {
            return false;
        }
    }

    private BackupValidationResult ValidateFullZipBackupInternal(string fullZipPath, CancellationToken cancellationToken)
    {
        var tempVerifyRoot = Path.Combine(Path.GetTempPath(), $"cim_zip_verify_{Guid.NewGuid():N}");
        var tempAttachmentsDir = Path.Combine(tempVerifyRoot, "attachments");

        try
        {
            var fileInfo = new FileInfo(fullZipPath);
            if (fileInfo.Length < 22)
            {
                return BackupValidationResult.Invalid("ملف النسخة الاحتياطية المضغوط (ZIP) فارغ أو تالف.");
            }

            Directory.CreateDirectory(tempVerifyRoot);
            Directory.CreateDirectory(tempAttachmentsDir);

            var extracted = ExtractAndVerifyFullZipToStaging(fullZipPath, tempVerifyRoot, tempAttachmentsDir, cancellationToken);
            return BackupValidationResult.Valid(
                isFullZipBackup: true,
                attachmentCount: extracted.RestoredAttachmentsCount,
                summaryDetails: $"نسخة احتياطية كاملة (ZIP) سليمة — قاعدة البيانات سليمة + {extracted.RestoredAttachmentsCount} مرفق موثّق ببصمة SHA-256.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (InvalidDataException)
        {
            return BackupValidationResult.Invalid("ملف النسخة المضغوطة (ZIP) تالف أو غير مكتمل ولا يمكن قراءته.");
        }
        catch (InvalidOperationException ex)
        {
            return BackupValidationResult.Invalid(ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return BackupValidationResult.Invalid($"تعذر فحص ملف النسخة الاحتياطية المضغوطة (ZIP): {ex.Message}");
        }
        finally
        {
            TryDeleteDirectoryQuietly(tempVerifyRoot);
        }
    }

    private BackupValidationResult ValidateSqliteFileInternal(
        string fullBackupPath,
        bool checkSelfPath,
        CancellationToken cancellationToken)
    {
        if (checkSelfPath)
        {
            var targetDbPath = ResolveDatabasePath();
            if (string.Equals(fullBackupPath, targetDbPath, StringComparison.OrdinalIgnoreCase))
            {
                return BackupValidationResult.Invalid(
                    "لا يمكن استعادة ملف قاعدة البيانات النشط حالياً على نفسه. يرجى اختيار ملف نسخة احتياطية آخر.");
            }
        }

        try
        {
            var fileInfo = new FileInfo(fullBackupPath);
            if (fileInfo.Length < MinimumSqliteFileSizeBytes)
            {
                return BackupValidationResult.Invalid(
                    "الملف المختار فارغ أو صغير جداً وليس قاعدة بيانات SQLite صالحة.");
            }

            var headerBuffer = new byte[SqliteHeaderMagic.Length];
            using (var stream = new FileStream(fullBackupPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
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
                    return BackupValidationResult.Invalid(
                        "الملف المختار ليس قاعدة بيانات SQLite صالحة (ترويسة الملف غير صحيحة). يرجى اختيار ملف .db أو .zip سليم.");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BackupValidationResult.Invalid(
                $"تعذر قراءة ملف النسخة الاحتياطية المختار. تأكد أن الملف غير مفتوح في برنامج آخر.\nالتفاصيل: {ex.Message}");
        }

        try
        {
            return ExecuteWithReadOnlySqliteInspection(fullBackupPath, cancellationToken, connection =>
            {
                // 1. Verify full SQLite B-tree and page integrity
                var integrityResults = new List<string>();
                using (var integrityCmd = connection.CreateCommand())
                {
                    integrityCmd.CommandText = "PRAGMA integrity_check;";
                    using var reader = integrityCmd.ExecuteReader();
                    while (reader.Read())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!reader.IsDBNull(0))
                        {
                            integrityResults.Add(reader.GetString(0));
                        }
                    }
                }

                if (integrityResults.Count != 1 ||
                    !string.Equals(integrityResults[0], "ok", StringComparison.OrdinalIgnoreCase))
                {
                    return BackupValidationResult.Invalid(
                        "ملف النسخة الاحتياطية تالف ولم يجتز فحص سلامة قاعدة البيانات (PRAGMA integrity_check).");
                }

                // 2. Verify required core application tables exist
                var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using (var tablesCmd = connection.CreateCommand())
                {
                    tablesCmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                    using var reader = tablesCmd.ExecuteReader();
                    while (reader.Read())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (!reader.IsDBNull(0))
                        {
                            tables.Add(reader.GetString(0));
                        }
                    }
                }

                var missingTables = RequiredCoreTables
                    .Where(required => !tables.Contains(required))
                    .ToList();

                if (missingTables.Count > 0)
                {
                    return BackupValidationResult.Invalid(
                        $"ملف قاعدة البيانات المختار لا يخص هذا النظام أو غير مكتمل (الجداول الأساسية المفقودة: {string.Join("، ", missingTables)}).");
                }

                // 3. Confirm each core table can actually be read
                foreach (var tableName in RequiredCoreTables)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var probeCmd = connection.CreateCommand();
                    probeCmd.CommandText = $"SELECT 1 FROM \"{tableName}\" LIMIT 1;";
                    probeCmd.ExecuteScalar();
                }

                // 4. R1 — Forward-schema downgrade guard: reject backups from newer versions containing unknown migrations
                var (hasHistoryTable, appliedMigrationIds) = ReadAppliedMigrationIds(connection, cancellationToken);
                if (hasHistoryTable && appliedMigrationIds.Count > 0)
                {
                    var knownIds = KnownMigrationIds.Value;
                    var unknownMigrations = appliedMigrationIds
                        .Except(knownIds, StringComparer.OrdinalIgnoreCase)
                        .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                        .ToList();

                    if (unknownMigrations.Count > 0)
                    {
                        return BackupValidationResult.Invalid(
                            $"لا يمكن استعادة هذه النسخة الاحتياطية لأنها مُنشأة بإصدار أحدث من البرنامج وتحتوي على ترقيات مخطط غير مدعومة في هذا الإصدار ({unknownMigrations.Count}). " +
                            "يرجى ترقية البرنامج إلى أحدث إصدار أولاً ثم إعادة محاولة الاستعادة.");
                    }
                }

                return BackupValidationResult.Valid(
                    isFullZipBackup: false,
                    attachmentCount: 0,
                    summaryDetails: "ملف قاعدة بيانات SQLite سليم واجتاز فحص PRAGMA integrity_check.");
            });
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SqliteException)
        {
            return BackupValidationResult.Invalid(
                "ملف النسخة الاحتياطية تالف أو غير قابل للقراءة كقاعدة بيانات SQLite سليمة.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return BackupValidationResult.Invalid(
                $"تعذر فتح ملف النسخة الاحتياطية للفحص: {ex.Message}");
        }
    }

    private async Task<string> CreatePreRestoreSafetyBackupAsync(string currentDatabasePath)
    {
        Directory.CreateDirectory(_backupDirectory);

        var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..UniqueSuffixLength];
        var safetyBackupPath = Path.Combine(_backupDirectory, $"pre_restore_{timestamp}_{uniqueSuffix}.db");

        await CreateSqliteBackupFileAsync(currentDatabasePath, safetyBackupPath, SqliteOpenMode.ReadWrite, CancellationToken.None);

        if (!File.Exists(safetyBackupPath) || new FileInfo(safetyBackupPath).Length < MinimumSqliteFileSizeBytes)
        {
            throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية التلقائية قبل الاستعادة.");
        }

        return safetyBackupPath;
    }

    private async Task<DatabaseMigrationResult> RunStandalonePostRestoreMigrationsAsync(
        string targetDbPath,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(targetDbPath))
            .Options;

        await using var migrationContext = new AppDbContext(options);
        var migrationService = new DatabaseMigrationService(this, _loggingService);
        var result = await migrationService.InitializeDatabaseAsync(migrationContext, _backupDirectory, cancellationToken);
        await migrationContext.Database.CloseConnectionAsync();
        return result;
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

                Thread.Sleep(attempt * 50);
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
                var missingMessage = $"Safety backup file not found for atomic rollback: '{safetyBackupPath}'.";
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

    private sealed record DatabaseSequenceSnapshot(
        int CasesCount,
        string? LatestCaseNumber,
        int CorrespondencesCount,
        string? LatestCorrespondenceNumber,
        HashSet<int> CaseIds,
        int AppliedMigrationsCount,
        int PendingMigrationsCount);

    private BackupRestorePreview InspectRestoreImpactInternal(
        string backupFilePath,
        CancellationToken cancellationToken)
    {
        var validation = ValidateBackupFileInternal(backupFilePath, cancellationToken);
        if (!validation.IsValid)
        {
            return new BackupRestorePreview
            {
                Validation = validation,
                IsFullZipBackup = validation.IsFullZipBackup,
                FormattedArabicWarning = validation.ErrorMessage ?? "ملف النسخة الاحتياطية غير صالح."
            };
        }

        var fullBackupPath = Path.GetFullPath(backupFilePath.Trim());
        var liveDbPath = ResolveDatabasePath();
        var liveSnapshot = File.Exists(liveDbPath) && new FileInfo(liveDbPath).Length >= MinimumSqliteFileSizeBytes
            ? ReadDatabaseSequenceSnapshot(liveDbPath, cancellationToken)
            : new DatabaseSequenceSnapshot(0, null, 0, null, new HashSet<int>(), 0, 0);

        DatabaseSequenceSnapshot backupSnapshot;
        var tempExtractRoot = string.Empty;
        try
        {
            if (validation.IsFullZipBackup)
            {
                tempExtractRoot = Path.Combine(Path.GetTempPath(), $"cim_restore_preview_{Guid.NewGuid():N}");
                var tempAttachmentsDir = Path.Combine(tempExtractRoot, "attachments");
                Directory.CreateDirectory(tempExtractRoot);
                Directory.CreateDirectory(tempAttachmentsDir);

                var extracted = ExtractAndVerifyFullZipToStaging(fullBackupPath, tempExtractRoot, tempAttachmentsDir, cancellationToken);
                backupSnapshot = ReadDatabaseSequenceSnapshot(extracted.ExtractedDbPath, cancellationToken);
            }
            else
            {
                backupSnapshot = ReadDatabaseSequenceSnapshot(fullBackupPath, cancellationToken);
            }
        }
        finally
        {
            TryDeleteDirectoryQuietly(tempExtractRoot);
            SqliteConnection.ClearAllPools();
        }

        var attachmentsRoot = ResolveManagedAttachmentsDirectory();
        var unmatchedFolderNames = FindUnmatchedCaseFolderNames(attachmentsRoot, backupSnapshot.CaseIds);

        var appearsOlder =
            liveSnapshot.CasesCount > backupSnapshot.CasesCount ||
            liveSnapshot.CorrespondencesCount > backupSnapshot.CorrespondencesCount ||
            CompareSequenceDisplay(liveSnapshot.LatestCaseNumber, backupSnapshot.LatestCaseNumber) > 0 ||
            CompareSequenceDisplay(liveSnapshot.LatestCorrespondenceNumber, backupSnapshot.LatestCorrespondenceNumber) > 0;

        var requiresSchemaUpgrade = backupSnapshot.PendingMigrationsCount > 0;

        var fileName = Path.GetFileName(fullBackupPath);
        var warningBuilder = new StringBuilder();
        warningBuilder.AppendLine("تحذير هام قبل استعادة النسخة الاحتياطية!");
        warningBuilder.AppendLine();
        warningBuilder.AppendLine($"الملف المختار: {fileName}");
        warningBuilder.AppendLine(validation.IsFullZipBackup
            ? $"نوع النسخة: نسخة احتياطية كاملة (ZIP — قاعدة البيانات + {validation.AttachmentCount} مرفق)."
            : "نوع النسخة: قاعدة بيانات فقط (.db بدون مرفقات).");
        warningBuilder.AppendLine();
        warningBuilder.AppendLine("مقارنة البيانات الحالية مع النسخة المختارة:");
        warningBuilder.AppendLine($"• آخر رقم شكوى حالي: {liveSnapshot.LatestCaseNumber ?? "لا يوجد"} (إجمالي الشكاوى: {liveSnapshot.CasesCount})");
        warningBuilder.AppendLine($"• آخر رقم شكوى في النسخة: {backupSnapshot.LatestCaseNumber ?? "لا يوجد"} (إجمالي الشكاوى: {backupSnapshot.CasesCount})");
        warningBuilder.AppendLine($"• آخر رقم مراسلة سنوي حالي: {liveSnapshot.LatestCorrespondenceNumber ?? "لا يوجد"} (إجمالي المراسلات: {liveSnapshot.CorrespondencesCount})");
        warningBuilder.AppendLine($"• آخر رقم مراسلة سنوي في النسخة: {backupSnapshot.LatestCorrespondenceNumber ?? "لا يوجد"} (إجمالي المراسلات: {backupSnapshot.CorrespondencesCount})");

        if (requiresSchemaUpgrade)
        {
            warningBuilder.AppendLine();
            warningBuilder.AppendLine(
                $"تنبيه ترقية المخطط: هذه النسخة الاحتياطية من مخطط قاعدة بيانات أقدم ({backupSnapshot.AppliedMigrationsCount} من أصل {KnownMigrationIds.Value.Count}، ويتطلب تطبيق {backupSnapshot.PendingMigrationsCount} ترقية مخطط). " +
                "سيقوم البرنامج بترقية قاعدة البيانات تلقائياً بعد إنشاء نسخة أمان إلزامية قبل الترقية.");
        }

        if (appearsOlder)
        {
            warningBuilder.AppendLine();
            warningBuilder.AppendLine("تنبيه: البيانات الحالية أحدث من النسخة الاحتياطية المختارة. أي شكاوى أو مراسلات أو تعديلات أُضيفت بعد تاريخ النسخة ستفقد من قاعدة البيانات النشطة.");
        }

        if (unmatchedFolderNames.Count > 0)
        {
            var previewFolders = string.Join("، ", unmatchedFolderNames.Take(MaxPreviewUnmatchedFolders));
            var moreText = unmatchedFolderNames.Count > 5
                ? $" (+{unmatchedFolderNames.Count - 5} أخرى)"
                : string.Empty;
            warningBuilder.AppendLine();
            warningBuilder.AppendLine($"مجلدات مرفقات زائدة غير موجودة في النسخة ({unmatchedFolderNames.Count}): {previewFolders}{moreText}.");
            warningBuilder.AppendLine("لن يتم حذف هذه المجلدات؛ سيتم نقلها تلقائياً إلى مجلد أرشيف مؤرخ داخل مجلد المرفقات حفاظاً على ملفاتك.");
        }

        warningBuilder.AppendLine();
        warningBuilder.Append("ملاحظة أمان: سيقوم البرنامج تلقائياً بأخذ نسخة احتياطية أمان قبل الاستعادة. هل أنت متأكد من المتابعة؟");

        return new BackupRestorePreview
        {
            Validation = validation,
            IsFullZipBackup = validation.IsFullZipBackup,
            CurrentCasesCount = liveSnapshot.CasesCount,
            CurrentLatestCaseNumber = liveSnapshot.LatestCaseNumber,
            CurrentCorrespondencesCount = liveSnapshot.CorrespondencesCount,
            CurrentLatestCorrespondenceNumber = liveSnapshot.LatestCorrespondenceNumber,
            BackupCasesCount = backupSnapshot.CasesCount,
            BackupLatestCaseNumber = backupSnapshot.LatestCaseNumber,
            BackupCorrespondencesCount = backupSnapshot.CorrespondencesCount,
            BackupLatestCorrespondenceNumber = backupSnapshot.LatestCorrespondenceNumber,
            UnmatchedAttachmentFoldersCount = unmatchedFolderNames.Count,
            UnmatchedAttachmentFolderNames = unmatchedFolderNames,
            BackupAppearsOlder = appearsOlder,
            BackupAppliedMigrationsCount = backupSnapshot.AppliedMigrationsCount,
            PendingMigrationsAfterRestoreCount = backupSnapshot.PendingMigrationsCount,
            FormattedArabicWarning = warningBuilder.ToString()
        };
    }

    private static (bool HasHistoryTable, HashSet<string> AppliedMigrationIds) ReadAppliedMigrationIds(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!SqliteTableExists(connection, "__EFMigrationsHistory"))
        {
            return (false, applied);
        }

        if (!SqliteColumnExists(connection, "__EFMigrationsHistory", "MigrationId"))
        {
            return (true, applied);
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """SELECT "MigrationId" FROM "__EFMigrationsHistory";""";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!reader.IsDBNull(0))
            {
                var migrationId = reader.GetString(0)?.Trim();
                if (!string.IsNullOrWhiteSpace(migrationId))
                {
                    applied.Add(migrationId);
                }
            }
        }

        return (true, applied);
    }

    private DatabaseSequenceSnapshot ReadDatabaseSequenceSnapshot(
        string sqliteDbPath,
        CancellationToken cancellationToken)
    {
        var caseIds = new HashSet<int>();
        int casesCount = 0;
        int corrsCount = 0;
        string? latestCaseNumber = null;
        string? latestCorrNumber = null;
        int appliedMigrationsCount = 0;
        int pendingMigrationsCount = 0;

        try
        {
            ExecuteWithReadOnlySqliteInspection(sqliteDbPath, cancellationToken, conn =>
            {
                // Inspect applied vs known migrations using exact case-insensitive set difference (R2)
                var knownIds = KnownMigrationIds.Value;
                var (hasHistoryTable, appliedIds) = ReadAppliedMigrationIds(conn, cancellationToken);
                if (hasHistoryTable)
                {
                    appliedMigrationsCount = appliedIds.Count;
                    pendingMigrationsCount = knownIds
                        .Except(appliedIds, StringComparer.OrdinalIgnoreCase)
                        .Count();
                }
                else if (SqliteTableExists(conn, "Cases"))
                {
                    // Legacy pre-EF-history DB: estimate post-bootstrap pending migrations accurately
                    var bootstrappedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                    {
                        DatabaseMigrationService.InitialCreateMigrationId,
                        DatabaseMigrationService.AddEnhancedCategoriesMigrationId
                    };

                    if (SqliteTableExists(conn, "Attachments") &&
                        SqliteColumnExists(conn, "Attachments", "FileSize"))
                    {
                        var syncId = knownIds.FirstOrDefault(m =>
                            m.EndsWith(DatabaseMigrationService.SyncExistingSchemaMigrationSuffix, StringComparison.OrdinalIgnoreCase));
                        if (!string.IsNullOrWhiteSpace(syncId))
                        {
                            bootstrappedIds.Add(syncId);
                        }
                    }

                    appliedMigrationsCount = 0;
                    pendingMigrationsCount = knownIds
                        .Except(bootstrappedIds, StringComparer.OrdinalIgnoreCase)
                        .Count();
                }

                // Read ALL Cases (including soft-deleted Recycle Bin cases) so their attachment folders are NEVER treated as unmatched
                if (SqliteTableExists(conn, "Cases"))
                {
                    using (var idCmd = conn.CreateCommand())
                    {
                        idCmd.CommandText = """SELECT "Id" FROM "Cases";""";
                        using var reader = idCmd.ExecuteReader();
                        while (reader.Read())
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (!reader.IsDBNull(0))
                            {
                                caseIds.Add(reader.GetInt32(0));
                                casesCount++;
                            }
                        }
                    }

                    if (SqliteColumnExists(conn, "Cases", "CaseNumber"))
                    {
                        using var maxCaseCmd = conn.CreateCommand();
                        maxCaseCmd.CommandText = """
                            SELECT "CaseNumber"
                            FROM "Cases"
                            WHERE "CaseNumber" IS NOT NULL AND trim("CaseNumber") <> ''
                            ORDER BY trim("CaseNumber") DESC
                            LIMIT 1;
                            """;
                        var raw = maxCaseCmd.ExecuteScalar() as string;
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            latestCaseNumber = raw.Trim();
                        }
                    }
                }

                // Read ALL Correspondences (including soft-deleted)
                if (SqliteTableExists(conn, "Correspondences"))
                {
                    using (var countCmd = conn.CreateCommand())
                    {
                        countCmd.CommandText = """SELECT COUNT(*) FROM "Correspondences";""";
                        corrsCount = Convert.ToInt32(countCmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
                    }

                    if (SqliteColumnExists(conn, "Correspondences", "YearlySequenceNumber"))
                    {
                        using var maxCorrCmd = conn.CreateCommand();
                        maxCorrCmd.CommandText = """
                            SELECT "YearlySequenceNumber"
                            FROM "Correspondences"
                            WHERE "YearlySequenceNumber" IS NOT NULL AND trim("YearlySequenceNumber") <> ''
                            ORDER BY trim("YearlySequenceNumber") DESC
                            LIMIT 1;
                            """;
                        var raw = maxCorrCmd.ExecuteScalar() as string;
                        if (!string.IsNullOrWhiteSpace(raw))
                        {
                            latestCorrNumber = raw.Trim();
                        }
                    }
                }

                // Also inspect SequenceCounters (if present) so deleted high-watermarks are reflected in the pre-restore warning
                if (SqliteTableExists(conn, "SequenceCounters"))
                {
                    using var seqCmd = conn.CreateCommand();
                    seqCmd.CommandText = """SELECT "SequenceKey", "Year", "LastValue" FROM "SequenceCounters";""";
                    using var reader = seqCmd.ExecuteReader();
                    while (reader.Read())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var key = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                        var year = reader.IsDBNull(1) ? 0 : reader.GetInt32(1);
                        var lastVal = reader.IsDBNull(2) ? 0 : reader.GetInt32(2);

                        if (lastVal <= 0)
                        {
                            continue;
                        }

                        if (key.StartsWith("CASE:", StringComparison.OrdinalIgnoreCase) && key.Length == 12)
                        {
                            // CASE:YYYY-MM -> YYYY-MM-NNNN
                            var ymPart = key[5..];
                            var candidate = string.Create(CultureInfo.InvariantCulture, $"{ymPart}-{lastVal:D4}");
                            if (CompareSequenceDisplay(candidate, latestCaseNumber) > 0)
                            {
                                latestCaseNumber = candidate;
                            }
                        }
                        else if (key.StartsWith("CORR:", StringComparison.OrdinalIgnoreCase) && year > 1900)
                        {
                            var candidate = string.Create(CultureInfo.InvariantCulture, $"{year:D4}-{lastVal:D4}");
                            if (CompareSequenceDisplay(candidate, latestCorrNumber) > 0)
                            {
                                latestCorrNumber = candidate;
                            }
                        }
                    }
                }

                return true;
            });
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Unable to inspect sequence snapshot from '{sqliteDbPath}': {ex.Message}");
        }

        return new DatabaseSequenceSnapshot(
            casesCount,
            latestCaseNumber,
            corrsCount,
            latestCorrNumber,
            caseIds,
            appliedMigrationsCount,
            pendingMigrationsCount);
    }

    private HashSet<int> ReadAllCaseIdsFromDatabase(string sqliteDbPath, CancellationToken cancellationToken)
    {
        return ReadDatabaseSequenceSnapshot(sqliteDbPath, cancellationToken).CaseIds;
    }

    private static int CompareSequenceDisplay(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) && string.IsNullOrWhiteSpace(right))
        {
            return 0;
        }

        if (string.IsNullOrWhiteSpace(left))
        {
            return -1;
        }

        if (string.IsNullOrWhiteSpace(right))
        {
            return 1;
        }

        return string.Compare(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseManagedCaseFolderId(string folderName, out int caseId)
    {
        caseId = 0;
        if (string.IsNullOrWhiteSpace(folderName) ||
            !folderName.StartsWith("Case_", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var idSegment = folderName[5..];
        return idSegment.Length > 0 &&
               idSegment.All(char.IsAsciiDigit) &&
               int.TryParse(idSegment, NumberStyles.Integer, CultureInfo.InvariantCulture, out caseId) &&
               caseId > 0;
    }

    private static List<string> FindUnmatchedCaseFolderNames(string attachmentsRoot, HashSet<int> validCaseIds)
    {
        var unmatched = new List<string>();
        if (string.IsNullOrWhiteSpace(attachmentsRoot) || !Directory.Exists(attachmentsRoot))
        {
            return unmatched;
        }

        try
        {
            foreach (var dirPath in Directory.EnumerateDirectories(attachmentsRoot, "Case_*", SearchOption.TopDirectoryOnly))
            {
                var folderName = Path.GetFileName(dirPath);
                if (folderName.StartsWith(ArchivedRestoreFolderPrefix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (TryParseManagedCaseFolderId(folderName, out var caseId) && !validCaseIds.Contains(caseId))
                {
                    unmatched.Add(folderName);
                }
            }
        }
        catch
        {
            // Best-effort folder scan
        }

        unmatched.Sort(StringComparer.OrdinalIgnoreCase);
        return unmatched;
    }

    private async Task<(int ArchivedCount, string? ArchiveDirectory, List<string> ArchivedFolderNames)> ArchiveUnmatchedCaseFoldersAsync(
        IEnumerable<string> directoriesToScan,
        HashSet<int> validRestoredCaseIds,
        string targetAttachmentsRoot,
        CancellationToken cancellationToken)
    {
        var archivedNames = new List<string>();
        string? archiveDir = null;

        try
        {
            Directory.CreateDirectory(targetAttachmentsRoot);

            foreach (var scanDir in directoriesToScan.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(scanDir) || !Directory.Exists(scanDir))
                {
                    continue;
                }

                foreach (var caseDir in Directory.EnumerateDirectories(scanDir, "Case_*", SearchOption.TopDirectoryOnly).ToList())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var folderName = Path.GetFileName(caseDir);
                    if (folderName.StartsWith(ArchivedRestoreFolderPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!TryParseManagedCaseFolderId(folderName, out var caseId))
                    {
                        continue;
                    }

                    if (validRestoredCaseIds.Contains(caseId))
                    {
                        continue;
                    }

                    if (archiveDir == null)
                    {
                        var timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
                        var candidateArchive = Path.Combine(targetAttachmentsRoot, $"{ArchivedRestoreFolderPrefix}{timestamp}");
                        var suffix = 1;
                        while (Directory.Exists(candidateArchive))
                        {
                            candidateArchive = Path.Combine(targetAttachmentsRoot, $"{ArchivedRestoreFolderPrefix}{timestamp}_{suffix}");
                            suffix++;
                        }

                        Directory.CreateDirectory(candidateArchive);
                        archiveDir = candidateArchive;
                    }

                    var destPath = Path.Combine(archiveDir, folderName);
                    var collisionCounter = 1;
                    while (Directory.Exists(destPath))
                    {
                        destPath = Path.Combine(archiveDir, $"{folderName}_{collisionCounter}");
                        collisionCounter++;
                    }

                    try
                    {
                        await MoveDirectoryWithRetryAsync(caseDir, destPath, cancellationToken);
                        archivedNames.Add(Path.GetFileName(destPath));
                    }
                    catch (Exception moveEx)
                    {
                        _loggingService?.LogWarning(
                            $"Failed to archive unmatched attachment folder '{caseDir}' to '{destPath}': {moveEx.Message}");
                    }
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _loggingService?.LogWarning($"Unmatched attachment folder archiving encountered a non-fatal error: {ex.Message}");
        }

        return (archivedNames.Count, archivedNames.Count > 0 ? archiveDir : null, archivedNames);
    }

    private static bool SqliteTableExists(SqliteConnection conn, string tableName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        return cmd.ExecuteScalar() != null;
    }

    private static bool SqliteColumnExists(SqliteConnection conn, string tableName, string columnName)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private AppDbContext CreateAuditContext(string databasePath)
    {
        if (string.IsNullOrWhiteSpace(_explicitDatabasePath) && _contextFactory != null)
        {
            return _contextFactory.CreateDbContext();
        }

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(databasePath))
            .Options;
        return new AppDbContext(options);
    }

    private async Task<Employee?> ResolveAuditActorAsync(AppDbContext context, CancellationToken cancellationToken = default)
    {
        var currentUser = _currentUserSession?.CurrentUser;
        if (currentUser != null)
        {
            var trimmedPerf = currentUser.PerformanceNumber?.Trim();
            if (!string.IsNullOrWhiteSpace(trimmedPerf))
            {
                var normalizedPerfUpper = trimmedPerf.ToUpper();
                var byPerf = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(
                        e => e.PerformanceNumber != null && e.PerformanceNumber.ToUpper() == normalizedPerfUpper,
                        cancellationToken);
                if (byPerf != null)
                {
                    return byPerf;
                }
            }

            if (currentUser.Id > 0)
            {
                var byId = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.Id == currentUser.Id, cancellationToken);
                if (byId != null)
                {
                    return byId;
                }
            }
        }

        var activeAdmin = await context.Employees
            .AsNoTracking()
            .Where(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == AdminGuardLock.AdminRoleUpper)
            .OrderBy(e => e.Id)
            .FirstOrDefaultAsync(cancellationToken);
        if (activeAdmin != null)
        {
            return activeAdmin;
        }

        return await context.Employees
            .AsNoTracking()
            .OrderByDescending(e => e.IsActive)
            .ThenBy(e => e.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    private static void TryDeleteFileQuietly(string filePath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
            // Best-effort cleanup of temp/sidecar files
        }
    }

    private static void TryDeleteDirectoryQuietly(string dirPath)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(dirPath) && Directory.Exists(dirPath))
            {
                Directory.Delete(dirPath, recursive: true);
            }
        }
        catch
        {
            // Best-effort cleanup of staging directories
        }
    }
}
