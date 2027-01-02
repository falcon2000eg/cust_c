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

public partial class CaseExportService : ICaseExportService
{
    /// <summary>
    /// Row-count threshold above which Excel exports switch from ClosedXML in-memory DOM
    /// to O(1)-memory SAX streaming via <see cref="StreamingExcelExporter"/> (<c>OpenXmlWriter</c>).
    /// </summary>
    public const int StreamingExportThresholdRows = 10_000;

    private const int ExportProgressBatchSize = 250;
    private const int ExportFileStreamBufferSize = 65536;
    private const int MaxZebraStripingRows = 5000;
    private const int MaxAutoAdjustContentRows = 2000;
    private const double MinExcelColumnWidth = 12;
    private const double MaxExcelColumnWidth = 45;
    private const double ExcelHeaderRowHeight = 26;
    private const double ExcelDataRowHeight = 22;

    private static readonly string[] KpiDetailsHeaders =
    {
        "رقم الشكوى",
        "اسم العميل",
        "رقم المشترك",
        "تصنيف الشكوى",
        "حالة الشكوى",
        "الأولوية",
        "تاريخ الإضافة",
        "آخر تعديل",
        "أنشئت بواسطة",
        "عُدّلت بواسطة",
        "الموظف المسؤول",
        "رقم الهاتف",
        "تاريخ الاستلام",
        "تاريخ الحل",
        "موضوع الشكوى",
        "عنوان السكن",
        "وصف الشكوى",
        "الإجراءات المتخذة",
        "آخر قراءة عداد",
        "تاريخ آخر قراءة",
        "مبلغ المديونية",
        "نوع المشترك",
        "النشاط التجاري",
        "رقم العداد",
        "كود العداد"
    };

    public const string KpiSummarySheetName = "ملخص المؤشرات";
    public const string KpiDetailsSheetName = "تفاصيل الشكاوى";

    private static readonly string[] ExportHeaders =
    {
        "رقم الشكوى",
        "اسم العميل",
        "رقم المشترك",
        "تصنيف الشكوى",
        "حالة الشكوى",
        "الأولوية",
        "تاريخ الإضافة",
        "آخر تعديل",
        "أنشئ بواسطة",
        "عدل بواسطة",
        "الموظف المسؤول",
        "رقم الهاتف",
        "تاريخ الاستلام",
        "تاريخ الحل",
        "موضوع الشكوى",
        "عنوان السكن",
        "وصف الشكوى",
        "الإجراءات المتخذة",
        "آخر قراءة عداد",
        "تاريخ آخر قراءة",
        "مبلغ المديونية",
        "نوع المشترك",
        "النشاط التجاري",
        "رقم العداد",
        "كود العداد"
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
                .Include(c => c.BusinessActivity)
                .Include(c => c.MeterCode)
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
                .Include(c => c.CaseActions)
                    .ThenInclude(a => a.PerformedBy)
                .Include(c => c.MeterFaults)
                    .ThenInclude(f => f.FaultType)
                .Include(c => c.MeterReadingError)
                .Include(c => c.MeterTampering)
                    .ThenInclude(t => t!.TamperingType)
                .Include(c => c.SubscriberTransfer)
                .FirstOrDefaultAsync(c => c.Id == caseId);
        }

        if (caseData == null)
            throw new ArgumentException("لم يتم العثور على الشكوى المطلوبة.", nameof(caseId));

