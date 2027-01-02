using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة قوالب خطابات Word (.docx) العربية RTL القابلة للتعديل بواسطة المستخدم.
/// لا تفتح قالب المصدر للكتابة أبداً؛ تنسخه أولاً إلى ملف .tmp في نفس مجلد الوجهة ثم تستبدل المتغيرات بأمان.
/// </summary>
public sealed class WordTemplateService : IWordTemplateService
{
    private static readonly Regex PlaceholderRegex = new(@"\{\{([A-Za-z0-9_]+)\}\}", RegexOptions.Compiled);

    private static readonly HashSet<string> LtrPlaceholderKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "CaseNumber",
        "SubscriberNumber",
        "ReceivedDate",
        "CreatedDate",
        "SolvedDate",
        "TodayDate",
        "Phone",
        "LastMeterReading",
        "LastReadingDate",
        "MeterNumber"
    };

    private static readonly IReadOnlyList<WordTemplatePlaceholderInfo> SupportedPlaceholders = new[]
    {
        new WordTemplatePlaceholderInfo("{{CaseNumber}}", "رقم الشكوى", "رقم الشكوى الرسمي التلقائي"),
        new WordTemplatePlaceholderInfo("{{SubscriberName}}", "اسم العميل / المشترك", "الاسم المسجل للعميل في الشكوى"),
        new WordTemplatePlaceholderInfo("{{SubscriberNumber}}", "رقم المشترك", "رقم المشترك بالصيغة القياسية (أو القيمة المسجلة)"),
        new WordTemplatePlaceholderInfo("{{ComplaintSubject}}", "موضوع الشكوى", "عنوان وموضوع الشكوى المختصر"),
        new WordTemplatePlaceholderInfo("{{ComplaintDescription}}", "وصف الشكوى", "النص الكامل لوصف الشكوى"),
        new WordTemplatePlaceholderInfo("{{ComplaintStatus}}", "حالة الشكوى", "حالة سير العمل الحالية للشكوى"),
        new WordTemplatePlaceholderInfo("{{Priority}}", "الأولوية", "أولوية الشكوى (عادية / متوسطة / عاجلة)"),
        new WordTemplatePlaceholderInfo("{{Category}}", "تصنيف الشكوى", "اسم التصنيف المرتبط بالشكوى"),
        new WordTemplatePlaceholderInfo("{{ReceivedDate}}", "تاريخ الاستلام", "تاريخ استلام الشكوى بصيغة yyyy/MM/dd"),
        new WordTemplatePlaceholderInfo("{{CreatedDate}}", "تاريخ التسجيل", "تاريخ إنشاء الشكوى بصيغة yyyy/MM/dd"),
        new WordTemplatePlaceholderInfo("{{SolvedDate}}", "تاريخ الحل", "تاريخ حل الشكوى إن وُجد"),
        new WordTemplatePlaceholderInfo("{{TodayDate}}", "تاريخ اليوم", "تاريخ إنشاء الخطاب بصيغة yyyy/MM/dd"),
        new WordTemplatePlaceholderInfo("{{Phone}}", "رقم الهاتف", "رقم هاتف العميل المسجل"),
        new WordTemplatePlaceholderInfo("{{Address}}", "عنوان السكن", "عنوان السكن المسجل للعميل"),
        new WordTemplatePlaceholderInfo("{{ResponsibleEmployee}}", "الموظف المسؤول", "اسم الموظف المسؤول عن المتابعة"),
        new WordTemplatePlaceholderInfo("{{ResolutionNotes}}", "الإجراءات المتخذة", "ملخص الإجراءات المتخذة وملاحظات الحل"),
        new WordTemplatePlaceholderInfo("{{LastMeterReading}}", "آخر قراءة للعداد", "قيمة آخر قراءة مسجلة للعداد"),
        new WordTemplatePlaceholderInfo("{{LastReadingDate}}", "تاريخ آخر قراءة", "تاريخ آخر قراءة مسجلة بصيغة yyyy/MM/dd"),
        new WordTemplatePlaceholderInfo("{{DebtAmount}}", "مبلغ المديونية", "مبلغ المديونية المسجل على الشكوى"),
        new WordTemplatePlaceholderInfo("{{CurrentEmployee}}", "الموظف الحالي", "اسم الموظف القائم بإصدار الخطاب"),
        new WordTemplatePlaceholderInfo("{{SubscriberType}}", "نوع المشترك", "نوع المشترك (منزلي / تجاري / غير محدد)"),
        new WordTemplatePlaceholderInfo("{{BusinessActivity}}", "النشاط التجاري", "النشاط التجاري المسجل للمشترك التجاري"),
        new WordTemplatePlaceholderInfo("{{MeterNumber}}", "رقم العداد", "رقم العداد المسجل على الشكوى"),
        new WordTemplatePlaceholderInfo("{{MeterCode}}", "كود العداد", "كود العداد من القائمة المرجعية"),
        new WordTemplatePlaceholderInfo("{{MeterFaultsSummary}}", "ملخص أعطال العداد", "ملخص عدد فترات وإجمالي أيام أعطال العداد"),
        new WordTemplatePlaceholderInfo("{{ReadingErrorSummary}}", "ملخص خطأ القراءة", "ملخص القراءة الخاطئة والصحيحة والفرق واتجاهه"),
        new WordTemplatePlaceholderInfo("{{TamperingSummary}}", "ملخص العبث بالعداد", "ملخص نوع العبث وتاريخ ضبطه"),
        new WordTemplatePlaceholderInfo("{{TransferSummary}}", "ملخص نقل المشترك", "ملخص واقعة نقل رقم المشترك بين العميلين")
    };

    private readonly ICaseService _caseService;
    private readonly ICorrespondenceService _correspondenceService;
    private readonly IFileManagerService _fileManagerService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;
    private readonly string? _customTemplatesDirectory;

    public WordTemplateService(
        ICaseService caseService,
        ICorrespondenceService correspondenceService,
        IFileManagerService fileManagerService,
        ICurrentUserSession currentUserSession,
        TimeProvider? timeProvider = null)
        : this(caseService, correspondenceService, fileManagerService, currentUserSession, timeProvider, customTemplatesDirectory: null)
    {
    }

    internal WordTemplateService(
        ICaseService caseService,
        ICorrespondenceService correspondenceService,
        IFileManagerService fileManagerService,
        ICurrentUserSession currentUserSession,
        TimeProvider? timeProvider,
        string? customTemplatesDirectory)
    {
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _correspondenceService = correspondenceService ?? throw new ArgumentNullException(nameof(correspondenceService));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? TimeProvider.System;
        _customTemplatesDirectory = string.IsNullOrWhiteSpace(customTemplatesDirectory)
            ? null
            : Path.GetFullPath(customTemplatesDirectory.Trim());
    }

    public string GetTemplatesDirectory()
    {
        return _customTemplatesDirectory ?? DatabasePathResolver.TemplatesPath;
    }

    public IReadOnlyList<WordTemplatePlaceholderInfo> GetSupportedPlaceholders() => SupportedPlaceholders;

    public void EnsureStarterTemplatesSeeded()
    {
        var templatesDir = GetTemplatesDirectory();
        Directory.CreateDirectory(templatesDir);

        var existingDocx = Directory.EnumerateFiles(templatesDir, "*.docx", SearchOption.TopDirectoryOnly)
            .Any(f => !Path.GetFileName(f).StartsWith("~$", StringComparison.Ordinal) &&
                      !Path.GetFileName(f).StartsWith(".", StringComparison.Ordinal));

        if (existingDocx)
        {
            return;
        }

        var generatedAt = _timeProvider.GetLocalNow().DateTime;

        SeedTemplate(
            Path.Combine(templatesDir, "خطاب_رد_على_مشترك.docx"),
            headerTitle: "خطاب رد رسمي على شكوى مشترك",
            bannerTitle: "خطاب رد رسمي على شكوى مشترك",
            generatedAt: generatedAt,
            paragraphs: new[]
            {
                "التاريخ: {{TodayDate}}",
                "رقم الشكوى: {{CaseNumber}}   |   رقم المشترك: {{SubscriberNumber}}",
                "السيد / {{SubscriberName}} المحترم",
                "عنوان السكن: {{Address}}   |   الهاتف: {{Phone}}",
                "تحية طيبة وبعد،،،",
                "بالإشارة إلى الشكوى المقدمة من سيادتكم بتاريخ {{ReceivedDate}} بشأن «{{ComplaintSubject}}» والمصنفة تحت «{{Category}}»:",
                "نفيدكم علماً بأنه تمت دراسة الشكوى ومراجعة البيانات المسجلة لدينا، وتم اتخاذ الإجراءات التالية:",
                "{{ResolutionNotes}}",
                "وتقف حالة الشكوى حالياً عند: {{ComplaintStatus}}، تحت متابعة المسؤول: {{ResponsibleEmployee}}.",
                "وتفضلوا بقبول فائق الاحترام والتقدير،،،",
                "إدارة خدمة العملاء — حرر بمعرفة: {{CurrentEmployee}}"
            });

        SeedTemplate(
            Path.Combine(templatesDir, "خطاب_تحويل_للفحص_الفني.docx"),
            headerTitle: "مذكرة تحويل شكوى للفحص الفني",
            bannerTitle: "مذكرة تحويل شكوى للفحص الفني الميداني",
            generatedAt: generatedAt,
            paragraphs: new[]
            {
                "التاريخ: {{TodayDate}}",
                "السيد مدير الإدارة الفنية المحترم،",
                "تحية طيبة وبعد،،،",
                "نحيل إلى سيادتكم الشكوى رقم {{CaseNumber}} الواردة بتاريخ {{ReceivedDate}} بالأولوية «{{Priority}}» للفحص الفني والإفادة:",
                "اسم العميل: {{SubscriberName}}   |   رقم المشترك: {{SubscriberNumber}}",
                "عنوان السكن: {{Address}}   |   رقم الهاتف: {{Phone}}",
                "موضوع الشكوى: {{ComplaintSubject}}   |   التصنيف: {{Category}}",
                "آخر قراءة مسجلة للعداد: {{LastMeterReading}} بتاريخ {{LastReadingDate}}   |   المديونية: {{DebtAmount}}",
                "وصف الشكوى:",
                "{{ComplaintDescription}}",
                "يرجى التكرم بالفحص الميداني وموافاتنا بتقرير الإجراء المتخذ في أقرب وقت ممكن.",
                "المسؤول عن المتابعة: {{ResponsibleEmployee}}   |   محرر المذكرة: {{CurrentEmployee}}"
            });

        SeedTemplate(
            Path.Combine(templatesDir, "خطاب_إخطار_إغلاق_شكوى.docx"),
            headerTitle: "إخطار بإغلاق شكوى",
            bannerTitle: "إخطار رسمي بإغلاق الشكوى",
            generatedAt: generatedAt,
            paragraphs: new[]
            {
                "التاريخ: {{TodayDate}}",
                "رقم الشكوى: {{CaseNumber}}   |   رقم المشترك: {{SubscriberNumber}}",
                "السيد / {{SubscriberName}} المحترم",
                "تحية طيبة وبعد،،،",
                "نحيط سيادتكم علماً بأنه تم الانتهاء من معالجة الشكوى الواردة بتاريخ {{ReceivedDate}} بشأن «{{ComplaintSubject}}».",
                "ملخص الإجراءات المتخذة:",
                "{{ResolutionNotes}}",
                "حالة الشكوى الحالية: {{ComplaintStatus}}   |   تاريخ الحل: {{SolvedDate}}",
                "نشكركم على تواصلكم معنا، ونسعد دائماً بخدمتكم.",
                "إدارة خدمة العملاء — {{CurrentEmployee}}"
            });
    }

    public IReadOnlyList<WordTemplateInfo> GetAvailableTemplates()
    {
        EnsureStarterTemplatesSeeded();
        var templatesDir = GetTemplatesDirectory();
        if (!Directory.Exists(templatesDir))
        {
            return Array.Empty<WordTemplateInfo>();
        }

        return Directory.EnumerateFiles(templatesDir, "*.docx", SearchOption.TopDirectoryOnly)
            .Select(p => new FileInfo(p))
            .Where(fi => !fi.Name.StartsWith("~$", StringComparison.Ordinal) &&
                         !fi.Name.StartsWith(".", StringComparison.Ordinal))
            .OrderBy(fi => fi.Name, StringComparer.OrdinalIgnoreCase)
            .Select(fi => new WordTemplateInfo
            {
                Name = Path.GetFileNameWithoutExtension(fi.Name).Replace('_', ' '),
                FileName = fi.Name,
                FullPath = fi.FullName,
                LastModifiedUtc = fi.LastWriteTimeUtc
            })
            .ToList();
    }

    public async Task<WordLetterGenerationResult> GenerateLetterFromTemplateAsync(
        string templatePath,
        Case caseData,
        string outputFilePath,
        WordLetterGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templatePath);
        ArgumentNullException.ThrowIfNull(caseData);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputFilePath);
        cancellationToken.ThrowIfCancellationRequested();

        var sourceTemplateFullPath = Path.GetFullPath(templatePath.Trim());
        if (!File.Exists(sourceTemplateFullPath))
        {
            throw new FileNotFoundException("ملف القالب المختار غير موجود على الجهاز.", sourceTemplateFullPath);
        }

        var targetFullPath = Path.GetFullPath(WordRtlDocumentBuilder.EnsureDocxExtension(outputFilePath.Trim()));
        if (string.Equals(sourceTemplateFullPath, targetFullPath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("لا يمكن حفظ الخطاب فوق ملف القالب الأصلي نفسه. يرجى اختيار اسم أو مسار حفظ مختلف.");
        }

        var effectiveOptions = options ?? new WordLetterGenerationOptions();
        var replacements = BuildPlaceholderMap(caseData);
        var unresolved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int replacedCount = 0;

        await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tempPath = WordRtlDocumentBuilder.CreateSameDirectoryTempPath(targetFullPath);
            var movedToTarget = false;

            try
            {
                // Copy template to same-directory temp file first so source template is NEVER opened for writing
                try
                {
                    File.Copy(sourceTemplateFullPath, tempPath, overwrite: false);
                    var attrs = File.GetAttributes(tempPath);
                    if ((attrs & FileAttributes.ReadOnly) != 0)
                    {
                        File.SetAttributes(tempPath, attrs & ~FileAttributes.ReadOnly);
                    }
                }
                catch (IOException ex)
                {
                    throw new IOException(
                        $"تعذر قراءة ملف القالب '{Path.GetFileName(sourceTemplateFullPath)}'. تأكد من أنه غير مقفل ببرنامج آخر.",
                        ex);
                }

                cancellationToken.ThrowIfCancellationRequested();

                try
                {
                    using var tempStream = new FileStream(tempPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    using (var doc = WordprocessingDocument.Open(tempStream, isEditable: true))
                    {
                        var mainPart = doc.MainDocumentPart
                            ?? throw new InvalidDataException("ملف القالب المختار لا يحتوي على مستند Word صالح.");

                        if (mainPart.Document?.Body != null)
                        {
                            replacedCount += ReplacePlaceholdersInContainer(mainPart.Document.Body, replacements, unresolved);
                            mainPart.Document.Save();
                        }

                        foreach (var headerPart in mainPart.HeaderParts)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (headerPart.Header != null)
                            {
                                replacedCount += ReplacePlaceholdersInContainer(headerPart.Header, replacements, unresolved);
                                headerPart.Header.Save();
                            }
                        }

                        foreach (var footerPart in mainPart.FooterParts)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (footerPart.Footer != null)
                            {
                                replacedCount += ReplacePlaceholdersInContainer(footerPart.Footer, replacements, unresolved);
                                footerPart.Footer.Save();
                            }
                        }

                        doc.Save();
                    }

                    tempStream.Flush(flushToDisk: true);
                }
                catch (Exception ex) when (ex is OpenXmlPackageException or InvalidDataException or FileFormatException)
                {
                    throw new InvalidDataException(
                        $"تعذر فتح ملف القالب '{Path.GetFileName(sourceTemplateFullPath)}' لأنه تالف أو ليس ملف Word (.docx) صالحاً.",
                        ex);
                }

                cancellationToken.ThrowIfCancellationRequested();
                File.Move(tempPath, targetFullPath, overwrite: true);
                movedToTarget = true;
            }
            finally
            {
                if (!movedToTarget)
                {
                    WordRtlDocumentBuilder.TryDeleteFileQuietly(tempPath);
                }
            }
        }, cancellationToken);

        var warnings = new List<string>();
        Correspondence? loggedCorrespondence = null;
        Attachment? addedAttachment = null;

        var actorId = effectiveOptions.ActorEmployeeId
            ?? _currentUserSession.CurrentUserId
            ?? caseData.CreatedById;

        if (effectiveOptions.LogAsOutgoingCorrespondence)
        {
            if (caseData.Id <= 0)
            {
                warnings.Add("تعذر تسجيل المراسلة تلقائياً لأن الشكوى غير محفوظة بعد.");
            }
            else if (actorId <= 0)
            {
                warnings.Add("تعذر تسجيل المراسلة تلقائياً لعدم توفر موظف مسجل للجلسة الحالية.");
            }
            else
            {
                var templateDisplayName = Path.GetFileNameWithoutExtension(sourceTemplateFullPath).Replace('_', ' ');
                var subject = string.IsNullOrWhiteSpace(effectiveOptions.CorrespondenceSubject)
                    ? $"{templateDisplayName} — شكوى {CaseNumberHelper.GetDisplayNumber(caseData)}"
                    : effectiveOptions.CorrespondenceSubject.Trim();
                var sender = string.IsNullOrWhiteSpace(effectiveOptions.Sender)
                    ? (_currentUserSession.CurrentUser?.Name ?? "إدارة خدمة العملاء")
                    : effectiveOptions.Sender.Trim();
                var receiver = string.IsNullOrWhiteSpace(effectiveOptions.Receiver)
                    ? caseData.CustomerName
                    : effectiveOptions.Receiver.Trim();
                var authorId = effectiveOptions.AuthorEmployeeId ?? actorId;

                var correspondence = new Correspondence
                {
                    CaseId = caseData.Id,
                    Sender = sender,
                    Receiver = receiver,
                    Subject = subject,
                    MessageContent = $"تم إصدار خطاب Word من القالب «{templateDisplayName}» باسم الملف: {Path.GetFileName(targetFullPath)}",
                    SentDate = _timeProvider.GetLocalNow().DateTime,
                    RequiresReply = effectiveOptions.RequiresReply,
                    ExpectedReplyDate = effectiveOptions.RequiresReply ? effectiveOptions.ExpectedReplyDate : null,
                    CreatedById = authorId
                };

                loggedCorrespondence = await _correspondenceService.AddCorrespondenceAsync(
                    correspondence,
                    modifierId: actorId,
                    authorEmployeeId: authorId);
            }
        }

        if (effectiveOptions.AttachToComplaint)
        {
            if (caseData.Id <= 0)
            {
                warnings.Add("تعذر إرفاق الخطاب تلقائياً لأن الشكوى غير محفوظة بعد.");
            }
            else
            {
                string? copiedPath = null;
                try
                {
                    copiedPath = _fileManagerService.CopyFileToCaseFolder(targetFullPath, caseData.Id);
                    if (!string.IsNullOrWhiteSpace(copiedPath) && File.Exists(copiedPath))
                    {
                        var fi = new FileInfo(copiedPath);
                        var templateDisplayName = Path.GetFileNameWithoutExtension(sourceTemplateFullPath).Replace('_', ' ');
                        var attachment = new Attachment
                        {
                            CaseId = caseData.Id,
                            CorrespondenceId = loggedCorrespondence?.Id,
                            FileName = Path.GetFileName(copiedPath),
                            FilePath = _fileManagerService.ToStoredManagedPath(copiedPath),
                            FileType = _fileManagerService.GetFileType(copiedPath),
                            FileSize = fi.Length,
                            Description = $"خطاب مولّد من القالب: {templateDisplayName}",
                            UploadDate = _timeProvider.GetLocalNow().DateTime,
                            UploadedById = actorId > 0 ? actorId : caseData.CreatedById
                        };

                        addedAttachment = await _caseService.AddAttachmentAsync(
                            attachment,
                            actorId: actorId > 0 ? actorId : null,
                            isCopiedToCaseFolder: true);
                    }
                    else
                    {
                        warnings.Add("تعذر نسخ الخطاب إلى مجلد مرفقات الشكوى.");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    if (!string.IsNullOrWhiteSpace(copiedPath))
                    {
                        try
                        {
                            _fileManagerService.DeleteManagedFile(copiedPath);
                        }
                        catch
                        {
                            // Best-effort cleanup of orphaned attachment copy
                        }
                    }

                    warnings.Add(loggedCorrespondence != null
                        ? $"تم إنشاء الخطاب وتسجيل المراسلة برقم ({loggedCorrespondence.YearlySequenceNumber}) بنجاح، ولكن تعذر إرفاق الخطاب بالشكوى تلقائياً: {ex.Message}"
                        : $"تم إنشاء وحفظ الخطاب بنجاح، ولكن تعذر إرفاقه بالشكوى تلقائياً: {ex.Message}");
                }
            }
        }

        await TryLogTemplateAuditAsync(caseData, sourceTemplateFullPath, targetFullPath, loggedCorrespondence, addedAttachment, actorId);

        return new WordLetterGenerationResult
        {
            OutputFilePath = targetFullPath,
            ReplacedPlaceholderCount = replacedCount,
            UnresolvedPlaceholders = unresolved.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
            LoggedCorrespondence = loggedCorrespondence,
            AddedAttachment = addedAttachment,
            Warnings = warnings
        };
    }

    private Dictionary<string, string> BuildPlaceholderMap(Case caseData)
    {
        var now = _timeProvider.GetLocalNow().DateTime;
        var subscriberDisplay = SubscriberNumberFormatter.FormatForDisplay(caseData.SubscriberNumber);

        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CaseNumber"] = CaseNumberHelper.GetDisplayNumber(caseData, "—"),
            ["SubscriberName"] = WordRtlDocumentBuilder.SafeText(caseData.CustomerName, string.Empty),
            ["SubscriberNumber"] = string.IsNullOrWhiteSpace(subscriberDisplay) ? "—" : subscriberDisplay,
            ["ComplaintSubject"] = WordRtlDocumentBuilder.SafeText(caseData.Title, "—"),
            ["ComplaintDescription"] = WordRtlDocumentBuilder.SafeText(caseData.ProblemDescription, "—"),
            ["ComplaintStatus"] = WordRtlDocumentBuilder.SafeText(caseData.Status, "—"),
            ["Priority"] = CasePriorities.Normalize(caseData.Priority),
            ["Category"] = WordRtlDocumentBuilder.SafeText(caseData.Category?.CategoryName, "—"),
            ["ReceivedDate"] = DateDisplayFormatter.FormatDate(caseData.ReceivedDate, "—"),
            ["CreatedDate"] = DateDisplayFormatter.FormatDate(caseData.CreatedDate, "—"),
            ["SolvedDate"] = DateDisplayFormatter.FormatDate(caseData.SolvedDate, "—"),
            ["TodayDate"] = DateDisplayFormatter.FormatDate(now, "—"),
            ["Phone"] = WordRtlDocumentBuilder.SafeText(caseData.Phone, "—"),
            ["Address"] = WordRtlDocumentBuilder.SafeText(caseData.Address, "—"),
            ["ResponsibleEmployee"] = WordRtlDocumentBuilder.SafeText(caseData.ResponsibleEmployee?.Name, "غير محدد"),
            ["ResolutionNotes"] = WordRtlDocumentBuilder.SafeText(caseData.ActionsTaken, "—"),
            ["LastMeterReading"] = caseData.LastMeterReading.HasValue
                ? caseData.LastMeterReading.Value.ToString("0.##", CultureInfo.InvariantCulture)
                : "—",
            ["LastReadingDate"] = DateDisplayFormatter.FormatDate(caseData.LastReadingDate, "—"),
            ["DebtAmount"] = caseData.DebtAmount.HasValue
                ? $"{caseData.DebtAmount.Value.ToString("N2", CultureInfo.InvariantCulture)} ج.م"
                : "—",
            ["CurrentEmployee"] = WordRtlDocumentBuilder.SafeText(_currentUserSession.CurrentUser?.Name, "—"),
            ["SubscriberType"] = CaseV2ExportFormatter.FormatSubscriberType(caseData.SubscriberType),
            ["BusinessActivity"] = CaseV2ExportFormatter.FormatBusinessActivity(caseData),
            ["MeterNumber"] = CaseV2ExportFormatter.FormatMeterNumber(caseData.MeterNumber),
            ["MeterCode"] = CaseV2ExportFormatter.FormatMeterCode(caseData),
            ["MeterFaultsSummary"] = CaseV2ExportFormatter.BuildMeterFaultsOneLineSummary(caseData, now.Date),
            ["ReadingErrorSummary"] = CaseV2ExportFormatter.BuildReadingErrorOneLineSummary(caseData),
            ["TamperingSummary"] = CaseV2ExportFormatter.BuildTamperingOneLineSummary(caseData),
            ["TransferSummary"] = CaseV2ExportFormatter.BuildTransferOneLineSummary(caseData)
        };
    }

    private sealed record RunTextSegment(Run Run, Text TextNode, int StartOffset, int Length);

    internal static int ReplacePlaceholdersInContainer(
        OpenXmlCompositeElement container,
        IReadOnlyDictionary<string, string> replacements,
        HashSet<string> unresolved)
    {
        int replaced = 0;
        var paragraphs = container.Descendants<Paragraph>().ToList();

        foreach (var paragraph in paragraphs)
        {
            var segments = new List<RunTextSegment>();
            var fullTextBuilder = new StringBuilder();

            foreach (var run in paragraph.Descendants<Run>())
            {
                foreach (var textNode in run.Elements<Text>())
                {
                    var txt = textNode.Text ?? string.Empty;
                    if (txt.Length == 0)
                    {
                        continue;
                    }

                    segments.Add(new RunTextSegment(run, textNode, fullTextBuilder.Length, txt.Length));
                    fullTextBuilder.Append(txt);
                }
            }

            if (segments.Count == 0)
            {
                continue;
            }

            var fullText = fullTextBuilder.ToString();
            if (!fullText.Contains("{{", StringComparison.Ordinal))
            {
                continue;
            }

            var matches = PlaceholderRegex.Matches(fullText);
            if (matches.Count == 0)
            {
                continue;
            }

            var touchedRuns = new HashSet<Run>();

            // Process matches in reverse order so earlier character offsets remain valid
            for (int m = matches.Count - 1; m >= 0; m--)
            {
                var match = matches[m];
                var key = match.Groups[1].Value;
                if (!replacements.TryGetValue(key, out var rawValue))
                {
                    unresolved.Add(match.Value);
                    continue;
                }

                var value = WordRtlDocumentBuilder.Sanitize(rawValue);
                int matchStart = match.Index;
                int matchEnd = match.Index + match.Length;

                int firstIdx = FindSegmentIndex(segments, matchStart, isEndOffset: false);
                int lastIdx = FindSegmentIndex(segments, matchEnd, isEndOffset: true);
                if (firstIdx < 0 || lastIdx < 0)
                {
                    continue;
                }

                var firstSeg = segments[firstIdx];
                var lastSeg = segments[lastIdx];

                int localStart = matchStart - firstSeg.StartOffset;
                int localEnd = matchEnd - lastSeg.StartOffset;

                if (firstIdx == lastIdx)
                {
                    var current = firstSeg.TextNode.Text ?? string.Empty;
                    var prefix = current[..localStart];
                    var suffix = current[localEnd..];
                    firstSeg.TextNode.Text = prefix + value + suffix;
                    firstSeg.TextNode.Space = SpaceProcessingModeValues.Preserve;
                    AdjustRunDirection(firstSeg.Run, key, value, isStandaloneValue: prefix.Length == 0 && suffix.Length == 0);
                    touchedRuns.Add(firstSeg.Run);
                }
                else
                {
                    var firstText = firstSeg.TextNode.Text ?? string.Empty;
                    var lastText = lastSeg.TextNode.Text ?? string.Empty;
                    var prefix = firstText[..localStart];
                    var suffix = lastText[localEnd..];

                    firstSeg.TextNode.Text = prefix + value;
                    firstSeg.TextNode.Space = SpaceProcessingModeValues.Preserve;
                    AdjustRunDirection(firstSeg.Run, key, value, isStandaloneValue: prefix.Length == 0);
                    touchedRuns.Add(firstSeg.Run);

                    for (int idx = firstIdx + 1; idx < lastIdx; idx++)
                    {
                        segments[idx].TextNode.Text = string.Empty;
                    }

                    lastSeg.TextNode.Text = suffix;
                    lastSeg.TextNode.Space = SpaceProcessingModeValues.Preserve;
                }

                replaced++;
            }

            // Expand any embedded newlines inside touched runs into proper OOXML <w:br/> breaks
            foreach (var run in touchedRuns)
            {
                ExpandNewlinesInRun(run);
            }

            // Clean up completely emptied runs (only when they have no drawings, breaks, tabs, or fields)
            foreach (var seg in segments)
            {
                if (seg.Run.Parent == null)
                {
                    continue;
                }

                var hasNonEmptyText = seg.Run.Elements<Text>().Any(t => !string.IsNullOrEmpty(t.Text));
                var hasOtherContent = seg.Run.ChildElements.Any(c => c is not RunProperties and not Text);
                if (!hasNonEmptyText && !hasOtherContent)
                {
                    seg.Run.Remove();
                }
            }
        }

        return replaced;
    }

    private static int FindSegmentIndex(List<RunTextSegment> segments, int offset, bool isEndOffset)
    {
        for (int i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            int segEnd = seg.StartOffset + seg.Length;
            if (!isEndOffset)
            {
                if (offset >= seg.StartOffset && offset < segEnd)
                {
                    return i;
                }
            }
            else
            {
                if (offset > seg.StartOffset && offset <= segEnd)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static void AdjustRunDirection(Run run, string placeholderKey, string value, bool isStandaloneValue)
    {
        var rPr = run.RunProperties ?? run.PrependChild(new RunProperties());
        var existingRtl = rPr.Elements<RightToLeftText>().FirstOrDefault();

        if (isStandaloneValue && LtrPlaceholderKeys.Contains(placeholderKey) && !ContainsArabic(value))
        {
            if (existingRtl != null)
            {
                existingRtl.Val = false;
            }
            else
            {
                rPr.AppendChild(new RightToLeftText { Val = false });
            }

            return;
        }

        if (ContainsArabic(value))
        {
            if (existingRtl != null)
            {
                existingRtl.Val = null; // <w:rtl/> enabled
            }
            else
            {
                rPr.AppendChild(new RightToLeftText());
            }
        }
    }

    private static void ExpandNewlinesInRun(Run run)
    {
        var textNodes = run.Elements<Text>().ToList();
        foreach (var textNode in textNodes)
        {
            var text = textNode.Text ?? string.Empty;
            if (!text.Contains('\n', StringComparison.Ordinal) && !text.Contains('\r', StringComparison.Ordinal))
            {
                continue;
            }

            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
            textNode.Text = lines[0];
            textNode.Space = SpaceProcessingModeValues.Preserve;

            OpenXmlElement insertAfter = textNode;
            for (int i = 1; i < lines.Length; i++)
            {
                var br = new Break();
                run.InsertAfter(br, insertAfter);
                var nextText = new Text(lines[i]) { Space = SpaceProcessingModeValues.Preserve };
                run.InsertAfter(nextText, br);
                insertAfter = nextText;
            }
        }
    }

    private static bool ContainsArabic(string value)
    {
        foreach (char c in value)
        {
            if ((c >= '\u0600' && c <= '\u06FF') ||
                (c >= '\u0750' && c <= '\u077F') ||
                (c >= '\u08A0' && c <= '\u08FF'))
            {
                return true;
            }
        }

        return false;
    }

    private static void SeedTemplate(
        string filePath,
        string headerTitle,
        string bannerTitle,
        DateTime generatedAt,
        IReadOnlyList<string> paragraphs)
    {
        WordRtlDocumentBuilder.WriteAtomicDocx(filePath, doc =>
        {
            var (_, body) = WordRtlDocumentBuilder.InitializeRtlDocument(
                doc,
                headerTitle: headerTitle,
                generatedAt: generatedAt,
                landscape: false);

            WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBannerParagraph(bannerTitle));

            foreach (var line in paragraphs)
            {
                WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                    line,
                    spaceBefore: "60",
                    spaceAfter: "80"));
            }
        });
    }

    private async Task TryLogTemplateAuditAsync(
        Case caseData,
        string templatePath,
        string outputPath,
        Correspondence? loggedCorrespondence,
        Attachment? addedAttachment,
        int actorId)
    {
        try
        {
            await _caseService.LogSystemAuditAsync(
                actionType: "تصدير بيانات",
                actionDescription: $"تم توليد خطاب Word من القالب «{Path.GetFileNameWithoutExtension(templatePath)}» للشكوى رقم {CaseNumberHelper.GetDisplayNumber(caseData)}",
                newValues: new
                {
                    ExportType = "WordTemplate",
                    TemplateFile = Path.GetFileName(templatePath),
                    OutputFile = Path.GetFileName(outputPath),
                    LoggedCorrespondenceNumber = loggedCorrespondence?.YearlySequenceNumber,
                    AttachedFileName = addedAttachment?.FileName
                },
                caseId: caseData.Id > 0 ? caseData.Id : null,
                actorId: actorId > 0 ? actorId : null);
        }
        catch
        {
            // Non-fatal audit logging guard
        }
    }
}
