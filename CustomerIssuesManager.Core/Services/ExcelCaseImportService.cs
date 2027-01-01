using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// Admin-only controlled Excel (.xlsx) import service:
/// 1) Generates an official Arabic RTL template with live reference lists.
/// 2) Previews, validates, and detects in-file and database duplicates with guaranteed zero DB writes.
/// 3) Creates a mandatory verified pre-import backup BEFORE acquiring DB write locks, then commits
///    atomically in a single SQLite transaction with sequential CaseNumbers, Customers sync, and AuditLogs.
/// </summary>
public sealed class ExcelCaseImportService : IExcelCaseImportService
{
    public const int MaxImportRows = 5_000;
    public const string TemplateSheetName = "قالب_استيراد_الشكاوى";
    public const string ReferenceSheetName = "تعليمات_وقيم_مرجعية";
    public const string ExampleRowMarker = "[مثال - يُتجاهل تلقائياً]";

    private const int MaxCustomerNameLength = 200;
    private const int MaxPhoneLength = 50;
    private const int MaxAddressLength = 500;
    private const double MinTemplateColWidth = 14;
    private const double MaxTemplateColWidth = 42;
    private const int FileStreamBufferSize = 65536;

    private static readonly string[] DateParseFormats =
    {
        "yyyy/MM/dd",
        "yyyy/M/d",
        "yyyy-MM-dd",
        "yyyy-M-d",
        "dd/MM/yyyy",
        "d/M/yyyy",
        "dd-MM-yyyy",
        "d-M-yyyy"
    };

    public static readonly IReadOnlyList<string> OfficialTemplateHeaders = new[]
    {
        "اسم العميل *",
        "موضوع الشكوى *",
        "تصنيف الشكوى *",
        "وصف الشكوى *",
        "رقم المشترك",
        "رقم الهاتف",
        "عنوان السكن",
        "حالة الشكوى",
        "الأولوية",
        "تاريخ الاستلام",
        "الموظف المسؤول",
        "آخر قراءة عداد",
        "تاريخ آخر قراءة",
        "مبلغ المديونية",
        "الإجراءات المتخذة"
    };

    private enum ImportField
    {
        CustomerName,
        Title,
        Category,
        ProblemDescription,
        SubscriberNumber,
        Phone,
        Address,
        Status,
        Priority,
        ReceivedDate,
        ResponsibleEmployee,
        LastMeterReading,
        LastReadingDate,
        DebtAmount,
        ActionsTaken
    }

    private static readonly Dictionary<ImportField, string[]> HeaderAliases = new()
    {
        [ImportField.CustomerName] = new[] { "اسم العميل", "اسم المشترك", "العميل", "المشترك", "CustomerName" },
        [ImportField.Title] = new[] { "موضوع الشكوى", "عنوان الشكوى", "الموضوع", "Title" },
        [ImportField.Category] = new[] { "تصنيف الشكوى", "التصنيف", "نوع الشكوى", "Category", "CategoryName" },
        [ImportField.ProblemDescription] = new[] { "وصف الشكوى", "الوصف", "تفاصيل الشكوى", "ProblemDescription" },
        [ImportField.SubscriberNumber] = new[] { "رقم المشترك", "SubscriberNumber" },
        [ImportField.Phone] = new[] { "رقم الهاتف", "الهاتف", "التليفون", "الجوال", "Phone" },
        [ImportField.Address] = new[] { "عنوان السكن", "العنوان", "السكن", "Address" },
        [ImportField.Status] = new[] { "حالة الشكوى", "الحالة", "Status" },
        [ImportField.Priority] = new[] { "الأولوية", "الاولوية", "Priority" },
        [ImportField.ReceivedDate] = new[] { "تاريخ الاستلام", "تاريخ الورود", "ReceivedDate" },
        [ImportField.ResponsibleEmployee] = new[] { "الموظف المسؤول", "المسؤول", "ResponsibleEmployee" },
        [ImportField.LastMeterReading] = new[] { "آخر قراءة عداد", "اخر قراءة عداد", "قراءة العداد", "LastMeterReading" },
        [ImportField.LastReadingDate] = new[] { "تاريخ آخر قراءة", "تاريخ اخر قراءة", "LastReadingDate" },
        [ImportField.DebtAmount] = new[] { "مبلغ المديونية", "المديونية", "مبلغ الدين", "DebtAmount" },
        [ImportField.ActionsTaken] = new[] { "الإجراءات المتخذة", "الاجراءات المتخذة", "الإجراءات", "ActionsTaken" }
    };

    private static readonly Dictionary<string, ImportField> NormalizedHeaderLookup = BuildNormalizedHeaderLookup();

    private readonly IDbContextFactory<AppDbContext> _contextFactory;
    private readonly IBackupService _backupService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly ILoggingService? _loggingService;
    private readonly TimeProvider _timeProvider;