        var report = new StringBuilder();
        report.AppendLine("========== تقرير شكوى عميل ==========");
        report.AppendLine();
        report.AppendLine("--- بيانات الشكوى ---");
        report.AppendLine($"رقم الشكوى: {CaseNumberHelper.GetDisplayNumber(caseData)}");
        report.AppendLine($"اسم العميل: {caseData.CustomerName}");
        report.AppendLine($"موضوع الشكوى: {(string.IsNullOrWhiteSpace(caseData.Title) ? "—" : caseData.Title.Trim())}");
        report.AppendLine($"رقم المشترك: {SubscriberNumberFormatter.FormatForDisplay(caseData.SubscriberNumber)}");
        report.AppendLine($"الهاتف: {caseData.Phone ?? ""}");
        report.AppendLine($"عنوان السكن: {caseData.Address ?? ""}");
        report.AppendLine($"تصنيف الشكوى: {caseData.Category?.CategoryName ?? ""}");
        report.AppendLine($"حالة الشكوى: {caseData.Status}");
        report.AppendLine($"الأولوية: {CasePriorities.Normalize(caseData.Priority)}");
        report.AppendLine($"وصف الشكوى: {caseData.ProblemDescription ?? ""}");
        report.AppendLine($"الإجراءات المتخذة: {caseData.ActionsTaken ?? ""}");
        report.AppendLine($"آخر قراءة عداد: {FormatExportDecimal(caseData.LastMeterReading)}");
        report.AppendLine($"تاريخ آخر قراءة: {DateDisplayFormatter.FormatDate(caseData.LastReadingDate, "—")}");
        report.AppendLine($"مبلغ المديونية: {(caseData.DebtAmount.HasValue ? $"{caseData.DebtAmount.Value.ToString("N2", CultureInfo.InvariantCulture)} ج.م" : "—")}");
        report.AppendLine($"تاريخ الاستلام: {DateDisplayFormatter.FormatDate(caseData.ReceivedDate, "—")}");
        report.AppendLine($"تاريخ الإنشاء: {DateDisplayFormatter.FormatDateTime(caseData.CreatedDate, "—")}");
        report.AppendLine($"أنشئ بواسطة: {caseData.CreatedBy?.Name ?? ""}");
        report.AppendLine($"تاريخ التعديل: {DateDisplayFormatter.FormatDateTime(caseData.ModifiedDate, "—")}");
        report.AppendLine($"عدل بواسطة: {caseData.ModifiedBy?.Name ?? ""}");
        report.AppendLine($"الموظف المسؤول: {caseData.ResponsibleEmployee?.Name ?? "غير محدد"}");
        report.AppendLine($"تم الحل بواسطة: {caseData.SolvedBy?.Name ?? ""}");
        report.AppendLine($"تاريخ الحل: {DateDisplayFormatter.FormatDateTime(caseData.SolvedDate, "—")}");

        if (CaseV2ExportFormatter.HasAnySubscriberOrMeterV2Fields(caseData))
        {
            report.AppendLine($"نوع المشترك: {CaseV2ExportFormatter.FormatSubscriberType(caseData.SubscriberType)}");
            report.AppendLine($"النشاط التجاري: {CaseV2ExportFormatter.FormatBusinessActivity(caseData)}");
            report.AppendLine($"رقم العداد: {CaseV2ExportFormatter.FormatMeterNumber(caseData.MeterNumber)}");
            report.AppendLine($"كود العداد: {CaseV2ExportFormatter.FormatMeterCode(caseData)}");
        }

        var today = _timeProvider.GetLocalNow().DateTime.Date;
        var faults = CaseV2ExportFormatter.FormatMeterFaults(caseData, today);
        if (faults.Count > 0)
        {
            report.AppendLine();
            report.AppendLine("--- أعطال العداد ---");
            foreach (var f in faults)
            {
                report.AppendLine($"نوع العطل: {f.FaultTypeName} | البداية: {f.StartDate} | العودة: {f.ReturnDateOrOngoing} | المدة: {f.DaysDisplay} | فترة المحاسبة: {f.BillingPeriod} | ملاحظات: {f.Notes}");
            }
        }

        var readingErr = CaseV2ExportFormatter.FormatReadingError(caseData);
        if (readingErr != null)
        {
            report.AppendLine();
            report.AppendLine("--- بيانات خطأ القراءة ---");
            report.AppendLine($"القراءة الخاطئة: {readingErr.WrongReading} | القراءة الصحيحة: {readingErr.CorrectReading} | الفرق: {readingErr.Difference} ({readingErr.Direction})");
            report.AppendLine($"تاريخ البداية: {readingErr.StartDate} | تاريخ الصحيحة: {readingErr.CorrectDate} | المدة: {readingErr.Duration} | المتسبب: {readingErr.CausedBy}");
            report.AppendLine($"طريقة المعالجة: {readingErr.HandlingNotes}");
        }

