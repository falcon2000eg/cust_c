using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public interface IFileManagerService
    {
        void EnsureBaseDirectory();
        string GetManagedAttachmentsBasePath();
        string CreateCaseFolder(int caseId);
        string CopyFileToCaseFolder(string sourcePath, int caseId, string description = "");
        string ResolveAttachmentPath(string? storedPath);
        string ToStoredManagedPath(string? filePath);
        bool IsManagedAttachmentPath(string? filePath);
        bool DeleteManagedFile(string? filePath);
        bool DeleteManagedCaseFolder(int caseId, out List<string> warnings);
        Task<ManagedAttachmentsFolderMoveResult> MigrateManagedAttachmentsDirectoryAsync(
            string previousBasePath,
            string newBasePath,
            CancellationToken cancellationToken = default);
        bool IsCopyMode(string? attachmentManagementMode);
        OperationResult OpenFile(string filePath);
        OperationResult OpenCaseFolder(int caseId);
        string GetCaseFolderPath(int caseId);
        bool CaseFolderExists(int caseId);
        bool TryOpenCaseFolder(int caseId, out string? errorMessage);
        FileInfo? GetFileInfo(string filePath);
        Task<string> CopyAttachmentAsync(string sourcePath, int caseId);
        Task<string> CopyFileToCaseFolderAsync(
            string sourcePath,
            int caseId,
            IProgress<long>? bytesProgress = null,
            CancellationToken cancellationToken = default);
        Task<AttachmentBatchCopyResult> CopyFilesToCaseFolderAsync(
            int caseId,
            IReadOnlyList<string> sourcePaths,
            IProgress<AttachmentCopyProgressInfo>? progress = null,
            CancellationToken cancellationToken = default,
            bool rollbackCopiedOnCancel = true);
        Task<string> SaveBytesToCaseFolderAsync(
            int caseId,
            byte[] content,
            string suggestedFileName,
            CancellationToken cancellationToken = default);
        
        // New methods from Python version
        string GetFileType(string fileName);
        string FormatFileSize(long bytes);
        FileAttachmentInfo? GetAttachmentInfo(string filePath, string description = "");
        bool MoveFileToCase(string sourcePath, int targetCaseId, string description = "");
        string MoveFileToCaseFolder(string sourcePath, int targetCaseId);
        Task<CaseAttachmentsZipResult> CreateCaseAttachmentsZipAsync(
            int caseId,
            IEnumerable<Attachment> attachments,
            string destinationZipPath,
            CancellationToken cancellationToken = default);
        IEnumerable<FileAttachmentInfo> GetCaseFilesInfo(int caseId);
        string? CreateBackup(int caseId, string? backupPath = null);
        void CleanupOldBackups(int daysToKeep = 30);
        StorageInfo GetStorageInfo();
        
        // Attachment Management Settings
        void SetAttachmentManagementMode(string mode);
        void SetCustomAttachmentsFolder(string folderPath);
        void SetOrganizeByDate(bool organizeByDate);
        string GetAttachmentManagementMode();
        string GetCustomAttachmentsFolder();
        bool GetOrganizeByDate();
        string GetOrganizedFolderPath(int caseId, DateTime? date = null);
    }
}
