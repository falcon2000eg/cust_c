using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using WpfDataFormats = System.Windows.DataFormats;
using WpfIDataObject = System.Windows.IDataObject;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

internal sealed record AttachmentBatchResult(
    int SucceededCount,
    List<(string FileName, string Reason)> Failures);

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

    public static void OpenFile(string? filePath, string? displayFileName = null)
    {
        var trimmedPath = filePath?.Trim() ?? string.Empty;
        var safeName = !string.IsNullOrWhiteSpace(displayFileName)
            ? displayFileName.Trim()
            : (!string.IsNullOrWhiteSpace(trimmedPath) ? Path.GetFileName(trimmedPath) : "المرفق");

        if (string.IsNullOrWhiteSpace(trimmedPath))
        {
            WpfMessageBox.Show(
                "المرفق ده ملوش مسار ملف محفوظ.",
                "تعذر فتح الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        bool fileExists;
        try
        {
            fileExists = File.Exists(trimmedPath);
        }
        catch
        {
            fileExists = false;
        }

        if (!fileExists)
        {
            WpfMessageBox.Show(
                $"مش قادرين نلاقي الملف '{safeName}'.\n\n" +
                "ممكن يكون الملف اتمسح أو اتنقل من مكانه، أو كان محفوظ على فلاشة أو قرص خارجي مش متوصل دلوقتي.\n\n" +
                $"المسار المحفوظ:\n{trimmedPath}",
                "الملف غير موجود",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = trimmedPath,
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

    public static void OpenFileLocation(string? filePath)
    {
        var trimmedPath = filePath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedPath))
        {
            WpfMessageBox.Show(
                "المرفق ده ملوش مسار محفوظ لفتح موقعه.",
                "تعذر فتح موقع الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(trimmedPath);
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
                $"تعذر فتح موقع الملف لأن الملف ومجلده مش موجودين حالياً على الجهاز.\n\nالمسار المحفوظ:\n{trimmedPath}",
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

    public static async Task<AttachmentBatchResult> AddFilesToCaseAsync(
        int caseId,
        int uploadedById,
        IReadOnlyList<string> filePaths,
        bool copyToCaseFolder,
        string? description,
        ICaseService caseService,
        IFileManagerService fileManagerService)
    {
        var failures = new List<(string FileName, string Reason)>();
        int succeeded = 0;

        string resolvedDescription = string.IsNullOrWhiteSpace(description)
            ? $"مرفق تم إضافته في {DateDisplayFormatter.FormatDateTime(DateTime.Now)}"
            : description.Trim();

        foreach (var rawPath in filePaths)
        {
            string displayName = string.IsNullOrWhiteSpace(rawPath) ? "ملف غير معروف" : Path.GetFileName(rawPath);
            if (string.IsNullOrWhiteSpace(rawPath) || !File.Exists(rawPath))
            {
                failures.Add((displayName, "الملف غير موجود أو تعذر الوصول إليه حالياً."));
                continue;
            }

            string? copiedPathForRollback = null;
            try
            {
                string storedPath;
                if (copyToCaseFolder)
                {
                    storedPath = await Task.Run(() =>
                        fileManagerService.CopyFileToCaseFolder(rawPath, caseId, resolvedDescription));

                    if (string.IsNullOrWhiteSpace(storedPath) || !File.Exists(storedPath))
                    {
                        failures.Add((displayName, "فشل نسخ الملف لمجلد المشكلة."));
                        continue;
                    }

                    copiedPathForRollback = storedPath;
                }
                else
                {
                    storedPath = Path.GetFullPath(rawPath);
                    if (!File.Exists(storedPath))
                    {
                        failures.Add((displayName, "الملف الأصلي غير موجود حالياً."));
                        continue;
                    }
                }

                var storedFileInfo = fileManagerService.GetFileInfo(storedPath);
                var attachment = new Attachment
                {
                    CaseId = caseId,
                    FileName = Path.GetFileName(storedPath),
                    FilePath = storedPath,
                    FileType = Path.GetExtension(storedPath),
                    FileSize = storedFileInfo?.Length,
                    Description = resolvedDescription,
                    UploadDate = DateTime.Now,
                    UploadedById = uploadedById
                };

                await caseService.AddAttachmentAsync(attachment, uploadedById, copyToCaseFolder);
                succeeded++;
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
            }
        }

        return new AttachmentBatchResult(succeeded, failures);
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
