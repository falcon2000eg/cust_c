using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public partial class FileManagerService
    {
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
