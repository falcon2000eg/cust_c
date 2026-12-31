using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class CaseExportService : ICaseExportService
{
    private const int ExportProgressBatchSize = 250;
    private const int ExportFileStreamBufferSize = 65536;
    private const int MaxZebraStripingRows = 5000;
    private const int MaxAutoAdjustContentRows = 2000;
    private const double MinExcelColumnWidth = 12;
    private const double MaxExcelColumnWidth = 45;
    private const double ExcelHeaderRowHeight = 26;
    private const double ExcelDataRowHeight = 22;

    private static readonly string[] ExportHeaders =
    {
        "رقم الشكوى",
        "اسم العميل",
        "رقم المشترك",
        "تصنيف المشكلة",
        "حالة المشكلة",
        "الأولوية",
        "تاريخ الإضافة",
        "آخر تعديل",
        "أنشئ بواسطة",
        "عدل بواسطة",
        "الموظف المسؤول",
        "رقم الهاتف",
        "تاريخ الاستلام",
        "تاريخ الحل",
        "عنوان القضية",
        "العنوان",
        "وصف المشكلة",
        "الإجراءات المتخذة",
        "آخر قراءة عداد",
        "تاريخ آخر قراءة",
        "مبلغ المديونية"
    };

    private readonly IDbContextFactory<AppDbContext>? _contextFactory;
    private readonly AppDbContext? _sharedContext;
    private readonly ICurrentUserSession? _currentUserSession;
    private readonly TimeProvider _timeProvider;

    [ActivatorUtilitiesConstructor]
    public CaseExportService(
        IDbContextFactory<AppDbContext> contextFactory,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public CaseExportService(
        AppDbContext context,
        ICurrentUserSession? currentUserSession = null,
        TimeProvider? timeProvider = null)
    {
        _sharedContext = context ?? throw new ArgumentNullException(nameof(context));
        _currentUserSession = currentUserSession;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    private ValueTask<DbContextLease> AcquireContextAsync(CancellationToken cancellationToken = default) =>
        DbContextLease.AcquireAsync(_contextFactory, _sharedContext, cancellationToken);

    public async Task<string> GenerateCaseReportAsync(int caseId)
    {
        Case? caseData;
        await using (var lease = await AcquireContextAsync())
        {
            caseData = await lease.Context.Cases
                .AsNoTracking()
                .AsSplitQuery()
                .Include(c => c.Category)
                .Include(c => c.CreatedBy)
                .Include(c => c.ModifiedBy)
                .Include(c => c.SolvedBy)
                .Include(c => c.ResponsibleEmployee)
                .Include(c => c.Correspondences)
                    .ThenInclude(co => co.CreatedBy)
                .Include(c => c.Attachments)
                    .ThenInclude(a => a.UploadedBy)
                .Include(c => c.AuditLogs)
                    .ThenInclude(l => l.PerformedBy)
                .FirstOrDefaultAsync(c => c.Id == caseId);
        }

        if (caseData == null)
            throw new ArgumentException("Case not found", nameof(caseId));

        var report = new StringBuilder();
        report.AppendLine("========== تقرير حالة عميل ==========");
        report.AppendLine();
        report.AppendLine("--- بيانات المشكلة ---");
        report.AppendLine($"رقم الشكوى: {CaseNumberHelper.GetDisplayNumber(caseData)}");
        report.AppendLine($"اسم العميل: {caseData.CustomerName}");
        report.AppendLine($"عنوان القضية: {(string.IsNullOrWhiteSpace(caseData.Title) ? "—" : caseData.Title.Trim())}");
        report.AppendLine($"رقم المشترك: {SubscriberNumberFormatter.FormatForDisplay(caseData.SubscriberNumber)}");
        report.AppendLine($"الهاتف: {caseData.Phone ?? ""}");
        report.AppendLine($"العنوان: {caseData.Address ?? ""}");
        report.AppendLine($"تصنيف المشكلة: {caseData.Category?.CategoryName ?? ""}");
        report.AppendLine($"حالة المشكلة: {caseData.Status}");
        report.AppendLine($"الأولوية: {CasePriorities.Normalize(caseData.Priority)}");
        report.AppendLine($"وصف المشكلة: {caseData.ProblemDescription ?? ""}");
        report.AppendLine($"الإجراءات المتخذة: {caseData.ActionsTaken ?? ""}");
        report.AppendLine($"آخر قراءة عداد: {caseData.LastMeterReading}");
        report.AppendLine($"تاريخ آخر قراءة: {caseData.LastReadingDate}");
        report.AppendLine($"مبلغ الدين: {caseData.DebtAmount}");
        report.AppendLine($"تاريخ الورود: {caseData.ReceivedDate}");
        report.AppendLine($"تاريخ الإنشاء: {caseData.CreatedDate}");
        report.AppendLine($"أنشئ بواسطة: {caseData.CreatedBy?.Name ?? ""}");
        report.AppendLine($"تاريخ التعديل: {caseData.ModifiedDate}");
        report.AppendLine($"عدل بواسطة: {caseData.ModifiedBy?.Name ?? ""}");
        report.AppendLine($"الموظف المسؤول: {caseData.ResponsibleEmployee?.Name ?? "غير محدد"}");
        report.AppendLine($"تم الحل بواسطة: {caseData.SolvedBy?.Name ?? ""}");
        report.AppendLine($"تاريخ الحل: {caseData.SolvedDate}");

        report.AppendLine();
        report.AppendLine("--- المرفقات ---");
        if (caseData.Attachments?.Any() == true)
        {
            foreach (var attachment in caseData.Attachments)
            {
                report.AppendLine($"ملف: {attachment.FileName} | الوصف: {attachment.Description ?? ""} | التاريخ: {attachment.UploadDate}");
            }
        }
        else
        {
            report.AppendLine("لا يوجد مرفقات");
        }

        report.AppendLine();
        report.AppendLine("--- المراسلات ---");
        if (caseData.Correspondences?.Any() == true)
        {
            foreach (var correspondence in caseData.Correspondences)
            {
                report.AppendLine($"مرسل: {correspondence.Sender} | التاريخ: {correspondence.SentDate}");
                if (!string.IsNullOrWhiteSpace(correspondence.ManualReferenceNumber))
                    report.AppendLine($"رقم المراسلة الورقي / المرجعي: {correspondence.ManualReferenceNumber.Trim()}");
                if (!string.IsNullOrWhiteSpace(correspondence.CreatedBy?.Name))
                    report.AppendLine($"كاتب المراسلة: {correspondence.CreatedBy.Name.Trim()}");
                if (!string.IsNullOrWhiteSpace(correspondence.Subject))
                    report.AppendLine($"الموضوع: {correspondence.Subject.Trim()}");
                if (!string.IsNullOrWhiteSpace(correspondence.Receiver))
                    report.AppendLine($"المستلم: {correspondence.Receiver.Trim()}");
                if (CaseAuditSerializer.NormalizeOptionalDate(correspondence.DateReceived) is DateTime receivedDate)
                    report.AppendLine($"تاريخ الاستلام: {receivedDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)}");
                report.AppendLine($"المحتوى: {correspondence.MessageContent}");
                if (!string.IsNullOrWhiteSpace(correspondence.ResponseContent))
                    report.AppendLine($"محتوى الرد: {correspondence.ResponseContent.Trim()}");
                if (CaseAuditSerializer.NormalizeOptionalDate(correspondence.ResponseDate) is DateTime responseDate)
                    report.AppendLine($"تاريخ الرد: {responseDate.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)}");
                report.AppendLine("---");
            }
        }
        else
        {
            report.AppendLine("لا يوجد مراسلات");
        }

        report.AppendLine();
        report.AppendLine("--- سجل التعديلات ---");
        if (caseData.AuditLogs?.Any() == true)
        {
            foreach (var log in caseData.AuditLogs)
            {
                report.AppendLine($"{log.ActionType} | {log.ActionDescription} | {log.PerformedByName} | {log.Timestamp}");
            }
        }
        else
        {
            report.AppendLine("لا يوجد سجل تعديلات");
        }

        return report.ToString();
    }

    public async Task<IEnumerable<Case>> GetCasesForExportAsync()
    {
        await using var lease = await AcquireContextAsync();
        return await lease.Context.Cases
            .AsNoTracking()
            .Include(c => c.Category)
            .Include(c => c.CreatedBy)
            .Include(c => c.ModifiedBy)
            .Include(c => c.SolvedBy)
            .Include(c => c.ResponsibleEmployee)
            .OrderByDescending(c => c.CreatedDate)
            .ToListAsync();
    }

    public Task<string> ExportCasesToCsvAsync(IEnumerable<Case> cases, string filePath) =>
        ExportCasesToCsvAsync(cases, filePath, progress: null, cancellationToken: default);

    public async Task<string> ExportCasesToCsvAsync(
        IEnumerable<Case> cases,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshotCases = cases as IReadOnlyList<Case> ?? cases.ToList();
        int totalRows = snapshotCases.Count;

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalRows,
                StageMessage = "جاري تجهيز ملف CSV...",
                IsIndeterminate = totalRows == 0
            });

            var targetFullPath = Path.GetFullPath(filePath);
            var directory = Path.GetDirectoryName(targetFullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempFilePath = Path.Combine(
                directory ?? Path.GetTempPath(),
                $".{Path.GetFileName(targetFullPath)}.{Guid.NewGuid():N}.tmp");
            bool movedToTarget = false;

            try
            {
                using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, ExportFileStreamBufferSize))
                using (var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true))
                {
                    NewLine = "\r\n"
                })
                {
                    writer.WriteLine(string.Join(",", ExportHeaders.Select(FormatCsvField)));

                    for (int i = 0; i < totalRows; i++)
                    {
                        if ((i % ExportProgressBatchSize) == 0)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            progress?.Report(new ExportProgressInfo
                            {
                                ProcessedRows = i,
                                TotalRows = totalRows,
                                StageMessage = "جاري كتابة سجلات CSV...",
                                IsIndeterminate = false
                            });
                        }

                        var row = MapCaseToExportRow(snapshotCases[i]);
                        writer.WriteLine(string.Join(",", row.Select(FormatCsvField)));
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    writer.Flush();
                    fs.Flush(flushToDisk: true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "جاري إنهاء حفظ الملف...",
                    IsIndeterminate = true
                });

                File.Move(tempFilePath, targetFullPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "اكتمل التصدير بنجاح",
                    IsIndeterminate = false
                });
            }
            finally
            {
                if (!movedToTarget)
                {
                    TryDeleteTempFile(tempFilePath);
                }
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogExportAuditAsync("CSV", totalRows, filePath, scope: "قائمة المشاكل");
        return filePath;
    }

    public Task<string> ExportCasesToExcelAsync(IEnumerable<Case> cases, string filePath) =>
        ExportCasesToExcelAsync(cases, filePath, progress: null, cancellationToken: default);

    public async Task<string> ExportCasesToExcelAsync(
        IEnumerable<Case> cases,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshotCases = cases as IReadOnlyList<Case> ?? cases.ToList();
        int totalRows = snapshotCases.Count;

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalRows,
                StageMessage = "جاري تجهيز البيانات للتصدير...",
                IsIndeterminate = totalRows == 0
            });

            var rows = new List<string[]>(totalRows);
            for (int i = 0; i < totalRows; i++)
            {
                if ((i % ExportProgressBatchSize) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                rows.Add(MapCaseToExportRow(snapshotCases[i]));
            }

            var targetFullPath = Path.GetFullPath(filePath);
            var directory = Path.GetDirectoryName(targetFullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempFilePath = Path.Combine(
                directory ?? Path.GetTempPath(),
                $".{Path.GetFileName(targetFullPath)}.{Guid.NewGuid():N}.tmp");
            bool movedToTarget = false;

            try
            {
                using var workbook = new XLWorkbook();
                var worksheet = workbook.Worksheets.Add("الحالات");
                WriteCasesWorksheet(
                    worksheet,
                    ExportHeaders,
                    rows,
                    centeredColumns: new[] { 0, 2, 4, 5, 6, 7, 11, 12, 13, 18, 19, 20 },
                    progress,
                    cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "جاري حفظ وضغط ملف Excel...",
                    IsIndeterminate = true
                });

                using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, ExportFileStreamBufferSize))
                {
                    workbook.SaveAs(fs);
                    fs.Flush(flushToDisk: true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempFilePath, targetFullPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "اكتمل التصدير بنجاح",
                    IsIndeterminate = false
                });
            }
            finally
            {
                if (!movedToTarget)
                {
                    TryDeleteTempFile(tempFilePath);
                }
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogExportAuditAsync("Excel", totalRows, filePath, scope: "قائمة المشاكل");
        return filePath;
    }

    public async Task<string> ExportAgingReportToExcelAsync(
        CaseStatistics statistics,
        IEnumerable<Case> activeCases,
        string filePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(statistics);
        ArgumentNullException.ThrowIfNull(activeCases);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshotActiveCases = activeCases as IReadOnlyList<Case> ?? activeCases.ToList();
        int totalRows = snapshotActiveCases.Count;
        var referenceToday = _timeProvider.GetLocalNow().Date;

        string[] agingHeaders =
        {
            "رقم الشكوى",
            "اسم العميل",
            "رقم المشترك",
            "رقم الهاتف",
            "التصنيف",
            "الحالة",
            "الأولوية",
            "تاريخ الاستلام / الإنشاء",
            "عمر الحالة (يوم)",
            "الشريحة العمرية",
            "الموظف المسؤول",
            "عنوان القضية"
        };

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(new ExportProgressInfo
            {
                ProcessedRows = 0,
                TotalRows = totalRows,
                StageMessage = "جاري تجهيز تقرير عمر الحالات...",
                IsIndeterminate = totalRows == 0
            });

            var rows = new List<string[]>(totalRows);
            for (int i = 0; i < totalRows; i++)
            {
                if ((i % ExportProgressBatchSize) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                var c = snapshotActiveCases[i];
                var effectiveDate = CaseAgingHelper.GetEffectiveCaseDate(c);
                var ageDays = CaseAgingHelper.ComputeCaseAgeDays(c, referenceToday);
                var bucket = CaseAgingHelper.GetActiveCaseAgingBucket(c, referenceToday) ?? "غير محدد";

                rows.Add(new[]
                {
                    c.CaseNumber?.Trim() ?? string.Empty,
                    c.CustomerName ?? string.Empty,
                    SubscriberNumberFormatter.FormatForDisplay(c.SubscriberNumber),
                    c.Phone ?? string.Empty,
                    c.Category?.CategoryName ?? string.Empty,
                    c.Status ?? string.Empty,
                    CasePriorities.Normalize(c.Priority),
                    FormatExportDate(effectiveDate),
                    ageDays.ToString(CultureInfo.InvariantCulture),
                    bucket,
                    c.ResponsibleEmployee?.Name ?? "غير محدد",
                    c.Title?.Trim() ?? string.Empty
                });
            }

            var targetFullPath = Path.GetFullPath(filePath);
            var directory = Path.GetDirectoryName(targetFullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempFilePath = Path.Combine(
                directory ?? Path.GetTempPath(),
                $".{Path.GetFileName(targetFullPath)}.{Guid.NewGuid():N}.tmp");
            bool movedToTarget = false;

            try
            {
                using var workbook = new XLWorkbook();

                // Sheet 1: Aging Summary
                var summarySheet = workbook.Worksheets.Add("ملخص عمر الحالات");
                summarySheet.RightToLeft = true;
                summarySheet.Style.Font.FontName = "Segoe UI";
                summarySheet.Style.Font.FontSize = 11;

                summarySheet.Cell(1, 1).Value = "الشريحة العمرية للحالات النشطة";
                summarySheet.Cell(1, 2).Value = "عدد الحالات";
                summarySheet.Cell(1, 3).Value = "النسبة من النشطة";
                var sumHeader = summarySheet.Range(1, 1, 1, 3);
                sumHeader.Style.Font.Bold = true;
                sumHeader.Style.Font.FontColor = XLColor.White;
                sumHeader.Style.Fill.BackgroundColor = XLColor.FromHtml("#2B579A");
                sumHeader.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                sumHeader.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                summarySheet.Row(1).Height = ExcelHeaderRowHeight;

                var bucketRows = new (string Label, int Count)[]
                {
                    (CaseAgingHelper.UnderOneYear, statistics.ActiveCasesUnderOneYear),
                    (CaseAgingHelper.OneToThreeYears, statistics.ActiveCasesOneToThreeYears),
                    (CaseAgingHelper.ThreeToFiveYears, statistics.ActiveCasesThreeToFiveYears),
                    (CaseAgingHelper.OverFiveYears, statistics.ActiveCasesOverFiveYears)
                };

                int activeTotal = Math.Max(0, statistics.ActiveCases);
                for (int idx = 0; idx < bucketRows.Length; idx++)
                {
                    int r = idx + 2;
                    double pct = activeTotal > 0 ? (double)bucketRows[idx].Count / activeTotal * 100.0 : 0.0;
                    summarySheet.Cell(r, 1).Value = bucketRows[idx].Label;
                    summarySheet.Cell(r, 2).Value = bucketRows[idx].Count.ToString(CultureInfo.InvariantCulture);
                    summarySheet.Cell(r, 3).Value = string.Create(CultureInfo.InvariantCulture, $"{pct:F1}%");
                    summarySheet.Range(r, 1, r, 3).Style.NumberFormat.Format = "@";
                    summarySheet.Range(r, 1, r, 3).Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    summarySheet.Range(r, 1, r, 3).Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                    summarySheet.Row(r).Height = ExcelDataRowHeight;
                }

                int totalRowIdx = bucketRows.Length + 2;
                summarySheet.Cell(totalRowIdx, 1).Value = "إجمالي الحالات النشطة";
                summarySheet.Cell(totalRowIdx, 2).Value = activeTotal.ToString(CultureInfo.InvariantCulture);
                summarySheet.Cell(totalRowIdx, 3).Value = activeTotal > 0 ? "100.0%" : "0.0%";
                summarySheet.Range(totalRowIdx, 1, totalRowIdx, 3).Style.Font.Bold = true;
                summarySheet.Range(totalRowIdx, 1, totalRowIdx, 3).Style.Fill.BackgroundColor = XLColor.FromHtml("#EEF2F7");
                summarySheet.Range(totalRowIdx, 1, totalRowIdx, 3).Style.NumberFormat.Format = "@";
                summarySheet.Column(1).Width = 30;
                summarySheet.Column(2).Width = 18;
                summarySheet.Column(3).Width = 20;

                // Sheet 2: Detailed Active Cases
                var detailsSheet = workbook.Worksheets.Add("تفاصيل الحالات النشطة");
                WriteCasesWorksheet(
                    detailsSheet,
                    agingHeaders,
                    rows,
                    centeredColumns: new[] { 0, 2, 3, 5, 6, 7, 8, 9 },
                    progress,
                    cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "جاري حفظ ملف تقرير عمر الحالات...",
                    IsIndeterminate = true
                });

                using (var fs = new FileStream(tempFilePath, FileMode.Create, FileAccess.Write, FileShare.None, ExportFileStreamBufferSize))
                {
                    workbook.SaveAs(fs);
                    fs.Flush(flushToDisk: true);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempFilePath, targetFullPath, overwrite: true);
                movedToTarget = true;

                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = totalRows,
                    TotalRows = totalRows,
                    StageMessage = "اكتمل التصدير بنجاح",
                    IsIndeterminate = false
                });
            }
            finally
            {
                if (!movedToTarget)
                {
                    TryDeleteTempFile(tempFilePath);
                }
            }
        }, cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        await TryLogExportAuditAsync("Excel", totalRows, filePath, scope: "تقرير عمر الحالات النشطة");
        return filePath;
    }

    internal static string FormatExportDate(DateTime? date)
    {
        if (!date.HasValue || date.Value == DateTime.MinValue || date.Value.Year <= CaseAuditSerializer.MinValidDateYear)
        {
            return string.Empty;
        }

        return date.Value.TimeOfDay == TimeSpan.Zero
            ? date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : date.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    }

    internal static bool StartsWithFormulaTrigger(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        // OWASP CSV/Excel formula injection check: raw leading tab/CR must be caught BEFORE TrimStart()
        if (value[0] is '\t' or '\r')
        {
            return true;
        }

        var trimmedStart = value.TrimStart();
        if (trimmedStart.Length == 0)
        {
            return false;
        }

        return trimmedStart[0] is '=' or '+' or '-' or '@';
    }

    internal static string SanitizeXmlString(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        StringBuilder? sb = null;
        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            bool isInvalidXmlControl = ch <= 0x1F && ch is not ('\t' or '\n' or '\r');
            if (isInvalidXmlControl)
            {
                sb ??= new StringBuilder(value, 0, i, value.Length);
            }
            else
            {
                sb?.Append(ch);
            }
        }

        return sb?.ToString() ?? value;
    }

    private static string FormatExportDecimal(decimal? value) =>
        value.HasValue
            ? value.Value.ToString("0.##", CultureInfo.InvariantCulture)
            : string.Empty;

    private static string[] MapCaseToExportRow(Case caseItem) =>
        new[]
        {
            caseItem.CaseNumber?.Trim() ?? string.Empty,
            caseItem.CustomerName ?? string.Empty,
            SubscriberNumberFormatter.FormatForDisplay(caseItem.SubscriberNumber),
            caseItem.Category?.CategoryName ?? string.Empty,
            caseItem.Status ?? string.Empty,
            CasePriorities.Normalize(caseItem.Priority),
            FormatExportDate(caseItem.CreatedDate),
            FormatExportDate(caseItem.ModifiedDate),
            caseItem.CreatedBy?.Name ?? string.Empty,
            caseItem.ModifiedBy?.Name ?? string.Empty,
            caseItem.ResponsibleEmployee?.Name ?? string.Empty,
            caseItem.Phone ?? string.Empty,
            FormatExportDate(caseItem.ReceivedDate),
            FormatExportDate(caseItem.SolvedDate),
            caseItem.Title?.Trim() ?? string.Empty,
            caseItem.Address?.Trim() ?? string.Empty,
            caseItem.ProblemDescription?.Trim() ?? string.Empty,
            caseItem.ActionsTaken?.Trim() ?? string.Empty,
            FormatExportDecimal(caseItem.LastMeterReading),
            FormatExportDate(caseItem.LastReadingDate),
            FormatExportDecimal(caseItem.DebtAmount)
        };

    private static string FormatCsvField(string? rawValue)
    {
        var value = rawValue ?? string.Empty;
        if (StartsWithFormulaTrigger(value))
        {
            value = "'" + value;
        }

        if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }

    private static void ApplyFallbackColumnWidths(
        IXLWorksheet worksheet,
        IReadOnlyList<string> headers,
        IReadOnlyList<string[]> rows,
        double minWidth,
        double maxWidth,
        CancellationToken cancellationToken = default)
    {
        for (int col = 0; col < headers.Count; col++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int maxLength = headers[col].Length;
            for (int row = 0; row < rows.Count; row++)
            {
                if ((row & 0xFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }

                int len = rows[row][col].Length;
                if (len > maxLength)
                {
                    maxLength = len;
                }
            }

            worksheet.Column(col + 1).Width = Math.Clamp(maxLength + 4, minWidth, maxWidth);
        }
    }

    private static void TryDeleteTempFile(string? tempPath)
    {
        if (string.IsNullOrWhiteSpace(tempPath))
        {
            return;
        }

        try
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
        catch
        {
            // Best-effort cleanup of temp export file
        }
    }

    private static void WriteCasesWorksheet(
        IXLWorksheet worksheet,
        IReadOnlyList<string> headers,
        IReadOnlyList<string[]> rows,
        IReadOnlyCollection<int> centeredColumns,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        int colCount = headers.Count;
        int totalRows = rows.Count;

        worksheet.RightToLeft = true;
        worksheet.Style.Font.FontName = "Segoe UI";
        worksheet.Style.Font.FontSize = 11;

        for (int col = 0; col < colCount; col++)
        {
            var headerCell = worksheet.Cell(1, col + 1);
            headerCell.Value = headers[col];
            headerCell.Style.NumberFormat.Format = "@";
        }

        var headerRange = worksheet.Range(1, 1, 1, colCount);
        headerRange.Style.Font.Bold = true;
        headerRange.Style.Font.FontName = "Segoe UI";
        headerRange.Style.Font.FontSize = 11;
        headerRange.Style.Font.FontColor = XLColor.White;
        headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#2B579A");
        headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
        headerRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
        headerRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
        headerRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#1F4E79");
        headerRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#1F4E79");
        worksheet.Row(1).Height = ExcelHeaderRowHeight;
        worksheet.SheetView.FreezeRows(1);

        if (totalRows > 0)
        {
            var dataRange = worksheet.Range(2, 1, totalRows + 1, colCount);
            dataRange.Style.NumberFormat.Format = "@";
            dataRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            dataRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
            dataRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
            dataRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#D9D9D9");
            dataRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#D9D9D9");

            foreach (int centeredCol in centeredColumns)
            {
                if (centeredCol >= 0 && centeredCol < colCount)
                {
                    worksheet.Range(2, centeredCol + 1, totalRows + 1, centeredCol + 1)
                        .Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                }
            }

            bool applyZebraStriping = totalRows <= MaxZebraStripingRows;

            for (int rowIndex = 0; rowIndex < totalRows; rowIndex++)
            {
                if ((rowIndex % ExportProgressBatchSize) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report(new ExportProgressInfo
                    {
                        ProcessedRows = rowIndex,
                        TotalRows = totalRows,
                        StageMessage = "جاري كتابة صفوف Excel...",
                        IsIndeterminate = false
                    });
                }

                int excelRow = rowIndex + 2;
                var rowValues = rows[rowIndex];

                for (int col = 0; col < colCount; col++)
                {
                    var cell = worksheet.Cell(excelRow, col + 1);
                    var rawText = rowValues[col];
                    var text = SanitizeXmlString(rawText);

                    // Store exact literal string as text; never evaluate formulas
                    cell.Value = text;
                    if (StartsWithFormulaTrigger(text) || StartsWithFormulaTrigger(rawText))
                    {
                        cell.Style.IncludeQuotePrefix = true;
                    }
                }

                if (applyZebraStriping)
                {
                    worksheet.Row(excelRow).Height = ExcelDataRowHeight;
                    if (rowIndex % 2 == 1)
                    {
                        worksheet.Range(excelRow, 1, excelRow, colCount).Style.Fill.BackgroundColor =
                            XLColor.FromHtml("#F7F9FC");
                    }
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        worksheet.Range(1, 1, Math.Max(1, totalRows + 1), colCount).SetAutoFilter();

        if (totalRows <= MaxAutoAdjustContentRows)
        {
            try
            {
                worksheet.Columns(1, colCount).AdjustToContents(MinExcelColumnWidth, MaxExcelColumnWidth);
                for (int col = 1; col <= colCount; col++)
                {
                    var column = worksheet.Column(col);
                    column.Width = Math.Clamp(column.Width + 3, MinExcelColumnWidth, MaxExcelColumnWidth);
                }
            }
            catch
            {
                ApplyFallbackColumnWidths(worksheet, headers, rows, MinExcelColumnWidth, MaxExcelColumnWidth, cancellationToken);
            }
        }
        else
        {
            ApplyFallbackColumnWidths(worksheet, headers, rows, MinExcelColumnWidth, MaxExcelColumnWidth, cancellationToken);
        }
    }

    private async Task TryLogExportAuditAsync(string exportType, int rowCount, string filePath, string scope)
    {
        try
        {
            var fileName = Path.GetFileName(filePath);
            await CaseAuditSerializer.LogSystemAuditAsync(
                _contextFactory,
                _sharedContext,
                _currentUserSession,
                _timeProvider,
                actionType: "تصدير بيانات",
                actionDescription: $"تم تصدير {rowCount} سجل بصيغة {exportType} ({scope})",
                oldValues: null,
                newValues: new
                {
                    ExportType = exportType,
                    RowCount = rowCount,
                    Scope = scope,
                    FileName = fileName
                });
        }
        catch
        {
            // Non-fatal: isolated tests without a seeded Employees table must not fail file exports
        }
    }
}
