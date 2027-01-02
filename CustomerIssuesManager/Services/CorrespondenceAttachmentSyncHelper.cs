using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CustomerIssuesManager.Services;

/// <summary>
/// يمثل ملفاً جديداً مجهزاً في الذاكرة ليُرفق بالمراسلة فقط عند ضغط «حفظ».
/// </summary>
public sealed class PendingCorrespondenceAttachmentDraft
{
    public string? SourceFilePath { get; init; }
    public byte[]? PastedPngBytes { get; init; }
    public required string FileName { get; init; }
    public long? FileSize { get; init; }
    public bool IsPastedImage => PastedPngBytes != null && PastedPngBytes.Length > 0;
}

/// <summary>
/// نتيجة مزامنة تغييرات الأصل الورقي بعد حفظ المراسلة.
/// </summary>
public sealed class CorrespondenceAttachmentSyncResult
{
    public int AddedCount { get; set; }
    public int LinkedCount { get; set; }
    public int UnlinkedCount { get; set; }
    public List<(string ItemName, string Reason)> Failures { get; } = new();

    public bool HasAnyChange => AddedCount > 0 || LinkedCount > 0 || UnlinkedCount > 0;
    public bool HasFailures => Failures.Count > 0;

    public string BuildArabicSummaryMessage()
    {
        var parts = new List<string>();
        if (AddedCount > 0)
        {
            parts.Add($"إرفاق {AddedCount} صفحة");
        }
        if (LinkedCount > 0)
        {
            parts.Add($"ربط {LinkedCount} مرفق قائم");
        }
        if (UnlinkedCount > 0)
        {
            parts.Add($"فك ارتباط {UnlinkedCount} مرفق");
        }

        return parts.Count > 0
            ? $"تم حفظ المراسلة ({string.Join("، ", parts)})."
            : "تم حفظ المراسلة بنجاح.";
    }

    public string BuildFailureDetailsMessage()
    {
        if (Failures.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(
            Environment.NewLine,
            Failures.Select(f => $"• {f.ItemName}: {f.Reason}"));
    }
}

/// <summary>
/// مساعد مشترك في طبقة الواجهة فقط لمزامنة مرفقات المراسلة (الأصل الورقي) بعد الحفظ
/// وفتحها بشكل مباشر أو عبر قائمة اختيار صفحات واضحة.
/// </summary>
public static class CorrespondenceAttachmentSyncHelper
{
    public const string ScanFileDialogFilter =
        "صور وملفات PDF|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff;*.pdf|صور ممسوحة ضوئياً|*.jpg;*.jpeg;*.png;*.bmp;*.tif;*.tiff|ملفات PDF|*.pdf";

    public static async Task<CorrespondenceAttachmentSyncResult> ApplyPendingChangesAsync(
        int caseId,
        int correspondenceId,
        int? actorId,
        IReadOnlyCollection<int> unlinkAttachmentIds,
        IReadOnlyCollection<int> linkAttachmentIds,
        IReadOnlyCollection<PendingCorrespondenceAttachmentDraft> newFiles,
        ICaseService caseService,
        IFileManagerService fileManagerService,
        TimeProvider? timeProvider = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(caseService);
        ArgumentNullException.ThrowIfNull(fileManagerService);

        var result = new CorrespondenceAttachmentSyncResult();
        var now = (timeProvider ?? TimeProvider.System).GetLocalNow().DateTime;

        // 1. Unlink removed attachments first (keeps files intact in the complaint)
        if (unlinkAttachmentIds != null)
        {
            foreach (var attachmentId in unlinkAttachmentIds.Distinct())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await caseService.UnlinkAttachmentFromCorrespondenceAsync(attachmentId, actorId);
                    result.UnlinkedCount++;
                }
                catch (Exception ex)
                {
                    result.Failures.Add(($"مرفق #{attachmentId}", $"تعذر فك الارتباط: {ex.Message}"));
                }
            }
        }

