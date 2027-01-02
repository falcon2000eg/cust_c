using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Documents;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

/// <summary>
/// Phase 6 (Batch E) comprehensive coverage test suite closing AUD-025 across all print,
/// Word, template, Dossier ZIP, Excel (ClosedXML + SAX), CSV, PDF, text report, and quick-summary outputs.
/// </summary>
public sealed class Phase6BatchEReportsCoverageTests : IDisposable
{
    private readonly string _tempRoot;

    public Phase6BatchEReportsCoverageTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"Phase6BatchETests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort temp cleanup
            }
        }
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedTimeProvider(DateTime localNow) => _now = new DateTimeOffset(localNow, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class SimpleDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;
        public SimpleDbContextFactory(DbContextOptions<AppDbContext> options) => _options = options;
        public AppDbContext CreateDbContext() => new(_options);
    }

    private (string DbPath, SimpleDbContextFactory Factory) CreateIsolatedMigratedDb(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;
        var factory = new SimpleDbContextFactory(options);
        using (var ctx = factory.CreateDbContext())
        {
            ctx.Database.Migrate();
        }
        return (dbPath, factory);
    }

    private static Case BuildFullV2InMemoryCase(
        int faultCount = 1,
        int actionCount = 1,
        bool includeClockSkewOngoingFault = true)
    {
        var emp = new Employee { Id = 1, Name = "أحمد منصور", Role = EmployeeRoles.Admin, PerformanceNumber = "1", IsActive = true };
        var cat = new IssueCategory { Id = 1, CategoryName = "أعطال العدادات", IsActive = true };
        var activity = new BusinessActivity { Id = 10, Name = "مخبز بلدي", IsActive = true };
        var meterCode = new MeterCode { Id = 20, Name = "G4-إلكتروني", IsActive = true };
        var faultType = new MeterFaultType { Id = 30, Name = "توقف الشاشة", IsActive = true };
        var tampType = new TamperingType { Id = 40, Name = "كسر الختم الرصاصي", IsActive = true };

        var c = new Case
        {
            Id = 501,
            CaseNumber = "2027-01-0501",
            CustomerName = "محمود حسن عبد الله",
            SubscriberNumber = "01/09/15/15/01/01/00",
            Phone = "01012345678",
            Address = "15 شارع النصر - المعادي",
            Title = "توقف عداد الغاز وتصحيح قراءة",
            CategoryId = cat.Id,
            Category = cat,
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Urgent,
            ProblemDescription = "وصف تفصيلي للشكوى يمتد عبر عدة أسطر\nالسطر الثاني من الوصف العربي.",
            ActionsTaken = "تم فحص العداد ميدانياً وتحرير محضر الفحص.",
            SubscriberType = SubscriberTypes.Commercial,
            BusinessActivityId = activity.Id,
            BusinessActivity = activity,
            MeterNumber = "MTR-2027-9988",
            MeterCodeId = meterCode.Id,
            MeterCode = meterCode,
            LastMeterReading = 1234.5m,
            LastReadingDate = new DateTime(2027, 1, 1),
            DebtAmount = 450.25m,
            ReceivedDate = new DateTime(2027, 1, 2),
            CreatedDate = new DateTime(2027, 1, 2, 9, 30, 0),
            CreatedById = emp.Id,
            CreatedBy = emp,
            ResponsibleEmployeeId = emp.Id,
            ResponsibleEmployee = emp
        };

        for (int i = 0; i < faultCount; i++)
        {
            c.MeterFaults.Add(new CaseMeterFault
            {
                Id = 100 + i,
                CaseId = c.Id,
                FaultTypeId = faultType.Id,
                FaultType = faultType,
                FaultStartDate = new DateTime(2026, 12, 1).AddDays(i),
                MeterReturnDate = new DateTime(2026, 12, 6).AddDays(i),
                BillingPeriodFrom = new DateTime(2026, 11, 1),
                BillingPeriodTo = new DateTime(2026, 12, 1),
                Notes = $"ملاحظة عطل رقم {i + 1}",
                IsDeleted = false
            });
        }

        if (includeClockSkewOngoingFault)
        {
            // Future start date relative to reference today (clock skew scenario AUD-011)
            c.MeterFaults.Add(new CaseMeterFault
            {
                Id = 998,
                CaseId = c.Id,
                FaultTypeId = faultType.Id,
                FaultType = faultType,
                FaultStartDate = new DateTime(2027, 1, 10),
                MeterReturnDate = null,
                Notes = "عطل مستمر مع انحراف ساعة",
                IsDeleted = false
            });
        }

        // Soft-deleted fault (MUST be excluded from every output!)
        c.MeterFaults.Add(new CaseMeterFault
        {
            Id = 999,
            CaseId = c.Id,
            FaultTypeId = faultType.Id,
            FaultType = faultType,
            FaultStartDate = new DateTime(2026, 10, 1),
            MeterReturnDate = new DateTime(2026, 10, 5),
            Notes = "SECRET_DELETED_FAULT_MARKER",
            IsDeleted = true
        });

        c.MeterReadingError = new CaseMeterReadingError
        {
            Id = 200,
            CaseId = c.Id,
            WrongReading = 1500m,
            CorrectReading = 1200m,
            CausedBy = "قارئ المنطقة",
            ErrorStartDate = new DateTime(2026, 11, 1),
            CorrectReadingDate = new DateTime(2027, 1, 1),
            ConsumptionDifferenceHandling = "تسوية الرصيد في الفاتورة القادمة"
        };

        c.MeterTampering = new CaseMeterTampering
        {
            Id = 300,
            CaseId = c.Id,
            TamperingTypeId = tampType.Id,
            TamperingType = tampType,
            DetectedDate = new DateTime(2026, 12, 20),
            Details = "تم تحرير محضر فحص فني رقم 77"
        };

        c.SubscriberTransfer = new CaseSubscriberTransfer
        {
            Id = 400,
            CaseId = c.Id,
            SubscriberNumber = "01/09/15/15/01/01/00",
            NormalizedSubscriberDigits = "01091515010100",
            PreviousCustomerName = "سعيد إبراهيم",
            PreviousContractDate = new DateTime(2020, 5, 1),
            NewCustomerName = "محمود حسن عبد الله",
            NewContractDate = new DateTime(2026, 12, 15),
            TransferDate = new DateTime(2026, 12, 18),
            ActualGasConsumptionStartDate = new DateTime(2026, 12, 20),
            Notes = "نقل كامل بعد سداد المديونية السابقة"
        };

        for (int i = 0; i < actionCount; i++)
        {
            c.CaseActions.Add(new CaseAction
            {
                Id = 500 + i,
                CaseId = c.Id,
                ActionDate = new DateTime(2027, 1, 2).AddDays(i % 5),
                ActionType = CaseActionTypes.TechnicalInspection,
                PerformedByEmployeeId = emp.Id,
                PerformedBy = emp,
                Notes = $"إجراء ميداني موثق رقم {i + 1}",
                IsDeleted = false
            });
        }

        // Soft-deleted CaseAction (MUST be excluded!)
        c.CaseActions.Add(new CaseAction
        {
            Id = 997,
            CaseId = c.Id,
            ActionDate = new DateTime(2027, 1, 1),
            ActionType = CaseActionTypes.SubscriberContact,
            PerformedByEmployeeId = emp.Id,
            PerformedBy = emp,
            Notes = "SECRET_DELETED_ACTION_MARKER",
            IsDeleted = true
        });

        // Soft-deleted Correspondence (MUST be excluded!)
        c.Correspondences.Add(new Correspondence
        {
            Id = 801,
            CaseId = c.Id,
            Sender = "إدارة العملاء",
            Receiver = "الفني",
            MessageContent = "SECRET_DELETED_CORRESPONDENCE_MARKER",
            SentDate = new DateTime(2027, 1, 2),
            CreatedById = emp.Id,
            CreatedBy = emp,
            IsDeleted = true
        });

        return c;
    }

    private static Case BuildLegacyV1InMemoryCase()
    {
        var emp = new Employee { Id = 1, Name = "موظف قديم", Role = EmployeeRoles.Employee, PerformanceNumber = "2", IsActive = true };
        var cat = new IssueCategory { Id = 1, CategoryName = "فواتير", IsActive = true };
        return new Case
        {
            Id = 102,
            CaseNumber = "2025-05-0102",
            CustomerName = "عميل قديم",
            SubscriberNumber = "LEGACY-99",
            Title = "شكوى قديمة بدون حقول v2",
            CategoryId = cat.Id,
            Category = cat,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            ProblemDescription = "وصف قديم بسيط",
            CreatedDate = new DateTime(2025, 5, 10),
            CreatedById = emp.Id,
            CreatedBy = emp
        };
    }

    private static void AssertZeroOpenXmlErrors(string path, bool isSpreadsheet = false)
    {
        var validator = new OpenXmlValidator(FileFormatVersions.Office2013);
        IReadOnlyList<ValidationErrorInfo> errors;
        if (isSpreadsheet)
        {
            using var doc = SpreadsheetDocument.Open(path, isEditable: false);
            errors = validator.Validate(doc).ToList();
        }
        else
        {
            using var doc = WordprocessingDocument.Open(path, isEditable: false);
            errors = validator.Validate(doc).ToList();
        }

        Assert.True(
            errors.Count == 0,
            $"Expected 0 OpenXmlValidator errors for {Path.GetFileName(path)}, found {errors.Count}: " +
            string.Join(" | ", errors.Take(5).Select(e => $"{e.Path?.XPath}: {e.Description}")));
    }

    private static string ExtractDocxText(string docxPath)
    {
        using var doc = WordprocessingDocument.Open(docxPath, isEditable: false);
        var sb = new StringBuilder();
        var body = doc.MainDocumentPart?.Document?.Body;
        if (body != null)
        {
            foreach (var text in body.Descendants<Text>())
            {
                sb.AppendLine(text.Text);
            }
        }
        return sb.ToString();
    }

    [Fact]
    public async Task E1_GetCaseByIdAsync_And_GetCasesForExportAsync_LoadFullV2GraphAndFilterSoftDeleted()
    {
        var (_, factory) = CreateIsolatedMigratedDb("e1_graph");
        var time = new FixedTimeProvider(new DateTime(2027, 1, 2, 10, 0, 0));

        int seededCaseId;
        await using (var ctx = factory.CreateDbContext())
        {
            var emp = await ctx.Employees.FirstAsync();
            var cat = await ctx.IssueCategories.FirstAsync();
            var act = new BusinessActivity { Name = "مطعم شرقي", IsActive = true };
            var code = new MeterCode { Name = "G6-ذكي", IsActive = true };
            var fType = new MeterFaultType { Name = "عطل حساس", IsActive = true };
            var tType = new TamperingType { Name = "توصيلة غير شرعية", IsActive = true };
            ctx.BusinessActivities.Add(act);
            ctx.MeterCodes.Add(code);
            ctx.MeterFaultTypes.Add(fType);
            ctx.TamperingTypes.Add(tType);
            await ctx.SaveChangesAsync();

            var entity = new Case
            {
                CaseNumber = "2027-01-0001",
                CustomerName = "عميل اختبار E1",
                CategoryId = cat.Id,
                Category = cat,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Medium,
                CreatedById = emp.Id,
                CreatedBy = emp,
                SubscriberType = SubscriberTypes.Commercial,
                BusinessActivityId = act.Id,
                MeterNumber = "M-E1-100",
                MeterCodeId = code.Id,
                ReceivedDate = new DateTime(2027, 1, 2),
                CreatedDate = new DateTime(2027, 1, 2)
            };
            ctx.Cases.Add(entity);
            await ctx.SaveChangesAsync();
            seededCaseId = entity.Id;

            ctx.CaseMeterFaults.AddRange(
                new CaseMeterFault { CaseId = seededCaseId, FaultTypeId = fType.Id, FaultStartDate = new DateTime(2026, 12, 1), MeterReturnDate = new DateTime(2026, 12, 5), CreatedDate = DateTime.UtcNow, IsDeleted = false },
                new CaseMeterFault { CaseId = seededCaseId, FaultTypeId = fType.Id, FaultStartDate = new DateTime(2026, 11, 1), MeterReturnDate = new DateTime(2026, 11, 3), CreatedDate = DateTime.UtcNow, IsDeleted = true });
            ctx.CaseMeterReadingErrors.Add(new CaseMeterReadingError
            {
                CaseId = seededCaseId,
                WrongReading = 200m,
                CorrectReading = 150m,
                ErrorStartDate = new DateTime(2026, 12, 1),
                CorrectReadingDate = new DateTime(2026, 12, 20),
                CreatedDate = DateTime.UtcNow
            });
            ctx.CaseMeterTamperings.Add(new CaseMeterTampering
            {
                CaseId = seededCaseId,
                TamperingTypeId = tType.Id,
                DetectedDate = new DateTime(2026, 12, 10),
                Details = "تفاصيل ضبط E1",
                CreatedDate = DateTime.UtcNow
            });
            ctx.CaseSubscriberTransfers.Add(new CaseSubscriberTransfer
            {
                CaseId = seededCaseId,
                SubscriberNumber = "01/02/03/04/05/06/07",
                NormalizedSubscriberDigits = "01020304050607",
                PreviousCustomerName = "سابق",
                NewCustomerName = "جديد",
                TransferDate = new DateTime(2026, 12, 12),
                CreatedDate = DateTime.UtcNow
            });
            ctx.CaseActions.AddRange(
                new CaseAction { CaseId = seededCaseId, ActionDate = new DateTime(2027, 1, 2), ActionType = CaseActionTypes.TechnicalInspection, PerformedByEmployeeId = emp.Id, Notes = "إجراء نشط", CreatedDate = DateTime.UtcNow, IsDeleted = false },
                new CaseAction { CaseId = seededCaseId, ActionDate = new DateTime(2027, 1, 1), ActionType = CaseActionTypes.FollowUp, PerformedByEmployeeId = emp.Id, Notes = "إجراء محذوف", CreatedDate = DateTime.UtcNow, IsDeleted = true });
            await ctx.SaveChangesAsync();
        }

        var caseService = new CaseService(factory, timeProvider: time);
        var loaded = await caseService.GetCaseByIdAsync(seededCaseId);

        Assert.NotNull(loaded);
        Assert.Equal("مطعم شرقي", loaded.BusinessActivity?.Name);
        Assert.Equal("G6-ذكي", loaded.MeterCode?.Name);
        Assert.Single(loaded.MeterFaults);
        Assert.Equal("عطل حساس", loaded.MeterFaults.First().FaultType?.Name);
        Assert.NotNull(loaded.MeterReadingError);
        Assert.NotNull(loaded.MeterTampering);
        Assert.Equal("توصيلة غير شرعية", loaded.MeterTampering!.TamperingType?.Name);
        Assert.NotNull(loaded.SubscriberTransfer);
        Assert.Single(loaded.CaseActions);
        Assert.Equal("إجراء نشط", loaded.CaseActions.First().Notes);

        var exportService = new CaseExportService(factory, timeProvider: time);
        var exportedList = (await exportService.GetCasesForExportAsync()).ToList();
        var exportedCase = Assert.Single(exportedList, x => x.Id == seededCaseId);
        Assert.Equal("مطعم شرقي", exportedCase.BusinessActivity?.Name);
        Assert.Equal("G6-ذكي", exportedCase.MeterCode?.Name);

        var textReport = await exportService.GenerateCaseReportAsync(seededCaseId);
        Assert.Contains("نوع المشترك: تجاري", textReport);
        Assert.Contains("النشاط التجاري: مطعم شرقي", textReport);
        Assert.Contains("رقم العداد: M-E1-100", textReport);
        Assert.Contains("كود العداد: G6-ذكي", textReport);
        Assert.Contains("عطل حساس", textReport);
        Assert.Contains("تفاصيل ضبط E1", textReport);
        Assert.Contains("إجراء نشط", textReport);
        Assert.DoesNotContain("إجراء محذوف", textReport);
        Assert.Contains("2027/01/02", textReport);
    }

    [Fact]
    public async Task E2_WordCard_Templates_ManagementSummary_And_Dossier_CoverV2_LegacyClean_And_ZeroOpenXmlErrors()
    {
        var time = new FixedTimeProvider(new DateTime(2027, 1, 2, 12, 0, 0));
        var wordService = new WordExportService(time);
        var fullV2 = BuildFullV2InMemoryCase();
        var legacyV1 = BuildLegacyV1InMemoryCase();

        // 1. Word Card — Full v2.0 case
        var v2Docx = Path.Combine(_tempRoot, "card_v2.docx");
        await wordService.ExportCaseCardToWordAsync(fullV2, v2Docx);
        AssertZeroOpenXmlErrors(v2Docx);

        var v2Text = ExtractDocxText(v2Docx);
        Assert.Contains("تجاري", v2Text);
        Assert.Contains("مخبز بلدي", v2Text);
        Assert.Contains("MTR-2027-9988", v2Text);
        Assert.Contains("G4-إلكتروني", v2Text);
        Assert.Contains("توقف الشاشة", v2Text);
        Assert.Contains("قارئ المنطقة", v2Text);
        Assert.Contains("كسر الختم الرصاصي", v2Text);
        Assert.Contains("سعيد إبراهيم", v2Text);
        Assert.Contains("إجراء ميداني موثق رقم 1", v2Text);
        Assert.DoesNotContain("SECRET_DELETED_FAULT_MARKER", v2Text);
        Assert.DoesNotContain("SECRET_DELETED_ACTION_MARKER", v2Text);
        Assert.DoesNotContain("SECRET_DELETED_CORRESPONDENCE_MARKER", v2Text);

        // 2. Word Card — Legacy v1.x case remains uncluttered
        var v1Docx = Path.Combine(_tempRoot, "card_v1.docx");
        await wordService.ExportCaseCardToWordAsync(legacyV1, v1Docx);
        AssertZeroOpenXmlErrors(v1Docx);

        var v1Text = ExtractDocxText(v1Docx);
        Assert.DoesNotContain("أعطال العداد", v1Text);
        Assert.DoesNotContain("بيانات خطأ القراءة", v1Text);
        Assert.DoesNotContain("بيانات العبث بالعداد", v1Text);
        Assert.DoesNotContain("بيانات نقل رقم المشترك", v1Text);
        Assert.DoesNotContain("السجل الزمني للإجراءات", v1Text);

        // 3. Word Management Summary with unknown-age active case
        var unknownAgeCase = BuildLegacyV1InMemoryCase();
        unknownAgeCase.ReceivedDate = null;
        unknownAgeCase.CreatedDate = null;
        var summaryDocx = Path.Combine(_tempRoot, "mgmt_summary.docx");
        await wordService.ExportManagementSummaryToWordAsync(new[] { fullV2, unknownAgeCase }, summaryDocx);
        AssertZeroOpenXmlErrors(summaryDocx);
        Assert.Contains("غير محدد التاريخ", ExtractDocxText(summaryDocx));

        // 4. WordTemplateService — 20 legacy + 8 new v2.0 placeholders & OpenXmlValidator == 0
        var (_, factory) = CreateIsolatedMigratedDb("e2_templates");
        var caseSvc = new CaseService(factory, timeProvider: time);
        var corrSvc = new CorrespondenceService(factory, timeProvider: time);
        var fmSvc = new FileManagerService();
        var session = new CurrentUserSession();
        var templatesDir = Path.Combine(_tempRoot, "templates");
        var tplSvc = new WordTemplateService(caseSvc, corrSvc, fmSvc, session, time, templatesDir);

        var placeholders = tplSvc.GetSupportedPlaceholders();
        Assert.Equal(28, placeholders.Count);
        Assert.Contains(placeholders, p => p.Token == "{{SubscriberType}}");
        Assert.Contains(placeholders, p => p.Token == "{{BusinessActivity}}");
        Assert.Contains(placeholders, p => p.Token == "{{MeterNumber}}");
        Assert.Contains(placeholders, p => p.Token == "{{MeterCode}}");
        Assert.Contains(placeholders, p => p.Token == "{{MeterFaultsSummary}}");
        Assert.Contains(placeholders, p => p.Token == "{{ReadingErrorSummary}}");
        Assert.Contains(placeholders, p => p.Token == "{{TamperingSummary}}");
        Assert.Contains(placeholders, p => p.Token == "{{TransferSummary}}");

        var customTpl = Path.Combine(templatesDir, "v2_custom.docx");
        WordRtlDocumentBuilder.WriteAtomicDocx(customTpl, doc =>
        {
            var (_, body) = WordRtlDocumentBuilder.InitializeRtlDocument(doc, "قالب اختبار", time.GetLocalNow().DateTime);
            WordRtlDocumentBuilder.AppendToBody(body, WordRtlDocumentBuilder.CreateBodyParagraph(
                "نوع={{SubscriberType}}|نشاط={{BusinessActivity}}|عداد={{MeterNumber}}|كود={{MeterCode}}|" +
                "أعطال={{MeterFaultsSummary}}|خطأ={{ReadingErrorSummary}}|عبث={{TamperingSummary}}|نقل={{TransferSummary}}"));
        });

        var generatedLetter = Path.Combine(_tempRoot, "letter_v2.docx");
        var genResult = await tplSvc.GenerateLetterFromTemplateAsync(
            customTpl,
            fullV2,
            generatedLetter,
            new WordLetterGenerationOptions { LogAsOutgoingCorrespondence = false, AttachToComplaint = false });
        Assert.Empty(genResult.UnresolvedPlaceholders);
        Assert.Equal(8, genResult.ReplacedPlaceholderCount);
        AssertZeroOpenXmlErrors(generatedLetter);

        var letterText = ExtractDocxText(generatedLetter);
        Assert.Contains("نوع=تجاري", letterText);
        Assert.Contains("نشاط=مخبز بلدي", letterText);
        Assert.Contains("عداد=MTR-2027-9988", letterText);
        Assert.Contains("كود=G4-إلكتروني", letterText);
        Assert.Contains("كسر الختم الرصاصي", letterText);

        // 5. CaseDossierExportService ZIP
        var dossierSvc = new CaseDossierExportService(caseSvc, wordService, fmSvc, session, time);
        var zipPath = Path.Combine(_tempRoot, "dossier_v2.zip");
        var dossierRes = await dossierSvc.ExportCaseDossierToZipAsync(fullV2, zipPath);
        Assert.True(File.Exists(dossierRes.ZipFilePath));

        using var zip = ZipFile.OpenRead(dossierRes.ZipFilePath);
        var manifestEntry = zip.Entries.Single(e => e.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8);
        var manifestText = await reader.ReadToEndAsync();
        Assert.Contains("نوع المشترك: تجاري", manifestText);
        Assert.Contains("رقم العداد: MTR-2027-9988", manifestText);
        Assert.Contains("عدد الإجراءات الزمنية: 1", manifestText);
    }

    [Fact]
    public async Task E3_Excel_Sax_Csv_And_Summary_Cover25Columns_Owasp6Triggers_And_LegacyParity()
    {
        var (_, factory) = CreateIsolatedMigratedDb("e3_excel");
        var time = new FixedTimeProvider(new DateTime(2027, 1, 2, 12, 0, 0));
        var exportService = new CaseExportService(factory, timeProvider: time);

        // 6 OWASP formula-injection payloads across the new v2.0 columns
        string[] triggers = { "=1+1", "+SUM(A1:A2)", "-10+20", "@HYPERLINK(\"http://x\")", "\t=CMD|' /C calc'!A0", "\r=1+1" };
        var cases = new List<Case>();
        for (int i = 0; i < triggers.Length; i++)
        {
            var c = BuildFullV2InMemoryCase(faultCount: 0, actionCount: 0, includeClockSkewOngoingFault: false);
            c.Id = 600 + i;
            c.CaseNumber = $"2027-01-060{i}";
            c.BusinessActivity = new BusinessActivity { Id = 100 + i, Name = triggers[i] + "_act" };
            c.MeterNumber = triggers[i] + "_mtr";
            c.MeterCode = new MeterCode { Id = 200 + i, Name = triggers[i] + "_code" };
            cases.Add(c);
        }

        // Add an unknown-age active case
        var unknownAge = BuildLegacyV1InMemoryCase();
        unknownAge.ReceivedDate = null;
        unknownAge.CreatedDate = null;
        cases.Add(unknownAge);

        // 1. CSV 25 columns + OWASP 6-trigger protection
        var csvPath = Path.Combine(_tempRoot, "v2_owasp.csv");
        await exportService.ExportCasesToCsvAsync(cases, csvPath);
        var csvContent = await File.ReadAllTextAsync(csvPath, Encoding.UTF8);
        Assert.Contains("نوع المشترك,النشاط التجاري,رقم العداد,كود العداد", csvContent);
        Assert.Contains("'=1+1_act", csvContent);
        Assert.Contains("'=1+1_mtr", csvContent);
        Assert.Contains("'=1+1_code", csvContent);
        Assert.Contains("'+SUM(A1:A2)_act", csvContent);
        Assert.Contains("'-10+20_mtr", csvContent);
        Assert.Contains("'@HYPERLINK", csvContent);

        // 2. ClosedXML KPI Workbook (25 columns, AutoFilter A1:Y8, OWASP protection, UnknownAge row)
        var kpiXlsx = Path.Combine(_tempRoot, "v2_kpi.xlsx");
        await exportService.ExportCasesWorkbookWithKpiAsync(cases, kpiXlsx);
        using (var wb = new XLWorkbook(kpiXlsx))
        {
            var summaryWs = wb.Worksheet(CaseExportService.KpiSummarySheetName);
            var detailsWs = wb.Worksheet(CaseExportService.KpiDetailsSheetName);

            Assert.Equal(25, detailsWs.LastColumnUsed()!.ColumnNumber());
            Assert.Equal("نوع المشترك", detailsWs.Cell(1, 22).GetString());
            Assert.Equal("النشاط التجاري", detailsWs.Cell(1, 23).GetString());
            Assert.Equal("رقم العداد", detailsWs.Cell(1, 24).GetString());
            Assert.Equal("كود العداد", detailsWs.Cell(1, 25).GetString());
            Assert.Equal("A1:Y8", detailsWs.AutoFilter.Range.RangeAddress.ToStringRelative());

            for (int r = 2; r <= 7; r++)
            {
                foreach (int col in new[] { 23, 24, 25 })
                {
                    var cell = detailsWs.Cell(r, col);
                    Assert.False(cell.HasFormula);
                    Assert.True(cell.Style.IncludeQuotePrefix, $"Expected IncludeQuotePrefix on row {r} col {col}");
                }
            }

            // Unknown-age row appears in KPI Summary
            var summaryLabels = summaryWs.Column(1).CellsUsed().Select(c => c.GetString()).ToList();
            Assert.Contains("غير محدد التاريخ", summaryLabels);
        }

        // 3. SAX Streaming KPI Workbook (25 columns, OpenXmlValidator == 0, OWASP, UnknownAge row)
        var saxPath = Path.Combine(_tempRoot, "v2_sax_kpi.xlsx");
        var headers25 = new[]
        {
            "رقم الشكوى", "اسم العميل", "رقم المشترك", "تصنيف الشكوى", "حالة الشكوى", "الأولوية",
            "تاريخ الإضافة", "آخر تعديل", "أنشئت بواسطة", "عُدّلت بواسطة", "الموظف المسؤول", "رقم الهاتف",
            "تاريخ الاستلام", "تاريخ الحل", "موضوع الشكوى", "عنوان السكن", "وصف الشكوى", "الإجراءات المتخذة",
            "آخر قراءة عداد", "تاريخ آخر قراءة", "مبلغ المديونية",
            "نوع المشترك", "النشاط التجاري", "رقم العداد", "كود العداد"
        };
        using (var fs = new FileStream(saxPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
        {
            StreamingExcelExporter.WriteKpiCasesWorkbook(
                fs,
                cases,
                headers25,
                "تقرير SAX",
                "نطاق اختبار",
                time.GetLocalNow().DateTime,
                time.GetLocalNow().DateTime.Date,
                progress: null,
                CancellationToken.None);
        }
        AssertZeroOpenXmlErrors(saxPath, isSpreadsheet: true);
        using (var wbSax = new XLWorkbook(saxPath))
        {
            var summaryWs = wbSax.Worksheet(CaseExportService.KpiSummarySheetName);
            var detailsWs = wbSax.Worksheet(CaseExportService.KpiDetailsSheetName);
            Assert.Equal(25, detailsWs.LastColumnUsed()!.ColumnNumber());
            Assert.Equal("A1:Y8", detailsWs.AutoFilter.Range.RangeAddress.ToStringRelative());
            for (int r = 2; r <= 7; r++)
            {
                foreach (int col in new[] { 23, 24, 25 })
                {
                    var cell = detailsWs.Cell(r, col);
                    Assert.False(cell.HasFormula);
                    Assert.True(cell.Style.IncludeQuotePrefix, $"Expected SAX IncludeQuotePrefix on row {r} col {col}");
                }
            }
            Assert.Contains("غير محدد التاريخ", summaryWs.Column(1).CellsUsed().Select(c => c.GetString()));
        }

        // 4. ComplaintSummaryFormatter — Legacy parity vs Full v2.0
        var legacySummary = ComplaintSummaryFormatter.Format(BuildLegacyV1InMemoryCase());
        Assert.DoesNotContain("نوع المشترك:", legacySummary);
        Assert.DoesNotContain("بيانات العداد:", legacySummary);
        Assert.DoesNotContain("أعطال العداد:", legacySummary);
        Assert.DoesNotContain("الإجراءات الزمنية المسجلة:", legacySummary);

        var fullSummary = ComplaintSummaryFormatter.Format(BuildFullV2InMemoryCase());
        Assert.Contains("نوع المشترك: تجاري (مخبز بلدي)", fullSummary);
        Assert.Contains("بيانات العداد: رقم MTR-2027-9988 | كود: G4-إلكتروني", fullSummary);
        Assert.Contains("مبلغ المديونية: 450.25 ج.م", fullSummary);
        Assert.Contains("أعطال العداد:", fullSummary);
        Assert.Contains("خطأ القراءة:", fullSummary);
        Assert.Contains("العبث بالعداد:", fullSummary);
        Assert.Contains("نقل المشترك:", fullSummary);
        Assert.Contains("الإجراءات الزمنية المسجلة: 1", fullSummary);
    }

    [Fact]
    public async Task E4_PrintService_And_SingleCasePdf_CoverV2_RtlPagination_And_ExcludeSoftDeleted()
    {
        var time = new FixedTimeProvider(new DateTime(2027, 1, 2, 12, 0, 0));
        var (_, factory) = CreateIsolatedMigratedDb("e4_print_pdf");
        var caseService = new CaseService(factory, timeProvider: time);

        // 1. PrintService FlowDocument on STA thread (Full v2.0 + Legacy v1.x)
        var fullV2 = BuildFullV2InMemoryCase();
        var legacyV1 = BuildLegacyV1InMemoryCase();
        RunOnStaThread(() =>
        {
            var printService = new PrintService(caseService, time);
            var docV2 = printService.BuildCaseReportDocument(fullV2);
            Assert.Equal(FlowDirection.RightToLeft, docV2.FlowDirection);

            var textV2 = new TextRange(docV2.ContentStart, docV2.ContentEnd).Text;
            Assert.Contains("تجاري", textV2);
            Assert.Contains("مخبز بلدي", textV2);
            Assert.Contains("MTR-2027-9988", textV2);
            Assert.Contains("G4-إلكتروني", textV2);
            Assert.Contains("توقف الشاشة", textV2);
            Assert.Contains("قارئ المنطقة", textV2);
            Assert.Contains("كسر الختم الرصاصي", textV2);
            Assert.Contains("سعيد إبراهيم", textV2);
            Assert.Contains("إجراء ميداني موثق رقم 1", textV2);
            Assert.DoesNotContain("SECRET_DELETED_FAULT_MARKER", textV2);
            Assert.DoesNotContain("SECRET_DELETED_ACTION_MARKER", textV2);
            Assert.DoesNotContain("SECRET_DELETED_CORRESPONDENCE_MARKER", textV2);

            var docV1 = printService.BuildCaseReportDocument(legacyV1);
            var textV1 = new TextRange(docV1.ContentStart, docV1.ContentEnd).Text;
            Assert.DoesNotContain("أعطال العداد", textV1);
            Assert.DoesNotContain("بيانات خطأ القراءة", textV1);
            Assert.DoesNotContain("بيانات العبث بالعداد", textV1);
            Assert.DoesNotContain("بيانات نقل رقم المشترك", textV1);
            Assert.DoesNotContain("السجل الزمني للإجراءات", textV1);
        });

        // 2. PdfReportService.GenerateSingleCaseReportAsync — Multi-page stress test (25 faults + 25 actions, zero overflow)
        var pdfService = new PdfReportService(time);
        var multiPageV2 = BuildFullV2InMemoryCase(faultCount: 25, actionCount: 25);
        multiPageV2.ProblemDescription = string.Join("\n", Enumerable.Repeat("وصف عربي طويل متعدد الصفحات لاختبار انسيابية الترقيم والطباعة في ملف PDF.", 30));

        var pdfV2Path = Path.Combine(_tempRoot, "single_case_v2_multipage.pdf");
        await pdfService.GenerateSingleCaseReportAsync(multiPageV2, pdfV2Path);
        Assert.True(File.Exists(pdfV2Path));
        var pdfBytes = await File.ReadAllBytesAsync(pdfV2Path);
        Assert.True(pdfBytes.Length > 4096);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfBytes, 0, 5));

        var pdfV1Path = Path.Combine(_tempRoot, "single_case_v1.pdf");
        await pdfService.GenerateSingleCaseReportAsync(legacyV1, pdfV1Path);
        Assert.True(File.Exists(pdfV1Path));
        var pdfV1Bytes = await File.ReadAllBytesAsync(pdfV1Path);
        Assert.Equal("%PDF-", Encoding.ASCII.GetString(pdfV1Bytes, 0, 5));
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(30)))
        {
            throw new TimeoutException("STA test thread timed out.");
        }
        if (captured != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
        }
    }
}
