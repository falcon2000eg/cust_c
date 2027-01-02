using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using CsvHelper;
using CsvHelper.Configuration;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class CaseExportTests : IDisposable
{
    private static readonly string[] ExpectedHeaders =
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

    private readonly string _tempRoot;

    public CaseExportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CaseExportTests_{Guid.NewGuid():N}");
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
                // Best-effort cleanup of temp test folder
            }
        }
    }

    private (AppDbContext Context, CaseService Service, SqliteConnection Connection) CreateSqliteService()
    {
        var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();

        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connection)
            .Options;

        var context = new AppDbContext(options);
        context.Database.EnsureCreated();
        return (context, new CaseService(context), connection);
    }

    private static Case CreateSampleCase(
        string customerName = "أحمد محمد",
        string? subscriberNumber = "01091515010100",
        string categoryName = "مشكلة فواتير",
        string status = CaseStatuses.Solved,
        string priority = CasePriorities.Default,
        DateTime? createdDate = null,
        DateTime? modifiedDate = null,
        string createdByName = "كريم علي",
        string? modifiedByName = "منى حسن",
        string? responsibleEmployeeName = null,
        string? phone = "01001234567",
        DateTime? receivedDate = null,
        DateTime? solvedDate = null,
        string? title = null,
        string? caseNumber = "2025-03-0001",
        string? address = null,
        string? problemDescription = null,
        string? actionsTaken = null,
        decimal? lastMeterReading = null,
        DateTime? lastReadingDate = null,
        decimal? debtAmount = null)
    {
        var category = new IssueCategory { Id = 1, CategoryName = categoryName };
        var creator = new Employee { Id = 1, Name = createdByName, PerformanceNumber = "EMP-001", IsActive = true };
        var modifier = modifiedByName != null
            ? new Employee { Id = 2, Name = modifiedByName, PerformanceNumber = "EMP-002", IsActive = true }
            : null;
        var responsible = responsibleEmployeeName != null
            ? new Employee { Id = 3, Name = responsibleEmployeeName, PerformanceNumber = "EMP-003", IsActive = true }
            : null;

        return new Case
        {
            Id = 1,
            CaseNumber = caseNumber,
            CustomerName = customerName,
            Title = title,
            SubscriberNumber = subscriberNumber,
            CategoryId = category.Id,
            Category = category,
            Status = status,
            Priority = priority,
            CreatedDate = createdDate,
            ModifiedDate = modifiedDate,
            CreatedById = creator.Id,
            CreatedBy = creator,
            ModifiedById = modifier?.Id,
            ModifiedBy = modifier,
            ResponsibleEmployeeId = responsible?.Id,
            ResponsibleEmployee = responsible,
            Phone = phone,
            Address = address,
            ProblemDescription = problemDescription,
            ActionsTaken = actionsTaken,
            LastMeterReading = lastMeterReading,
            LastReadingDate = lastReadingDate,
            DebtAmount = debtAmount,
            ReceivedDate = receivedDate,
            SolvedDate = solvedDate
        };
    }

    private static List<string[]> ReadCsvRows(string filePath)
    {
        var rows = new List<string[]>();
        using var reader = new StreamReader(filePath, Encoding.UTF8);
        var config = new CsvConfiguration(CultureInfo.InvariantCulture)
        {
            HasHeaderRecord = false
        };
        using var csv = new CsvReader(reader, config);
        while (csv.Read())
        {
            var record = new string[csv.Parser.Count];
            for (int i = 0; i < csv.Parser.Count; i++)
            {
                record[i] = csv.GetField(i) ?? string.Empty;
            }
            rows.Add(record);
        }

        return rows;
    }

    [Fact]
    public async Task ExportCasesToCsvAsync_WritesAll13ColumnsInExpectedOrderWithUtf8Bom()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var caseItem = CreateSampleCase(
            customerName: "سارة محمود",
            subscriberNumber: "01091515010100",
            categoryName: "انقطاع خدمة",
            status: CaseStatuses.Solved,
            priority: CasePriorities.Urgent,
            createdDate: new DateTime(2025, 3, 15, 10, 30, 0),
            modifiedDate: new DateTime(2025, 3, 16, 14, 45, 0),
            createdByName: "أحمد سمير",
            modifiedByName: "ندى عادل",
            responsibleEmployeeName: "سلمى طارق",
            phone: "01098765432",
            receivedDate: new DateTime(2025, 3, 14),
            solvedDate: new DateTime(2025, 3, 16, 15, 0, 0),
            title: "شكوى انقطاع غاز متكرر",
            address: "شارع التحرير - الدقي",
            problemDescription: "انقطاع الغاز منذ يومين",
            actionsTaken: "تم إرسال فني الصيانة",
            lastMeterReading: 1450.5m,
            lastReadingDate: new DateTime(2025, 3, 10),
            debtAmount: 320.75m);

        var filePath = Path.Combine(_tempRoot, "cases.csv");
        await service.ExportCasesToCsvAsync(new[] { caseItem }, filePath);

        // Verify UTF-8 BOM for Arabic compatibility in Excel
        var rawBytes = await File.ReadAllBytesAsync(filePath);
        Assert.True(rawBytes.Length >= 3);
        Assert.Equal(0xEF, rawBytes[0]);
        Assert.Equal(0xBB, rawBytes[1]);
        Assert.Equal(0xBF, rawBytes[2]);

        var rows = ReadCsvRows(filePath);
        Assert.Equal(2, rows.Count);
        Assert.Equal(ExpectedHeaders, rows[0]);
        Assert.Equal(new[]
        {
            "2025-03-0001",
            "سارة محمود",
            "01/09/15/15/01/01/00",
            "انقطاع خدمة",
            CaseStatuses.Solved,
            "عاجلة",
            "2025/03/15 10:30",
            "2025/03/16 14:45",
            "أحمد سمير",
            "ندى عادل",
            "سلمى طارق",
            "01098765432",
            "2025/03/14",
            "2025/03/16 15:00",
            "شكوى انقطاع غاز متكرر",
            "شارع التحرير - الدقي",
            "انقطاع الغاز منذ يومين",
            "تم إرسال فني الصيانة",
            "1450.5",
            "2025/03/10",
            "320.75",
            "",
            "",
            "",
            ""
        }, rows[1]);
    }

    [Fact]
    public async Task ExportCasesToExcelAsync_WritesRtlWorksheetWithStyledHeadersAndAll13Columns()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var caseItem = CreateSampleCase(
            customerName: "سارة محمود",
            subscriberNumber: "01091515010100",
            categoryName: "انقطاع خدمة",
            status: CaseStatuses.Solved,
            priority: CasePriorities.Urgent,
            createdDate: new DateTime(2025, 3, 15, 10, 30, 0),
            modifiedDate: new DateTime(2025, 3, 16, 14, 45, 0),
            createdByName: "أحمد سمير",
            modifiedByName: "ندى عادل",
            responsibleEmployeeName: "سلمى طارق",
            phone: "01098765432",
            receivedDate: new DateTime(2025, 3, 14),
            solvedDate: new DateTime(2025, 3, 16, 15, 0, 0),
            title: "شكوى انقطاع غاز متكرر",
            address: "شارع التحرير - الدقي",
            problemDescription: "انقطاع الغاز منذ يومين",
            actionsTaken: "تم إرسال فني الصيانة",
            lastMeterReading: 1450.5m,
            lastReadingDate: new DateTime(2025, 3, 10),
            debtAmount: 320.75m);

        var filePath = Path.Combine(_tempRoot, "cases.xlsx");
        await service.ExportCasesToExcelAsync(new[] { caseItem }, filePath);

        Assert.True(File.Exists(filePath));

        using var workbook = new XLWorkbook(filePath);
        var ws = workbook.Worksheets.First();

        Assert.True(ws.RightToLeft);

        for (int col = 1; col <= ExpectedHeaders.Length; col++)
        {
            var headerCell = ws.Cell(1, col);
            Assert.Equal(ExpectedHeaders[col - 1], headerCell.GetString());
            Assert.True(headerCell.Style.Font.Bold);
            Assert.Equal(XLColor.White, headerCell.Style.Font.FontColor);
            Assert.Equal(XLColor.FromHtml("#2B579A"), headerCell.Style.Fill.BackgroundColor);
            Assert.True(ws.Column(col).Width >= 12);
            Assert.True(ws.Column(col).Width <= 45);
        }

        var expectedValues = new[]
        {
            "2025-03-0001",
            "سارة محمود",
            "01/09/15/15/01/01/00",
            "انقطاع خدمة",
            CaseStatuses.Solved,
            "عاجلة",
            "2025/03/15 10:30",
            "2025/03/16 14:45",
            "أحمد سمير",
            "ندى عادل",
            "سلمى طارق",
            "01098765432",
            "2025/03/14",
            "2025/03/16 15:00",
            "شكوى انقطاع غاز متكرر",
            "شارع التحرير - الدقي",
            "انقطاع الغاز منذ يومين",
            "تم إرسال فني الصيانة",
            "1450.5",
            "2025/03/10",
            "320.75",
            "",
            "",
            "",
            ""
        };

        for (int col = 1; col <= expectedValues.Length; col++)
        {
            var dataCell = ws.Cell(2, col);
            Assert.Equal(XLDataType.Text, dataCell.DataType);
            Assert.False(dataCell.HasFormula);
            Assert.Equal("@", dataCell.Style.NumberFormat.Format);
            Assert.Equal(expectedValues[col - 1], dataCell.GetString());
            Assert.False(dataCell.Style.IncludeQuotePrefix);
        }
    }

    [Fact]
    public async Task Export_EmptyAndMinValueDates_OutputEmptyStringsNever0001()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var caseWithNullDates = CreateSampleCase(
            customerName: "عميل بدون تواريخ",
            createdDate: null,
            modifiedDate: null,
            receivedDate: null,
            solvedDate: null,
            modifiedByName: null,
            phone: null);

        var caseWithMinDates = CreateSampleCase(
            customerName: "عميل تواريخ افتراضية",
            createdDate: DateTime.MinValue,
            modifiedDate: DateTime.MinValue,
            receivedDate: DateTime.MinValue,
            solvedDate: DateTime.MinValue);

        var csvPath = Path.Combine(_tempRoot, "empty_dates.csv");
        var xlsxPath = Path.Combine(_tempRoot, "empty_dates.xlsx");

        await service.ExportCasesToCsvAsync(new[] { caseWithNullDates, caseWithMinDates }, csvPath);
        await service.ExportCasesToExcelAsync(new[] { caseWithNullDates, caseWithMinDates }, xlsxPath);

        var csvRaw = await File.ReadAllTextAsync(csvPath, Encoding.UTF8);
        Assert.DoesNotContain("0001-01-01", csvRaw);
        Assert.DoesNotContain("01/01/0001", csvRaw);

        var csvRows = ReadCsvRows(csvPath);
        Assert.Equal(3, csvRows.Count);
        foreach (int rowIdx in new[] { 1, 2 })
        {
            Assert.Equal(string.Empty, csvRows[rowIdx][6]);  // تاريخ الإضافة
            Assert.Equal(string.Empty, csvRows[rowIdx][7]);  // آخر تعديل
            Assert.Equal(string.Empty, csvRows[rowIdx][12]); // تاريخ الاستلام
            Assert.Equal(string.Empty, csvRows[rowIdx][13]); // تاريخ الحل
        }

        using var workbook = new XLWorkbook(xlsxPath);
        var ws = workbook.Worksheets.First();
        foreach (int excelRow in new[] { 2, 3 })
        {
            foreach (int dateCol in new[] { 7, 8, 13, 14 })
            {
                var cellValue = ws.Cell(excelRow, dateCol).GetString();
                Assert.Equal(string.Empty, cellValue);
                Assert.DoesNotContain("0001", cellValue);
            }
        }
    }

    [Theory]
    [InlineData("=SUM(A1)")]
    [InlineData("+1+1")]
    [InlineData("-2+3")]
    [InlineData("@SUM(1,2)")]
    [InlineData("  =CMD|' /C calc'!A0")]
    [InlineData("\t=HYPERLINK(\"http://example.com\",\"click, here\")")]
    public async Task Export_FormulaInjectionPayloads_AreNeutralizedInCsvAndStoredAsLiteralTextInExcel(string payload)
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var caseItem = CreateSampleCase(
            customerName: payload,
            phone: "+201001234567",
            categoryName: "عادي");

        var csvPath = Path.Combine(_tempRoot, $"injection_{Guid.NewGuid():N}.csv");
        var xlsxPath = Path.Combine(_tempRoot, $"injection_{Guid.NewGuid():N}.xlsx");

        await service.ExportCasesToCsvAsync(new[] { caseItem }, csvPath);
        await service.ExportCasesToExcelAsync(new[] { caseItem }, xlsxPath);

        // CSV: neutralized with leading single quote BEFORE RFC-4180 escaping
        var csvRows = ReadCsvRows(csvPath);
        Assert.Equal("'" + payload, csvRows[1][1]);
        Assert.Equal("'+201001234567", csvRows[1][11]);

        // Excel: exact original literal string stored as text, never formula, with IncludeQuotePrefix=true and "@" format
        using var workbook = new XLWorkbook(xlsxPath);
        var ws = workbook.Worksheets.First();

        var nameCell = ws.Cell(2, 2);
        Assert.False(nameCell.HasFormula);
        Assert.Equal(string.Empty, nameCell.FormulaA1);
        Assert.Equal(XLDataType.Text, nameCell.DataType);
        Assert.Equal(payload, nameCell.GetString());
        Assert.Equal("@", nameCell.Style.NumberFormat.Format);
        Assert.True(nameCell.Style.IncludeQuotePrefix);

        var phoneCell = ws.Cell(2, 12);
        Assert.False(phoneCell.HasFormula);
        Assert.Equal(XLDataType.Text, phoneCell.DataType);
        Assert.Equal("+201001234567", phoneCell.GetString());
        Assert.Equal("@", phoneCell.Style.NumberFormat.Format);
        Assert.True(phoneCell.Style.IncludeQuotePrefix);
    }

    [Fact]
    public async Task ExportCasesToCsvAsync_AppliesRfc4180EscapingForCommasQuotesAndNewlines()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var trickyName = "=SUM(\"A1,B1\")\nسطر ثاني";
        var normalWithCommaAndQuotes = "شركة \"النور\", فرع القاهرة";
        var caseItem = CreateSampleCase(
            customerName: trickyName,
            categoryName: normalWithCommaAndQuotes);

        var csvPath = Path.Combine(_tempRoot, "rfc4180.csv");
        await service.ExportCasesToCsvAsync(new[] { caseItem }, csvPath);

        var rows = ReadCsvRows(csvPath);
        Assert.Equal(2, rows.Count);
        Assert.Equal("'" + trickyName, rows[1][1]);
        Assert.Equal(normalWithCommaAndQuotes, rows[1][3]);
    }

    [Theory]
    [InlineData("01091515010100", "01/09/15/15/01/01/00")]
    [InlineData("01/09/15/15/01/01/00", "01/09/15/15/01/01/00")]
    [InlineData("٠١٠٩١٥١٥٠١٠١٠٠", "01/09/15/15/01/01/00")]
    [InlineData("LEGACY-123", "LEGACY-123")]
    [InlineData(null, "")]
    [InlineData("   ", "")]
    public async Task Export_FormatsSubscriberNumberConsistentlyInCsvAndExcel(string? rawSubscriber, string expectedFormatted)
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var caseItem = CreateSampleCase(subscriberNumber: rawSubscriber);

        var csvPath = Path.Combine(_tempRoot, $"sub_{Guid.NewGuid():N}.csv");
        var xlsxPath = Path.Combine(_tempRoot, $"sub_{Guid.NewGuid():N}.xlsx");

        await service.ExportCasesToCsvAsync(new[] { caseItem }, csvPath);
        await service.ExportCasesToExcelAsync(new[] { caseItem }, xlsxPath);

        var csvRows = ReadCsvRows(csvPath);
        Assert.Equal(expectedFormatted, csvRows[1][2]);

        using var workbook = new XLWorkbook(xlsxPath);
        var ws = workbook.Worksheets.First();
        var subCell = ws.Cell(2, 3);
        Assert.Equal(XLDataType.Text, subCell.DataType);
        Assert.Equal("@", subCell.Style.NumberFormat.Format);
        Assert.Equal(expectedFormatted, subCell.GetString());
    }

    [Fact]
    public async Task GetAllCasesAsync_And_SearchCasesAsync_IncludeModifiedByForFilteredExport()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var creator = new Employee { Name = "طارق محمود", PerformanceNumber = "EMP-101", IsActive = true };
        var modifier = new Employee { Name = "هبة الله", PerformanceNumber = "EMP-102", IsActive = true };
        var category = new IssueCategory { CategoryName = "عدادات" };

        context.Employees.AddRange(creator, modifier);
        context.IssueCategories.Add(category);
        await context.SaveChangesAsync();

        var case1 = new Case
        {
            CustomerName = "عميل أول",
            SubscriberNumber = "01091515010100",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.InProgress,
            CreatedById = creator.Id,
            CreatedBy = creator,
            ModifiedById = modifier.Id,
            ModifiedBy = modifier,
            CreatedDate = new DateTime(2025, 4, 1, 9, 0, 0),
            ModifiedDate = new DateTime(2025, 4, 2, 11, 0, 0),
            Phone = "01112223334",
            ReceivedDate = new DateTime(2025, 3, 31)
        };
        var case2 = new Case
        {
            CustomerName = "عميل ثاني",
            SubscriberNumber = "02030405060708",
            CategoryId = category.Id,
            Category = category,
            Status = CaseStatuses.New,
            CreatedById = creator.Id,
            CreatedBy = creator,
            CreatedDate = new DateTime(2025, 4, 3, 9, 0, 0)
        };

        context.Cases.AddRange(case1, case2);
        await context.SaveChangesAsync();

        // Detach tracked entities to ensure queries truly Include ModifiedBy from SQLite
        context.ChangeTracker.Clear();

        var allCases = (await service.GetAllCasesAsync()).ToList();
        var loadedCase1 = Assert.Single(allCases, c => c.CustomerName == "عميل أول");
        Assert.NotNull(loadedCase1.ModifiedBy);
        Assert.Equal("هبة الله", loadedCase1.ModifiedBy!.Name);

        context.ChangeTracker.Clear();
        var searchFiltered = (await service.SearchCasesAsync("عميل أول")).ToList();
        Assert.Single(searchFiltered);
        Assert.NotNull(searchFiltered[0].ModifiedBy);
        Assert.Equal("هبة الله", searchFiltered[0].ModifiedBy!.Name);

        var xlsxPath = Path.Combine(_tempRoot, "filtered_export.xlsx");
        await service.ExportCasesToExcelAsync(searchFiltered, xlsxPath);

        using var workbook = new XLWorkbook(xlsxPath);
        var ws = workbook.Worksheets.First();
        Assert.Equal(2, ws.LastRowUsed()!.RowNumber()); // 1 header + 1 filtered row
        Assert.Equal("عميل أول", ws.Cell(2, 2).GetString());
        Assert.Equal("متوسطة", ws.Cell(2, 6).GetString());
        Assert.Equal("هبة الله", ws.Cell(2, 10).GetString());
        Assert.Equal(string.Empty, ws.Cell(2, 11).GetString());
        Assert.Equal("01112223334", ws.Cell(2, 12).GetString());
        Assert.Equal("2025/03/31", ws.Cell(2, 13).GetString());
        Assert.Equal(string.Empty, ws.Cell(2, 14).GetString());
    }

    [Fact]
    public async Task CaseFilterHelper_CombinesAllFiltersAndPreservesStatusCategoryWhenSearchCleared()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var c1 = CreateSampleCase(
            customerName: "أحمد علي",
            subscriberNumber: "01/09/15/15/01/01/00",
            categoryName: "فواتير",
            status: CaseStatuses.Solved,
            createdDate: new DateTime(2025, 2, 10, 9, 0, 0));
        var c2 = CreateSampleCase(
            customerName: "أحمد حسن",
            subscriberNumber: "02/03/04/05/06/07/08",
            categoryName: "عدادات",
            status: CaseStatuses.Solved,
            createdDate: new DateTime(2025, 5, 10, 9, 0, 0));
        var c3 = CreateSampleCase(
            customerName: "منى سعيد",
            subscriberNumber: "01/09/15/15/01/01/99",
            categoryName: "فواتير",
            status: CaseStatuses.New,
            createdDate: new DateTime(2024, 8, 1, 9, 0, 0));
        var c4 = CreateSampleCase(
            customerName: "يوسف طارق",
            subscriberNumber: "05/06/07/08/09/10/11",
            categoryName: "فواتير",
            status: CaseStatuses.Solved,
            createdDate: new DateTime(2025, 11, 20, 9, 0, 0));
        var c5 = CreateSampleCase(
            customerName: "بدون تاريخ",
            subscriberNumber: null,
            categoryName: "فواتير",
            status: CaseStatuses.Solved,
            createdDate: DateTime.MinValue);

        var allCases = new[] { c1, c2, c3, c4, c5 };

        // 1. Combined search + status + category + year
        var combined = CaseFilterHelper.FilterCases(
            allCases,
            searchText: "أحمد",
            searchType: "اسم العميل",
            yearFilter: "2025",
            statusFilter: CaseStatuses.Solved,
            categoryFilter: "فواتير");
        Assert.Single(combined);
        Assert.Equal("أحمد علي", combined[0].CustomerName);

        // 2. Regression: clearing QuickSearch text must NOT drop active Status / Category / Year filters
        var afterClearingQuickSearch = CaseFilterHelper.FilterCases(
            allCases,
            searchText: "",
            searchType: "الكل",
            yearFilter: "2025",
            statusFilter: CaseStatuses.Solved,
            categoryFilter: "فواتير");
        Assert.Equal(2, afterClearingQuickSearch.Count);
        Assert.Equal(new[] { "أحمد علي", "يوسف طارق" }, afterClearingQuickSearch.Select(c => c.CustomerName).ToArray());

        // 3. Subscriber search with slash-less Arabic digits + status filter
        var subscriberFiltered = CaseFilterHelper.FilterCases(
            allCases,
            searchText: "٠١٠٩١٥١٥",
            searchType: "رقم المشترك",
            yearFilter: "الكل",
            statusFilter: CaseStatuses.New,
            categoryFilter: "الكل");
        Assert.Single(subscriberFiltered);
        Assert.Equal("منى سعيد", subscriberFiltered[0].CustomerName);

        // 4. Zero-match filter returns empty list
        var noMatch = CaseFilterHelper.FilterCases(
            allCases,
            searchText: "غير موجود",
            searchType: "الكل",
            yearFilter: "2025",
            statusFilter: CaseStatuses.Closed,
            categoryFilter: "عدادات");
        Assert.Empty(noMatch);

        // 5. Exporting filtered subset writes ONLY those filtered rows in both Excel and CSV
        var xlsxPath = Path.Combine(_tempRoot, "combined_filtered.xlsx");
        var csvPath = Path.Combine(_tempRoot, "combined_filtered.csv");
        await service.ExportCasesToExcelAsync(afterClearingQuickSearch, xlsxPath);
        await service.ExportCasesToCsvAsync(afterClearingQuickSearch, csvPath);

        using (var wb = new XLWorkbook(xlsxPath))
        {
            var ws = wb.Worksheets.First();
            Assert.Equal(3, ws.LastRowUsed()!.RowNumber()); // 1 header + 2 filtered rows
            Assert.Equal("أحمد علي", ws.Cell(2, 2).GetString());
            Assert.Equal("يوسف طارق", ws.Cell(3, 2).GetString());
        }

        var csvRows = ReadCsvRows(csvPath);
        Assert.Equal(3, csvRows.Count); // 1 header + 2 filtered rows
        Assert.Equal("أحمد علي", csvRows[1][1]);
        Assert.Equal("يوسف طارق", csvRows[2][1]);
    }

    [Fact]
    public async Task SearchCasesComprehensiveAsync_ResultsIncludeAllExportNavigationsAndExportOnlyMatches()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var creator = new Employee { Name = "خالد منصور", PerformanceNumber = "EMP-201", IsActive = true };
        var modifier = new Employee { Name = "دينا سامي", PerformanceNumber = "EMP-202", IsActive = true };
        var catBilling = new IssueCategory { CategoryName = "فواتير" };
        var catMeter = new IssueCategory { CategoryName = "عدادات" };

        context.Employees.AddRange(creator, modifier);
        context.IssueCategories.AddRange(catBilling, catMeter);
        await context.SaveChangesAsync();

        context.Cases.AddRange(
            new Case
            {
                CustomerName = "عميل مطابق للبحث المتقدم",
                SubscriberNumber = "01/02/03/04/05/06/07",
                CategoryId = catBilling.Id,
                Category = catBilling,
                Status = CaseStatuses.Solved,
                CreatedById = creator.Id,
                CreatedBy = creator,
                ModifiedById = modifier.Id,
                ModifiedBy = modifier,
                CreatedDate = new DateTime(2025, 6, 1, 10, 0, 0),
                ModifiedDate = new DateTime(2025, 6, 2, 12, 0, 0),
                Phone = "01223344556",
                ReceivedDate = new DateTime(2025, 5, 30),
                SolvedDate = new DateTime(2025, 6, 2)
            },
            new Case
            {
                CustomerName = "عميل غير مطابق",
                SubscriberNumber = "09/08/07/06/05/04/03",
                CategoryId = catMeter.Id,
                Category = catMeter,
                Status = CaseStatuses.New,
                CreatedById = creator.Id,
                CreatedBy = creator,
                CreatedDate = new DateTime(2024, 1, 15, 8, 0, 0)
            });
        await context.SaveChangesAsync();

        context.ChangeTracker.Clear();

        var criteria = new SearchCriteria
        {
            Status = CaseStatuses.Solved,
            Category = "فواتير",
            Year = 2025,
            DateField = DateFieldTypes.CreatedDate
        };

        var advancedResults = (await service.SearchCasesComprehensiveAsync(criteria)).ToList();
        Assert.Single(advancedResults);
        Assert.NotNull(advancedResults[0].Category);
        Assert.NotNull(advancedResults[0].CreatedBy);
        Assert.NotNull(advancedResults[0].ModifiedBy);

        var xlsxPath = Path.Combine(_tempRoot, "advanced_search_export.xlsx");
        var csvPath = Path.Combine(_tempRoot, "advanced_search_export.csv");
        await service.ExportCasesToExcelAsync(advancedResults, xlsxPath);
        await service.ExportCasesToCsvAsync(advancedResults, csvPath);

        using (var wb = new XLWorkbook(xlsxPath))
        {
            var ws = wb.Worksheets.First();
            Assert.Equal(2, ws.LastRowUsed()!.RowNumber()); // header + 1 match
            Assert.Equal("عميل مطابق للبحث المتقدم", ws.Cell(2, 2).GetString());
            Assert.Equal("فواتير", ws.Cell(2, 4).GetString());
            Assert.Equal("متوسطة", ws.Cell(2, 6).GetString());
            Assert.Equal("خالد منصور", ws.Cell(2, 9).GetString());
            Assert.Equal("دينا سامي", ws.Cell(2, 10).GetString());
            Assert.Equal(string.Empty, ws.Cell(2, 11).GetString());
            Assert.Equal("01223344556", ws.Cell(2, 12).GetString());
            Assert.Equal("2025/05/30", ws.Cell(2, 13).GetString());
            Assert.Equal("2025/06/02", ws.Cell(2, 14).GetString());
        }

        var csvRows = ReadCsvRows(csvPath);
        Assert.Equal(2, csvRows.Count);
        Assert.Equal("عميل مطابق للبحث المتقدم", csvRows[1][1]);
        Assert.Equal("متوسطة", csvRows[1][5]);
        Assert.Equal("دينا سامي", csvRows[1][9]);
    }

    [Theory]
    [InlineData("\tplain_text", true)]
    [InlineData("\rplain_text", true)]
    [InlineData("\t=CMD|' /C calc'!A0", true)]
    [InlineData("\r+1+1", true)]
    [InlineData("  =SUM(A1)", true)]
    [InlineData("  plain_text", false)]
    [InlineData("عميل عادي", false)]
    public void StartsWithFormulaTrigger_DetectsRawLeadingTabAndCarriageReturnBeforeTrimStart(string input, bool expected)
    {
        Assert.Equal(expected, CaseService.StartsWithFormulaTrigger(input));
    }

    [Fact]
    public async Task ExportCasesToExcelAsync_WithXmlInvalidControlCharacters_StripsInvalidCharsAndProducesReadableWorkbook()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var dirtyCase = CreateSampleCase(
            customerName: "أحمد\u0000محمد\u000Bعلي\u001F",
            title: "عنوان\u0001تجريبي\u000C\u0008",
            phone: "010\u00021234567");

        var xlsxPath = Path.Combine(_tempRoot, "xml_control_chars.xlsx");
        await service.ExportCasesToExcelAsync(new[] { dirtyCase }, xlsxPath);

        Assert.True(File.Exists(xlsxPath));
        using var workbook = new XLWorkbook(xlsxPath);
        var ws = workbook.Worksheets.First();
        Assert.Equal("أحمدمحمدعلي", ws.Cell(2, 2).GetString());
        Assert.Equal("0101234567", ws.Cell(2, 12).GetString());
        Assert.Equal("عنوانتجريبي", ws.Cell(2, 15).GetString());
    }

    [Fact]
    public async Task GetAvailableYearsAsync_AndFormatExportDate_ExcludeYearOneAndMinValue()
    {
        var (context, service, connection) = CreateSqliteService();
        using var _ = connection;
        using var __ = context;

        var emp = new Employee { Name = "موظف", PerformanceNumber = "YR-1", IsActive = true };
        var cat = new IssueCategory { CategoryName = "تصنيف" };
        context.Employees.Add(emp);
        context.IssueCategories.Add(cat);
        await context.SaveChangesAsync();

        context.Cases.AddRange(
            new Case
            {
                CustomerName = "تاريخ MinValue",
                CategoryId = cat.Id,
                Category = cat,
                Status = CaseStatuses.New,
                CreatedDate = DateTime.MinValue,
                CreatedById = emp.Id,
                CreatedBy = emp
            },
            new Case
            {
                CustomerName = "سنة 1",
                CategoryId = cat.Id,
                Category = cat,
                Status = CaseStatuses.New,
                CreatedDate = new DateTime(1, 6, 15, 10, 0, 0),
                CreatedById = emp.Id,
                CreatedBy = emp
            },
            new Case
            {
                CustomerName = "سنة صالحة",
                CategoryId = cat.Id,
                Category = cat,
                Status = CaseStatuses.New,
                CreatedDate = new DateTime(2025, 8, 20, 9, 0, 0),
                CreatedById = emp.Id,
                CreatedBy = emp
            });
        await context.SaveChangesAsync();

        var years = (await service.GetAvailableYearsAsync()).ToList();
        Assert.Equal(new[] { "2025" }, years);
        Assert.DoesNotContain("1", years);

        Assert.Equal(string.Empty, CaseService.FormatExportDate(null));
        Assert.Equal(string.Empty, CaseService.FormatExportDate(DateTime.MinValue));
        Assert.Equal(string.Empty, CaseService.FormatExportDate(new DateTime(1, 12, 31, 23, 59, 0)));
        Assert.Equal("2025/08/20", CaseService.FormatExportDate(new DateTime(2025, 8, 20)));
    }
}
