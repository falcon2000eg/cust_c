using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

internal static class AttachmentZipBackupHelper
{
    public static async Task<CaseAttachmentsZipResult?> BackupCaseAttachmentsToZipAsync(
        Window owner,
        int caseId,
        ICaseService caseService,
        IFileManagerService fileManagerService,
        Action<string>? setStatus = null,
        params UIElement?[] controlsToDisable)
    {
        if (caseId <= 0)
        {
            WpfMessageBox.Show(
                "يرجى اختيار شكوى محفوظة أولاً لعمل نسخة مضغوطة من مرفقاتها.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return null;
        }

        List<Attachment> attachments;
        try
        {
            setStatus?.Invoke("جاري تجهيز مرفقات الشكوى...");
            using (BusyScope.Enter(controlsToDisable))
            {
                var fullCase = await caseService.GetCaseByIdAsync(caseId);
                attachments = fullCase?.Attachments?.ToList() ?? new List<Attachment>();
            }
        }
        catch (Exception ex)
        {
            setStatus?.Invoke("جاهز");
            WpfMessageBox.Show(
                $"تعذر تحميل مرفقات الشكوى رقم {caseId}:\n{ex.Message}",
                "خطأ في التحميل",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return null;
        }

        if (attachments.Count == 0)
        {
            setStatus?.Invoke("جاهز");
            WpfMessageBox.Show(
                $"لا توجد مرفقات مسجلة للشكوى رقم {caseId} لعمل نسخة مضغوطة (ZIP).",
                "لا توجد مرفقات",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return null;
        }

        var saveDialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "حفظ نسخة احتياطية لمرفقات الشكوى (ZIP)",
            Filter = "ملف مضغوط (*.zip)|*.zip",
            DefaultExt = ".zip",
            AddExtension = true,
            OverwritePrompt = true,
            FileName = $"Case_{caseId}_Attachments_{DateTime.Now:yyyyMMdd_HHmmss}.zip"
        };

        if (saveDialog.ShowDialog(owner) != true || string.IsNullOrWhiteSpace(saveDialog.FileName))
        {
            setStatus?.Invoke("جاهز");
            return null;
        }

        CaseAttachmentsZipResult? result = null;
        string? unexpectedError = null;

        try
        {
            setStatus?.Invoke("جاري ضغط مرفقات الشكوى...");
            using (BusyScope.Enter(controlsToDisable))
            {
                result = await fileManagerService.CreateCaseAttachmentsZipAsync(
                    caseId,
                    attachments,
                    saveDialog.FileName);
            }
        }
        catch (Exception ex)
        {
            unexpectedError = ex.Message;
        }

        if (!string.IsNullOrEmpty(unexpectedError))
        {
            setStatus?.Invoke("جاهز");
            WpfMessageBox.Show(
                $"حدث خطأ أثناء إنشاء الملف المضغوط للمرفقات:\n{unexpectedError}",
                "خطأ في النسخ الاحتياطي للمرفقات",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return null;
        }

        if (result == null || !result.Success)
        {
            setStatus?.Invoke("جاهز");
            var failureBuilder = new StringBuilder();
            failureBuilder.AppendLine(result?.ErrorMessage ?? "تعذر إنشاء الملف المضغوط لمرفقات الشكوى.");

            if (result?.MissingFiles.Count > 0)
            {
                failureBuilder.AppendLine();
                failureBuilder.AppendLine("الملفات غير الموجودة أو المتعذر قراءتها:");
                AppendFileListPreview(failureBuilder, result.MissingFiles);
            }

            WpfMessageBox.Show(
                failureBuilder.ToString().TrimEnd(),
                "تعذر إنشاء الملف المضغوط",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return result;
        }

        setStatus?.Invoke($"تم حفظ {result.ArchivedCount} مرفق في ملف مضغوط بنجاح");

        var summaryBuilder = new StringBuilder();
        summaryBuilder.AppendLine($"تم حفظ نسخة مضغوطة من مرفقات الشكوى رقم {caseId} بنجاح.");
        summaryBuilder.AppendLine($"عدد الملفات المضغوطة: {result.ArchivedCount} من أصل {result.TotalAttachments}");
        summaryBuilder.AppendLine($"حجم الملف المضغوط: {FileManagerService.FormatFileSizeBytes(result.ZipSizeBytes)}");
        summaryBuilder.AppendLine($"المسار: {result.ZipPath}");

        if (result.MissingFiles.Count > 0)
        {
            summaryBuilder.AppendLine();
            summaryBuilder.AppendLine($"⚠ تنبيه: تم تخطي {result.MissingFiles.Count} ملف لعدم توفرها على الجهاز:");
            AppendFileListPreview(summaryBuilder, result.MissingFiles);
        }

        summaryBuilder.AppendLine();
        summaryBuilder.Append("هل تريد فتح المجلد الذي يحتوي على الملف المضغوط الآن؟");

        var openFolder = ArabicConfirmDialog.Confirm(
            owner,
            result.MissingFiles.Count > 0 ? "اكتمل النسخ مع تنبيهات" : "تم حفظ المرفقات بنجاح",
            summaryBuilder.ToString(),
            confirmButtonText: "نعم، فتح المجلد",
            cancelButtonText: "إغلاق",
            tone: result.MissingFiles.Count > 0 ? ArabicConfirmTone.Warning : ArabicConfirmTone.Info,
            isDestructive: false);

        if (openFolder)
        {
            OpenContainingFolder(result.ZipPath);
        }

        return result;
    }

    private static void AppendFileListPreview(StringBuilder builder, IReadOnlyList<string> files)
    {
        const int maxPreview = 10;
        int countToShow = Math.Min(files.Count, maxPreview);
        for (int i = 0; i < countToShow; i++)
        {
            builder.AppendLine($"• {files[i]}");
        }

        if (files.Count > maxPreview)
        {
            builder.AppendLine($"• ... وعدد {files.Count - maxPreview} ملفات أخرى");
        }
    }

    private static void OpenContainingFolder(string filePath)
    {
        try
        {
            string fullPath = Path.GetFullPath(filePath);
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

            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = directory,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح المجلد:\n{ex.Message}",
                "خطأ في فتح المجلد",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }
}
