using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Win32;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Services
{
    public class FileManagerService : IFileManagerService
    {
        private readonly string _defaultAttachmentsBasePath;
        private readonly ISettingsService? _settingsService;
        private readonly Action<string>? _openPathAction;
        private readonly Action<string, string, System.Windows.MessageBoxImage>? _notifyAction;
        private string _attachmentManagementMode = "KeepOriginal";
        private string _customAttachmentsFolder = "";
        private bool _organizeByDate = true;

        public FileManagerService(string attachmentsBasePath = "Attachments")
        {
            _defaultAttachmentsBasePath = ResolveBasePath(attachmentsBasePath);
            _settingsService = null;
            EnsureBaseDirectory();
        }

        internal FileManagerService(
            string attachmentsBasePath,
            Action<string>? openPathAction,
            Action<string, string, System.Windows.MessageBoxImage>? notifyAction = null)
            : this(attachmentsBasePath)
        {
            _openPathAction = openPathAction;
            _notifyAction = notifyAction;
        }

        public FileManagerService(ISettingsService settingsService, string defaultAttachmentsBasePath = "Attachments")
        {
            _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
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

        public static string ResolveBasePath(string? path, string defaultRelativeFolder = "Attachments")
        {
            var candidate = string.IsNullOrWhiteSpace(path) ? defaultRelativeFolder : path.Trim();
            if (Path.IsPathFullyQualified(candidate))
            {
                return Path.GetFullPath(candidate);
            }

            var relativeCandidate = candidate.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.IsNullOrWhiteSpace(relativeCandidate))
            {
                relativeCandidate = defaultRelativeFolder;
            }

            return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, relativeCandidate));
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
                string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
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

        public bool IsManagedAttachmentPath(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return false;

            string trimmedPath = filePath.Trim();
            if (!Path.IsPathFullyQualified(trimmedPath))
                return false;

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

            return false;
        }

        public bool DeleteManagedFile(string? filePath)
        {
            if (!IsManagedAttachmentPath(filePath))
                return false;

            string normalizedPath = Path.GetFullPath(filePath!.Trim());
            if (!File.Exists(normalizedPath))
                return false;

            File.Delete(normalizedPath);
            return true;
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

        public void DeleteFile(string filePath)
        {
            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
                File.Delete(filePath);
        }

        public void OpenFile(string filePath)
        {
            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
                }
                catch (Exception ex)
                {
                    // Provide user feedback instead of just debug output
                    System.Windows.MessageBox.Show(
                        $"تعذر فتح الملف:\n{ex.Message}",
                        "خطأ في فتح الملف",
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Error);
                }
            }
            else
            {
                System.Windows.MessageBox.Show(
                    "الملف مش موجود في المسار المحفوظ. ممكن يكون اتمسح أو اتنقل أو كان على فلاشة/قرص خارجي مش متوصل دلوقتي.",
                    "الملف غير موجود",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }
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

        public void OpenCaseFolder(int caseId)
        {
            if (TryOpenCaseFolder(caseId, out var errorMessage))
            {
                return;
            }

            var message = errorMessage ?? "مجلد مرفقات القضية غير موجود حالياً على الجهاز.";
            if (_notifyAction != null)
            {
                _notifyAction(message, "مجلد القضية غير موجود", System.Windows.MessageBoxImage.Warning);
            }
            else
            {
                System.Windows.MessageBox.Show(
                    message,
                    "مجلد القضية غير موجود",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
            }
        }

        public FileInfo? GetFileInfo(string filePath)
        {
            if (File.Exists(filePath))
                return new FileInfo(filePath);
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
                < 1024 => $"{bytes} بايت",
                < 1024 * 1024 => $"{bytes / 1024.0:F1} كيلوبايت",
                < 1024 * 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):F1} ميجابايت",
                _ => $"{bytes / (1024.0 * 1024.0 * 1024.0):F1} جيجابايت"
            };
        }

        public async Task<string> CopyAttachmentAsync(string sourcePath, int caseId)
        {
            return await Task.FromResult(CopyFileToCaseFolder(sourcePath, caseId));
        }

        public string? SelectAndCopyFile(int caseId, string description = "")
        {
            var openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "اختر الملف",
                Filter = "ملفات الصور|*.jpg;*.jpeg;*.png;*.gif;*.bmp|ملفات PDF|*.pdf|ملفات Word|*.doc;*.docx|ملفات Excel|*.xls;*.xlsx|جميع الملفات|*.*",
                Multiselect = false
            };

            if (openFileDialog.ShowDialog() == true)
            {
                return CopyFileToCaseFolder(openFileDialog.FileName, caseId, description);
            }

            return null;
        }

        public FileAttachmentInfo? GetAttachmentInfo(string filePath, string description = "")
        {
            if (string.IsNullOrWhiteSpace(filePath))
                return null;

            try
            {
                if (!File.Exists(filePath))
                    return null;

                var fileInfo = new FileInfo(filePath);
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

        public bool MoveFileToCase(string sourcePath, int targetCaseId, string description = "")
        {
            if (!File.Exists(sourcePath))
                return false;

            try
            {
                string targetFolder = CreateCaseFolder(targetCaseId);
                string fileName = Path.GetFileName(sourcePath);
                string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                string newFileName = $"{timestamp}_{fileName}";
                string newFilePath = Path.Combine(targetFolder, newFileName);

                File.Move(sourcePath, newFilePath);
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error moving file: {ex.Message}");
                return false;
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

            string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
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

        public void CleanupOldBackups(int daysToKeep = 30)
        {
            string backupPath = Path.Combine(GetManagedAttachmentsBasePath(), "Backups");
            if (!Directory.Exists(backupPath))
                return;

            var cutoffTime = DateTime.Now.AddDays(-daysToKeep);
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
}