    public ExcelCaseImportService(
        IDbContextFactory<AppDbContext> contextFactory,
        IBackupService backupService,
        ICurrentUserSession currentUserSession,
        ILoggingService? loggingService = null,
        TimeProvider? timeProvider = null)
    {
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _backupService = backupService ?? throw new ArgumentNullException(nameof(backupService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _loggingService = loggingService;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<string> GenerateImportTemplateAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        cancellationToken.ThrowIfCancellationRequested();

        var resolvedPath = string.Equals(Path.GetExtension(filePath), ".xlsx", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFullPath(filePath)
            : Path.GetFullPath(filePath + ".xlsx");

        List<IssueCategory> activeCategories;
        List<Employee> activeEmployees;

        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            activeCategories = await context.IssueCategories
                .AsNoTracking()
                .Where(c => c.IsActive)
                .OrderBy(c => c.CategoryName)
                .ToListAsync(cancellationToken);

            activeEmployees = await context.Employees
                .AsNoTracking()
                .Where(e => e.IsActive)
                .OrderBy(e => e.Name)
                .ToListAsync(cancellationToken);
        }

        var today = _timeProvider.GetLocalNow().Date;

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var directory = Path.GetDirectoryName(resolvedPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = Path.Combine(
                directory ?? Path.GetTempPath(),
                $".{Path.GetFileName(resolvedPath)}.{Guid.NewGuid():N}.tmp");
            bool moved = false;

            try
            {
                using var workbook = new XLWorkbook();

                // Sheet 1: Official Import Template (RTL)
                var dataSheet = workbook.Worksheets.Add(TemplateSheetName);
                dataSheet.RightToLeft = true;
                dataSheet.Style.Font.FontName = "Segoe UI";
                dataSheet.Style.Font.FontSize = 11;

                int colCount = OfficialTemplateHeaders.Count;
                for (int col = 0; col < colCount; col++)
                {
                    var cell = dataSheet.Cell(1, col + 1);
                    SetSafeTextCell(cell, OfficialTemplateHeaders[col]);
                }

                var headerRange = dataSheet.Range(1, 1, 1, colCount);
                headerRange.Style.Font.Bold = true;
                headerRange.Style.Font.FontColor = XLColor.White;
                headerRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#2B579A");
                headerRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                headerRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                headerRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                headerRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                headerRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#1F4E79");
                headerRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#1F4E79");
                dataSheet.Row(1).Height = 28;
                dataSheet.SheetView.FreezeRows(1);

                // Row 2: Clearly marked example row (skipped automatically during preview/import)
                var sampleCategory = activeCategories.FirstOrDefault()?.CategoryName ?? "أخرى";
                var sampleEmployee = activeEmployees.FirstOrDefault()?.Name ?? string.Empty;
                var sampleDate = today.ToString("yyyy/MM/dd", CultureInfo.InvariantCulture);

                var exampleValues = new[]
                {
                    "أحمد محمد علي (مثال)",
                    "مراجعة قراءة العداد للفترة الحالية",
                    sampleCategory,
                    "مثال توضيحي لوصف الشكوى — يمكنك حذف هذا الصف أو تركه وسيتم تجاهله تلقائياً",
                    SubscriberNumberFormatter.ExampleFormat,
                    "01000000000",
                    "شارع الجمهورية - عمارة 5",
                    CaseStatuses.New,
                    CasePriorities.Medium,
                    sampleDate,
                    sampleEmployee,
                    "1250.5",
                    sampleDate,
                    "0",
                    ExampleRowMarker
                };

                for (int col = 0; col < colCount; col++)
                {
                    var cell = dataSheet.Cell(2, col + 1);
                    SetSafeTextCell(cell, exampleValues[col]);
                }

                var exampleRange = dataSheet.Range(2, 1, 2, colCount);
                exampleRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#FEF9C3");
                exampleRange.Style.Font.Italic = true;
                exampleRange.Style.Font.FontColor = XLColor.FromHtml("#713F12");
                exampleRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                exampleRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                exampleRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                exampleRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                exampleRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#D9D9D9");
                exampleRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#D9D9D9");
                dataSheet.Row(2).Height = 24;

                // Format empty entry columns as text to preserve leading zeros in SubscriberNumber & Phone
                dataSheet.Columns(1, colCount).Style.NumberFormat.Format = "@";
                ApplyBoundedTemplateWidths(dataSheet, OfficialTemplateHeaders, exampleValues);

                // Sheet 2: Instructions & Live Reference Values (RTL + Formula-Injection Safe)
                var refSheet = workbook.Worksheets.Add(ReferenceSheetName);
                refSheet.RightToLeft = true;
                refSheet.Style.Font.FontName = "Segoe UI";
                refSheet.Style.Font.FontSize = 11;

                var titleRange = refSheet.Range(1, 1, 1, 4);
                titleRange.Merge();
                SetSafeTextCell(refSheet.Cell(1, 1), "تعليمات استيراد الشكاوى والقيم المرجعية المعتمدة");
                titleRange.Style.Font.Bold = true;
                titleRange.Style.Font.FontSize = 14;
                titleRange.Style.Font.FontColor = XLColor.White;
                titleRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#1E293B");
                titleRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                titleRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                refSheet.Row(1).Height = 30;

                var instructions = new[]
                {
                    "1. الحقول الإلزامية مميزة بعلامة (*): اسم العميل، موضوع الشكوى، تصنيف الشكوى، ووصف الشكوى.",
                    $"2. صيغة التواريخ المعتمدة: yyyy/MM/dd (مثال: {sampleDate}) ولا يُقبل أي تاريخ مستقبلي بعد تاريخ اليوم.",
                    $"3. صيغة رقم المشترك القياسية: 14 رقماً مقسمة إلى 7 مجموعات ثنائية مفصولة بشرطة مائلة (مثال: {SubscriberNumberFormatter.ExampleFormat}).",
                    "4. إذا تُركت «حالة الشكوى» فارغة تُعتمد تلقائياً (جديدة)، وإذا تُركت «الأولوية» فارغة تُعتمد تلقائياً (متوسطة).",
                    $"5. الصف الثاني في ورقة «{TemplateSheetName}» هو صف مثال يحتوي على العلامة {ExampleRowMarker} ويُتجاهل تلقائياً.",
                    $"6. الحد الأقصى المسموح به في عملية الاستيراد الواحدة هو {MaxImportRows:N0} صف، وتُنشأ نسخة احتياطية إلزامية قبل حفظ أي صف."
                };

                for (int i = 0; i < instructions.Length; i++)
                {
                    int row = 2 + i;
                    var instrRange = refSheet.Range(row, 1, row, 4);
                    instrRange.Merge();
                    SetSafeTextCell(refSheet.Cell(row, 1), instructions[i]);
                    instrRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                    instrRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    instrRange.Style.Alignment.WrapText = true;
                    instrRange.Style.Fill.BackgroundColor = i % 2 == 0
                        ? XLColor.FromHtml("#F8FAFC")
                        : XLColor.White;
                    refSheet.Row(row).Height = 22;
                }

                int refHeaderRow = 2 + instructions.Length + 1;
                var refHeaders = new[]
                {
                    "التصنيفات النشطة المعتمدة",
                    "حالات الشكوى المعتمدة",
                    "الأولويات المعتمدة",
                    "الموظفون النشطون (الاسم / رقم الأداء)"
                };

                for (int c = 0; c < refHeaders.Length; c++)
                {
                    var hCell = refSheet.Cell(refHeaderRow, c + 1);
                    SetSafeTextCell(hCell, refHeaders[c]);
                }

                var refHeaderRange = refSheet.Range(refHeaderRow, 1, refHeaderRow, 4);
                refHeaderRange.Style.Font.Bold = true;
                refHeaderRange.Style.Font.FontColor = XLColor.White;
                refHeaderRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#2B579A");
                refHeaderRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
                refHeaderRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                refSheet.Row(refHeaderRow).Height = 25;

                int maxListRows = Math.Max(
                    Math.Max(activeCategories.Count, CaseStatuses.All.Count),
                    Math.Max(CasePriorities.All.Count, activeEmployees.Count));

                for (int i = 0; i < maxListRows; i++)
                {
                    int row = refHeaderRow + 1 + i;

                    if (i < activeCategories.Count)
                    {
                        SetSafeTextCell(refSheet.Cell(row, 1), activeCategories[i].CategoryName);
                    }

                    if (i < CaseStatuses.All.Count)
                    {
                        SetSafeTextCell(refSheet.Cell(row, 2), CaseStatuses.All[i]);
                    }

                    if (i < CasePriorities.All.Count)
                    {
                        SetSafeTextCell(refSheet.Cell(row, 3), CasePriorities.All[i]);
                    }

                    if (i < activeEmployees.Count)
                    {
                        var emp = activeEmployees[i];
                        var empLabel = string.IsNullOrWhiteSpace(emp.PerformanceNumber)
                            ? emp.Name
                            : $"{emp.Name} ({emp.PerformanceNumber})";
                        SetSafeTextCell(refSheet.Cell(row, 4), empLabel);
                    }

                    var rowRange = refSheet.Range(row, 1, row, 4);
                    rowRange.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Right;
                    rowRange.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
                    rowRange.Style.Border.OutsideBorder = XLBorderStyleValues.Thin;
                    rowRange.Style.Border.InsideBorder = XLBorderStyleValues.Thin;
                    rowRange.Style.Border.OutsideBorderColor = XLColor.FromHtml("#CBD5E1");
                    rowRange.Style.Border.InsideBorderColor = XLColor.FromHtml("#CBD5E1");
                    if (i % 2 == 1)
                    {
                        rowRange.Style.Fill.BackgroundColor = XLColor.FromHtml("#F8FAFC");
                    }
                    refSheet.Row(row).Height = 21;
                }

                refSheet.Column(1).Width = 30;
                refSheet.Column(2).Width = 24;
                refSheet.Column(3).Width = 22;
                refSheet.Column(4).Width = 36;

                cancellationToken.ThrowIfCancellationRequested();

                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, FileStreamBufferSize))
                {
                    workbook.SaveAs(fs);
                    fs.Flush(flushToDisk: true);
                }

                File.Move(tempPath, resolvedPath, overwrite: true);
                moved = true;
            }
            finally
            {
                if (!moved)
                {
                    TryDeleteTempFile(tempPath);
                }
            }
        }, cancellationToken);