        var tampering = CaseV2ExportFormatter.FormatTampering(caseData);
        if (tampering != null)
        {
            report.AppendLine();
            report.AppendLine("--- بيانات العبث بالعداد ---");
            report.AppendLine($"نوع العبث: {tampering.TamperingTypeName} | تاريخ الضبط: {tampering.DetectedDate}");
            report.AppendLine($"التفاصيل: {tampering.Details}");
        }

        var transfer = CaseV2ExportFormatter.FormatTransfer(caseData);
        if (transfer != null)
        {
            report.AppendLine();
            report.AppendLine("--- بيانات نقل رقم المشترك ---");
            report.AppendLine($"رقم المشترك المنقول: {transfer.TransferredSubscriberNumber} | تاريخ النقل: {transfer.TransferDate}");
            report.AppendLine($"العميل السابق: {transfer.PreviousCustomerName} (تعاقد: {transfer.PreviousContractDate}) | العميل الجديد: {transfer.NewCustomerName} (تعاقد: {transfer.NewContractDate})");
            report.AppendLine($"بدء الاستهلاك الفعلي: {transfer.ActualConsumptionStartDate} | ملاحظات: {transfer.Notes}");
        }

        var actions = CaseV2ExportFormatter.FormatActiveCaseActions(caseData);
        if (actions.Count > 0)
        {
            report.AppendLine();
            report.AppendLine("--- السجل الزمني للإجراءات ---");
            foreach (var act in actions)
            {
                report.AppendLine($"{act.ActionDate} | {act.ActionType} | {act.PerformedByName} | {act.Notes}");
            }
        }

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
            .Include(c => c.BusinessActivity)
            .Include(c => c.MeterCode)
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
                    var lineBuilder = new StringBuilder(512);
                    AppendCsvRow(lineBuilder, ExportHeaders);
                    writer.WriteLine(lineBuilder.ToString());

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

