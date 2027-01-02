using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using WpfDataFormats = System.Windows.DataFormats;
using WpfIDataObject = System.Windows.IDataObject;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public sealed record AttachmentBatchResult(
    int SucceededCount,
    List<(string FileName, string Reason)> Failures,
    bool WasCancelled = false);

internal sealed record PreparedAttachmentsPlan(
    List<string> FilesToAttach,
    List<string> TempStagingFilesToCleanup,
    int CompressedCount,
    int SkippedByUserCount);

internal static class AttachmentQuickActionHelper
{
    public static List<string> ExtractDroppedFiles(WpfIDataObject? data, out int skippedDirectoryCount)
    {
        skippedDirectoryCount = 0;
        var validFiles = new List<string>();
        if (data == null || !data.GetDataPresent(WpfDataFormats.FileDrop))
        {
            return validFiles;
        }

        if (data.GetData(WpfDataFormats.FileDrop) is not string[] droppedPaths || droppedPaths.Length == 0)
        {
            return validFiles;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawPath in droppedPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            var trimmed = rawPath.Trim();
            if (Directory.Exists(trimmed))
            {
                skippedDirectoryCount++;
                continue;
            }

            if (File.Exists(trimmed))
            {
                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(trimmed);
                }
                catch
                {
                    fullPath = trimmed;
                }

                if (seen.Add(fullPath))
                {
                    validFiles.Add(fullPath);
                }
            }
        }

