using ClosedXML.Excel;
using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة تصدير ملف الشكوى الشامل بضغطة واحدة إلى حزمة ZIP ذرية معزولة وآمنة.
/// تتعامل برفق مع المرفقات المفقودة أو المقفلة وتمنع تسرب أي ملفات قاعدة بيانات أو إعدادات حساسة.
/// </summary>
public sealed class CaseDossierExportService : ICaseDossierExportService
{
    private const int FileStreamBufferSize = 65536;

    private static readonly HashSet<string> BlockedFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "settings.json",
        "portable.mode"
    };

    private static readonly HashSet<string> BlockedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".db",
        ".db-wal",
        ".db-shm"
    };

    private readonly ICaseService _caseService;
    private readonly IWordExportService _wordExportService;
    private readonly IFileManagerService _fileManagerService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;

    public CaseDossierExportService(
        ICaseService caseService,
        IWordExportService wordExportService,
        IFileManagerService fileManagerService,
        ICurrentUserSession currentUserSession,
        TimeProvider? timeProvider = null)
    {
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _wordExportService = wordExportService ?? throw new ArgumentNullException(nameof(wordExportService));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<CaseDossierExportResult> ExportCaseDossierToZipAsync(
        int caseId,
        string outputZipPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (caseId <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(caseId), "معرّف الشكوى غير صالح.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(outputZipPath);
        cancellationToken.ThrowIfCancellationRequested();

        var fullCase = await _caseService.GetCaseByIdAsync(caseId);
        if (fullCase == null)
        {
            throw new ArgumentException($"الشكوى رقم {caseId} غير موجودة.", nameof(caseId));
        }

        return await ExportCaseDossierToZipAsync(fullCase, outputZipPath, progress, cancellationToken);
    }

    public async Task<CaseDossierExportResult> ExportCaseDossierToZipAsync(
        Case fullCase,
        string outputZipPath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fullCase);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputZipPath);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedZipPath = Path.GetFullPath(EnsureZipExtension(outputZipPath.Trim()));
        var destinationDir = Path.GetDirectoryName(resolvedZipPath) ?? AppContext.BaseDirectory;
        Directory.CreateDirectory(destinationDir);

        var caseNumberDisplay = CaseNumberHelper.GetDisplayNumber(fullCase, $"Case_{fullCase.Id}");
        var safeCaseNumberToken = SanitizeFileNameSegment(caseNumberDisplay, fallback: $"Case_{fullCase.Id}");

        var correspondences = (fullCase.Correspondences ?? Enumerable.Empty<Correspondence>())
            .Where(c => c != null && !c.IsDeleted)
            .OrderBy(c => c.SentDate)
            .ThenBy(c => c.YearlySequenceNumber, StringComparer.Ordinal)
            .ToList();

        var attachments = (fullCase.Attachments ?? Enumerable.Empty<Attachment>())
            .OrderBy(a => a.UploadDate)
            .ThenBy(a => a.Id)
            .ToList();

        int totalSteps = attachments.Count + 3; // Word + Excel + attachments + Manifest/Finalize
        var tempZipPath = WordRtlDocumentBuilder.CreateSameDirectoryTempPath(resolvedZipPath);
        var tempWordPath = WordRtlDocumentBuilder.CreateSameDirectoryTempPath(
            Path.Combine(destinationDir, $"بطاقة_الشكوى_{safeCaseNumberToken}.docx"));
        var tempExcelPath = WordRtlDocumentBuilder.CreateSameDirectoryTempPath(
            Path.Combine(destinationDir, $"سجل_المراسلات_{safeCaseNumberToken}.xlsx"));

        var includedEntries = new List<string>();
        var missingOrUnreadable = new List<string>();
        var skippedBlocked = new List<string>();
        int exportedAttachmentsCount = 0;
        bool movedToTarget = false;

        try
        {
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalSteps,
                StageMessage = "جاري إنشاء بطاقة الشكوى بصيغة Word...",
                IsIndeterminate = false
            });

            // 1. Generate Word Complaint Card (.docx) in destination directory temp file
            await _wordExportService.ExportCaseCardToWordAsync(
                fullCase,
                tempWordPath,
                progress: null,
                cancellationToken: cancellationToken);

            // Note: EnsureDocxExtension may append .docx to tempWordPath
            var actualTempWordPath = WordRtlDocumentBuilder.EnsureDocxExtension(tempWordPath);

            cancellationToken.ThrowIfCancellationRequested();

            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 1,
                TotalRows = totalSteps,
                StageMessage = "جاري تجهيز سجل المراسلات بصيغة Excel...",
                IsIndeterminate = false
            });

            await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();

                // 2. Generate RTL Correspondences Excel workbook (.xlsx) with strict Formula-Injection protection
                WriteCorrespondencesExcel(tempExcelPath, fullCase, correspondences);

                cancellationToken.ThrowIfCancellationRequested();

                var wordEntryName = NormalizeZipEntryPath($"بطاقة_الشكوى_{safeCaseNumberToken}.docx");
                var excelEntryName = NormalizeZipEntryPath($"سجل_المراسلات_{safeCaseNumberToken}.xlsx");
                var manifestEntryName = NormalizeZipEntryPath("ملخص_حزمة_الشكوى.txt");

                using (var zipStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, FileStreamBufferSize))
                using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false, Encoding.UTF8))
                {
                    AddFileToArchive(archive, actualTempWordPath, wordEntryName);
                    includedEntries.Add(wordEntryName);

                    AddFileToArchive(archive, tempExcelPath, excelEntryName);
                    includedEntries.Add(excelEntryName);

                    // 3. Copy all linked/managed physical attachments safely with sanitized collision-safe filenames
                    var usedAttachmentEntryNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                    for (int i = 0; i < attachments.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var attachment = attachments[i];

                        progress?.Report(new ExportProgressInfo
                        {
                            ProcessedRows = 2 + i,
                            TotalRows = totalSteps,
                            StageMessage = $"جاري تضمين المرفق {i + 1} من {attachments.Count}...",
                            IsIndeterminate = false
                        });

                        var displayName = !string.IsNullOrWhiteSpace(attachment.FileName)
                            ? attachment.FileName.Trim()
                            : Path.GetFileName(attachment.FilePath ?? string.Empty);

                        var resolvedSourcePath = _fileManagerService.ResolveAttachmentPath(attachment.FilePath);

                        if (IsBlockedFileName(displayName) || IsBlockedFileName(Path.GetFileName(resolvedSourcePath)))
                        {
                            skippedBlocked.Add(string.IsNullOrWhiteSpace(displayName) ? "(ملف محظور)" : displayName);
                            continue;
                        }

                        if (string.IsNullOrWhiteSpace(resolvedSourcePath) || !File.Exists(resolvedSourcePath))
                        {
                            missingOrUnreadable.Add($"{(string.IsNullOrWhiteSpace(displayName) ? $"مرفق #{attachment.Id}" : displayName)} (الملف غير موجود على المسار المحفوظ)");
                            continue;
                        }

                        var safeBaseName = SanitizeAttachmentFileName(displayName, Path.GetFileName(resolvedSourcePath), attachment.Id);
                        var uniqueEntryName = AllocateUniqueAttachmentEntryPath(safeBaseName, usedAttachmentEntryNames);

                        try
                        {
                            AddFileToArchive(archive, resolvedSourcePath, uniqueEntryName);
                            includedEntries.Add(uniqueEntryName);
                            exportedAttachmentsCount++;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            missingOrUnreadable.Add($"{safeBaseName} (تعذرت القراءة أو الملف مقفل: {ex.Message})");
                        }
                    }

                    // 4. Write UTF-8 BOM Arabic summary manifest inside ZIP
                    var activeCorrIds = correspondences.Select(c => c.Id).Where(id => id > 0).ToHashSet();
                    int linkedToCorrespondenceCount = attachments.Count(a =>
                        a.CorrespondenceId.HasValue &&
                        (activeCorrIds.Contains(a.CorrespondenceId.Value) ||
                         (a.Correspondence != null && !a.Correspondence.IsDeleted)));

                    var manifestContent = BuildManifestText(
                        fullCase,
                        caseNumberDisplay,
                        correspondences.Count,
                        attachments.Count,
                        exportedAttachmentsCount,
                        linkedToCorrespondenceCount,
                        includedEntries,
                        missingOrUnreadable,
                        skippedBlocked,
                        _timeProvider.GetLocalNow().DateTime);

                    var manifestEntry = archive.CreateEntry(manifestEntryName, CompressionLevel.Optimal);
                    using (var entryStream = manifestEntry.Open())
                    using (var writer = new StreamWriter(entryStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
                    {
                        writer.Write(manifestContent);
                        writer.Flush();
                    }

                    includedEntries.Add(manifestEntryName);
                }

                cancellationToken.ThrowIfCancellationRequested();

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalSteps - 1,
                    TotalRows = totalSteps,
                    StageMessage = "جاري التحقق من سلامة حزمة الشكوى وحفظها...",
                    IsIndeterminate = true
                });

                // Verify ZIP integrity before atomic replace
                using (var verifyZip = ZipFile.OpenRead(tempZipPath))
                {
                    if (verifyZip.Entries.Count < 3)
                    {
                        throw new InvalidDataException("فشل التحقق من محتويات حزمة الشكوى قبل الحفظ النهائي.");
                    }
                }

                File.Move(tempZipPath, resolvedZipPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalSteps,
                    TotalRows = totalSteps,
                    StageMessage = "اكتمل تصدير ملف الشكوى الشامل بنجاح",
                    IsIndeterminate = false
                });
            }, cancellationToken);
        }
        finally
        {
            WordRtlDocumentBuilder.TryDeleteFileQuietly(tempWordPath);
            WordRtlDocumentBuilder.TryDeleteFileQuietly(WordRtlDocumentBuilder.EnsureDocxExtension(tempWordPath));
            WordRtlDocumentBuilder.TryDeleteFileQuietly(tempExcelPath);

            if (!movedToTarget)
            {
                WordRtlDocumentBuilder.TryDeleteFileQuietly(tempZipPath);
            }
        }

        await TryLogDossierAuditAsync(fullCase, resolvedZipPath, exportedAttachmentsCount, missingOrUnreadable.Count);

        return new CaseDossierExportResult
        {
            ZipFilePath = resolvedZipPath,
            CaseNumber = caseNumberDisplay,
            ExportedAttachmentsCount = exportedAttachmentsCount,
            TotalLinkedAttachmentsCount = attachments.Count,
            CorrespondencesCount = correspondences.Count,
            MissingOrUnreadableAttachments = missingOrUnreadable,
            SkippedBlockedFiles = skippedBlocked,
            IncludedEntries = includedEntries
        };
    }

    private static string EnsureZipExtension(string filePath)
    {
        return string.Equals(Path.GetExtension(filePath), ".zip", StringComparison.OrdinalIgnoreCase)
            ? filePath
            : filePath + ".zip";
    }

    internal static bool IsBlockedFileName(string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var trimmed = Path.GetFileName(fileName.Trim());
        if (BlockedFileNames.Contains(trimmed))
        {
            return true;
        }

        var ext = Path.GetExtension(trimmed);
        if (BlockedExtensions.Contains(ext))
        {
            return true;
        }

        return trimmed.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase) ||
               trimmed.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase);
    }

    public static string SanitizeFileNameSegment(string? rawName, string fallback = "item")
    {
        if (string.IsNullOrWhiteSpace(rawName))
        {
            return fallback;
        }

        var invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(rawName.Length);
        foreach (var ch in rawName.Trim())
        {
            if (ch == '/' || ch == '\\' || ch == ':' || ch == '\0' || Array.IndexOf(invalidChars, ch) >= 0)
            {
                sb.Append('_');
            }
            else
            {
                sb.Append(ch);
            }
        }

        var sanitized = sb.ToString().Trim(' ', '.');
        while (sanitized.Contains("..", StringComparison.Ordinal))
        {
            sanitized = sanitized.Replace("..", "_", StringComparison.Ordinal);
        }

        return string.IsNullOrWhiteSpace(sanitized) ? fallback : sanitized;
    }

    private static string SanitizeAttachmentFileName(string? displayFileName, string? fallbackFileName, int attachmentId)
    {
        var candidate = !string.IsNullOrWhiteSpace(displayFileName) ? displayFileName : fallbackFileName;
        var baseName = Path.GetFileName(candidate?.Replace('\\', '/').Trim() ?? string.Empty);
        var sanitized = SanitizeFileNameSegment(baseName, $"attachment_{attachmentId}");

        if (sanitized.Length > 120)
        {
            var ext = Path.GetExtension(sanitized);
            var stem = Path.GetFileNameWithoutExtension(sanitized);
            var maxStem = Math.Max(16, 120 - ext.Length);
            sanitized = stem[..Math.Min(stem.Length, maxStem)] + ext;
        }

        return sanitized;
    }

    private static string NormalizeZipEntryPath(string rawEntryPath)
    {
        var normalized = rawEntryPath.Replace('\\', '/').TrimStart('/');
        if (normalized.Contains("..", StringComparison.Ordinal) || normalized.Contains(':', StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"مسار الإدخال داخل الحزمة غير آمن: {rawEntryPath}");
        }

        return normalized;
    }

    private static string AllocateUniqueAttachmentEntryPath(string safeFileName, HashSet<string> usedEntryNames)
    {
        var candidate = NormalizeZipEntryPath($"Attachments/{safeFileName}");
        if (usedEntryNames.Add(candidate))
        {
            return candidate;
        }

        var stem = Path.GetFileNameWithoutExtension(safeFileName);
        var ext = Path.GetExtension(safeFileName);
        int counter = 1;
        while (true)
        {
            candidate = NormalizeZipEntryPath($"Attachments/{stem}_{counter}{ext}");
            if (usedEntryNames.Add(candidate))
            {
                return candidate;
            }

            counter++;
        }
    }

    private static void AddFileToArchive(ZipArchive archive, string sourceFilePath, string entryPath)
    {
        var entry = archive.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var sourceStream = new FileStream(sourceFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, FileStreamBufferSize);
        using var entryStream = entry.Open();
        sourceStream.CopyTo(entryStream, FileStreamBufferSize);
    }

    private static void WriteCorrespondencesExcel(string filePath, Case fullCase, IReadOnlyList<Correspondence> correspondences)
    {
        string[] headers =
        {
            "رقم الشكوى",
            "الرقم السنوي",
            "الرقم المرجعي",
            "تاريخ الإرسال",
            "المرسل",
            "المستلم",
            "الموضوع",
            "محتوى المراسلة",
            "تحتاج رد",
            "موعد الرد المتوقع",
            "تاريخ الاستلام",
            "محتوى الرد",
            "تاريخ الرد",
            "كاتب المراسلة",
            "المرفقات المرتبطة"
        };

        using var workbook = new XLWorkbook();
        var ws = workbook.Worksheets.Add("سجل المراسلات");
        ws.RightToLeft = true;
        ws.Style.Font.FontName = "Segoe UI";
        ws.Style.Font.FontSize = 11;

        for (int col = 0; col < headers.Length; col++)
        {
            var cell = ws.Cell(1, col + 1);
            cell.Value = headers[col];
            cell.Style.NumberFormat.Format = "@";
        }

        var headerRange = ws.Range(1, 1, 1, headers.Length);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Font.FontColor = XLColor.White;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E3A5F");
        headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        headerRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        headerRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        ws.Row(1).Height = 26;
        ws.SheetView.FreezeRows(1);

        var caseNumber = CaseNumberHelper.GetDisplayNumber(fullCase, string.Empty);
        var caseAttachmentsByCorrId = (fullCase.Attachments ?? Enumerable.Empty<Attachment>())
            .Where(a => a != null && a.CorrespondenceId.HasValue)
            .GroupBy(a => a.CorrespondenceId!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        for (int i = 0; i < correspondences.Count; i++)
        {
            var c = correspondences[i];
            int r = i + 2;

            var linkedNames = new List<string>();
            if (c.Attachments != null && c.Attachments.Count > 0)
            {
                foreach (var att in c.Attachments)
                {
                    if (!string.IsNullOrWhiteSpace(att?.FileName))
                    {
                        linkedNames.Add(att.FileName.Trim());
                    }
                }
            }
            else if (c.Id > 0 && caseAttachmentsByCorrId.TryGetValue(c.Id, out var fromCase))
            {
                foreach (var att in fromCase)
                {
                    if (!string.IsNullOrWhiteSpace(att.FileName))
                    {
                        linkedNames.Add(att.FileName.Trim());
                    }
                }
            }

            var linkedAttachmentsText = linkedNames.Count > 0
                ? CaseExportService.SanitizeXmlString(string.Join("، ", linkedNames))
                : "—";

            var values = new[]
            {
                caseNumber,
                c.YearlySequenceNumber ?? string.Empty,
                c.ManualReferenceNumber ?? string.Empty,
                DateDisplayFormatter.FormatDate(c.SentDate),
                c.Sender ?? string.Empty,
                c.Receiver ?? string.Empty,
                c.Subject ?? string.Empty,
                c.MessageContent ?? string.Empty,
                c.RequiresReply ? "نعم" : "لا",
                DateDisplayFormatter.FormatDate(c.ExpectedReplyDate),
                DateDisplayFormatter.FormatDate(c.DateReceived),
                c.ResponseContent ?? string.Empty,
                DateDisplayFormatter.FormatDate(c.ResponseDate),
                c.CreatedBy?.Name ?? string.Empty,
                linkedAttachmentsText
            };

            for (int col = 0; col < values.Length; col++)
            {
                var cell = ws.Cell(r, col + 1);
                CaseExportService.WriteSafeTextCell(cell, values[col]);
            }

            ws.Row(r).Height = 22;
            if (i % 2 == 1)
            {
                ws.Range(r, 1, r, headers.Length).Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
            }
        }

        if (correspondences.Count > 0)
        {
            var dataRange = ws.Range(2, 1, correspondences.Count + 1, headers.Length);
            dataRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            dataRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
            dataRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");

            // Wrap multiline message/response and linked-attachments columns
            ws.Range(2, 8, correspondences.Count + 1, 8).Style.Alignment.WrapText = true;
            ws.Range(2, 12, correspondences.Count + 1, 12).Style.Alignment.WrapText = true;
            ws.Range(2, 15, correspondences.Count + 1, 15).Style.Alignment.WrapText = true;
        }

        ws.Range(1, 1, Math.Max(1, correspondences.Count + 1), headers.Length).SetAutoFilter();
        for (int col = 1; col <= headers.Length; col++)
        {
            ws.Column(col).Width = col is 8 or 12 ? 38 : col is 7 or 15 ? 28 : 16;
        }

        using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None, FileStreamBufferSize);
        workbook.SaveAs(fs);
        fs.Flush(flushToDisk: true);
    }

    private static string BuildManifestText(
        Case fullCase,
        string caseNumberDisplay,
        int correspondencesCount,
        int totalAttachments,
        int exportedAttachments,
        int linkedToCorrespondenceCount,
        IReadOnlyList<string> includedEntries,
        IReadOnlyList<string> missingOrUnreadable,
        IReadOnlyList<string> skippedBlocked,
        DateTime generatedAt)
    {
        var sb = new StringBuilder();
        sb.AppendLine("============================================================");
        sb.AppendLine("تقرير تصدير ملف الشكوى الشامل — نظام إدارة شكاوى العملاء");
        sb.AppendLine("============================================================");
        sb.AppendLine($"تاريخ التصدير: {DateDisplayFormatter.FormatDateTime(generatedAt)}");
        sb.AppendLine($"رقم الشكوى: {caseNumberDisplay}");
        sb.AppendLine($"اسم العميل: {fullCase.CustomerName}");
        sb.AppendLine($"رقم المشترك: {SubscriberNumberFormatter.FormatForDisplay(fullCase.SubscriberNumber)}");
        if (fullCase.SubscriberType.HasValue)
        {
            sb.AppendLine($"نوع المشترك: {CaseV2ExportFormatter.FormatSubscriberType(fullCase.SubscriberType)}");
        }
        if (!string.IsNullOrWhiteSpace(fullCase.MeterNumber))
        {
            sb.AppendLine($"رقم العداد: {CaseV2ExportFormatter.FormatMeterNumber(fullCase.MeterNumber)}");
        }
        sb.AppendLine($"موضوع الشكوى: {WordRtlDocumentBuilder.SafeText(fullCase.Title)}");
        sb.AppendLine($"حالة الشكوى: {WordRtlDocumentBuilder.SafeText(fullCase.Status)}");
        var activeActionsCount = CaseV2ExportFormatter.FormatActiveCaseActions(fullCase).Count;
        if (activeActionsCount > 0)
        {
            sb.AppendLine($"عدد الإجراءات الزمنية: {activeActionsCount.ToString(CultureInfo.InvariantCulture)}");
        }
        sb.AppendLine($"عدد المراسلات: {correspondencesCount.ToString(CultureInfo.InvariantCulture)}");
        sb.AppendLine($"المرفقات المصدّرة: {exportedAttachments.ToString(CultureInfo.InvariantCulture)} من {totalAttachments.ToString(CultureInfo.InvariantCulture)}");
        if (linkedToCorrespondenceCount > 0)
        {
            sb.AppendLine($"المرفقات المرتبطة بمراسلات: {linkedToCorrespondenceCount.ToString(CultureInfo.InvariantCulture)}");
        }
        sb.AppendLine();
        sb.AppendLine("--- الملفات المضمّنة في الحزمة ---");
        foreach (var entry in includedEntries)
        {
            sb.AppendLine($"- {entry}");
        }

        if (missingOrUnreadable.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- تنبيه: مرفقات مفقودة أو تعذرت قراءتها ---");
            foreach (var item in missingOrUnreadable)
            {
                sb.AppendLine($"! {item}");
            }
        }

        if (skippedBlocked.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("--- ملفات تم استبعادها تلقائياً لاعتبارات الأمان ---");
            foreach (var item in skippedBlocked)
            {
                sb.AppendLine($"! {item}");
            }
        }

        return sb.ToString();
    }

    private async Task TryLogDossierAuditAsync(Case fullCase, string zipPath, int exportedAttachmentsCount, int missingCount)
    {
        try
        {
            await _caseService.LogSystemAuditAsync(
                actionType: "تصدير بيانات",
                actionDescription: $"تم تصدير ملف الشكوى الشامل رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} (حزمة ZIP)",
                newValues: new
                {
                    ExportType = "ComplaintDossierZIP",
                    FileName = Path.GetFileName(zipPath),
                    ExportedAttachmentsCount = exportedAttachmentsCount,
                    MissingAttachmentsCount = missingCount
                },
                caseId: fullCase.Id > 0 ? fullCase.Id : null,
                actorId: _currentUserSession.CurrentUserId);
        }
        catch
        {
            // Non-fatal audit guard
        }
    }
}