                        lineBuilder.Clear();
                        AppendCaseCsvRow(lineBuilder, snapshotCases[i]);
                        writer.WriteLine(lineBuilder.ToString());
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
        await TryLogExportAuditAsync("CSV", totalRows, filePath, scope: "قائمة الشكاوى");
        return filePath;
    }


    internal static string FormatExportDate(DateTime? date)
    {
        if (!date.HasValue || date.Value == DateTime.MinValue || date.Value.Year <= CaseAuditSerializer.MinValidDateYear)
        {
            return string.Empty;
        }

        return date.Value.TimeOfDay == TimeSpan.Zero
            ? date.Value.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture)
            : date.Value.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture);
    }

    internal static bool NeedsExactCountFormula(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (StartsWithFormulaTrigger(value))
        {
            return true;
        }

        // Excel COUNTIF treats '*', '?', '~' as wildcards and leading '<', '>', '=' as comparison operators.
        return value.IndexOfAny(new[] { '*', '?', '~', '<', '>', '=' }) >= 0;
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

    internal static void WriteSafeTextCell(IXLCell cell, string? rawValue)
    {
        var rawText = rawValue ?? string.Empty;
        var text = SanitizeXmlString(rawText);
        cell.Value = text;
        cell.Style.NumberFormat.Format = "@";
        if (StartsWithFormulaTrigger(text) || StartsWithFormulaTrigger(rawText))
        {
            cell.Style.IncludeQuotePrefix = true;
        }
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
            FormatExportDecimal(caseItem.DebtAmount),
            CaseV2ExportFormatter.FormatSubscriberType(caseItem.SubscriberType, string.Empty),
            CaseV2ExportFormatter.FormatBusinessActivity(caseItem, string.Empty),
            CaseV2ExportFormatter.FormatMeterNumber(caseItem.MeterNumber, string.Empty),
            CaseV2ExportFormatter.FormatMeterCode(caseItem, string.Empty)
        };

    private static void AppendCsvField(StringBuilder sb, string? rawValue, bool isFirst)
    {
        if (!isFirst)
        {
            sb.Append(',');
        }

        var value = rawValue ?? string.Empty;
        bool prefixQuote = StartsWithFormulaTrigger(value);
        bool needsWrapping = value.IndexOfAny(CsvEscapeChars) >= 0;

        if (!needsWrapping)
        {
            if (prefixQuote)
            {
                sb.Append('\'');
            }

            sb.Append(value);
            return;
        }

        sb.Append('"');
        if (prefixQuote)
        {
            sb.Append('\'');
        }

        for (int i = 0; i < value.Length; i++)
        {
            char ch = value[i];
            if (ch == '"')
            {
                sb.Append("\"\"");
            }
            else
            {
                sb.Append(ch);
            }
        }

        sb.Append('"');
    }

    private static readonly char[] CsvEscapeChars = { ',', '"', '\r', '\n' };

    private static void AppendCsvRow(StringBuilder sb, IReadOnlyList<string> fields)
    {
        for (int i = 0; i < fields.Count; i++)
        {
            AppendCsvField(sb, fields[i], i == 0);
        }
    }

    private static void AppendCaseCsvRow(StringBuilder sb, Case caseItem)
    {
        AppendCsvField(sb, caseItem.CaseNumber?.Trim(), isFirst: true);
        AppendCsvField(sb, caseItem.CustomerName, isFirst: false);
        AppendCsvField(sb, SubscriberNumberFormatter.FormatForDisplay(caseItem.SubscriberNumber), isFirst: false);
        AppendCsvField(sb, caseItem.Category?.CategoryName, isFirst: false);
        AppendCsvField(sb, caseItem.Status, isFirst: false);
        AppendCsvField(sb, CasePriorities.Normalize(caseItem.Priority), isFirst: false);
        AppendCsvField(sb, FormatExportDate(caseItem.CreatedDate), isFirst: false);
        AppendCsvField(sb, FormatExportDate(caseItem.ModifiedDate), isFirst: false);
        AppendCsvField(sb, caseItem.CreatedBy?.Name, isFirst: false);
        AppendCsvField(sb, caseItem.ModifiedBy?.Name, isFirst: false);
        AppendCsvField(sb, caseItem.ResponsibleEmployee?.Name, isFirst: false);
        AppendCsvField(sb, caseItem.Phone, isFirst: false);
        AppendCsvField(sb, FormatExportDate(caseItem.ReceivedDate), isFirst: false);
        AppendCsvField(sb, FormatExportDate(caseItem.SolvedDate), isFirst: false);
        AppendCsvField(sb, caseItem.Title?.Trim(), isFirst: false);
        AppendCsvField(sb, caseItem.Address?.Trim(), isFirst: false);
        AppendCsvField(sb, caseItem.ProblemDescription?.Trim(), isFirst: false);
        AppendCsvField(sb, caseItem.ActionsTaken?.Trim(), isFirst: false);
        AppendCsvField(sb, FormatExportDecimal(caseItem.LastMeterReading), isFirst: false);
        AppendCsvField(sb, FormatExportDate(caseItem.LastReadingDate), isFirst: false);
        AppendCsvField(sb, FormatExportDecimal(caseItem.DebtAmount), isFirst: false);
        AppendCsvField(sb, CaseV2ExportFormatter.FormatSubscriberType(caseItem.SubscriberType, string.Empty), isFirst: false);
        AppendCsvField(sb, CaseV2ExportFormatter.FormatBusinessActivity(caseItem, string.Empty), isFirst: false);
        AppendCsvField(sb, CaseV2ExportFormatter.FormatMeterNumber(caseItem.MeterNumber, string.Empty), isFirst: false);
        AppendCsvField(sb, CaseV2ExportFormatter.FormatMeterCode(caseItem, string.Empty), isFirst: false);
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