        // 2. Link existing complaint attachments
        if (linkAttachmentIds != null)
        {
            foreach (var attachmentId in linkAttachmentIds.Distinct())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    await caseService.LinkAttachmentToCorrespondenceAsync(attachmentId, correspondenceId, actorId);
                    result.LinkedCount++;
                }
                catch (Exception ex)
                {
                    result.Failures.Add(($"مرفق #{attachmentId}", $"تعذر ربط المرفق بالمراسلة: {ex.Message}"));
                }
            }
        }

        // 3. Add newly attached disk files (stream-copied directly, never buffered as byte[])
        //    and clipboard-pasted PNG bytes (via AddCorrespondenceAttachmentFromBytesAsync)
        if (newFiles != null)
        {
            foreach (var draft in newFiles)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (draft.IsPastedImage)
                    {
                        await caseService.AddCorrespondenceAttachmentFromBytesAsync(
                            caseId,
                            correspondenceId,
                            draft.PastedPngBytes!,
                            draft.FileName,
                            description: "أصل ورقي للمراسلة (صورة ملصقة من الحافظة)",
                            actorId: actorId,
                            cancellationToken: cancellationToken);
                        result.AddedCount++;
                    }
                    else if (!string.IsNullOrWhiteSpace(draft.SourceFilePath))
                    {
                        await AddDiskFileToCorrespondenceAsync(
                            caseId,
                            correspondenceId,
                            draft.SourceFilePath,
                            draft.FileName,
                            actorId,
                            now,
                            caseService,
                            fileManagerService,
                            cancellationToken);
                        result.AddedCount++;
                    }
                }
                catch (Exception ex)
                {
                    result.Failures.Add((draft.FileName, ex.Message));
                }
            }
        }

        return result;
    }

    private static async Task AddDiskFileToCorrespondenceAsync(
        int caseId,
        int correspondenceId,
        string sourceFilePath,
        string displayFileName,
        int? actorId,
        DateTime uploadDate,
        ICaseService caseService,
        IFileManagerService fileManagerService,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("الملف المختار غير موجود أو تعذر الوصول إليه.", sourceFilePath);
        }

        if (!FileManagerService.IsSupportedCorrespondenceScanExtension(sourceFilePath))
        {
            throw new ArgumentException("صيغة الملف غير مدعومة لمرفقات المراسلات (JPG, JPEG, PNG, BMP, TIF, TIFF, PDF).");
        }

        string? copiedPhysicalPath = null;
        try
        {
            copiedPhysicalPath = await fileManagerService.CopyFileToCaseFolderAsync(
                sourceFilePath,
                caseId,
                bytesProgress: null,
                cancellationToken: cancellationToken);

            var fileInfo = new FileInfo(copiedPhysicalPath);
            var storedPath = fileManagerService.ToStoredManagedPath(copiedPhysicalPath);
            var fileName = string.IsNullOrWhiteSpace(displayFileName)
                ? Path.GetFileName(copiedPhysicalPath)
                : Path.GetFileName(copiedPhysicalPath);

            var attachment = new Attachment
            {
                CaseId = caseId,
                CorrespondenceId = correspondenceId,
                FileName = fileName,
                FilePath = storedPath,
                FileType = fileManagerService.GetFileType(copiedPhysicalPath),
                FileSize = fileInfo.Length,
                Description = "أصل ورقي للمراسلة",
                UploadDate = uploadDate,
                UploadedById = actorId.GetValueOrDefault()
            };

            await caseService.AddAttachmentAsync(attachment, actorId, isCopiedToCaseFolder: true);
        }
        catch
        {
            // Clean up newly copied managed file immediately if DB save fails
            if (!string.IsNullOrWhiteSpace(copiedPhysicalPath))
            {
                try
                {
                    fileManagerService.DeleteManagedFile(copiedPhysicalPath);
                }
                catch
                {
                    // Best-effort cleanup of orphaned copied file
                }
            }

            throw;
        }
    }

    public static void OpenPaperOriginals(
        FrameworkElement placementTarget,
        IReadOnlyList<Attachment> attachments,
        IFileManagerService fileManagerService,
        Action? openEditDialogFallback = null)
    {
        ArgumentNullException.ThrowIfNull(fileManagerService);

        if (attachments == null || attachments.Count == 0)
        {
            return;
        }

        if (attachments.Count == 1)
        {
            var single = attachments[0];
            AttachmentQuickActionHelper.OpenFile(single.FilePath, single.FileName, fileManagerService);
            return;
        }

        var menu = new ContextMenu
        {
            FlowDirection = FlowDirection.RightToLeft,
            PlacementTarget = placementTarget
        };

        var openIconGeom = placementTarget.TryFindResource("IconOpenFileGeometry") as Geometry;
        var editIconGeom = placementTarget.TryFindResource("IconEditGeometry") as Geometry;

        for (int i = 0; i < attachments.Count; i++)
        {
            var att = attachments[i];
            var sizeSuffix = !string.IsNullOrWhiteSpace(att.FormattedFileSize) && att.FormattedFileSize != "—"
                ? $" ({att.FormattedFileSize})"
                : string.Empty;
            var item = new MenuItem
            {
                Header = $"صفحة {i + 1}: {att.FileName}{sizeSuffix}",
                ToolTip = "فتح هذه الصفحة مباشرة"
            };
            if (openIconGeom != null)
            {
                item.Icon = CreateMenuIconPath(placementTarget, openIconGeom);
            }
            item.Click += (_, _) =>
                AttachmentQuickActionHelper.OpenFile(att.FilePath, att.FileName, fileManagerService);
            menu.Items.Add(item);
        }

        if (openEditDialogFallback != null)
        {
            menu.Items.Add(new Separator());
            var manageItem = new MenuItem
            {
                Header = "إدارة صفحات الأصل الورقي...",
                ToolTip = "فتح حوار تعديل المراسلة لإدارة الصفحات المرتبطة"
            };
            if (editIconGeom != null)
            {
                manageItem.Icon = CreateMenuIconPath(placementTarget, editIconGeom);
            }
            manageItem.Click += (_, _) => openEditDialogFallback();
            menu.Items.Add(manageItem);
        }

        menu.IsOpen = true;
    }

    private static System.Windows.Shapes.Path CreateMenuIconPath(FrameworkElement scope, Geometry geometry)
    {
        var path = new System.Windows.Shapes.Path
        {
            Data = geometry
        };
        if (scope.TryFindResource("AppMenuIconPathStyle") is Style iconStyle)
        {
            path.Style = iconStyle;
        }
        return path;
    }

    public static string WritePreviewStagingPng(byte[] pngBytes, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);

        var targetDir = AttachmentImageHelper.StagingRootDirectory;
        Directory.CreateDirectory(targetDir);

        var now = (timeProvider ?? TimeProvider.System).GetLocalNow().DateTime;
        var fileName = $"corr_preview_{now:yyyyMMdd_HHmmss}_{Guid.NewGuid():N}.png";
        var fullPath = Path.Combine(targetDir, fileName);

        File.WriteAllBytes(fullPath, pngBytes);
        return fullPath;
    }
}