        return resolvedPath;
    }

    public async Task<ExcelImportPreviewResult> PreviewImportAsync(
        string filePath,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();
        cancellationToken.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(filePath))
        {
            return BuildFileErrorPreview(string.Empty, "يرجى اختيار ملف Excel (.xlsx) للمعاينة.");
        }

        var fullPath = Path.GetFullPath(filePath.Trim());
        var fileName = Path.GetFileName(fullPath);

        if (!File.Exists(fullPath))
        {
            return BuildFileErrorPreview(fullPath, "ملف Excel المحدد غير موجود على الجهاز.");
        }

        if (!string.Equals(Path.GetExtension(fullPath), ".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            return BuildFileErrorPreview(fullPath, "صيغة الملف غير مدعومة. يرجى اختيار ملف Excel بصيغة (.xlsx) فقط.");
        }

        // Load read-only DB lookup snapshots (guaranteed 0 DB writes during preview)
        List<IssueCategory> activeCategories;
        List<Employee> activeEmployees;
        List<ExistingCaseFingerprint> existingCases;

        await using (var context = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            activeCategories = await context.IssueCategories
                .AsNoTracking()
                .Where(c => c.IsActive)
                .ToListAsync(cancellationToken);

            activeEmployees = await context.Employees
                .AsNoTracking()
                .Where(e => e.IsActive)
                .ToListAsync(cancellationToken);

            existingCases = await context.Cases
                .AsNoTracking()
                .Select(c => new ExistingCaseFingerprint(
                    c.CaseNumber ?? $"#{c.Id}",
                    c.CustomerName,
                    c.Title,
                    c.SubscriberNumber,
                    c.Status,
                    c.ReceivedDate))
                .ToListAsync(cancellationToken);
        }

        var today = _timeProvider.GetLocalNow().Date;

        return await Task.Run(() =>
            ParseAndValidateWorkbook(
                fullPath,
                fileName,
                activeCategories,
                activeEmployees,
                existingCases,
                today,
                cancellationToken),
            cancellationToken);
    }

    public async Task<ExcelImportExecutionResult> ExecuteImportAsync(
        string filePath,
        ExcelImportExecutionOptions? options = null,
        IProgress<ExcelImportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default)
    {
        _currentUserSession.EnsureAdmin();
        cancellationToken.ThrowIfCancellationRequested();

        options ??= new ExcelImportExecutionOptions();

        progress?.Report(new ExcelImportProgressInfo
        {
            ProcessedRows = 0,
            TotalRows = 0,
            StageMessage = "جاري التحقق من بيانات ملف Excel قبل الاستيراد...",
            IsIndeterminate = true
        });

        var preview = await PreviewImportAsync(filePath, cancellationToken);
        if (preview.HasBlockingFileError)
        {
            return new ExcelImportExecutionResult
            {
                Succeeded = false,
                SourceFileName = preview.SourceFileName,
                ErrorMessage = string.Join("\n", preview.FileLevelErrors)
            };
        }

        var eligibleRows = preview.Rows
            .Where(r => r.Status == ExcelImportRowStatus.Valid ||
                        (options.IncludeDuplicates && r.Status == ExcelImportRowStatus.DuplicateWarning))
            .ToList();

        var skippedDuplicateCount = preview.Rows.Count(r =>
            r.Status == ExcelImportRowStatus.DuplicateWarning && !options.IncludeDuplicates);
        var skippedErrorCount = preview.ErrorCount;
        var skippedExampleCount = preview.SkippedExampleCount;

        if (eligibleRows.Count == 0)
        {
            return new ExcelImportExecutionResult
            {
                Succeeded = false,
                SourceFileName = preview.SourceFileName,
                SkippedDuplicateCount = skippedDuplicateCount,
                SkippedErrorCount = skippedErrorCount,
                SkippedExampleCount = skippedExampleCount,
                ErrorMessage = "لا توجد صفوف صالحة للاستيراد وفق الخيارات المحددة."
            };
        }

        // HARD REQUIREMENT (T30): Mandatory verified pre-import backup BEFORE acquiring DB write locks or opening transaction
        progress?.Report(new ExcelImportProgressInfo
        {
            ProcessedRows = 0,
            TotalRows = eligibleRows.Count,
            StageMessage = "جاري إنشاء النسخة الاحتياطية الإلزامية قبل الاستيراد...",
            IsIndeterminate = true
        });

        string preImportBackupPath;
        try
        {
            preImportBackupPath = await _backupService.CreatePreImportBackupAsync(cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _loggingService?.LogError("Pre-import mandatory backup failed; aborting Excel import with 0 rows inserted.", ex);
            return new ExcelImportExecutionResult
            {
                Succeeded = false,
                SourceFileName = preview.SourceFileName,
                SkippedDuplicateCount = skippedDuplicateCount,
                SkippedErrorCount = skippedErrorCount,
                SkippedExampleCount = skippedExampleCount,
                ErrorMessage = $"تعذر إنشاء النسخة الاحتياطية الإلزامية قبل الاستيراد، وتم إيقاف العملية بالكامل حفاظاً على البيانات:\n{ex.Message}"
            };
        }

        if (string.IsNullOrWhiteSpace(preImportBackupPath) ||
            !File.Exists(preImportBackupPath) ||
            new FileInfo(preImportBackupPath).Length == 0)
        {
            return new ExcelImportExecutionResult
            {
                Succeeded = false,
                SourceFileName = preview.SourceFileName,
                SkippedDuplicateCount = skippedDuplicateCount,
                SkippedErrorCount = skippedErrorCount,
                SkippedExampleCount = skippedExampleCount,
                ErrorMessage = "فشل التحقق من ملف النسخة الاحتياطية الإلزامية قبل الاستيراد، وتم إيقاف العملية مع 0 صفوف مستوردة."
            };
        }

        var preImportBackupFileName = Path.GetFileName(preImportBackupPath);
        var actorId = CaseAuditSerializer.ResolveAuthenticatedActorId(_currentUserSession, 0);

        string lockKey;
        await using (var probeContext = await _contextFactory.CreateDbContextAsync(cancellationToken))
        {
            lockKey = CaseDatabaseLocks.GetDatabaseLockKey(probeContext);
        }

        var dbLock = CaseDatabaseLocks.CaseNumberSequenceLocks.GetOrAdd(lockKey, _ => new SemaphoreSlim(1, 1));
        await dbLock.WaitAsync(cancellationToken);
        try
        {
            await using var context = await _contextFactory.CreateDbContextAsync(cancellationToken);

            var actor = await context.Employees
                .AsNoTracking()
                .FirstOrDefaultAsync(e => e.Id == actorId, cancellationToken)
                ?? throw new UnauthorizedAccessException("تعذر التحقق من حساب المدير المنفذ لعملية الاستيراد.");

            var now = _timeProvider.GetLocalNow().DateTime;
            var batchId = $"IMP-{now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";

            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken);
            try
            {
                progress?.Report(new ExcelImportProgressInfo
                {
                    ProcessedRows = 0,
                    TotalRows = eligibleRows.Count,
                    StageMessage = "جاري تجهيز سجل المشتركين وتوليد أرقام الشكاوى...",
                    IsIndeterminate = false
                });

                // 1. Preload existing Customers for distinct normalized subscriber numbers in the batch (chunked)
                var distinctSubscribers = eligibleRows
                    .Select(r => r.NormalizedSubscriberNumber)
                    .Where(s => !string.IsNullOrWhiteSpace(s))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                var customerIdByNormalizedSub = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var batch in distinctSubscribers.Chunk(CaseSequenceHelper.IdQueryBatchSize))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var existingCustomers = await context.Customers
                        .AsNoTracking()
                        .Where(cu => batch.Contains(cu.NormalizedSubscriberNumber))
                        .Select(cu => new { cu.Id, cu.NormalizedSubscriberNumber })
                        .ToListAsync(cancellationToken);

                    foreach (var ec in existingCustomers)
                    {
                        customerIdByNormalizedSub[ec.NormalizedSubscriberNumber] = ec.Id;
                    }
                }

                // Create missing Customers once per distinct normalized subscriber number
                var newCustomersToInsert = new List<Customer>();
                foreach (var row in eligibleRows)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(row.NormalizedSubscriberNumber))
                    {
                        continue;
                    }

                    if (customerIdByNormalizedSub.ContainsKey(row.NormalizedSubscriberNumber))
                    {
                        continue;
                    }

                    var newCustomer = new Customer
                    {
                        CustomerName = string.IsNullOrWhiteSpace(row.CustomerName) ? "مشترك غير مسمى" : row.CustomerName,
                        SubscriberNumber = row.SubscriberNumber ?? row.NormalizedSubscriberNumber,
                        NormalizedSubscriberNumber = row.NormalizedSubscriberNumber,
                        Phone = row.Phone,
                        Address = row.Address,
                        Notes = null,
                        CreatedDate = now,
                        CreatedById = actor.Id
                    };

                    newCustomersToInsert.Add(newCustomer);
                    customerIdByNormalizedSub[row.NormalizedSubscriberNumber] = 0; // Placeholder until SaveChanges assigns Id
                }

                if (newCustomersToInsert.Count > 0)
                {
                    context.Customers.AddRange(newCustomersToInsert);
                    await context.SaveChangesAsync(cancellationToken);
                    foreach (var nc in newCustomersToInsert)
                    {
                        customerIdByNormalizedSub[nc.NormalizedSubscriberNumber] = nc.Id;
                    }
                }

                // 2. Allocate sequential CaseNumbers via collision-free batch allocator
                var sequenceAllocator = new CaseSequenceHelper.CaseSequenceBatchAllocator();
                var createdCases = new List<Case>(eligibleRows.Count);

                for (int i = 0; i < eligibleRows.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var row = eligibleRows[i];
                    var (caseYear, caseMonth) = CaseNumberHelper.ResolveYearMonth(now, now);
                    var caseNumber = await sequenceAllocator.AllocateNextAsync(context, caseYear, caseMonth, cancellationToken);

                    int? customerId = !string.IsNullOrWhiteSpace(row.NormalizedSubscriberNumber) &&
                                      customerIdByNormalizedSub.TryGetValue(row.NormalizedSubscriberNumber, out var cid) &&
                                      cid > 0
                        ? cid
                        : null;

                    bool isTerminal = CaseStatuses.IsTerminal(row.CaseStatus);

                    var caseEntity = new Case
                    {
                        CaseNumber = caseNumber,
                        CustomerName = row.CustomerName,
                        Title = row.Title,
                        SubscriberNumber = row.SubscriberNumber,
                        CustomerId = customerId,
                        Phone = row.Phone,
                        Address = row.Address,
                        CategoryId = row.ResolvedCategoryId!.Value,
                        Category = null!,
                        Status = row.CaseStatus,
                        Priority = row.Priority,
                        ProblemDescription = row.ProblemDescription,
                        ActionsTaken = row.ActionsTaken,
                        LastMeterReading = row.LastMeterReading,
                        LastReadingDate = row.LastReadingDate,
                        DebtAmount = row.DebtAmount,
                        ReceivedDate = row.ReceivedDate,
                        CreatedDate = now,
                        CreatedById = actor.Id,
                        CreatedBy = null!,
                        ResponsibleEmployeeId = row.ResolvedResponsibleEmployeeId,
                        SolvedDate = isTerminal ? now : null,
                        SolvedById = isTerminal ? actor.Id : null,
                        RowVersion = 1,
                        IsDeleted = false
                    };

                    createdCases.Add(caseEntity);

                    if ((i + 1) % 50 == 0 || i == eligibleRows.Count - 1)
                    {
                        progress?.Report(new ExcelImportProgressInfo
                        {
                            ProcessedRows = i + 1,
                            TotalRows = eligibleRows.Count,
                            StageMessage = $"جاري تجهيز الشكاوى للاستيراد ({i + 1} من {eligibleRows.Count})...",
                            IsIndeterminate = false
                        });
                    }
                }

                // 3. Persist cases + SequenceCounters (AppDbContext auto-syncs NormalizedSearchText & NormalizedSubscriberDigits)
                context.Cases.AddRange(createdCases);
                await sequenceAllocator.FlushSequenceCountersAsync(context, now);
                cancellationToken.ThrowIfCancellationRequested();

                progress?.Report(new ExcelImportProgressInfo
                {
                    ProcessedRows = eligibleRows.Count,
                    TotalRows = eligibleRows.Count,
                    StageMessage = "جاري حفظ الشكاوى وتسجيل سجل التدقيق...",
                    IsIndeterminate = true
                });

                await context.SaveChangesAsync(cancellationToken);

                // 4. Write per-case creation audit logs + 1 import batch summary audit log
                var auditLogs = new List<AuditLog>(createdCases.Count + 1);
                foreach (var created in createdCases)
                {
                    auditLogs.Add(new AuditLog
                    {
                        CaseId = created.Id,
                        ActionType = "إنشاء (استيراد Excel)",
                        ActionDescription = $"تم استيراد الشكوى رقم {created.CaseNumber} للعميل '{created.CustomerName}' من ملف '{preview.SourceFileName}' (دفعة {batchId})",
                        PerformedById = actor.Id,
                        PerformedBy = null!,
                        PerformedByName = actor.Name,
                        Timestamp = now,
                        OldValues = null,
                        NewValues = CaseAuditSerializer.SerializeCaseAuditSnapshot(created)
                    });
                }

                auditLogs.Add(new AuditLog
                {
                    CaseId = null,
                    ActionType = "استيراد من Excel",
                    ActionDescription =
                        $"تم استيراد {createdCases.Count} شكوى من ملف '{preview.SourceFileName}' " +
                        $"(تكرارات متخطاة: {skippedDuplicateCount}، أخطاء متخطاة: {skippedErrorCount}، نسخة أمان: {preImportBackupFileName}) (دفعة {batchId})",
                    PerformedById = actor.Id,
                    PerformedBy = null!,
                    PerformedByName = actor.Name,
                    Timestamp = now,
                    OldValues = null,
                    NewValues = JsonSerializer.Serialize(new
                    {
                        BatchId = batchId,
                        SourceFileName = preview.SourceFileName,
                        PreImportBackupFileName = preImportBackupFileName,
                        ImportedCount = createdCases.Count,
                        SkippedDuplicateCount = skippedDuplicateCount,
                        SkippedErrorCount = skippedErrorCount,
                        SkippedExampleCount = skippedExampleCount,
                        IncludeDuplicates = options.IncludeDuplicates
                    }, CaseAuditSerializer.ReadableAuditJsonOptions)
                });

                context.AuditLogs.AddRange(auditLogs);
                cancellationToken.ThrowIfCancellationRequested();
                await context.SaveChangesAsync(cancellationToken);

                await transaction.CommitAsync(cancellationToken);

                return new ExcelImportExecutionResult
                {
                    Succeeded = true,
                    BatchId = batchId,
                    SourceFileName = preview.SourceFileName,
                    PreImportBackupPath = preImportBackupPath,
                    PreImportBackupFileName = preImportBackupFileName,
                    ImportedCount = createdCases.Count,
                    SkippedDuplicateCount = skippedDuplicateCount,
                    SkippedErrorCount = skippedErrorCount,
                    SkippedExampleCount = skippedExampleCount,
                    CreatedCaseIds = createdCases.Select(c => c.Id).ToList(),
                    CreatedCaseNumbers = createdCases.Select(c => c.CaseNumber ?? string.Empty).ToList()
                };
            }
            catch (Exception ex)
            {
                await TransactionRollbackHelper.RollbackSafelyAsync(
                    transaction,
                    ex,
                    nameof(ExecuteImportAsync),
                    _loggingService);
                throw;
            }
        }
        finally
        {
            dbLock.Release();
        }
    }

    private static ExcelImportPreviewResult ParseAndValidateWorkbook(
        string fullPath,
        string fileName,
        List<IssueCategory> activeCategories,
        List<Employee> activeEmployees,
        List<ExistingCaseFingerprint> existingCases,
        DateTime today,
        CancellationToken cancellationToken)
    {
        try
        {
            // Open with FileShare.ReadWrite so an Excel file currently open in Microsoft Excel can be read safely
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, FileStreamBufferSize);
            using var workbook = new XLWorkbook(stream);

            if (workbook.Worksheets.Count == 0)
            {
                return BuildFileErrorPreview(fullPath, "ملف Excel لا يحتوي على أي أوراق عمل.");
            }

            var sheet = workbook.Worksheets.FirstOrDefault(w =>
                string.Equals(w.Name.Trim(), TemplateSheetName, StringComparison.OrdinalIgnoreCase))
                ?? workbook.Worksheets.First();

            var usedRange = sheet.RangeUsed();
            if (usedRange == null)
            {
                return BuildFileErrorPreview(fullPath, "ورقة العمل فارغة ولا تحتوي على عناوين أو صفوف للاستيراد.");
            }

            int headerRowNumber = usedRange.FirstRow().RowNumber();
            int lastRowNumber = usedRange.LastRow().RowNumber();
            int firstCol = usedRange.FirstColumn().ColumnNumber();
            int lastCol = usedRange.LastColumn().ColumnNumber();

            var columnByField = new Dictionary<ImportField, int>();
            for (int col = firstCol; col <= lastCol; col++)
            {
                var rawHeader = ReadCellText(sheet.Cell(headerRowNumber, col));
                var normalizedHeader = NormalizeHeaderKey(rawHeader);
                if (!string.IsNullOrEmpty(normalizedHeader) &&
                    NormalizedHeaderLookup.TryGetValue(normalizedHeader, out var field) &&
                    !columnByField.ContainsKey(field))
                {
                    columnByField[field] = col;
                }
            }

            var missingRequiredColumns = new List<string>();
            if (!columnByField.ContainsKey(ImportField.CustomerName)) missingRequiredColumns.Add("اسم العميل");
            if (!columnByField.ContainsKey(ImportField.Title)) missingRequiredColumns.Add("موضوع الشكوى");
            if (!columnByField.ContainsKey(ImportField.Category)) missingRequiredColumns.Add("تصنيف الشكوى");
            if (!columnByField.ContainsKey(ImportField.ProblemDescription)) missingRequiredColumns.Add("وصف الشكوى");

            if (missingRequiredColumns.Count > 0)
            {
                return BuildFileErrorPreview(
                    fullPath,
                    $"الملف يفتقد الأعمدة الإلزامية التالية: {string.Join("، ", missingRequiredColumns)}. يرجى استخدام قالب Excel الرسمي.");
            }

            // Build lookup dictionaries for Categories, Employees, Statuses, Priorities
            var categoryByExact = new Dictionary<string, IssueCategory>(StringComparer.OrdinalIgnoreCase);
            var categoryByNormalized = new Dictionary<string, IssueCategory>(StringComparer.Ordinal);
            foreach (var cat in activeCategories)
            {
                var trimmed = cat.CategoryName.Trim();
                categoryByExact.TryAdd(trimmed, cat);
                var norm = ArabicTextNormalizer.Normalize(trimmed);
                if (!string.IsNullOrEmpty(norm))
                {
                    categoryByNormalized.TryAdd(norm, cat);
                }
            }

            var employeeByExactName = new Dictionary<string, Employee>(StringComparer.OrdinalIgnoreCase);
            var employeeByNormalizedName = new Dictionary<string, Employee>(StringComparer.Ordinal);
            var employeeByPerfNumber = new Dictionary<string, Employee>(StringComparer.OrdinalIgnoreCase);
            foreach (var emp in activeEmployees)
            {
                var trimmedName = emp.Name.Trim();
                employeeByExactName.TryAdd(trimmedName, emp);
                var normName = ArabicTextNormalizer.Normalize(trimmedName);
                if (!string.IsNullOrEmpty(normName))
                {
                    employeeByNormalizedName.TryAdd(normName, emp);
                }

                if (!string.IsNullOrWhiteSpace(emp.PerformanceNumber))
                {
                    employeeByPerfNumber.TryAdd(emp.PerformanceNumber.Trim(), emp);
                }
            }

            var statusByNormalized = CaseStatuses.All
                .ToDictionary(s => ArabicTextNormalizer.Normalize(s), s => s, StringComparer.Ordinal);
            var priorityByNormalized = CasePriorities.All
                .ToDictionary(p => ArabicTextNormalizer.Normalize(p), p => p, StringComparer.Ordinal);

            // Build DB duplicate lookup structures
            var dbBySubAndTitle = new Dictionary<(string Sub, string Title), string>();
            var dbActiveBySub = new Dictionary<string, string>(StringComparer.Ordinal);
            var dbByNameTitleDate = new Dictionary<(string Name, string Title, DateTime Date), string>();

            foreach (var existing in existingCases)
            {
                var normSub = SubscriberNumberFormatter.NormalizeForLookup(existing.SubscriberNumber);
                var normTitle = ArabicTextNormalizer.Normalize(existing.Title);
                var normName = ArabicTextNormalizer.Normalize(existing.CustomerName);

                if (!string.IsNullOrEmpty(normSub))
                {
                    if (!string.IsNullOrEmpty(normTitle))
                    {
                        dbBySubAndTitle.TryAdd((normSub, normTitle), existing.DisplayNumber);
                    }

                    if (CaseStatuses.IsActive(existing.Status))
                    {
                        dbActiveBySub.TryAdd(normSub, existing.DisplayNumber);
                    }
                }
                else if (!string.IsNullOrEmpty(normName) &&
                         !string.IsNullOrEmpty(normTitle) &&
                         existing.ReceivedDate.HasValue &&
                         CaseAuditSerializer.IsValidDate(existing.ReceivedDate))
                {
                    dbByNameTitleDate.TryAdd((normName, normTitle, existing.ReceivedDate.Value.Date), existing.DisplayNumber);
                }
            }

            var seenInFileKeys = new Dictionary<string, int>(StringComparer.Ordinal);
            var previewRows = new List<ExcelImportRowPreview>();

            for (int rowNum = headerRowNumber + 1; rowNum <= lastRowNumber; rowNum++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (IsRowCompletelyEmpty(sheet, rowNum, columnByField.Values))
                {
                    continue;
                }

                if (previewRows.Count >= MaxImportRows)
                {
                    return BuildFileErrorPreview(
                        fullPath,
                        $"يتجاوز الملف الحد الأقصى المسموح به للاستيراد ({MaxImportRows:N0} صف). يرجى تقسيم الملف إلى دفعات أصغر.");
                }

                string GetFieldText(ImportField field) =>
                    columnByField.TryGetValue(field, out int col)
                        ? SanitizeImportedText(ReadCellText(sheet.Cell(rowNum, col)))
                        : string.Empty;

                IXLCell? GetFieldCell(ImportField field) =>
                    columnByField.TryGetValue(field, out int col)
                        ? sheet.Cell(rowNum, col)
                        : null;

                var customerName = GetFieldText(ImportField.CustomerName);
                var title = GetFieldText(ImportField.Title);
                var categoryText = GetFieldText(ImportField.Category);
                var description = GetFieldText(ImportField.ProblemDescription);
                var subscriberRaw = GetFieldText(ImportField.SubscriberNumber);
                var phone = GetFieldText(ImportField.Phone);
                var address = GetFieldText(ImportField.Address);
                var statusRaw = GetFieldText(ImportField.Status);
                var priorityRaw = GetFieldText(ImportField.Priority);
                var responsibleRaw = GetFieldText(ImportField.ResponsibleEmployee);
                var actionsTaken = GetFieldText(ImportField.ActionsTaken);

                // Skip ONLY rows explicitly marked as the template example row
                if (!string.IsNullOrEmpty(actionsTaken) &&
                    actionsTaken.Contains(ExampleRowMarker, StringComparison.Ordinal))
                {
                    previewRows.Add(new ExcelImportRowPreview
                    {
                        RowNumber = rowNum,
                        Status = ExcelImportRowStatus.ExampleSkipped,
                        CustomerName = customerName,
                        Title = title,
                        SubscriberNumber = subscriberRaw,
                        CategoryName = categoryText,
                        ProblemDescription = description,
                        ActionsTaken = actionsTaken
                    });
                    continue;
                }

                var errors = new List<string>();
                var warnings = new List<string>();

                // Required fields
                if (string.IsNullOrWhiteSpace(customerName))
                {
                    errors.Add("اسم العميل مطلوب.");
                }
                else if (customerName.Length > MaxCustomerNameLength)
                {
                    errors.Add($"اسم العميل يتجاوز الحد الأقصى ({MaxCustomerNameLength} حرف).");
                }

                if (string.IsNullOrWhiteSpace(title))
                {
                    errors.Add("موضوع الشكوى مطلوب.");
                }
                else if (title.Length > CaseService.MaxCaseTitleLength)
                {
                    errors.Add($"موضوع الشكوى يتجاوز الحد الأقصى ({CaseService.MaxCaseTitleLength} حرف).");
                }

                IssueCategory? resolvedCategory = null;
                if (string.IsNullOrWhiteSpace(categoryText))
                {
                    errors.Add("تصنيف الشكوى مطلوب.");
                }
                else if (!TryMatchCategory(categoryText, categoryByExact, categoryByNormalized, out resolvedCategory))
                {
                    errors.Add($"تصنيف الشكوى '{categoryText}' غير موجود أو غير نشط.");
                }

                if (string.IsNullOrWhiteSpace(description))
                {
                    errors.Add("وصف الشكوى مطلوب.");
                }

                // Optional fields
                string? formattedSubscriber = null;
                string? normalizedSubscriber = null;
                if (!string.IsNullOrWhiteSpace(subscriberRaw))
                {
                    if (SubscriberNumberFormatter.TryFormat(subscriberRaw, out var canonical))
                    {
                        formattedSubscriber = canonical;
                        normalizedSubscriber = canonical;
                    }
                    else
                    {
                        errors.Add($"رقم المشترك '{subscriberRaw}' غير مطابق للصيغة القياسية (14 رقماً مثل {SubscriberNumberFormatter.ExampleFormat}).");
                    }
                }

                if (phone.Length > MaxPhoneLength)
                {
                    errors.Add($"رقم الهاتف يتجاوز الحد الأقصى ({MaxPhoneLength} حرف).");
                }

                if (address.Length > MaxAddressLength)
                {
                    errors.Add($"عنوان السكن يتجاوز الحد الأقصى ({MaxAddressLength} حرف).");
                }

                string resolvedStatus = CaseStatuses.Default;
                if (!string.IsNullOrWhiteSpace(statusRaw))
                {
                    var normStatus = ArabicTextNormalizer.Normalize(statusRaw);
                    if (statusByNormalized.TryGetValue(normStatus, out var matchedStatus))
                    {
                        resolvedStatus = matchedStatus;
                    }
                    else
                    {
                        errors.Add($"حالة الشكوى '{statusRaw}' غير معتمدة (القيم المعتمدة: {string.Join("، ", CaseStatuses.All)}).");
                    }
                }

                string resolvedPriority = CasePriorities.Default;
                if (!string.IsNullOrWhiteSpace(priorityRaw))
                {
                    var normPriority = ArabicTextNormalizer.Normalize(priorityRaw);
                    if (priorityByNormalized.TryGetValue(normPriority, out var matchedPriority))
                    {
                        resolvedPriority = matchedPriority;
                    }
                    else
                    {
                        errors.Add($"الأولوية '{priorityRaw}' غير معتمدة (القيم المعتمدة: {string.Join("، ", CasePriorities.All)}).");
                    }
                }

                DateTime? receivedDate = null;
                var receivedCell = GetFieldCell(ImportField.ReceivedDate);
                if (receivedCell != null && !receivedCell.IsEmpty())
                {
                    if (TryParseExcelDate(receivedCell, out var parsedReceived))
                    {
                        var check = CaseDateValidator.ValidateNotFutureDate(parsedReceived, "تاريخ الاستلام", today: today);
                        if (!check.IsValid)
                        {
                            errors.Add(check.ErrorMessage!);
                        }
                        else
                        {
                            receivedDate = parsedReceived;
                        }
                    }
                    else
                    {
                        errors.Add($"تاريخ الاستلام '{ReadCellText(receivedCell)}' غير صالح (استخدم الصيغة yyyy/MM/dd).");
                    }
                }

                Employee? resolvedEmployee = null;
                if (!string.IsNullOrWhiteSpace(responsibleRaw))
                {
                    if (!TryMatchEmployee(responsibleRaw, employeeByExactName, employeeByNormalizedName, employeeByPerfNumber, out resolvedEmployee))
                    {
                        errors.Add($"الموظف المسؤول '{responsibleRaw}' غير موجود أو غير نشط.");
                    }
                }

                decimal? lastMeterReading = null;
                var meterCell = GetFieldCell(ImportField.LastMeterReading);
                if (meterCell != null && !meterCell.IsEmpty())
                {
                    if (TryParseExcelNonNegativeDecimal(meterCell, out var parsedMeter))
                    {
                        lastMeterReading = parsedMeter;
                    }
                    else
                    {
                        errors.Add($"آخر قراءة عداد '{ReadCellText(meterCell)}' غير صالحة (يجب أن تكون رقماً غير سالب).");
                    }
                }

                DateTime? lastReadingDate = null;
                var readingDateCell = GetFieldCell(ImportField.LastReadingDate);
                if (readingDateCell != null && !readingDateCell.IsEmpty())
                {
                    if (TryParseExcelDate(readingDateCell, out var parsedReadingDate))
                    {
                        var check = CaseDateValidator.ValidateNotFutureDate(parsedReadingDate, "تاريخ آخر قراءة", today: today);
                        if (!check.IsValid)
                        {
                            errors.Add(check.ErrorMessage!);
                        }
                        else
                        {
                            lastReadingDate = parsedReadingDate;
                        }
                    }
                    else
                    {
                        errors.Add($"تاريخ آخر قراءة '{ReadCellText(readingDateCell)}' غير صالح (استخدم الصيغة yyyy/MM/dd).");
                    }
                }

                decimal? debtAmount = null;
                var debtCell = GetFieldCell(ImportField.DebtAmount);
                if (debtCell != null && !debtCell.IsEmpty())
                {
                    if (TryParseExcelNonNegativeDecimal(debtCell, out var parsedDebt))
                    {
                        debtAmount = parsedDebt;
                    }
                    else
                    {
                        errors.Add($"مبلغ المديونية '{ReadCellText(debtCell)}' غير صالح (يجب أن يكون رقماً غير سالب).");
                    }
                }

                bool isInFileDuplicate = false;
                bool isDbDuplicate = false;

                if (errors.Count == 0)
                {
                    var normTitle = ArabicTextNormalizer.Normalize(title);
                    var normName = ArabicTextNormalizer.Normalize(customerName);
                    var dateKey = receivedDate.HasValue ? receivedDate.Value.ToString("yyyyMMdd", CultureInfo.InvariantCulture) : string.Empty;

                    // 1. In-file duplicate check
                    var inFileKey = !string.IsNullOrEmpty(normalizedSubscriber)
                        ? $"SUB:{normalizedSubscriber}|{normTitle}|{dateKey}"
                        : $"NAME:{normName}|{normTitle}|{dateKey}";

                    if (seenInFileKeys.TryGetValue(inFileKey, out int firstSeenRow))
                    {
                        isInFileDuplicate = true;
                        warnings.Add($"تكرار داخل نفس الملف (مطابق للصف رقم {firstSeenRow}).");
                    }
                    else
                    {
                        seenInFileKeys[inFileKey] = rowNum;
                    }

                    // 2. Database duplicate check
                    if (!string.IsNullOrEmpty(normalizedSubscriber))
                    {
                        if (dbBySubAndTitle.TryGetValue((normalizedSubscriber, normTitle), out var matchedCaseNo))
                        {
                            isDbDuplicate = true;
                            warnings.Add($"توجد شكوى مسجّلة مسبقاً بنفس رقم المشترك وموضوع الشكوى (رقم {matchedCaseNo}).");
                        }
                        else if (dbActiveBySub.TryGetValue(normalizedSubscriber, out var activeCaseNo))
                        {
                            isDbDuplicate = true;
                            warnings.Add($"توجد شكوى نشطة حالياً لنفس رقم المشترك (رقم {activeCaseNo}).");
                        }
                    }
                    else if (receivedDate.HasValue &&
                             dbByNameTitleDate.TryGetValue((normName, normTitle, receivedDate.Value.Date), out var matchedNoSubCaseNo))
                    {
                        isDbDuplicate = true;
                        warnings.Add($"توجد شكوى مسجّلة مسبقاً بنفس اسم العميل والموضوع وتاريخ الاستلام (رقم {matchedNoSubCaseNo}).");
                    }
                }

                var rowStatus = errors.Count > 0
                    ? ExcelImportRowStatus.Error
                    : (isInFileDuplicate || isDbDuplicate)
                        ? ExcelImportRowStatus.DuplicateWarning
                        : ExcelImportRowStatus.Valid;

                previewRows.Add(new ExcelImportRowPreview
                {
                    RowNumber = rowNum,
                    Status = rowStatus,
                    CustomerName = customerName,
                    Title = title,
                    SubscriberNumber = formattedSubscriber ?? (string.IsNullOrWhiteSpace(subscriberRaw) ? null : subscriberRaw),
                    NormalizedSubscriberNumber = normalizedSubscriber,
                    Phone = string.IsNullOrWhiteSpace(phone) ? null : phone,
                    Address = string.IsNullOrWhiteSpace(address) ? null : address,
                    CategoryName = resolvedCategory?.CategoryName ?? categoryText,
                    ResolvedCategoryId = resolvedCategory?.Id,
                    CaseStatus = resolvedStatus,
                    Priority = resolvedPriority,
                    ReceivedDate = receivedDate,
                    ResponsibleEmployeeName = resolvedEmployee?.Name ?? (string.IsNullOrWhiteSpace(responsibleRaw) ? null : responsibleRaw),
                    ResolvedResponsibleEmployeeId = resolvedEmployee?.Id,
                    ProblemDescription = description,
                    ActionsTaken = string.IsNullOrWhiteSpace(actionsTaken) ? null : actionsTaken,
                    LastMeterReading = lastMeterReading,
                    LastReadingDate = lastReadingDate,
                    DebtAmount = debtAmount,
                    IsInFileDuplicate = isInFileDuplicate,
                    IsDatabaseDuplicate = isDbDuplicate,
                    Errors = errors,
                    Warnings = warnings
                });
            }

            if (previewRows.Count == 0)
            {
                return BuildFileErrorPreview(fullPath, "لا توجد صفوف بيانات داخل ملف Excel للمعاينة.");
            }

            return new ExcelImportPreviewResult
            {
                SourceFilePath = fullPath,
                SourceFileName = fileName,
                TotalRows = previewRows.Count,
                ValidCount = previewRows.Count(r => r.Status == ExcelImportRowStatus.Valid),
                DuplicateWarningCount = previewRows.Count(r => r.Status == ExcelImportRowStatus.DuplicateWarning),
                ErrorCount = previewRows.Count(r => r.Status == ExcelImportRowStatus.Error),
                SkippedExampleCount = previewRows.Count(r => r.Status == ExcelImportRowStatus.ExampleSkipped),
                Rows = previewRows
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return BuildFileErrorPreview(fullPath, $"تعذر قراءة ملف Excel. تأكد من أن الملف سليم وبصيغة (.xlsx) صالحة:\n{ex.Message}");
        }
    }

    private static ExcelImportPreviewResult BuildFileErrorPreview(string filePath, string errorMessage) =>
        new()
        {
            SourceFilePath = filePath,
            SourceFileName = string.IsNullOrWhiteSpace(filePath) ? string.Empty : Path.GetFileName(filePath),
            FileLevelErrors = new List<string> { errorMessage }
        };

    private static Dictionary<string, ImportField> BuildNormalizedHeaderLookup()
    {
        var map = new Dictionary<string, ImportField>(StringComparer.Ordinal);
        foreach (var (field, aliases) in HeaderAliases)
        {
            foreach (var alias in aliases)
            {
                var key = NormalizeHeaderKey(alias);
                if (!string.IsNullOrEmpty(key))
                {
                    map.TryAdd(key, field);
                }
            }
        }

        return map;
    }

    private static string NormalizeHeaderKey(string? header)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return string.Empty;
        }

        var cleaned = header
            .Replace("*", string.Empty, StringComparison.Ordinal)
            .Replace("(", " ", StringComparison.Ordinal)
            .Replace(")", " ", StringComparison.Ordinal)
            .Trim();

        // Collapse whitespace and normalize Arabic characters
        var parts = cleaned.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return ArabicTextNormalizer.Normalize(string.Join(" ", parts));
    }

    private static bool IsRowCompletelyEmpty(IXLWorksheet sheet, int rowNum, IEnumerable<int> mappedColumns)
    {
        foreach (int col in mappedColumns)
        {
            if (!string.IsNullOrWhiteSpace(ReadCellText(sheet.Cell(rowNum, col))))
            {
                return false;
            }
        }

        return true;
    }

    private static string ReadCellText(IXLCell cell)
    {
        if (cell.IsEmpty())
        {
            return string.Empty;
        }

        if (cell.DataType == XLDataType.Text)
        {
            return cell.GetText()?.Trim() ?? string.Empty;
        }

        return cell.GetFormattedString()?.Trim() ?? string.Empty;
    }

    private static string SanitizeImportedText(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var trimmed = CaseExportService.SanitizeXmlString(raw).Trim();

        // Strip accidental single-quote escape prefix produced by CSV/Excel formula neutralization
        if (trimmed.Length >= 2 && trimmed[0] == '\'' && CaseExportService.StartsWithFormulaTrigger(trimmed[1..]))
        {
            trimmed = trimmed[1..];
        }

        // Neutralize leading spreadsheet formula triggers (=, +, -, @) cleanly on imported plain-text fields
        // unless it is a pure numeric/phone string starting with '+' (e.g. +2010...)
        if (trimmed.Length > 0 && trimmed[0] is '=' or '@')
        {
            trimmed = trimmed.TrimStart('=', '@').Trim();
        }

        return trimmed;
    }

    private static bool TryMatchCategory(
        string input,
        Dictionary<string, IssueCategory> byExact,
        Dictionary<string, IssueCategory> byNormalized,
        out IssueCategory? category)
    {
        var trimmed = input.Trim();
        if (byExact.TryGetValue(trimmed, out category))
        {
            return true;
        }

        var norm = ArabicTextNormalizer.Normalize(trimmed);
        return byNormalized.TryGetValue(norm, out category);
    }

    private static bool TryMatchEmployee(
        string input,
        Dictionary<string, Employee> byExactName,
        Dictionary<string, Employee> byNormalizedName,
        Dictionary<string, Employee> byPerfNumber,
        out Employee? employee)
    {
        var trimmed = input.Trim();
        if (byExactName.TryGetValue(trimmed, out employee) ||
            byPerfNumber.TryGetValue(trimmed, out employee))
        {
            return true;
        }

        var norm = ArabicTextNormalizer.Normalize(trimmed);
        if (byNormalizedName.TryGetValue(norm, out employee))
        {
            return true;
        }

        // Also support "Name (PerformanceNumber)" format copied directly from Reference Sheet 2
        int openParen = trimmed.LastIndexOf('(');
        int closeParen = trimmed.LastIndexOf(')');
        if (openParen > 0 && closeParen > openParen)
        {
            var perfPart = trimmed[(openParen + 1)..closeParen].Trim();
            if (!string.IsNullOrEmpty(perfPart) && byPerfNumber.TryGetValue(perfPart, out employee))
            {
                return true;
            }

            var namePart = trimmed[..openParen].Trim();
            if (byExactName.TryGetValue(namePart, out employee) ||
                byNormalizedName.TryGetValue(ArabicTextNormalizer.Normalize(namePart), out employee))
            {
                return true;
            }
        }

        employee = null;
        return false;
    }

    private static bool TryParseExcelDate(IXLCell cell, out DateTime date)
    {
        date = default;

        if (cell.DataType == XLDataType.DateTime && cell.TryGetValue(out DateTime dt))
        {
            date = dt.Date;
            return date.Year >= 1900;
        }

        if (cell.DataType == XLDataType.Number && cell.TryGetValue(out double serial) && serial >= 1 && serial < 2958466)
        {
            try
            {
                date = DateTime.FromOADate(serial).Date;
                return date.Year >= 1900;
            }
            catch
            {
                return false;
            }
        }

        var rawText = ReadCellText(cell);
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return false;
        }

        var asciiText = NormalizeDigitsToAscii(rawText);
        if (DateTime.TryParseExact(
            asciiText,
            DateParseFormats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var exactDate))
        {
            date = exactDate.Date;
            return date.Year >= 1900;
        }

        return false;
    }

    private static bool TryParseExcelNonNegativeDecimal(IXLCell cell, out decimal value)
    {
        value = 0m;
        if (cell.DataType == XLDataType.Number && cell.TryGetValue(out double dbl))
        {
            if (double.IsNaN(dbl) || double.IsInfinity(dbl) || dbl < 0)
            {
                return false;
            }

            value = Convert.ToDecimal(dbl, CultureInfo.InvariantCulture);
            return true;
        }

        return ArabicTextNormalizer.TryParseNonNegativeDecimal(ReadCellText(cell), out value);
    }

    private static string NormalizeDigitsToAscii(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            sb.Append(SubscriberNumberFormatter.TryNormalizeDigit(c, out char asciiDigit) ? asciiDigit : c);
        }

        return sb.ToString().Trim();
    }

    private static void SetSafeTextCell(IXLCell cell, string? rawText)
    {
        var text = CaseExportService.SanitizeXmlString(rawText);
        cell.Value = text;
        cell.Style.NumberFormat.Format = "@";
        if (CaseExportService.StartsWithFormulaTrigger(text) || CaseExportService.StartsWithFormulaTrigger(rawText))
        {
            cell.Style.IncludeQuotePrefix = true;
        }
    }

    private static void ApplyBoundedTemplateWidths(
        IXLWorksheet sheet,
        IReadOnlyList<string> headers,
        IReadOnlyList<string> exampleRow)
    {
        for (int col = 0; col < headers.Count; col++)
        {
            int maxLen = Math.Max(headers[col].Length, col < exampleRow.Count ? exampleRow[col].Length : 0);
            sheet.Column(col + 1).Width = Math.Clamp(maxLen + 5, MinTemplateColWidth, MaxTemplateColWidth);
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
            // Best-effort temp cleanup
        }
    }

    private sealed record ExistingCaseFingerprint(
        string DisplayNumber,
        string CustomerName,
        string? Title,
        string? SubscriberNumber,
        string Status,
        DateTime? ReceivedDate);
}