        return validFiles;
    }

    public static void OpenFile(
        string? filePath,
        string? displayFileName = null,
        IFileManagerService? fileManagerService = null)
    {
        var rawPath = filePath?.Trim() ?? string.Empty;
        var resolvedPath = fileManagerService != null && !string.IsNullOrWhiteSpace(rawPath)
            ? fileManagerService.ResolveAttachmentPath(rawPath)
            : rawPath;
        var safeName = !string.IsNullOrWhiteSpace(displayFileName)
            ? displayFileName.Trim()
            : (!string.IsNullOrWhiteSpace(rawPath) ? Path.GetFileName(rawPath) : "المرفق");

        if (string.IsNullOrWhiteSpace(resolvedPath))
        {
            WpfMessageBox.Show(
                "لا يوجد مسار ملف محفوظ لهذا المرفق.",
                "تعذر فتح الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        bool fileExists;
        try
        {
            fileExists = File.Exists(resolvedPath);
        }
        catch
        {
            fileExists = false;
        }

        if (!fileExists)
        {
            WpfMessageBox.Show(
                $"تعذر العثور على الملف '{safeName}'.\n\n" +
                "قد يكون الملف قد حُذف أو نُقل من مكانه، أو كان محفوظاً على وسيط تخزين خارجي غير متصل حالياً.\n\n" +
                $"المسار المحفوظ:\n{resolvedPath}",
                "الملف غير موجود",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = resolvedPath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح الملف '{safeName}'.\n\nالتفاصيل: {ex.Message}",
                "خطأ في فتح الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    public static void OpenFileLocation(
        string? filePath,
        IFileManagerService? fileManagerService = null)
    {
        var rawPath = filePath?.Trim() ?? string.Empty;
        var resolvedPath = fileManagerService != null && !string.IsNullOrWhiteSpace(rawPath)
            ? fileManagerService.ResolveAttachmentPath(rawPath)
            : rawPath;

        if (string.IsNullOrWhiteSpace(resolvedPath))
        {
            WpfMessageBox.Show(
                "لا يوجد مسار ملف محفوظ لهذا المرفق لفتح موقعه.",
                "تعذر فتح موقع الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(resolvedPath);
            if (File.Exists(fullPath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{fullPath}\"",
                    UseShellExecute = true
                });
                return;
            }

            string? containingDirectory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(containingDirectory) && Directory.Exists(containingDirectory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = containingDirectory,
                    UseShellExecute = true
                });
                return;
            }

            WpfMessageBox.Show(
                $"تعذر فتح موقع الملف لأن الملف ومجلده غير موجودين حالياً على الجهاز.\n\nالمسار المحفوظ:\n{resolvedPath}",
                "الموقع غير موجود",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح موقع الملف.\n\nالتفاصيل: {ex.Message}",
                "خطأ في فتح موقع الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    public static PreparedAttachmentsPlan PrepareFilesWithLargeFileGuard(
        Window owner,
        IReadOnlyList<string> rawPaths,
        TimeProvider? timeProvider = null)
    {
        var filesToAttach = new List<string>(rawPaths.Count);
        var tempStagingFiles = new List<string>();
        int compressedCount = 0;
        int skippedByUserCount = 0;

        foreach (var path in rawPaths)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                continue;
            }

            long fileSizeBytes = 0;
            try
            {
                fileSizeBytes = new FileInfo(path).Length;
            }
            catch
            {
                // Let downstream handle unreadable file
            }

            if (!FileManagerService.IsLargeAttachment(fileSizeBytes))
            {
                filesToAttach.Add(path);
                continue;
            }

            bool isImage = AttachmentImageHelper.IsSupportedCompressibleImage(path);
            var warningDialog = new LargeAttachmentWarningDialog(Path.GetFileName(path), fileSizeBytes, isImage)
            {
                Owner = owner
            };
            warningDialog.ShowDialog();

            switch (warningDialog.Decision)
            {
                case LargeAttachmentDecision.CompressAndAttach when isImage:
                    try
                    {
                        var compressed = AttachmentImageHelper.CompressImageToTempJpeg(
                            path,
                            timeProvider: timeProvider);
                        filesToAttach.Add(compressed.CompressedFilePath);
                        tempStagingFiles.Add(compressed.CompressedFilePath);
                        compressedCount++;
                    }
                    catch (Exception ex)
                    {
                        var keepOriginal = ArabicConfirmDialog.Confirm(
                            owner,
                            "تعذر ضغط الصورة",
                            $"تعذر ضغط الصورة '{Path.GetFileName(path)}':\n{ex.Message}\n\nهل ترغب في إرفاق الصورة الأصلية كما هي؟",
                            confirmButtonText: "إرفاق كما هي",
                            cancelButtonText: "إلغاء",
                            tone: ArabicConfirmTone.Warning,
                            isDestructive: false);

                        if (keepOriginal)
                        {
                            filesToAttach.Add(path);
                        }
                        else
                        {
                            skippedByUserCount++;
                        }
                    }
                    break;

                case LargeAttachmentDecision.AttachAsIs:
                    filesToAttach.Add(path);
                    break;

                default:
                    skippedByUserCount++;
                    break;
            }
        }

        return new PreparedAttachmentsPlan(filesToAttach, tempStagingFiles, compressedCount, skippedByUserCount);
    }

    public static void CleanupTempStagingFiles(IEnumerable<string>? tempPaths)
    {
        if (tempPaths == null)
        {
            return;
        }

        foreach (var path in tempPaths)
        {
            AttachmentImageHelper.TryDeleteStagingFile(path);
        }
    }

    public static async Task<AttachmentBatchResult> AddFilesToCaseAsync(
        int caseId,
        int uploadedById,
        IReadOnlyList<string> filePaths,
        bool copyToCaseFolder,
        string? description,
        ICaseService caseService,
        IFileManagerService fileManagerService,
        IProgress<AttachmentCopyProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var failures = new List<(string FileName, string Reason)>();
        int succeeded = 0;
        bool wasCancelled = false;

        string resolvedDescription = string.IsNullOrWhiteSpace(description)
            ? $"مرفق تم إضافته في {DateDisplayFormatter.FormatDateTime(DateTime.Now)}"
            : description.Trim();

        long totalBytes = 0;
        var fileSizes = new long[filePaths.Count];
        for (int idx = 0; idx < filePaths.Count; idx++)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(filePaths[idx]) && File.Exists(filePaths[idx]))
                {
                    fileSizes[idx] = new FileInfo(filePaths[idx]).Length;
                    totalBytes += fileSizes[idx];
                }
            }
            catch
            {
                fileSizes[idx] = 0;
            }
        }

        long completedBytes = 0;
        int totalFiles = filePaths.Count;

        for (int i = 0; i < filePaths.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                wasCancelled = true;
                break;
            }

            var rawPath = filePaths[i];
            int fileNumber = i + 1;
            long currentFileTotalBytes = fileSizes[i];
            string displayName = string.IsNullOrWhiteSpace(rawPath) ? "ملف غير معروف" : Path.GetFileName(rawPath);

            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
            {
                failures.Add((displayName, "الملف غير موجود أو تعذر الوصول إليه حالياً."));
                continue;
            }

            void ReportCurrentProgress(long currentFileBytes, string? stageOverride = null)
            {
                long totalCopied = completedBytes + currentFileBytes;
                double percentage = totalBytes > 0
                    ? Math.Clamp((totalCopied * 100.0) / totalBytes, 0, 100)
                    : Math.Clamp(((fileNumber - 1) * 100.0) / Math.Max(1, totalFiles), 0, 100);

                progress?.Report(new AttachmentCopyProgressInfo
                {
                    CurrentFileIndex = fileNumber,
                    TotalFiles = totalFiles,
                    CurrentFileName = displayName,
                    CurrentFileBytesCopied = currentFileBytes,
                    CurrentFileTotalBytes = currentFileTotalBytes,
                    TotalBytesCopied = totalCopied,
                    TotalBytes = totalBytes,
                    Percentage = percentage,
                    StageMessage = stageOverride ?? $"جاري نسخ وإرفاق ({fileNumber} من {totalFiles}): {displayName}",
                    IsIndeterminate = false
                });
            }

            string? copiedPathForRollback = null;
            try
            {
                ReportCurrentProgress(0);

                string physicalPath;
                string storedDbPath;
                if (copyToCaseFolder)
                {
                    var perFileProgress = new Progress<long>(bytes => ReportCurrentProgress(bytes));
                    physicalPath = await fileManagerService.CopyFileToCaseFolderAsync(
                        rawPath,
                        caseId,
                        perFileProgress,
                        cancellationToken);

                    if (string.IsNullOrWhiteSpace(physicalPath) || !File.Exists(physicalPath))
                    {
                        failures.Add((displayName, "فشل نسخ الملف إلى مجلد الشكوى."));
                        completedBytes += currentFileTotalBytes;
                        continue;
                    }

                    copiedPathForRollback = physicalPath;
                    storedDbPath = fileManagerService.ToStoredManagedPath(physicalPath);
                }
                else
                {
                    physicalPath = Path.GetFullPath(rawPath);
                    if (!File.Exists(physicalPath))
                    {
                        failures.Add((displayName, "الملف الأصلي غير موجود حالياً."));
                        completedBytes += currentFileTotalBytes;
                        continue;
                    }

                    storedDbPath = physicalPath;
                }

                cancellationToken.ThrowIfCancellationRequested();

                ReportCurrentProgress(currentFileTotalBytes, $"جاري تسجيل المرفق ({fileNumber} من {totalFiles}): {displayName}");

                var storedFileInfo = fileManagerService.GetFileInfo(physicalPath);
                var attachment = new Attachment
                {
                    CaseId = caseId,
                    FileName = Path.GetFileName(physicalPath),
                    FilePath = storedDbPath,
                    FileType = Path.GetExtension(physicalPath),
                    FileSize = storedFileInfo?.Length,
                    Description = resolvedDescription,
                    UploadDate = DateTime.Now,
                    UploadedById = uploadedById
                };

                await caseService.AddAttachmentAsync(attachment, uploadedById, copyToCaseFolder);
                copiedPathForRollback = null; // Committed in DB
                succeeded++;
                completedBytes += currentFileTotalBytes;
                ReportCurrentProgress(0);
            }
            catch (OperationCanceledException)
            {
                if (!string.IsNullOrWhiteSpace(copiedPathForRollback))
                {
                    try
                    {
                        fileManagerService.DeleteManagedFile(copiedPathForRollback);
                    }
                    catch
                    {
                        // Best-effort cleanup of uncommitted file on cancellation
                    }
                }

                wasCancelled = true;
                break;
            }
            catch (Exception ex)
            {
                if (!string.IsNullOrWhiteSpace(copiedPathForRollback))
                {
                    try
                    {
                        fileManagerService.DeleteManagedFile(copiedPathForRollback);
                    }
                    catch
                    {
                        // Best-effort cleanup of copied file when DB persistence fails
                    }
                }

                failures.Add((displayName, ex.Message));
                completedBytes += currentFileTotalBytes;
            }
        }

        if (!wasCancelled && totalFiles > 0)
        {
            progress?.Report(new AttachmentCopyProgressInfo
            {
                CurrentFileIndex = totalFiles,
                TotalFiles = totalFiles,
                CurrentFileName = Path.GetFileName(filePaths[^1]),
                CurrentFileBytesCopied = fileSizes[^1],
                CurrentFileTotalBytes = fileSizes[^1],
                TotalBytesCopied = totalBytes,
                TotalBytes = totalBytes,
                Percentage = 100,
                StageMessage = "اكتملت عملية نسخ وإرفاق الملفات.",
                IsIndeterminate = false
            });
        }

        return new AttachmentBatchResult(succeeded, failures, wasCancelled);
    }

    public static string BuildBatchSummaryMessage(AttachmentBatchResult result, bool copyToCaseFolder, int skippedDirectories = 0)
    {
        var verb = copyToCaseFolder ? "نسخ وإضافة" : "ربط وإضافة";
        var parts = new List<string>();

        if (result.SucceededCount > 0)
        {
            parts.Add(result.SucceededCount == 1
                ? $"تم {verb} مرفق واحد بنجاح"
                : $"تم {verb} {result.SucceededCount} مرفقات بنجاح");
        }

        if (result.Failures.Count > 0)
        {
            parts.Add($"فشل {result.Failures.Count}");
        }

        if (skippedDirectories > 0)
        {
            parts.Add($"تم تخطي {skippedDirectories} مجلد");
        }

        return parts.Count > 0 ? string.Join(" — ", parts) : "لم يتم إضافة أي مرفقات";
    }

    public static string BuildFailureDetailsMessage(IReadOnlyList<(string FileName, string Reason)> failures)
    {
        return string.Join(
            "\n",
            failures.Take(10).Select(f => $"• {f.FileName}: {f.Reason}"))
            + (failures.Count > 10 ? $"\n... و {failures.Count - 10} ملفات أخرى" : string.Empty);
    }
}
