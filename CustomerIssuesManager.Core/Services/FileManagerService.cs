using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Services
{
    public class FileManagerService : IFileManagerService
    {
        public const int DefaultBackupCleanupDays = 30;
        public const long LargeAttachmentWarningThresholdBytes = 25L * 1024L * 1024L;
        private const int AsyncCopyBufferSizeBytes = 81920;
        private const long BytesPerKilobyte = 1024L;
        private const long BytesPerMegabyte = 1024L * 1024L;
        private const long BytesPerGigabyte = 1024L * 1024L * 1024L;

        private static readonly HashSet<string> CompressibleImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".png", ".jpg", ".jpeg", ".bmp", ".tif", ".tiff"
        };

        public static bool IsLargeAttachment(long fileSizeBytes) =>
            fileSizeBytes > LargeAttachmentWarningThresholdBytes;

        public static bool IsCompressibleImageExtension(string? pathOrExtension)
        {
            if (string.IsNullOrWhiteSpace(pathOrExtension))
            {
                return false;
            }

            var ext = Path.GetExtension(pathOrExtension.Trim());
            if (string.IsNullOrWhiteSpace(ext) && pathOrExtension.Trim().StartsWith(".", StringComparison.Ordinal))
            {
                ext = pathOrExtension.Trim();
            }

            return !string.IsNullOrWhiteSpace(ext) && CompressibleImageExtensions.Contains(ext);
        }

        private readonly string _defaultAttachmentsBasePath;
        private readonly ISettingsService? _settingsService;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly Action<string>? _openPathAction;
        private readonly TimeProvider _timeProvider;
        private string _attachmentManagementMode = SettingsService.DefaultAttachmentMode;
        private string _customAttachmentsFolder = "";
        private bool _organizeByDate = true;

        public FileManagerService(
            string attachmentsBasePath = "Attachments",
            ICurrentUserSession? currentUserSession = null,
            TimeProvider? timeProvider = null)
        {
            _defaultAttachmentsBasePath = ResolveBasePath(attachmentsBasePath);
            _settingsService = null;
            _currentUserSession = currentUserSession;
            _timeProvider = timeProvider ?? TimeProvider.System;
            EnsureBaseDirectory();
        }

        internal FileManagerService(
            string attachmentsBasePath,
            Action<string>? openPathAction,
            ICurrentUserSession? currentUserSession = null,
            TimeProvider? timeProvider = null)
            : this(attachmentsBasePath, currentUserSession, timeProvider)
        {
            _openPathAction = openPathAction;
        }

        [ActivatorUtilitiesConstructor]
        public FileManagerService(
            ISettingsService settingsService,
            ICurrentUserSession currentUserSession,
            string defaultAttachmentsBasePath = "Attachments",
            TimeProvider? timeProvider = null)
            : this(settingsService, defaultAttachmentsBasePath, currentUserSession, requireSession: true, timeProvider: timeProvider)
        {
        }

        public FileManagerService(
            ISettingsService settingsService,
            string defaultAttachmentsBasePath = "Attachments",
            TimeProvider? timeProvider = null)
            : this(settingsService, defaultAttachmentsBasePath, currentUserSession: null, requireSession: false, timeProvider: timeProvider)
        {
        }

        private FileManagerService(
            ISettingsService settingsService,
            string defaultAttachmentsBasePath,
            ICurrentUserSession? currentUserSession,
            bool requireSession,
            TimeProvider? timeProvider = null)
        {
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
            if (requireSession && currentUserSession == null)
            {
                throw new ArgumentNullException(nameof(currentUserSession));
            }

            _currentUserSession = currentUserSession;
            _timeProvider = timeProvider ?? TimeProvider.System;
            _defaultAttachmentsBasePath = ResolveBasePath(defaultAttachmentsBasePath);
            try
            {
                EnsureBaseDirectory();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Warning ensuring attachments base directory: {ex.Message}");
            }
        }

        public static string ResolveBasePath(string? path, string defaultRelativeFolder = DatabasePathResolver.DefaultAttachmentsFolderName)
        {
            return DatabasePathResolver.ResolveAttachmentsDirectory(path, baseDirectory: null, defaultRelativeFolder);
        }

        public static bool IsCopyModeDefault(string? attachmentManagementMode)
        {
            if (string.IsNullOrWhiteSpace(attachmentManagementMode))
                return true;

            var normalized = attachmentManagementMode.Trim();
            if (normalized.Equals("KeepOriginal", StringComparison.OrdinalIgnoreCase) ||
                normalized.Equals("Link", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        public bool IsCopyMode(string? attachmentManagementMode) => IsCopyModeDefault(attachmentManagementMode);

        public string GetManagedAttachmentsBasePath()
        {
            if (_settingsService != null)
            {
                var configuredFolder = _settingsService.GetCustomAttachmentsFolder();
                if (!string.IsNullOrWhiteSpace(configuredFolder))
                {
                    return ResolveBasePath(configuredFolder);
                }
            }

            if (!string.IsNullOrWhiteSpace(_customAttachmentsFolder))
            {
                return ResolveBasePath(_customAttachmentsFolder);
            }

            return _defaultAttachmentsBasePath;
        }

        public void EnsureBaseDirectory()
        {
            string basePath = GetManagedAttachmentsBasePath();
            if (!Directory.Exists(basePath))
                Directory.CreateDirectory(basePath);
        }

        public string CreateCaseFolder(int caseId)
        {
            string caseFolder = Path.Combine(GetManagedAttachmentsBasePath(), $"Case_{caseId}");
            if (!Directory.Exists(caseFolder))
                Directory.CreateDirectory(caseFolder);
            return caseFolder;
        }

        public string CopyFileToCaseFolder(string sourcePath, int caseId, string description = "")
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
                return string.Empty;

            string caseFolder = CreateCaseFolder(caseId);
            string fileName = Path.GetFileName(sourcePath);
            string destPath = Path.Combine(caseFolder, fileName);

            // Avoid overwriting existing files (including same-second collisions)
            if (File.Exists(destPath))
            {
                string nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
                string extension = Path.GetExtension(fileName);
                string timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyyMMdd_HHmmss");
                destPath = Path.Combine(caseFolder, $"{nameWithoutExt}_{timestamp}{extension}");

                int counter = 1;
                while (File.Exists(destPath))
                {
                    destPath = Path.Combine(caseFolder, $"{nameWithoutExt}_{timestamp}_{counter}{extension}");
                    counter++;
                }
            }

            try
            {
                File.Copy(sourcePath, destPath, overwrite: false);
                return Path.GetFullPath(destPath);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error copying file from {sourcePath} to {destPath}: {ex.Message}");
                throw new InvalidOperationException($"فشل في نسخ الملف: {ex.Message}", ex);
            }
        }

        public string ResolveAttachmentPath(string? storedPath)
        {
            return ResolveAttachmentPathStatic(storedPath, GetManagedAttachmentsBasePath(), _defaultAttachmentsBasePath);
        }

        internal static string ResolveAttachmentPathStatic(
            string? storedPath,
            string managedBasePath,
            string defaultBasePath)
        {
            if (string.IsNullOrWhiteSpace(storedPath))
                return string.Empty;

            string trimmedPath = storedPath.Trim();

            if (!Path.IsPathFullyQualified(trimmedPath))
            {
                if (!TryNormalizeSafeRelativeAttachmentPath(trimmedPath, out string relativeUnderAttachments))
                {
                    return string.Empty;
                }

                string primaryCandidate = Path.GetFullPath(Path.Combine(managedBasePath, relativeUnderAttachments));
                if (!IsPathInsideDirectory(primaryCandidate, managedBasePath))
                {
                    return string.Empty;
                }

                if (File.Exists(primaryCandidate))
                {
                    return primaryCandidate;
                }

                if (!string.IsNullOrWhiteSpace(defaultBasePath) &&
                    !string.Equals(Path.GetFullPath(managedBasePath), Path.GetFullPath(defaultBasePath), StringComparison.OrdinalIgnoreCase))
                {
                    string fallbackCandidate = Path.GetFullPath(Path.Combine(defaultBasePath, relativeUnderAttachments));
                    if (IsPathInsideDirectory(fallbackCandidate, defaultBasePath) && File.Exists(fallbackCandidate))
                    {
                        return fallbackCandidate;
                    }
                }

                return primaryCandidate;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(trimmedPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return string.Empty;
            }

            // In Standard Mode, if a legacy absolute path points inside AppBaseDirectory\Attachments\Case_<id>\...,
            // prefer the migrated copy inside the active managed Attachments directory so it remains writable/managed
            // even while original legacy files stay untouched in a read-only installation folder.
            if (!DatabasePathResolver.IsPortableMode)
            {
                var legacyAttachmentsRoot = DatabasePathResolver.GetDefaultAttachmentsDirectory(DatabasePathResolver.AppBaseDirectory);
                if (IsPathInsideDirectory(fullPath, legacyAttachmentsRoot) &&
                    TryExtractLegacyManagedRelativeSuffix(fullPath, out string migratedRelative))
                {
                    string migratedPrimary = Path.GetFullPath(Path.Combine(managedBasePath, migratedRelative));
                    if (IsPathInsideDirectory(migratedPrimary, managedBasePath) && File.Exists(migratedPrimary))
                    {
                        return migratedPrimary;
                    }

                    if (!string.IsNullOrWhiteSpace(defaultBasePath) &&
                        !string.Equals(Path.GetFullPath(managedBasePath), Path.GetFullPath(defaultBasePath), StringComparison.OrdinalIgnoreCase))
                    {
                        string migratedFallback = Path.GetFullPath(Path.Combine(defaultBasePath, migratedRelative));
                        if (IsPathInsideDirectory(migratedFallback, defaultBasePath) && File.Exists(migratedFallback))
                        {
                            return migratedFallback;
                        }
                    }
                }
            }

            if (File.Exists(fullPath))
            {
                return fullPath;
            }

            // Portability fallback: if a legacy absolute path under .../Attachments/Case_<id>/... was moved to another drive/folder
            if (TryExtractLegacyManagedRelativeSuffix(fullPath, out string legacyRelative))
            {
                string relocatedPrimary = Path.GetFullPath(Path.Combine(managedBasePath, legacyRelative));
                if (IsPathInsideDirectory(relocatedPrimary, managedBasePath) && File.Exists(relocatedPrimary))
                {
                    return relocatedPrimary;
                }

                if (!string.IsNullOrWhiteSpace(defaultBasePath) &&
                    !string.Equals(Path.GetFullPath(managedBasePath), Path.GetFullPath(defaultBasePath), StringComparison.OrdinalIgnoreCase))
                {
                    string relocatedFallback = Path.GetFullPath(Path.Combine(defaultBasePath, legacyRelative));
                    if (IsPathInsideDirectory(relocatedFallback, defaultBasePath) && File.Exists(relocatedFallback))
                    {
                        return relocatedFallback;
                    }
                }
            }

            return fullPath;
        }

        public string ToStoredManagedPath(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return string.Empty;

            string trimmedPath = filePath.Trim();

            if (!Path.IsPathFullyQualified(trimmedPath))
            {
                if (TryNormalizeSafeRelativeAttachmentPath(trimmedPath, out string relativeNormalized) &&
                    IsManagedRelativeSubpath(relativeNormalized))
                {
                    return relativeNormalized;
                }

                return trimmedPath;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(trimmedPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return trimmedPath;
            }

            string managedBase = GetManagedAttachmentsBasePath();
            if (IsPathInsideDirectory(fullPath, managedBase))
            {
                return Path.GetRelativePath(managedBase, fullPath).Replace('\\', '/');
            }

            if (IsPathInsideDirectory(fullPath, _defaultAttachmentsBasePath))
            {
                return Path.GetRelativePath(_defaultAttachmentsBasePath, fullPath).Replace('\\', '/');
            }

            return trimmedPath;
        }

        public bool IsManagedAttachmentPath(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return false;

            string trimmedPath = filePath.Trim();
            if (!Path.IsPathFullyQualified(trimmedPath))
            {
                if (!TryNormalizeSafeRelativeAttachmentPath(trimmedPath, out string normalizedRelative))
                {
                    return false;
                }

                if (!IsManagedRelativeSubpath(normalizedRelative))
                {
                    return false;
                }

                string resolved = ResolveAttachmentPath(trimmedPath);
                if (string.IsNullOrWhiteSpace(resolved))
                {
                    return false;
                }

                return IsPathInsideDirectory(resolved, GetManagedAttachmentsBasePath()) ||
                       IsPathInsideDirectory(resolved, _defaultAttachmentsBasePath);
            }

            string normalizedFilePath;
            try
            {
                normalizedFilePath = Path.GetFullPath(trimmedPath);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }

            if (IsPathInsideDirectory(normalizedFilePath, GetManagedAttachmentsBasePath()))
                return true;

            if (IsPathInsideDirectory(normalizedFilePath, _defaultAttachmentsBasePath))
                return true;

            // Legacy absolute attachment path migrated from AppBaseDirectory\Attachments into the active managed folder
            if (!DatabasePathResolver.IsPortableMode)
            {
                var legacyAttachmentsRoot = DatabasePathResolver.GetDefaultAttachmentsDirectory(DatabasePathResolver.AppBaseDirectory);
                if (IsPathInsideDirectory(normalizedFilePath, legacyAttachmentsRoot))
                {
                    var resolved = ResolveAttachmentPath(trimmedPath);
                    if (!string.IsNullOrWhiteSpace(resolved) &&
                        (IsPathInsideDirectory(resolved, GetManagedAttachmentsBasePath()) ||
                         IsPathInsideDirectory(resolved, _defaultAttachmentsBasePath)))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public bool DeleteManagedFile(string? filePath)
        {
            if (!IsManagedAttachmentPath(filePath))
                return false;

            string resolvedPath = ResolveAttachmentPath(filePath);
            if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
                return false;

            if (!IsPathInsideDirectory(resolvedPath, GetManagedAttachmentsBasePath()) &&
                !IsPathInsideDirectory(resolvedPath, _defaultAttachmentsBasePath))
            {
                return false;
            }

            File.Delete(resolvedPath);
            return true;
        }

        public bool DeleteManagedCaseFolder(int caseId, out List<string> warnings)
        {
            warnings = new List<string>();
            if (caseId <= 0)
            {
                return false;
            }

            var expectedFolderName = $"Case_{caseId}";
            var candidateFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var primaryBase = GetManagedAttachmentsBasePath();
            if (!string.IsNullOrWhiteSpace(primaryBase))
            {
                var primaryCaseFolder = Path.GetFullPath(Path.Combine(primaryBase, expectedFolderName));
                if (IsPathInsideDirectory(primaryCaseFolder, primaryBase) &&
                    string.Equals(Path.GetFileName(primaryCaseFolder), expectedFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    candidateFolders.Add(primaryCaseFolder);
                }
            }

            if (!string.IsNullOrWhiteSpace(_defaultAttachmentsBasePath))
            {
                var defaultCaseFolder = Path.GetFullPath(Path.Combine(_defaultAttachmentsBasePath, expectedFolderName));
                if (IsPathInsideDirectory(defaultCaseFolder, _defaultAttachmentsBasePath) &&
                    string.Equals(Path.GetFileName(defaultCaseFolder), expectedFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    candidateFolders.Add(defaultCaseFolder);
                }
            }

            var deletedAny = false;
            foreach (var caseFolder in candidateFolders)
            {
                if (!Directory.Exists(caseFolder))
                {
                    continue;
                }

                foreach (var file in Directory.EnumerateFiles(caseFolder, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        File.Delete(file);
                        deletedAny = true;
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        warnings.Add($"تعذر حذف الملف '{Path.GetFileName(file)}' من مجلد {expectedFolderName}: {ex.Message}");
                    }
                }

                try
                {
                    Directory.Delete(caseFolder, recursive: true);
                    deletedAny = true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // If folder still contains a locked file, record warning only if not already captured
                    if (warnings.Count == 0)
                    {
                        warnings.Add($"تعذر حذف مجلد المرفقات '{expectedFolderName}': {ex.Message}");
                    }
                }
            }

            return deletedAny;
        }

        private static bool TryNormalizeSafeRelativeAttachmentPath(string rawPath, out string normalizedRelative)
        {
            normalizedRelative = string.Empty;
            if (string.IsNullOrWhiteSpace(rawPath))
                return false;

            if (rawPath.IndexOf('\0') >= 0 || rawPath.Contains(':', StringComparison.Ordinal))
                return false;

            string normalized = rawPath.Trim().Replace('\\', '/');
            if (normalized.StartsWith("/", StringComparison.Ordinal))
                return false;

            var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                return false;

            foreach (var seg in segments)
            {
                if (seg == "." || seg == "..")
                    return false;
            }

            // Strip optional leading "Attachments/" folder segment for unified Case_<id>/... resolution
            if (segments.Length >= 2 &&
                string.Equals(segments[0], DatabasePathResolver.DefaultAttachmentsFolderName, StringComparison.OrdinalIgnoreCase))
            {
                normalizedRelative = string.Join("/", segments.Skip(1));
                return true;
            }

            normalizedRelative = string.Join("/", segments);
            return true;
        }

        private static bool IsManagedRelativeSubpath(string normalizedRelative)
        {
            if (string.IsNullOrWhiteSpace(normalizedRelative))
                return false;

            var slashIndex = normalizedRelative.IndexOf('/');
            if (slashIndex <= 5 || slashIndex >= normalizedRelative.Length - 1)
                return false;

            var firstSegment = normalizedRelative[..slashIndex];
            if (!firstSegment.StartsWith("Case_", StringComparison.OrdinalIgnoreCase))
                return false;

            var idPart = firstSegment[5..];
            return idPart.Length > 0 && idPart.All(char.IsAsciiDigit);
        }

        private static bool TryExtractLegacyManagedRelativeSuffix(string fullPath, out string relativeSuffix)
        {
            relativeSuffix = string.Empty;
            if (string.IsNullOrWhiteSpace(fullPath) || fullPath.Contains("..", StringComparison.Ordinal))
                return false;

            string normalized = fullPath.Replace('\\', '/');
            string marker = $"/{DatabasePathResolver.DefaultAttachmentsFolderName}/Case_";
            int idx = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;

            string candidate = normalized[(idx + DatabasePathResolver.DefaultAttachmentsFolderName.Length + 2)..];
            if (TryNormalizeSafeRelativeAttachmentPath(candidate, out string safeRelative) &&
                IsManagedRelativeSubpath(safeRelative))
            {
                relativeSuffix = safeRelative;
                return true;
            }

            return false;
        }

        public Task<ManagedAttachmentsFolderMoveResult> MigrateManagedAttachmentsDirectoryAsync(
            string previousBasePath,
            string newBasePath,
            CancellationToken cancellationToken = default)
        {
            _currentUserSession?.EnsureAdmin();

            return Task.Run(() =>
            {
                var result = new ManagedAttachmentsFolderMoveResult();
                if (string.IsNullOrWhiteSpace(previousBasePath) || string.IsNullOrWhiteSpace(newBasePath))
                {
                    return result;
                }

                string fullPrev = Path.GetFullPath(previousBasePath.Trim());
                string fullNew = Path.GetFullPath(newBasePath.Trim());

                if (string.Equals(
                        fullPrev.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        fullNew.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return result;
                }

                if (SettingsService.IsSameOrAncestorPath(fullPrev, fullNew) ||
                    SettingsService.IsSameOrAncestorPath(fullNew, fullPrev))
                {
                    throw new InvalidOperationException(
                        "لا يمكن نقل مجلد المرفقات إلى مجلد فرعي داخله أو إلى مجلد أب يحتوي عليه.");
                }

                if (!Directory.Exists(fullPrev))
                {
                    return result;
                }

                Directory.CreateDirectory(fullNew);

                foreach (var caseDir in Directory.EnumerateDirectories(fullPrev, "Case_*", SearchOption.TopDirectoryOnly))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var caseDirName = Path.GetFileName(caseDir);
                    foreach (var srcFile in Directory.EnumerateFiles(caseDir, "*", SearchOption.AllDirectories))
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        var relativeInsideCase = Path.GetRelativePath(caseDir, srcFile);
                        var destFile = Path.Combine(fullNew, caseDirName, relativeInsideCase);
                        var destDir = Path.GetDirectoryName(destFile);
                        string? tempDestFile = null;

                        try
                        {
                            if (!string.IsNullOrWhiteSpace(destDir))
                            {
                                Directory.CreateDirectory(destDir);
                            }

                            if (File.Exists(destFile))
                            {
                                result.SkippedExistingCount++;
                                continue;
                            }

                            // Atomic same-directory .tmp -> File.Move so interrupted copies never leave truncated destination files
                            tempDestFile = Path.Combine(
                                destDir ?? fullNew,
                                $".{Path.GetFileName(destFile)}.{Guid.NewGuid():N}.tmp");
                            File.Copy(srcFile, tempDestFile, overwrite: true);
                            File.Move(tempDestFile, destFile, overwrite: false);
                            tempDestFile = null;

                            try
                            {
                                File.Delete(srcFile);
                            }
                            catch (Exception deleteEx)
                            {
                                // Destination copy succeeded; record non-fatal note if source is locked
                                result.FailedFiles.Add($"{caseDirName}/{relativeInsideCase} (تم النسخ لكن تعذر حذف النسخة القديمة: {deleteEx.Message})");
                                result.MovedFilesCount++;
                                continue;
                            }

                            result.MovedFilesCount++;
                        }
                        catch (Exception ex)
                        {
                            result.FailedFiles.Add($"{caseDirName}/{relativeInsideCase}: {ex.Message}");
                        }
                        finally
                        {
                            if (!string.IsNullOrWhiteSpace(tempDestFile) && File.Exists(tempDestFile))
                            {
                                try
                                {
                                    File.Delete(tempDestFile);
                                }
                                catch
                                {
                                    // Best-effort cleanup of temp file
                                }
                            }
                        }
                    }

                    // Remove source Case_* directory if now completely empty
                    try
                    {
                        if (!Directory.EnumerateFileSystemEntries(caseDir).Any())
                        {
                            Directory.Delete(caseDir, recursive: false);
                        }
                    }
                    catch
                    {
                        // Best-effort cleanup of empty source folder
                    }
                }

                return result;
            }, cancellationToken);
        }

        private static bool IsPathInsideDirectory(string normalizedFilePath, string directoryPath)
        {
            if (string.IsNullOrWhiteSpace(directoryPath))
                return false;

            string normalizedRoot;
            try
            {
                normalizedRoot = Path.GetFullPath(directoryPath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }

            return normalizedFilePath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase) &&
                   normalizedFilePath.Length > normalizedRoot.Length;
        }

        public OperationResult OpenFile(string filePath)
        {
            string resolvedPath = ResolveAttachmentPath(filePath);
            if (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
            {
                try
                {
                    if (_openPathAction != null)
                    {
                        _openPathAction(resolvedPath);
                    }
                    else
                    {
                        Process.Start(new ProcessStartInfo(resolvedPath) { UseShellExecute = true });
                    }

                    return OperationResult.Success();
                }
                catch (Exception ex)
                {
                    return OperationResult.Failure(
                        $"تعذر فتح الملف:\n{ex.Message}",
                        "خطأ في فتح الملف");
                }
            }

            return OperationResult.Warning(
                "الملف غير موجود في المسار المحفوظ. قد يكون قد حُذف أو نُقل أو كان محفوظاً على وسيط تخزين خارجي غير متصل حالياً.",
                "الملف غير موجود");
        }

        public string GetCaseFolderPath(int caseId)
        {
            return Path.GetFullPath(Path.Combine(GetManagedAttachmentsBasePath(), $"Case_{caseId}"));
        }

        public bool CaseFolderExists(int caseId)
        {
            if (caseId <= 0)
                return false;

            string caseFolder = GetCaseFolderPath(caseId);
            return Directory.Exists(caseFolder);
        }

        public bool TryOpenCaseFolder(int caseId, out string? errorMessage)
        {
            if (caseId <= 0)
            {
                errorMessage = "لا يوجد مجلد محفوظ لهذه القضية حالياً لأنها لم تُحفظ بعد.";
                return false;
            }

            string caseFolder = GetCaseFolderPath(caseId);
            if (!Directory.Exists(caseFolder))
            {
                errorMessage = $"مجلد مرفقات القضية رقم {caseId} غير موجود حالياً على الجهاز (لم يتم نسخ أي مرفقات لهذه القضية بعد).";
                return false;
            }

            try
            {
                if (_openPathAction != null)
                {
                    _openPathAction(caseFolder);
                }
                else
                {
                    Process.Start(new ProcessStartInfo(caseFolder) { UseShellExecute = true });
                }

                errorMessage = null;
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = $"فشل في فتح مجلد القضية:\n{ex.Message}";
                return false;
            }
        }

        public OperationResult OpenCaseFolder(int caseId)
        {
            if (TryOpenCaseFolder(caseId, out var errorMessage))
            {
                return OperationResult.Success();
            }

            var message = errorMessage ?? "مجلد مرفقات القضية غير موجود حالياً على الجهاز.";
            return OperationResult.Warning(message, "مجلد القضية غير موجود");
        }

        public FileInfo? GetFileInfo(string filePath)
        {
            string resolvedPath = ResolveAttachmentPath(filePath);
            if (!string.IsNullOrWhiteSpace(resolvedPath) && File.Exists(resolvedPath))
                return new FileInfo(resolvedPath);
            return null;
        }

        public string GetFileType(string fileName)
        {
            var extension = Path.GetExtension(fileName).ToLowerInvariant();
            return extension switch
            {
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" => "صورة",
                ".pdf" => "PDF",
                ".doc" or ".docx" => "Word",
                ".xls" or ".xlsx" => "Excel",
                ".txt" => "نص",
                ".zip" or ".rar" => "مضغوط",
                _ => "آخر"
            };
        }

        public string FormatFileSize(long bytes) => FormatFileSizeBytes(bytes);

        public static string FormatFileSizeBytes(long bytes)
        {
            return bytes switch
            {
                < BytesPerKilobyte => $"{bytes} بايت",
                < BytesPerMegabyte => $"{bytes / (double)BytesPerKilobyte:F1} كيلوبايت",
                < BytesPerGigabyte => $"{bytes / (double)BytesPerMegabyte:F1} ميجابايت",
                _ => $"{bytes / (double)BytesPerGigabyte:F1} جيجابايت"
            };
        }

        public async Task<string> CopyAttachmentAsync(string sourcePath, int caseId)
        {
            return await CopyFileToCaseFolderAsync(sourcePath, caseId);
        }

        public async Task<string> CopyFileToCaseFolderAsync(
            string sourcePath,
            int caseId,
            IProgress<long>? bytesProgress = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
            {
                return string.Empty;
            }

            cancellationToken.ThrowIfCancellationRequested();

            string caseFolder = CreateCaseFolder(caseId);
            string fileName = Path.GetFileName(sourcePath);
            string destPath = BuildCollisionSafeCaseFilePath(caseFolder, fileName);
            string tempPath = Path.Combine(caseFolder, $".{Path.GetFileName(destPath)}.{Guid.NewGuid():N}.tmp");

            try
            {
                var buffer = new byte[AsyncCopyBufferSizeBytes];
                long copiedBytes = 0;

                await using (var sourceStream = new FileStream(
                    sourcePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite,
                    bufferSize: AsyncCopyBufferSizeBytes,
                    FileOptions.Asynchronous | FileOptions.SequentialScan))
                await using (var tempStream = new FileStream(
                    tempPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: AsyncCopyBufferSizeBytes,
                    FileOptions.Asynchronous))
                {
                    int bytesRead;
                    while ((bytesRead = await sourceStream.ReadAsync(buffer.AsMemory(0, buffer.Length), cancellationToken)) > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        await tempStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken);
                        copiedBytes += bytesRead;
                        bytesProgress?.Report(copiedBytes);
                    }

                    await tempStream.FlushAsync(cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();

                // Re-check collision just before atomic move in case another copy claimed the same name
                if (File.Exists(destPath))
                {
                    destPath = BuildCollisionSafeCaseFilePath(caseFolder, fileName);
                }

                File.Move(tempPath, destPath, overwrite: false);
                return Path.GetFullPath(destPath);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error copying file async from {sourcePath} to {destPath}: {ex.Message}");
                throw new InvalidOperationException($"فشل في نسخ الملف: {ex.Message}", ex);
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
                        // Best-effort cleanup of incomplete temp file
                    }
                }
            }
        }

        public async Task<AttachmentBatchCopyResult> CopyFilesToCaseFolderAsync(
            int caseId,
            IReadOnlyList<string> sourcePaths,
            IProgress<AttachmentCopyProgressInfo>? progress = null,
            CancellationToken cancellationToken = default,
            bool rollbackCopiedOnCancel = true)
        {
            ArgumentNullException.ThrowIfNull(sourcePaths);

            var validSources = new List<(string Path, string FileName, long SizeBytes)>(sourcePaths.Count);
            var failedItems = new List<AttachmentBatchCopyItemResult>();
            var succeededItems = new List<AttachmentBatchCopyItemResult>();

            foreach (var rawPath in sourcePaths)
            {
                var displayName = string.IsNullOrWhiteSpace(rawPath) ? "ملف غير معروف" : Path.GetFileName(rawPath);
                if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
                {
                    failedItems.Add(new AttachmentBatchCopyItemResult
                    {
                        SourcePath = rawPath ?? string.Empty,
                        FileName = displayName,
                        Succeeded = false,
                        ErrorMessage = "الملف غير موجود أو تعذر الوصول إليه حالياً."
                    });
                    continue;
                }

                long sizeBytes = 0;
                try
                {
                    sizeBytes = new FileInfo(rawPath).Length;
                }
                catch
                {
                    // Keep 0 if size probe fails transiently
                }

                validSources.Add((Path.GetFullPath(rawPath), displayName, sizeBytes));
            }

            long totalBytes = validSources.Sum(s => s.SizeBytes);
            int totalFiles = validSources.Count;
            long completedFilesBytes = 0;
            bool wasCancelled = false;

            try
            {
                for (int i = 0; i < validSources.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var (srcPath, fileName, fileSizeBytes) = validSources[i];
                    int fileNumber = i + 1;

                    void ReportProgress(long currentFileBytes)
                    {
                        long totalCopied = completedFilesBytes + currentFileBytes;
                        double percentage = totalBytes > 0
                            ? Math.Clamp((totalCopied * 100.0) / totalBytes, 0, 100)
                            : Math.Clamp(((fileNumber - 1) * 100.0) / Math.Max(1, totalFiles), 0, 100);

                        progress?.Report(new AttachmentCopyProgressInfo
                        {
                            CurrentFileIndex = fileNumber,
                            TotalFiles = totalFiles,
                            CurrentFileName = fileName,
                            CurrentFileBytesCopied = currentFileBytes,
                            CurrentFileTotalBytes = fileSizeBytes,
                            TotalBytesCopied = totalCopied,
                            TotalBytes = totalBytes,
                            Percentage = percentage,
                            StageMessage = $"جاري نسخ الملف ({fileNumber} من {totalFiles}): {fileName}",
                            IsIndeterminate = false
                        });
                    }

                    ReportProgress(0);

                    try
                    {
                        var perFileProgress = new Progress<long>(ReportProgress);
                        var copiedPath = await CopyFileToCaseFolderAsync(srcPath, caseId, perFileProgress, cancellationToken);
                        if (string.IsNullOrWhiteSpace(copiedPath) || !File.Exists(copiedPath))
                        {
                            failedItems.Add(new AttachmentBatchCopyItemResult
                            {
                                SourcePath = srcPath,
                                FileName = fileName,
                                Succeeded = false,
                                ErrorMessage = "فشل نسخ الملف إلى مجلد الشكوى."
                            });
                            continue;
                        }

                        var finalSize = new FileInfo(copiedPath).Length;
                        succeededItems.Add(new AttachmentBatchCopyItemResult
                        {
                            SourcePath = srcPath,
                            DestinationPath = copiedPath,
                            StoredManagedPath = ToStoredManagedPath(copiedPath),
                            FileName = Path.GetFileName(copiedPath),
                            FileSizeBytes = finalSize,
                            Succeeded = true
                        });

                        completedFilesBytes += fileSizeBytes;
                        ReportProgress(0);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failedItems.Add(new AttachmentBatchCopyItemResult
                        {
                            SourcePath = srcPath,
                            FileName = fileName,
                            Succeeded = false,
                            ErrorMessage = ex.Message
                        });
                        completedFilesBytes += fileSizeBytes;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                wasCancelled = true;
                if (rollbackCopiedOnCancel)
                {
                    foreach (var item in succeededItems)
                    {
                        try
                        {
                            DeleteManagedFile(item.DestinationPath);
                        }
                        catch
                        {
                            // Best-effort rollback of unattached batch files on cancel
                        }
                    }

                    succeededItems.Clear();
                }

                throw;
            }

            if (!wasCancelled && totalFiles > 0)
            {
                progress?.Report(new AttachmentCopyProgressInfo
                {
                    CurrentFileIndex = totalFiles,
                    TotalFiles = totalFiles,
                    CurrentFileName = validSources[^1].FileName,
                    CurrentFileBytesCopied = validSources[^1].SizeBytes,
                    CurrentFileTotalBytes = validSources[^1].SizeBytes,
                    TotalBytesCopied = totalBytes,
                    TotalBytes = totalBytes,
                    Percentage = 100,
                    StageMessage = "اكتمل نسخ الملفات بنجاح.",
                    IsIndeterminate = false
                });
            }

            return new AttachmentBatchCopyResult
            {
                CaseId = caseId,
                TotalRequested = sourcePaths.Count,
                SucceededItems = succeededItems,
                FailedItems = failedItems,
                WasCancelled = wasCancelled
            };
        }

        private string BuildCollisionSafeCaseFilePath(string caseFolder, string fileName)
        {
            string destPath = Path.Combine(caseFolder, fileName);
            if (!File.Exists(destPath))
            {
                return destPath;
            }

            string nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
            string extension = Path.GetExtension(fileName);
            string timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyyMMdd_HHmmss");
            destPath = Path.Combine(caseFolder, $"{nameWithoutExt}_{timestamp}{extension}");

            int counter = 1;
            while (File.Exists(destPath))
            {
                destPath = Path.Combine(caseFolder, $"{nameWithoutExt}_{timestamp}_{counter}{extension}");
                counter++;
            }

            return destPath;
        }

        public FileAttachmentInfo? GetAttachmentInfo(string filePath, string description = "")
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;

            try
            {
                string resolvedPath = ResolveAttachmentPath(filePath);
                if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
                    return null;

                var fileInfo = new FileInfo(resolvedPath);
                return new FileAttachmentInfo
                {
                    FileName = fileInfo.Name,
                    FilePath = fileInfo.FullName,
                    FileType = GetFileType(fileInfo.Name),
                    Description = description ?? string.Empty,
                    Size = FormatFileSize(fileInfo.Length),
                    SizeBytes = fileInfo.Length,
                    ModifiedDate = fileInfo.LastWriteTime
                };
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        public string MoveFileToCaseFolder(string sourcePath, int targetCaseId)
        {
            if (string.IsNullOrWhiteSpace(sourcePath))
                throw new ArgumentException("مسار الملف المطلوب نقله غير صالح.", nameof(sourcePath));

            if (targetCaseId <= 0)
                throw new ArgumentOutOfRangeException(nameof(targetCaseId), "رقم الشكوى المستهدفة غير صالح.");

            string normalizedSource = ResolveAttachmentPath(sourcePath);
            if (string.IsNullOrWhiteSpace(normalizedSource) || !File.Exists(normalizedSource))
                throw new FileNotFoundException(
                    "تعذر نقل المرفق لأن الملف الأصلي غير موجود حالياً في المسار المحفوظ على الجهاز.",
                    normalizedSource);

            string targetFolder = CreateCaseFolder(targetCaseId);
            string fileName = Path.GetFileName(normalizedSource);
            string destPath = Path.Combine(targetFolder, fileName);

            if (File.Exists(destPath))
            {
                string nameWithoutExt = Path.GetFileNameWithoutExtension(fileName);
                string extension = Path.GetExtension(fileName);
                string timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyyMMdd_HHmmss");
                destPath = Path.Combine(targetFolder, $"{nameWithoutExt}_{timestamp}{extension}");

                int counter = 1;
                while (File.Exists(destPath))
                {
                    destPath = Path.Combine(targetFolder, $"{nameWithoutExt}_{timestamp}_{counter}{extension}");
                    counter++;
                }
            }

            string normalizedDest = Path.GetFullPath(destPath);
            if (string.Equals(normalizedSource, normalizedDest, StringComparison.OrdinalIgnoreCase))
            {
                return normalizedDest;
            }

            try
            {
                File.Move(normalizedSource, normalizedDest, overwrite: false);
                return normalizedDest;
            }
            catch (IOException ex)
            {
                throw new IOException(
                    $"تعذر نقل الملف '{fileName}' لأنه مستخدم حالياً في برنامج آخر (مثل قارئ PDF أو Word). يرجى إغلاق الملف والمحاولة مرة أخرى.",
                    ex);
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new IOException(
                    $"تعذر نقل الملف '{fileName}' بسبب عدم توفر صلاحيات كافية أو لأن الملف مفتوح حالياً في برنامج آخر. يرجى إغلاق الملف والمحاولة مرة أخرى.",
                    ex);
            }
        }

        public bool MoveFileToCase(string sourcePath, int targetCaseId, string description = "")
        {
            if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath) || targetCaseId <= 0)
                return false;

            try
            {
                MoveFileToCaseFolder(sourcePath, targetCaseId);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error moving file: {ex.Message}");
                return false;
            }
        }

        public async Task<CaseAttachmentsZipResult> CreateCaseAttachmentsZipAsync(
            int caseId,
            IEnumerable<Attachment> attachments,
            string destinationZipPath,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(destinationZipPath))
                throw new ArgumentException("مسار حفظ الملف المضغوط غير صالح.", nameof(destinationZipPath));

            string fullDestPath = Path.GetFullPath(destinationZipPath.Trim());
            var attachmentsList = attachments?.ToList() ?? new List<Attachment>();

            if (attachmentsList.Count == 0)
            {
                return new CaseAttachmentsZipResult
                {
                    CaseId = caseId,
                    TotalAttachments = 0,
                    ArchivedCount = 0,
                    ZipPath = fullDestPath,
                    Success = false,
                    ErrorMessage = "لا توجد مرفقات مسجلة لهذه القضية للنسخ الاحتياطي."
                };
            }

            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                string tempZipPath = $"{fullDestPath}.{Guid.NewGuid():N}.tmp";
                var missingFiles = new List<string>();
                var readableCandidates = new List<(Attachment Attachment, string SourcePath)>();

                foreach (var attachment in attachmentsList)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string displayLabel = !string.IsNullOrWhiteSpace(attachment.FileName)
                        ? attachment.FileName.Trim()
                        : (attachment.FilePath?.Trim() ?? "ملف غير معروف");

                    if (string.IsNullOrWhiteSpace(attachment.FilePath))
                    {
                        missingFiles.Add(displayLabel);
                        continue;
                    }

                    string normalizedSource;
                    try
                    {
                        normalizedSource = ResolveAttachmentPath(attachment.FilePath);
                    }
                    catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                    {
                        missingFiles.Add(displayLabel);
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(normalizedSource))
                    {
                        missingFiles.Add(displayLabel);
                        continue;
                    }

                    // Skip any attachment pointing to the destination or temp ZIP path itself
                    if (string.Equals(normalizedSource, fullDestPath, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(normalizedSource, tempZipPath, StringComparison.OrdinalIgnoreCase))
                    {
                        missingFiles.Add($"{displayLabel} (تم تخطيه لأنه نفس مسار الملف المضغوط المستهدف)");
                        continue;
                    }

                    if (!File.Exists(normalizedSource))
                    {
                        missingFiles.Add(displayLabel);
                        continue;
                    }

                    readableCandidates.Add((attachment, normalizedSource));
                }

                if (readableCandidates.Count == 0)
                {
                    return new CaseAttachmentsZipResult
                    {
                        CaseId = caseId,
                        TotalAttachments = attachmentsList.Count,
                        ArchivedCount = 0,
                        MissingFiles = missingFiles,
                        ZipPath = fullDestPath,
                        Success = false,
                        ErrorMessage = "لا توجد ملفات مرفقات موجودة حالياً على الجهاز لإنشاء ملف مضغوط."
                    };
                }

                string? destDirectory = Path.GetDirectoryName(fullDestPath);
                if (!string.IsNullOrWhiteSpace(destDirectory) && !Directory.Exists(destDirectory))
                {
                    Directory.CreateDirectory(destDirectory);
                }

                int archivedCount = 0;
                var usedEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                try
                {
                    using (var zipStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
                    {
                        foreach (var (attachment, normalizedSource) in readableCandidates)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            FileStream sourceStream;
                            try
                            {
                                sourceStream = new FileStream(
                                    normalizedSource,
                                    FileMode.Open,
                                    FileAccess.Read,
                                    FileShare.ReadWrite);
                            }
                            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException or UnauthorizedAccessException)
                            {
                                string label = !string.IsNullOrWhiteSpace(attachment.FileName)
                                    ? attachment.FileName.Trim()
                                    : Path.GetFileName(normalizedSource);
                                missingFiles.Add(label);
                                continue;
                            }

                            using (sourceStream)
                            {
                                string entryName = BuildCollisionSafeZipEntryName(
                                    attachment.FileName,
                                    normalizedSource,
                                    usedEntryNames);

                                var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
                                try
                                {
                                    var lastWrite = File.GetLastWriteTime(normalizedSource);
                                    if (lastWrite.Year >= 1980 && lastWrite.Year <= 2107)
                                    {
                                        entry.LastWriteTime = lastWrite;
                                    }
                                }
                                catch
                                {
                                    // Keep default entry timestamp if file metadata is unavailable
                                }

                                using var entryStream = entry.Open();
                                sourceStream.CopyTo(entryStream);
                                archivedCount++;
                            }
                        }
                    }

                    if (archivedCount == 0)
                    {
                        return new CaseAttachmentsZipResult
                        {
                            CaseId = caseId,
                            TotalAttachments = attachmentsList.Count,
                            ArchivedCount = 0,
                            MissingFiles = missingFiles,
                            ZipPath = fullDestPath,
                            Success = false,
                            ErrorMessage = "تعذر قراءة أي من ملفات المرفقات لإنشاء الملف المضغوط."
                        };
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    File.Move(tempZipPath, fullDestPath, overwrite: true);

                    long zipSizeBytes = new FileInfo(fullDestPath).Length;

                    return new CaseAttachmentsZipResult
                    {
                        CaseId = caseId,
                        TotalAttachments = attachmentsList.Count,
                        ArchivedCount = archivedCount,
                        MissingFiles = missingFiles,
                        ZipPath = fullDestPath,
                        ZipSizeBytes = zipSizeBytes,
                        Success = true
                    };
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
                            // Best-effort temp cleanup
                        }
                    }
                }
            }, cancellationToken);
        }

        private static string BuildCollisionSafeZipEntryName(
            string? preferredFileName,
            string sourcePath,
            HashSet<string> usedEntryNames)
        {
            string rawName = !string.IsNullOrWhiteSpace(preferredFileName)
                ? Path.GetFileName(preferredFileName.Trim())
                : Path.GetFileName(sourcePath);

            if (string.IsNullOrWhiteSpace(rawName))
            {
                rawName = Path.GetFileName(sourcePath);
            }

            var invalidChars = Path.GetInvalidFileNameChars();
            string sanitized = new string(rawName
                .Select(ch => ch is '/' or '\\' || Array.IndexOf(invalidChars, ch) >= 0 ? '_' : ch)
                .ToArray())
                .Trim();

            if (string.IsNullOrWhiteSpace(sanitized) || sanitized is "." or "..")
            {
                sanitized = "attachment";
            }

            if (usedEntryNames.Add(sanitized))
            {
                return sanitized;
            }

            string nameWithoutExt = Path.GetFileNameWithoutExtension(sanitized);
            string extension = Path.GetExtension(sanitized);
            if (string.IsNullOrWhiteSpace(nameWithoutExt))
            {
                nameWithoutExt = "attachment";
            }

            int counter = 2;
            while (true)
            {
                string candidate = $"{nameWithoutExt}_{counter}{extension}";
                if (usedEntryNames.Add(candidate))
                {
                    return candidate;
                }
                counter++;
            }
        }

        public IEnumerable<FileAttachmentInfo> GetCaseFilesInfo(int caseId)
        {
            var filesInfo = new List<FileAttachmentInfo>();
            string caseFolder = Path.Combine(GetManagedAttachmentsBasePath(), $"Case_{caseId}");

            if (Directory.Exists(caseFolder))
            {
                foreach (var filePath in Directory.GetFiles(caseFolder))
                {
                    var fileInfo = new FileInfo(filePath);
                    filesInfo.Add(new FileAttachmentInfo
                    {
                        FileName = fileInfo.Name,
                        FilePath = fileInfo.FullName,
                        FileType = GetFileType(fileInfo.Name),
                        Size = FormatFileSize(fileInfo.Length),
                        SizeBytes = fileInfo.Length,
                        ModifiedDate = fileInfo.LastWriteTime
                    });
                }
            }

            return filesInfo;
        }

        public string? CreateBackup(int caseId, string? backupPath = null)
        {
            string basePath = GetManagedAttachmentsBasePath();
            string caseFolder = Path.Combine(basePath, $"Case_{caseId}");

            if (!Directory.Exists(caseFolder))
                return null;

            if (string.IsNullOrEmpty(backupPath))
            {
                backupPath = Path.Combine(basePath, "Backups");
                if (!Directory.Exists(backupPath))
                    Directory.CreateDirectory(backupPath);
            }

            string timestamp = _timeProvider.GetLocalNow().DateTime.ToString("yyyyMMdd_HHmmss");
            string backupName = $"Case_{caseId}_Backup_{timestamp}";
            string backupFullPath = Path.Combine(backupPath, backupName);

            try
            {
                CopyDirectory(caseFolder, backupFullPath);
                return backupFullPath;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error creating backup: {ex.Message}");
                return null;
            }
        }

        public void CleanupOldBackups(int daysToKeep = DefaultBackupCleanupDays)
        {
            _currentUserSession?.EnsureAdmin();

            string backupPath = Path.Combine(GetManagedAttachmentsBasePath(), "Backups");
            if (!Directory.Exists(backupPath))
                return;

            var cutoffTime = _timeProvider.GetLocalNow().DateTime.AddDays(-daysToKeep);
            var backupDirectories = Directory.GetDirectories(backupPath);

            foreach (var directory in backupDirectories)
            {
                var dirInfo = new DirectoryInfo(directory);
                if (dirInfo.CreationTime < cutoffTime)
                {
                    try
                    {
                        Directory.Delete(directory, true);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Error deleting old backup: {ex.Message}");
                    }
                }
            }
        }

        public StorageInfo GetStorageInfo()
        {
            long totalSize = 0;
            int totalFiles = 0;
            string basePath = GetManagedAttachmentsBasePath();

            if (Directory.Exists(basePath))
            {
                foreach (var file in Directory.GetFiles(basePath, "*", SearchOption.AllDirectories))
                {
                    try
                    {
                        var fileInfo = new FileInfo(file);
                        totalSize += fileInfo.Length;
                        totalFiles++;
                    }
                    catch
                    {
                        // Skip files that can't be accessed
                    }
                }
            }

            return new StorageInfo
            {
                TotalFiles = totalFiles,
                TotalSize = FormatFileSize(totalSize),
                TotalSizeBytes = totalSize,
                BasePath = basePath
            };
        }

        private void CopyDirectory(string sourceDir, string destDir)
        {
            var dir = new DirectoryInfo(sourceDir);
            Directory.CreateDirectory(destDir);

            foreach (var file in dir.GetFiles())
            {
                string tempPath = Path.Combine(destDir, file.Name);
                file.CopyTo(tempPath, false);
            }

            foreach (var subDir in dir.GetDirectories())
            {
                string tempPath = Path.Combine(destDir, subDir.Name);
                CopyDirectory(subDir.FullName, tempPath);
            }
        }

        // Attachment Management Settings Implementation
        public void SetAttachmentManagementMode(string mode)
        {
            _attachmentManagementMode = mode;
        }

        public void SetCustomAttachmentsFolder(string folderPath)
        {
            if (string.IsNullOrWhiteSpace(folderPath))
            {
                _customAttachmentsFolder = string.Empty;
                return;
            }

            string resolved = ResolveBasePath(folderPath);
            _customAttachmentsFolder = resolved;
            if (!Directory.Exists(resolved))
            {
                Directory.CreateDirectory(resolved);
            }
        }

        public void SetOrganizeByDate(bool organizeByDate)
        {
            _organizeByDate = organizeByDate;
        }

        public string GetAttachmentManagementMode()
        {
            if (_settingsService != null)
            {
                var mode = _settingsService.GetAttachmentManagementMode();
                if (!string.IsNullOrWhiteSpace(mode))
                    return mode;
            }

            return _attachmentManagementMode;
        }

        public string GetCustomAttachmentsFolder()
        {
            if (_settingsService != null)
            {
                return _settingsService.GetCustomAttachmentsFolder();
            }

            return _customAttachmentsFolder;
        }

        public bool GetOrganizeByDate()
        {
            return _organizeByDate;
        }

        public string GetOrganizedFolderPath(int caseId, DateTime? date = null)
        {
            string baseFolder = GetManagedAttachmentsBasePath();

            string caseFolder = Path.Combine(baseFolder, $"Case_{caseId}");

            if (_organizeByDate && date.HasValue)
            {
                string dateFolder = date.Value.ToString("yyyy-MM");
                caseFolder = Path.Combine(caseFolder, dateFolder);
            }

            if (!Directory.Exists(caseFolder))
            {
                Directory.CreateDirectory(caseFolder);
            }

            return caseFolder;
        }
    }

    public class FileAttachmentInfo
    {
        public string FileName { get; set; } = string.Empty;
        public string FilePath { get; set; } = string.Empty;
        public string FileType { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string Size { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public DateTime ModifiedDate { get; set; }
    }

    public class StorageInfo
    {
        public int TotalFiles { get; set; }
        public string TotalSize { get; set; } = string.Empty;
        public long TotalSizeBytes { get; set; }
        public string BasePath { get; set; } = string.Empty;
    }

    public sealed class CaseAttachmentsZipResult
    {
        public int CaseId { get; set; }
        public int TotalAttachments { get; set; }
        public int ArchivedCount { get; set; }
        public List<string> MissingFiles { get; set; } = new();
        public string ZipPath { get; set; } = string.Empty;
        public long ZipSizeBytes { get; set; }
        public bool Success { get; set; }
        public string? ErrorMessage { get; set; }
    }

    public sealed class ManagedAttachmentsFolderMoveResult
    {
        public int MovedFilesCount { get; set; }
        public int SkippedExistingCount { get; set; }
        public List<string> FailedFiles { get; set; } = new();
    }

    public sealed class AttachmentCopyProgressInfo
    {
        public int CurrentFileIndex { get; init; }
        public int TotalFiles { get; init; }
        public string CurrentFileName { get; init; } = string.Empty;
        public long CurrentFileBytesCopied { get; init; }
        public long CurrentFileTotalBytes { get; init; }
        public long TotalBytesCopied { get; init; }
        public long TotalBytes { get; init; }
        public double Percentage { get; init; }
        public string StageMessage { get; init; } = string.Empty;
        public bool IsIndeterminate { get; init; }
    }

    public sealed class AttachmentBatchCopyItemResult
    {
        public string SourcePath { get; init; } = string.Empty;
        public string DestinationPath { get; init; } = string.Empty;
        public string StoredManagedPath { get; init; } = string.Empty;
        public string FileName { get; init; } = string.Empty;
        public long FileSizeBytes { get; init; }
        public bool Succeeded { get; init; }
        public string? ErrorMessage { get; init; }
    }

    public sealed class AttachmentBatchCopyResult
    {
        public int CaseId { get; init; }
        public int TotalRequested { get; init; }
        public List<AttachmentBatchCopyItemResult> SucceededItems { get; init; } = new();
        public List<AttachmentBatchCopyItemResult> FailedItems { get; init; } = new();
        public bool WasCancelled { get; init; }
    }
}
