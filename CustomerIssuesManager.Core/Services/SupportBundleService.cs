using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public static class SupportBundleSanitizer
{
    private static readonly Regex WindowsUserProfilePathRegex = new(
        @"(?<drive>[A-Za-z]):\\Users\\[^\\/\r\n""'<>|]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UncSharePathRegex = new(
        @"\\\\[^\\/\s""'<>|]+\\[^\\/\s""'<>|]+",
        RegexOptions.Compiled);

    private static readonly Regex Pbkdf2HashRegex = new(
        @"(?:v\d+\$)?PBKDF2(?:-[A-Z0-9]+)?\$[^\s""',;\}\]]+",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex SecretKeyValueRegex = new(
        @"(?i)\b(passwordhash|password|passwd|pwd|secret|token|apikey|api_key|authorization)\b(\s*[:=]\s*)([^\r\n,;\}\]]+)",
        RegexOptions.Compiled);

    private static readonly Regex BearerTokenRegex = new(
        @"(?i)\bBearer\s+[A-Za-z0-9\-._~+/]+=*",
        RegexOptions.Compiled);

    private static readonly Regex SubscriberNumberRegex = new(
        @"(?<![0-9\u0660-\u0669\u06F0-\u06F9])(?:[0-9\u0660-\u0669\u06F0-\u06F9]{2}/){6}[0-9\u0660-\u0669\u06F0-\u06F9]{2}(?![0-9\u0660-\u0669\u06F0-\u06F9])",
        RegexOptions.Compiled);

    public static string SanitizeLogText(
        string? content,
        IEnumerable<string>? explicitPathsToRedact = null)
    {
        if (string.IsNullOrEmpty(content))
        {
            return string.Empty;
        }

        string sanitized = content;

        if (explicitPathsToRedact != null)
        {
            var orderedPaths = explicitPathsToRedact
                .Where(p => !string.IsNullOrWhiteSpace(p) && p.Trim().Length >= 4)
                .Select(p => p.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(p => p.Length);

            foreach (var rawPath in orderedPaths)
            {
                sanitized = sanitized.Replace(rawPath, "<REDACTED_PATH>", StringComparison.OrdinalIgnoreCase);
                var altSlash = rawPath.Replace('\\', '/');
                if (!string.Equals(altSlash, rawPath, StringComparison.Ordinal))
                {
                    sanitized = sanitized.Replace(altSlash, "<REDACTED_PATH>", StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        sanitized = WindowsUserProfilePathRegex.Replace(sanitized, "${drive}:\\Users\\<REDACTED>");
        sanitized = UncSharePathRegex.Replace(sanitized, @"\\<REDACTED_HOST>\<REDACTED_SHARE>");
        sanitized = Pbkdf2HashRegex.Replace(sanitized, "[REDACTED_HASH]");
        sanitized = BearerTokenRegex.Replace(sanitized, "Bearer [REDACTED_TOKEN]");
        sanitized = SecretKeyValueRegex.Replace(sanitized, "$1$2[REDACTED]");
        sanitized = SubscriberNumberRegex.Replace(sanitized, "[REDACTED_SUBSCRIBER]");

        return sanitized;
    }
}

public sealed class SupportBundleService : ISupportBundleService
{
    public const int MaxLogFilesIncluded = 10;
    public const int MaxPerLogFileBytes = 512 * 1024; // 512 KB tail per log file
    public const int MaxTotalLogBytes = 3 * 1024 * 1024; // 3 MB total log payload

    private static readonly JsonSerializerOptions PrettyJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactAuditJsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false
    };

    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly ISettingsService _settingsService;
    private readonly IFileManagerService _fileManagerService;
    private readonly IAttachmentsHealthService _attachmentsHealthService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;

    public SupportBundleService(
        IDbContextFactory<AppDbContext> contextFactory,
        ISettingsService settingsService,
        IFileManagerService fileManagerService,
        IAttachmentsHealthService attachmentsHealthService,
        ICurrentUserSession currentUserSession,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        _attachmentsHealthService = attachmentsHealthService ?? throw new ArgumentNullException(nameof(attachmentsHealthService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<SupportBundleResult> CreateSupportBundleAsync(
        string destinationZipPath,
        string appVersion,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();

        if (string.IsNullOrWhiteSpace(destinationZipPath))
        {
            throw new ArgumentException("مسار حفظ حزمة الدعم الفني غير صالح.", nameof(destinationZipPath));
        }

        string fullDestPath = Path.GetFullPath(destinationZipPath.Trim());
        string? destDir = Path.GetDirectoryName(fullDestPath);
        if (!string.IsNullOrWhiteSpace(destDir))
        {
            Directory.CreateDirectory(destDir);
        }

        var generatedAtUtc = _timeProvider.GetUtcNow().UtcDateTime;
        var cleanAppVersion = string.IsNullOrWhiteSpace(appVersion) ? "2.0.0" : appVersion.Trim();

        // 1. Collect strictly sanitized diagnostics summary (counts & metadata only — zero customer/complaint PII)
        object diagnosticsSummary = await BuildDiagnosticsSummaryAsync(cleanAppVersion, generatedAtUtc, cancellationToken);

        // 2. Build strict allowlist settings snapshot (NEVER copies raw settings.json or local paths)
        object sanitizedSettings = BuildSanitizedSettingsSnapshot();

        // 3. Collect aggregate attachments health counts ONLY (zero filenames, zero customer names)
        var healthReport = await _attachmentsHealthService.CheckHealthAsync(cancellationToken);
        object attachmentsHealthSummary = new
        {
            checkedAtUtc = healthReport.CheckedAtUtc,
            totalDbAttachments = healthReport.TotalDbAttachments,
            activeCaseAttachmentsCount = healthReport.ActiveCaseAttachmentsCount,
            softDeletedCaseAttachmentsCount = healthReport.SoftDeletedCaseAttachmentsCount,
            validAttachmentsCount = healthReport.ValidAttachmentsCount,
            missingFilesCount = healthReport.MissingFiles.Count,
            orphanedFilesCount = healthReport.OrphanedFiles.Count,
            totalOrphanedBytes = healthReport.TotalOrphanedBytes
        };

        // 4. Write atomically to same-directory .tmp -> verify allowlist/blocklist -> File.Move
        string tempZipPath = Path.Combine(
            destDir ?? DatabasePathResolver.DataRootPath,
            $".{Path.GetFileName(fullDestPath)}.{Guid.NewGuid():N}.tmp");

        var includedEntries = new List<string>();
        int includedLogFilesCount = 0;

        try
        {
            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                using (var fs = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
                {
                    WriteJsonEntry(archive, "diagnostics-summary.json", diagnosticsSummary, generatedAtUtc);
                    includedEntries.Add("diagnostics-summary.json");

                    WriteJsonEntry(archive, "settings-sanitized.json", sanitizedSettings, generatedAtUtc);
                    includedEntries.Add("settings-sanitized.json");

                    WriteJsonEntry(archive, "attachments-health-summary.json", attachmentsHealthSummary, generatedAtUtc);
                    includedEntries.Add("attachments-health-summary.json");

                    includedLogFilesCount = WriteSanitizedLogs(archive, includedEntries, cancellationToken);
                }

                // Post-write security verification before publishing the final ZIP
                VerifyBundleContainsZeroForbiddenEntries(tempZipPath);

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempZipPath, fullDestPath, overwrite: true);
            }, cancellationToken);
        }
        finally
        {
            if (File.Exists(tempZipPath))
            {
                try
                {
                    File.Delete(tempZipPath);
                }
                catch
                {
                    // Best-effort cleanup of temp ZIP
                }
            }
        }

        long zipSizeBytes = new FileInfo(fullDestPath).Length;

        var result = new SupportBundleResult
        {
            ZipFilePath = fullDestPath,
            SizeBytes = zipSizeBytes,
            IncludedLogFilesCount = includedLogFilesCount,
            TotalEntriesCount = includedEntries.Count,
            IncludedEntries = includedEntries,
            GeneratedAtUtc = generatedAtUtc
        };

        await TryWriteAuditLogAsync(result, cancellationToken);
        return result;
    }

    private async Task<object> BuildDiagnosticsSummaryAsync(
        string appVersion,
        DateTime generatedAtUtc,
        CancellationToken cancellationToken)
    {
        await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

        var appliedMigrations = (await context.Database.GetAppliedMigrationsAsync(cancellationToken)).ToList();

        var casesActive = await context.Cases.AsNoTracking().CountAsync(cancellationToken);
        var casesTotalAll = await context.Cases.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);
        var casesSoftDeleted = Math.Max(0, casesTotalAll - casesActive);

        var customersCount = await context.Customers.AsNoTracking().CountAsync(cancellationToken);

        var correspondencesActive = await context.Correspondences.AsNoTracking().CountAsync(cancellationToken);
        var correspondencesTotalAll = await context.Correspondences.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);
        var correspondencesSoftDeleted = Math.Max(0, correspondencesTotalAll - correspondencesActive);

        var attachmentsCount = await context.Attachments.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);
        var employeesCount = await context.Employees.AsNoTracking().CountAsync(cancellationToken);
        var categoriesCount = await context.IssueCategories.AsNoTracking().CountAsync(cancellationToken);
        var auditLogsCount = await context.AuditLogs.AsNoTracking().CountAsync(cancellationToken);
        var sequenceCountersCount = await context.SequenceCounters.AsNoTracking().CountAsync(cancellationToken);
        var caseActionsCount = await context.CaseActions.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);
        var businessActivitiesCount = await context.BusinessActivities.AsNoTracking().CountAsync(cancellationToken);
        var meterCodesCount = await context.MeterCodes.AsNoTracking().CountAsync(cancellationToken);
        var meterFaultTypesCount = await context.MeterFaultTypes.AsNoTracking().CountAsync(cancellationToken);
        var tamperingTypesCount = await context.TamperingTypes.AsNoTracking().CountAsync(cancellationToken);
        var caseMeterFaultsCount = await context.CaseMeterFaults.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);
        var caseMeterReadingErrorsCount = await context.CaseMeterReadingErrors.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);
        var caseMeterTamperingsCount = await context.CaseMeterTamperings.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);
        var caseSubscriberTransfersCount = await context.CaseSubscriberTransfers.IgnoreQueryFilters().AsNoTracking().CountAsync(cancellationToken);

        var dbPath = DatabasePathResolver.ResolveDatabasePath(_settingsService.GetDatabasePath());
        long dbFileSizeBytes = SafeGetFileLength(dbPath);
        long walFileSizeBytes = SafeGetFileLength(dbPath + "-wal");

        return new
        {
            generatedAtUtc,
            appVersion,
            dotnetRuntime = RuntimeInformation.FrameworkDescription,
            clrVersion = Environment.Version.ToString(),
            osDescription = RuntimeInformation.OSDescription,
            osArchitecture = RuntimeInformation.OSArchitecture.ToString(),
            processArchitecture = RuntimeInformation.ProcessArchitecture.ToString(),
            storageMode = DatabasePathResolver.IsPortableMode ? "Portable" : "Standard",
            appliedMigrationsCount = appliedMigrations.Count,
            appliedMigrations,
            databaseFileSizeBytes = dbFileSizeBytes,
            walFileSizeBytes = walFileSizeBytes,
            tableRowCounts = new
            {
                casesActive,
                casesSoftDeleted,
                customers = customersCount,
                correspondencesActive,
                correspondencesSoftDeleted,
                attachments = attachmentsCount,
                employees = employeesCount,
                issueCategories = categoriesCount,
                auditLogs = auditLogsCount,
                sequenceCounters = sequenceCountersCount,
                caseActions = caseActionsCount,
                businessActivities = businessActivitiesCount,
                meterCodes = meterCodesCount,
                meterFaultTypes = meterFaultTypesCount,
                tamperingTypes = tamperingTypesCount,
                caseMeterFaults = caseMeterFaultsCount,
                caseMeterReadingErrors = caseMeterReadingErrorsCount,
                caseMeterTamperings = caseMeterTamperingsCount,
                caseSubscriberTransfers = caseSubscriberTransfersCount
            }
        };
    }

    private object BuildSanitizedSettingsSnapshot()
    {
        return new
        {
            attachmentManagementMode = _settingsService.GetAttachmentManagementMode(),
            hasCustomAttachmentsFolder = !string.IsNullOrWhiteSpace(_settingsService.GetCustomAttachmentsFolder()),
            organizeByDate = _settingsService.GetOrganizeByDate(),
            showNotifications = _settingsService.GetShowNotifications(),
            language = _settingsService.GetLanguage(),
            autoBackup = _settingsService.GetAutoBackup(),
            backupCount = _settingsService.GetBackupCount(),
            backupRetentionDays = _settingsService.GetBackupRetention(),
            weeklyBackupRetentionWeeks = _settingsService.GetWeeklyBackupRetentionWeeks(),
            hasSecondaryBackupFolder = !string.IsNullOrWhiteSpace(_settingsService.GetSecondaryBackupFolder()),
            lastSuccessfulBackupUtc = _settingsService.GetLastSuccessfulBackupUtc(),
            lastSecondaryBackupUtc = _settingsService.GetLastSecondaryBackupUtc(),
            hasLastBackupFailure = !string.IsNullOrWhiteSpace(_settingsService.GetLastBackupFailureMessage()),
            hasLastSecondaryBackupFailure = !string.IsNullOrWhiteSpace(_settingsService.GetLastSecondaryBackupFailureMessage())
        };
    }

    private int WriteSanitizedLogs(
        ZipArchive archive,
        List<string> includedEntries,
        CancellationToken cancellationToken)
    {
        var logsDir = _loggingService?.LogDirectory ?? DatabasePathResolver.LogsPath;
        if (string.IsNullOrWhiteSpace(logsDir) || !Directory.Exists(logsDir))
        {
            return 0;
        }

        var pathsToRedact = new List<string>
        {
            DatabasePathResolver.DataRootPath,
            DatabasePathResolver.AppBaseDirectory,
            DatabasePathResolver.LogsPath,
            DatabasePathResolver.BackupsPath,
            DatabasePathResolver.AttachmentsPath,
            _fileManagerService.GetManagedAttachmentsBasePath(),
            _settingsService.GetCustomAttachmentsFolder(),
            _settingsService.GetSecondaryBackupFolder(),
            _settingsService.GetDatabasePath(),
            logsDir
        };

        var logFiles = new DirectoryInfo(logsDir)
            .EnumerateFiles("*.log", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Take(MaxLogFilesIncluded)
            .ToList();

        int includedCount = 0;
        long totalBytesWritten = 0;

        foreach (var file in logFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (totalBytesWritten >= MaxTotalLogBytes)
            {
                break;
            }

            try
            {
                var remainingBudget = (int)Math.Min(MaxPerLogFileBytes, MaxTotalLogBytes - totalBytesWritten);
                if (remainingBudget <= 0)
                {
                    break;
                }

                string rawText = ReadTailTextSafely(file.FullName, remainingBudget, out bool wasTruncated);
                string sanitizedText = SupportBundleSanitizer.SanitizeLogText(rawText, pathsToRedact);
                if (wasTruncated)
                {
                    sanitizedText = "[... تم اختصار بداية السجل حفاظاً على حجم حزمة الدعم ...]" + Environment.NewLine + sanitizedText;
                }

                string safeFileName = Path.GetFileName(file.Name);
                string entryName = $"logs/{safeFileName}";
                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                var utf8Bytes = Encoding.UTF8.GetBytes(sanitizedText);

                using (var entryStream = entry.Open())
                {
                    entryStream.Write(utf8Bytes, 0, utf8Bytes.Length);
                }

                totalBytesWritten += utf8Bytes.Length;
                includedEntries.Add(entryName);
                includedCount++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _loggingService?.LogWarning($"Support bundle skipped unreadable log file '{file.Name}': {ex.Message}");
            }
        }

        return includedCount;
    }

    private static string ReadTailTextSafely(string filePath, int maxBytes, out bool wasTruncated)
    {
        wasTruncated = false;
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length > maxBytes)
        {
            wasTruncated = true;
            stream.Seek(-maxBytes, SeekOrigin.End);
        }

        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        var text = reader.ReadToEnd();
        if (wasTruncated)
        {
            // Align cleanly to the next full line after mid-file seek
            int newlineIdx = text.IndexOf('\n');
            if (newlineIdx >= 0 && newlineIdx + 1 < text.Length)
            {
                text = text[(newlineIdx + 1)..];
            }
        }

        return text;
    }

    private static void WriteJsonEntry(ZipArchive archive, string entryName, object data, DateTime timestampUtc)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        if (timestampUtc.Year >= 1980 && timestampUtc.Year <= 2107)
        {
            entry.LastWriteTime = timestampUtc;
        }

        var json = JsonSerializer.Serialize(data, PrettyJsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        using var stream = entry.Open();
        stream.Write(bytes, 0, bytes.Length);
    }

    private static void VerifyBundleContainsZeroForbiddenEntries(string zipPath)
    {
        using var fs = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        foreach (var entry in archive.Entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith(".db", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(name), "settings.json", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(Path.GetFileName(name), DatabasePathResolver.PortableModeMarkerFileName, StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Attachments/", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith("Backups/", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"تم رفض إدراج ملف محظور داخل حزمة الدعم الفني: {name}");
            }
        }
    }

    private async Task TryWriteAuditLogAsync(SupportBundleResult result, CancellationToken cancellationToken)
    {
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);
            var performer = await ResolveAuditPerformerAsync(context, cancellationToken);
            if (!performer.EmployeeId.HasValue)
            {
                return;
            }

            var payload = new
            {
                bundleFileName = Path.GetFileName(result.ZipFilePath),
                sizeBytes = result.SizeBytes,
                includedLogFilesCount = result.IncludedLogFilesCount,
                totalEntriesCount = result.TotalEntriesCount
            };

            context.AuditLogs.Add(new AuditLog
            {
                CaseId = null,
                ActionType = "SupportBundleExported",
                ActionDescription = $"توليد حزمة دعم فني منقّاة ({Path.GetFileName(result.ZipFilePath)}، {result.TotalEntriesCount} ملفات)",
                PerformedById = performer.EmployeeId.Value,
                PerformedBy = null!,
                PerformedByName = performer.EmployeeName,
                Timestamp = _timeProvider.GetLocalNow().DateTime,
                OldValues = null,
                NewValues = JsonSerializer.Serialize(payload, CompactAuditJsonOptions)
            });

            await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _loggingService?.LogWarning($"Support bundle generated, but writing audit log failed: {ex.Message}");
        }
    }

    private async Task<(int? EmployeeId, string? EmployeeName)> ResolveAuditPerformerAsync(
        AppDbContext context,
        CancellationToken cancellationToken)
    {
        var sessionUser = _currentUserSession.CurrentUser;
        if (sessionUser != null && sessionUser.Id > 0)
        {
            var emp = await context.Employees
                .AsNoTracking()
                .Where(e => e.Id == sessionUser.Id)
                .Select(e => new { e.Id, e.Name })
                .FirstOrDefaultAsync(cancellationToken);

            if (emp != null)
            {
                return (emp.Id, emp.Name);
            }
        }

        var fallback = await context.Employees
            .AsNoTracking()
            .OrderByDescending(e => e.IsActive)
            .ThenBy(e => e.Id)
            .Select(e => new { e.Id, e.Name })
            .FirstOrDefaultAsync(cancellationToken);

        return fallback != null ? (fallback.Id, fallback.Name) : (null, null);
    }

    private static long SafeGetFileLength(string path)
    {
        try
        {
            return File.Exists(path) ? new FileInfo(path).Length : 0L;
        }
        catch
        {
            return 0L;
        }
    }
}
