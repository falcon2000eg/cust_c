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
    public partial class FileManagerService : IFileManagerService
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

        private static readonly HashSet<string> SupportedCorrespondenceScanExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff", ".pdf"
        };

        public static bool IsLargeAttachment(long fileSizeBytes) =>
            fileSizeBytes > LargeAttachmentWarningThresholdBytes;

        public static bool IsSupportedCorrespondenceScanExtension(string? pathOrExtension)
        {
            if (string.IsNullOrWhiteSpace(pathOrExtension))
            {
                return false;
            }

            var trimmed = pathOrExtension.Trim();
            var ext = Path.GetExtension(trimmed);
            if (string.IsNullOrWhiteSpace(ext) && trimmed.StartsWith(".", StringComparison.Ordinal))
            {
                ext = trimmed;
            }

            return !string.IsNullOrWhiteSpace(ext) && SupportedCorrespondenceScanExtensions.Contains(ext);
        }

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
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".tif" or ".tiff" => "صورة",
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
}
