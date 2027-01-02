using CustomerIssuesManager.Core.Models;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// High-throughput, O(1)-memory SAX streaming Excel (<c>.xlsx</c>) writer built on
/// <see cref="OpenXmlWriter"/> (<c>DocumentFormat.OpenXml</c>, MIT).
/// Activated automatically by <see cref="CaseExportService"/> when row count exceeds
/// <see cref="CaseExportService.StreamingExportThresholdRows"/> (10,000 rows),
/// producing ECMA-376 schema-valid workbooks with RTL layout, frozen headers, AutoFilter,
/// live Sheet 1 KPI formulas, and strict Formula-Injection protection (<c>quotePrefix="1"</c> + <c>@</c>).
/// </summary>
internal static class StreamingExcelExporter
{
    private const int ProgressBatchSize = 250;
    private const uint CustomTextFormatId = 164;       // "@"
    private const uint CustomIntegerFormatId = 165;    // "#,##0"
    private const uint CustomPercentFormatId = 166;    // "0.0%"

    // Style index table matching BuildStylesheet()
    private const uint StyleDefault = 0;
    private const uint StyleDetailsHeader = 1;
    private const uint StyleDetailsRight = 2;
    private const uint StyleDetailsRightQuote = 3;
    private const uint StyleDetailsCenter = 4;
    private const uint StyleDetailsCenterQuote = 5;
    private const uint StyleDetailsRightWrap = 6;
    private const uint StyleDetailsRightWrapQuote = 7;

    // KPI Summary styles
    private const uint StyleKpiBanner = 8;
    private const uint StyleKpiBannerQuote = 9;
    private const uint StyleKpiMetaLabel = 10;
    private const uint StyleKpiMetaValue = 11;
    private const uint StyleKpiMetaValueQuote = 12;
    private const uint StyleKpiSectionTitle = 13;
    private const uint StyleKpiTableHeader = 14;
    private const uint StyleKpiLabel = 15;
    private const uint StyleKpiLabelQuote = 16;
    private const uint StyleKpiLabelZebra = 17;
    private const uint StyleKpiLabelZebraQuote = 18;
    private const uint StyleKpiCount = 19;
    private const uint StyleKpiCountZebra = 20;
    private const uint StyleKpiPercent = 21;
    private const uint StyleKpiPercentZebra = 22;
    private const uint StyleKpiTotalLabel = 23;
    private const uint StyleKpiTotalCount = 24;
    private const uint StyleKpiTotalPercent = 25;
    private const uint StyleKpiHighlightAmberLabel = 26;
    private const uint StyleKpiHighlightAmberCount = 27;
    private const uint StyleKpiHighlightAmberPercent = 28;
    private const uint StyleKpiHighlightGreenLabel = 29;
    private const uint StyleKpiHighlightGreenCount = 30;
    private const uint StyleKpiHighlightGreenPercent = 31;

    private static readonly Row RowPrototype = new();
    private static readonly Cell CellPrototype = new();
    private static readonly InlineString InlineStringPrototype = new();
    private static readonly Text TextPrototype = new();
    private static readonly OpenXmlAttribute InlineStrDataTypeAttr = new("t", string.Empty, "inlineStr");
    private static readonly OpenXmlAttribute XmlSpacePreserveAttr = new("space", "http://www.w3.org/XML/1998/namespace", "preserve");
    private static readonly string[] CachedStyleStrings = Enumerable.Range(0, 32).Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray();

    /// <summary>
    /// Converts a zero-based column index to its Excel column name (0→A, 25→Z, 26→AA, 51→AZ, 52→BA, 701→ZZ, 702→AAA).
    /// Replaces the legacy 21-column ceiling so flexible reports with 25+ columns stream cleanly.
    /// </summary>
    internal static string ToExcelColumnName(int zeroBasedIndex)
    {
        if (zeroBasedIndex < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(zeroBasedIndex), "فهرس العمود يجب أن يكون صفراً أو أكبر.");
        }

        int dividend = zeroBasedIndex + 1;
        Span<char> buffer = stackalloc char[8];
        int pos = buffer.Length;
        while (dividend > 0)
        {
            int modulo = (dividend - 1) % 26;
            buffer[--pos] = (char)('A' + modulo);
            dividend = (dividend - 1) / 26;
        }

        return new string(buffer[pos..]);
    }

    internal sealed class FlexibleWorksheetStreamSpec
    {
        public required string SheetName { get; init; }
        public required IReadOnlyList<FlexibleReportColumnInfo> Columns { get; init; }
        public required IReadOnlyList<string[]> Rows { get; init; }
    }

    private static readonly double[] DefaultDetailsColumnWidths =
    {
        16, 26, 22, 20, 15, 13, 18, 18, 20, 20,
        20, 16, 16, 16, 28, 30, 38, 38, 16, 16, 15,
        15, 20, 18, 18
    };

    private static readonly HashSet<int> CenteredDetailColumns = new() { 0, 2, 4, 5, 6, 7, 11, 12, 13, 18, 19, 20, 21, 23 };
    private static readonly HashSet<int> WrappedDetailColumns = new() { 14, 15, 16, 17 };

    public static void WriteStandardCasesWorkbook(
        Stream outputStream,
        IReadOnlyList<Case> cases,
        IReadOnlyList<string> headers,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        using var document = SpreadsheetDocument.Create(outputStream, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = BuildStylesheet();
        stylesPart.Stylesheet.Save();

        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        string sheetRelId = workbookPart.GetIdOfPart(worksheetPart);

        StreamDetailsWorksheet(
            worksheetPart,
            headers,
            cases,
            useKpiFormatting: false,
            wrapTextColumns: false,
            progress,
            cancellationToken);

        var workbook = new Workbook();
        var sheets = workbook.AppendChild(new Sheets());
        sheets.AppendChild(new Sheet
        {
            Id = sheetRelId,
            SheetId = 1,
            Name = "الشكاوى"
        });
        workbookPart.Workbook = workbook;
        workbook.Save();
    }

    public static void WriteKpiCasesWorkbook(
        Stream outputStream,
        IReadOnlyList<Case> cases,
        IReadOnlyList<string> detailsHeaders,
        string? reportTitle,
        string? filterSummary,
        DateTime generatedAt,
        DateTime referenceToday,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        using var document = SpreadsheetDocument.Create(outputStream, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = BuildStylesheet();
        stylesPart.Stylesheet.Save();

        // Sheet 1: KPI Summary (compact, live Excel formulas)
        var kpiPart = workbookPart.AddNewPart<WorksheetPart>();
        string kpiRelId = workbookPart.GetIdOfPart(kpiPart);

        // Sheet 2: Streamed Details Sheet (O(1) memory via OpenXmlWriter)
        var detailsPart = workbookPart.AddNewPart<WorksheetPart>();
        string detailsRelId = workbookPart.GetIdOfPart(detailsPart);

        var kpiAgg = StreamDetailsWorksheetAndAggregateKpi(
            detailsPart,
            detailsHeaders,
            cases,
            referenceToday,
            progress,
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        WriteKpiSummaryWorksheet(
            kpiPart,
            cases.Count,
            kpiAgg,
            reportTitle,
            filterSummary,
            generatedAt);

        var workbook = new Workbook();
        var sheets = workbook.AppendChild(new Sheets());
        sheets.AppendChild(new Sheet
        {
            Id = kpiRelId,
            SheetId = 1,
            Name = CaseExportService.KpiSummarySheetName
        });
        sheets.AppendChild(new Sheet
        {
            Id = detailsRelId,
            SheetId = 2,
            Name = CaseExportService.KpiDetailsSheetName
        });
        workbookPart.Workbook = workbook;
        workbook.Save();
    }

    /// <summary>
    /// Writes a multi-sheet flexible Excel workbook using O(1)-memory <see cref="OpenXmlWriter"/> SAX streaming
    /// with arbitrary column counts (<c>A..Z, AA..ZZ, ...</c>), RTL sheet views, frozen header rows,
    /// ECMA-376 valid AutoFilter ranges (including 0-row worksheets), and 6-trigger OWASP Formula-Injection
    /// protection (<c>quotePrefix="1"</c> + <c>@</c>) across every worksheet.
    /// </summary>
    public static void WriteFlexibleWorkbook(
        Stream outputStream,
        IReadOnlyList<FlexibleWorksheetStreamSpec> worksheets,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(outputStream);
        ArgumentNullException.ThrowIfNull(worksheets);
        if (worksheets.Count == 0)
        {
            throw new ArgumentException("يجب أن يحتوي المصنف على ورقة عمل واحدة على الأقل.", nameof(worksheets));
        }

        int totalRowsAcrossSheets = 0;
        for (int i = 0; i < worksheets.Count; i++)
        {
            totalRowsAcrossSheets += worksheets[i].Rows.Count;
        }

        int processedRowsAcrossSheets = 0;

        using var document = SpreadsheetDocument.Create(outputStream, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = BuildStylesheet();
        stylesPart.Stylesheet.Save();

        var workbook = new Workbook();
        var sheetsElement = workbook.AppendChild(new Sheets());

        for (int sheetIndex = 0; sheetIndex < worksheets.Count; sheetIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var spec = worksheets[sheetIndex];
            if (spec.Columns.Count == 0)
            {
                throw new ArgumentException($"ورقة العمل «{spec.SheetName}» لا تحتوي على أعمدة.", nameof(worksheets));
            }

            var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
            string relId = workbookPart.GetIdOfPart(worksheetPart);

            StreamFlexibleWorksheet(
                worksheetPart,
                spec,
                isFirstSheet: sheetIndex == 0,
                ref processedRowsAcrossSheets,
                totalRowsAcrossSheets,
                progress,
                cancellationToken);

            sheetsElement.AppendChild(new Sheet
            {
                Id = relId,
                SheetId = (uint)(sheetIndex + 1),
                Name = spec.SheetName
            });
        }

        workbookPart.Workbook = workbook;
        workbook.Save();
    }

    private static void StreamFlexibleWorksheet(
        WorksheetPart worksheetPart,
        FlexibleWorksheetStreamSpec spec,
        bool isFirstSheet,
        ref int processedRowsAcrossSheets,
        int totalRowsAcrossSheets,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        var columns = spec.Columns;
        var rows = spec.Rows;
        int colCount = columns.Count;
        int rowCount = rows.Count;

        var colNames = new string[colCount];
        for (int col = 0; col < colCount; col++)
        {
            colNames[col] = ToExcelColumnName(col);
        }

        var rowAttrs = new List<OpenXmlAttribute>(1);
        var cellAttrs = new List<OpenXmlAttribute>(3);
        var textPreserveAttrs = new List<OpenXmlAttribute>(1) { XmlSpacePreserveAttr };

        using var writer = OpenXmlWriter.Create(worksheetPart);
        writer.WriteStartElement(new Worksheet());

        // 1. SheetViews (RTL + Frozen header row)
        writer.WriteStartElement(new SheetViews());
        var sheetView = new SheetView
        {
            RightToLeft = true,
            WorkbookViewId = 0U
        };
        if (isFirstSheet)
        {
            sheetView.TabSelected = true;
        }
        writer.WriteStartElement(sheetView);
        writer.WriteElement(new Pane
        {
            VerticalSplit = 1D,
            TopLeftCell = "A2",
            ActivePane = PaneValues.BottomLeft,
            State = PaneStateValues.Frozen
        });
        writer.WriteEndElement(); // SheetView
        writer.WriteEndElement(); // SheetViews

        // 2. SheetFormatProperties
        writer.WriteElement(new SheetFormatProperties { DefaultRowHeight = 22D });

        // 3. Columns
        writer.WriteStartElement(new Columns());
        for (int col = 0; col < colCount; col++)
        {
            double width = Math.Clamp(columns[col].DefaultColumnWidth, 12D, 45D);
            writer.WriteElement(new Column
            {
                Min = (uint)(col + 1),
                Max = (uint)(col + 1),
                Width = width,
                CustomWidth = true
            });
        }
        writer.WriteEndElement(); // Columns

        // 4. SheetData
        writer.WriteStartElement(new SheetData());

        // Header row (Row 1)
        writer.WriteStartElement(new Row { RowIndex = 1U, Height = 26D, CustomHeight = true });
        for (int col = 0; col < colCount; col++)
        {
            string sanitizedHeader = CaseExportService.SanitizeXmlString(columns[col].ArabicHeader);
            WriteInlineStringCell(writer, colNames[col] + "1", sanitizedHeader, StyleDetailsHeader);
        }
        writer.WriteEndElement(); // Row 1

        // Data rows (Rows 2..N+1)
        for (int i = 0; i < rowCount; i++)
        {
            if ((i % ProgressBatchSize) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = processedRowsAcrossSheets,
                    TotalRows = totalRowsAcrossSheets,
                    StageMessage = $"جاري كتابة ورقة «{spec.SheetName}» (وضع التدفق السريع)...",
                    IsIndeterminate = totalRowsAcrossSheets == 0
                });
            }

            var rowValues = rows[i];
            uint excelRow = (uint)(i + 2);
            string rowStr = excelRow.ToString(CultureInfo.InvariantCulture);
            rowAttrs.Clear();
            rowAttrs.Add(new OpenXmlAttribute("r", string.Empty, rowStr));
            writer.WriteStartElement(RowPrototype, rowAttrs);

            for (int col = 0; col < colCount; col++)
            {
                string rawText = col < rowValues.Length ? (rowValues[col] ?? string.Empty) : string.Empty;
                string sanitized = CaseExportService.SanitizeXmlString(rawText);
                bool needsQuotePrefix = CaseExportService.StartsWithFormulaTrigger(sanitized) ||
                                        CaseExportService.StartsWithFormulaTrigger(rawText);

                uint styleIndex = ResolveFlexibleCellStyle(columns[col], needsQuotePrefix);
                WriteInlineStringCellFast(writer, colNames[col] + rowStr, sanitized, styleIndex, cellAttrs, textPreserveAttrs);
            }

            writer.WriteEndElement(); // Row
            processedRowsAcrossSheets++;
        }

        writer.WriteEndElement(); // SheetData

        // 5. AutoFilter (valid A1:{LastCol}1 even when rowCount == 0)
        int lastRow = Math.Max(1, rowCount + 1);
        writer.WriteElement(new AutoFilter
        {
            Reference = string.Create(CultureInfo.InvariantCulture, $"A1:{colNames[colCount - 1]}{lastRow}")
        });

        writer.WriteEndElement(); // Worksheet
        writer.Close();
    }

    private static uint ResolveFlexibleCellStyle(FlexibleReportColumnInfo column, bool needsQuotePrefix)
    {
        if (column.IsCentered)
        {
            return needsQuotePrefix ? StyleDetailsCenterQuote : StyleDetailsCenter;
        }

        if (column.WrapText)
        {
            return needsQuotePrefix ? StyleDetailsRightWrapQuote : StyleDetailsRightWrap;
        }

        return needsQuotePrefix ? StyleDetailsRightQuote : StyleDetailsRight;
    }

    private sealed class KpiAggregation
    {
        public Dictionary<string, int> Categories { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> Employees { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> AgingBuckets { get; } = new(StringComparer.Ordinal);
        public int UnknownAgeCount { get; set; }
    }

    private static void StreamDetailsWorksheet(
        WorksheetPart worksheetPart,
        IReadOnlyList<string> headers,
        IReadOnlyList<Case> cases,
        bool useKpiFormatting,
        bool wrapTextColumns,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        _ = StreamDetailsWorksheetCore(
            worksheetPart,
            headers,
            cases,
            useKpiFormatting,
            wrapTextColumns,
            collectKpiAggregation: false,
            referenceToday: default,
            progress,
            cancellationToken);
    }

    private static KpiAggregation StreamDetailsWorksheetAndAggregateKpi(
        WorksheetPart worksheetPart,
        IReadOnlyList<string> headers,
        IReadOnlyList<Case> cases,
        DateTime referenceToday,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        return StreamDetailsWorksheetCore(
            worksheetPart,
            headers,
            cases,
            useKpiFormatting: true,
            wrapTextColumns: true,
            collectKpiAggregation: true,
            referenceToday,
            progress,
            cancellationToken)!;
    }

    private static KpiAggregation? StreamDetailsWorksheetCore(
        WorksheetPart worksheetPart,
        IReadOnlyList<string> headers,
        IReadOnlyList<Case> cases,
        bool useKpiFormatting,
        bool wrapTextColumns,
        bool collectKpiAggregation,
        DateTime referenceToday,
        IProgress<ExportProgressInfo>? progress,
        CancellationToken cancellationToken)
    {
        int colCount = headers.Count;
        int totalRows = cases.Count;
        var agg = collectKpiAggregation ? new KpiAggregation() : null;
        var rowBuffer = new string[colCount];
        var colNames = new string[colCount];
        for (int col = 0; col < colCount; col++)
        {
            colNames[col] = ToExcelColumnName(col);
        }
        var rowAttrs = new List<OpenXmlAttribute>(1);
        var cellAttrs = new List<OpenXmlAttribute>(3);
        var textPreserveAttrs = new List<OpenXmlAttribute>(1) { XmlSpacePreserveAttr };

        using var writer = OpenXmlWriter.Create(worksheetPart);
        writer.WriteStartElement(new Worksheet());

        // 1. SheetViews (RTL + Frozen header row)
        writer.WriteStartElement(new SheetViews());
        writer.WriteStartElement(new SheetView
        {
            TabSelected = true,
            RightToLeft = true,
            WorkbookViewId = 0U
        });
        writer.WriteElement(new Pane
        {
            VerticalSplit = 1D,
            TopLeftCell = "A2",
            ActivePane = PaneValues.BottomLeft,
            State = PaneStateValues.Frozen
        });
        writer.WriteEndElement(); // SheetView
        writer.WriteEndElement(); // SheetViews

        // 2. SheetFormatProperties
        writer.WriteElement(new SheetFormatProperties { DefaultRowHeight = 22D });

        // 3. Columns
        writer.WriteStartElement(new Columns());
        for (int col = 0; col < colCount; col++)
        {
            double width = col < DefaultDetailsColumnWidths.Length ? DefaultDetailsColumnWidths[col] : 18D;
            writer.WriteElement(new Column
            {
                Min = (uint)(col + 1),
                Max = (uint)(col + 1),
                Width = width,
                CustomWidth = true
            });
        }
        writer.WriteEndElement(); // Columns

        // 4. SheetData
        writer.WriteStartElement(new SheetData());

        // Header row (row 1)
        writer.WriteStartElement(new Row { RowIndex = 1U, Height = 26D, CustomHeight = true });
        for (int col = 0; col < colCount; col++)
        {
            WriteInlineStringCell(writer, colNames[col] + "1", headers[col], StyleDetailsHeader);
        }
        writer.WriteEndElement(); // Row 1

        // Data rows (streamed one-by-one with O(1) memory)
        for (int i = 0; i < totalRows; i++)
        {
            if ((i % ProgressBatchSize) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(new ExportProgressInfo
                {
                    ProcessedRows = i,
                    TotalRows = totalRows,
                    StageMessage = "جاري كتابة صفوف Excel (وضع التدفق السريع)...",
                    IsIndeterminate = false
                });
            }

            var caseItem = cases[i];
            if (useKpiFormatting)
            {
                FillKpiExportRowBuffer(caseItem, rowBuffer);
            }
            else
            {
                FillStandardExportRowBuffer(caseItem, rowBuffer);
            }

            if (agg != null)
            {
                string catName = string.IsNullOrWhiteSpace(caseItem.Category?.CategoryName)
                    ? "غير مصنف"
                    : caseItem.Category!.CategoryName.Trim();
                agg.Categories[catName] = agg.Categories.TryGetValue(catName, out int cCnt) ? cCnt + 1 : 1;

                string empName = string.IsNullOrWhiteSpace(caseItem.ResponsibleEmployee?.Name)
                    ? "غير محدد"
                    : caseItem.ResponsibleEmployee!.Name.Trim();
                agg.Employees[empName] = agg.Employees.TryGetValue(empName, out int eCnt) ? eCnt + 1 : 1;

                var bucket = CaseAgingHelper.GetActiveCaseAgingBucket(caseItem, referenceToday);
                if (!string.IsNullOrEmpty(bucket))
                {
                    agg.AgingBuckets[bucket] = agg.AgingBuckets.TryGetValue(bucket, out int bCnt) ? bCnt + 1 : 1;
                }
                else if (CaseStatuses.IsActive(caseItem.Status))
                {
                    agg.UnknownAgeCount++;
                }
            }

            uint excelRow = (uint)(i + 2);
            string rowStr = excelRow.ToString(CultureInfo.InvariantCulture);
            rowAttrs.Clear();
            rowAttrs.Add(new OpenXmlAttribute("r", string.Empty, rowStr));
            writer.WriteStartElement(RowPrototype, rowAttrs);

            for (int col = 0; col < colCount; col++)
            {
                string rawText = rowBuffer[col];
                string sanitized = CaseExportService.SanitizeXmlString(rawText);
                bool needsQuotePrefix = CaseExportService.StartsWithFormulaTrigger(sanitized) ||
                                        CaseExportService.StartsWithFormulaTrigger(rawText);

                uint styleIndex = ResolveDetailCellStyle(col, wrapTextColumns, needsQuotePrefix);
                WriteInlineStringCellFast(writer, colNames[col] + rowStr, sanitized, styleIndex, cellAttrs, textPreserveAttrs);
            }

            writer.WriteEndElement(); // Row
        }

        writer.WriteEndElement(); // SheetData

        // 5. AutoFilter
        int lastRow = Math.Max(1, totalRows + 1);
        writer.WriteElement(new AutoFilter
        {
            Reference = string.Create(CultureInfo.InvariantCulture, $"A1:{colNames[colCount - 1]}{lastRow}")
        });

        writer.WriteEndElement(); // Worksheet
        writer.Close();

        return agg;
    }

    private static uint ResolveDetailCellStyle(int colIndex, bool wrapTextColumns, bool needsQuotePrefix)
    {
        if (CenteredDetailColumns.Contains(colIndex))
        {
            return needsQuotePrefix ? StyleDetailsCenterQuote : StyleDetailsCenter;
        }

        if (wrapTextColumns && WrappedDetailColumns.Contains(colIndex))
        {
            return needsQuotePrefix ? StyleDetailsRightWrapQuote : StyleDetailsRightWrap;
        }

        return needsQuotePrefix ? StyleDetailsRightQuote : StyleDetailsRight;
    }

    private static void WriteKpiSummaryWorksheet(
        WorksheetPart kpiPart,
        int totalRows,
        KpiAggregation agg,
        string? reportTitle,
        string? filterSummary,
        DateTime generatedAt)
    {
        var titleText = string.IsNullOrWhiteSpace(reportTitle)
            ? "ملخص مؤشرات الشكاوى"
            : reportTitle.Trim();
        var scopeText = string.IsNullOrWhiteSpace(filterSummary)
            ? "جميع الشكاوى المصدّرة"
            : filterSummary.Trim();

        bool hasData = totalRows > 0;
        int lastDataRow = totalRows + 1;
        string detailsRef = $"'{CaseExportService.KpiDetailsSheetName}'";
        var merges = new List<string>(16);

        using var writer = OpenXmlWriter.Create(kpiPart);
        writer.WriteStartElement(new Worksheet());

        // 1. SheetViews (RTL + Frozen row 1)
        writer.WriteStartElement(new SheetViews());
        writer.WriteStartElement(new SheetView
        {
            TabSelected = true,
            RightToLeft = true,
            WorkbookViewId = 0U
        });
        writer.WriteElement(new Pane
        {
            VerticalSplit = 1D,
            TopLeftCell = "A2",
            ActivePane = PaneValues.BottomLeft,
            State = PaneStateValues.Frozen
        });
        writer.WriteEndElement(); // SheetView
        writer.WriteEndElement(); // SheetViews

        // 2. SheetFormatProperties
        writer.WriteElement(new SheetFormatProperties { DefaultRowHeight = 22D });

        // 3. Columns
        writer.WriteStartElement(new Columns());
        writer.WriteElement(new Column { Min = 1U, Max = 1U, Width = 38D, CustomWidth = true });
        writer.WriteElement(new Column { Min = 2U, Max = 2U, Width = 18D, CustomWidth = true });
        writer.WriteElement(new Column { Min = 3U, Max = 3U, Width = 16D, CustomWidth = true });
        writer.WriteEndElement();

        // 4. SheetData
        writer.WriteStartElement(new SheetData());

        // Row 1: Title Banner (merged A1:C1)
        merges.Add("A1:C1");
        writer.WriteStartElement(new Row { RowIndex = 1U, Height = 30D, CustomHeight = true });
        WriteSafeStyledTextCell(writer, "A1", titleText, StyleKpiBanner, StyleKpiBannerQuote);
        WriteEmptyStyledCell(writer, "B1", StyleKpiBanner);
        WriteEmptyStyledCell(writer, "C1", StyleKpiBanner);
        writer.WriteEndElement();

        // Row 2: Export Date (merged B2:C2)
        merges.Add("B2:C2");
        writer.WriteStartElement(new Row { RowIndex = 2U, Height = 22D, CustomHeight = true });
        WriteInlineStringCell(writer, "A2", "تاريخ التصدير", StyleKpiMetaLabel);
        WriteSafeStyledTextCell(writer, "B2", DateDisplayFormatter.FormatDateTime(generatedAt), StyleKpiMetaValue, StyleKpiMetaValueQuote);
        WriteEmptyStyledCell(writer, "C2", StyleKpiMetaValue);
        writer.WriteEndElement();

        // Row 3: Filter Scope (merged B3:C3)
        merges.Add("B3:C3");
        writer.WriteStartElement(new Row { RowIndex = 3U, Height = 22D, CustomHeight = true });
        WriteInlineStringCell(writer, "A3", "نطاق التصفية", StyleKpiMetaLabel);
        WriteSafeStyledTextCell(writer, "B3", scopeText, StyleKpiMetaValue, StyleKpiMetaValueQuote);
        WriteEmptyStyledCell(writer, "C3", StyleKpiMetaValue);
        writer.WriteEndElement();

        // Section 1: Status Breakdown (starts row 5)
        int r = 5;
        WriteKpiSectionHeaderRows(writer, merges, ref r, "توزيع الشكاوى حسب الحالة", "حالة الشكوى", "عدد الشكاوى", "النسبة");
        int statusFirstRow = r;
        int statusTotalRow = statusFirstRow + CaseStatuses.All.Count;

        for (int i = 0; i < CaseStatuses.All.Count; i++)
        {
            var status = CaseStatuses.All[i];
            bool zebra = i % 2 == 1;
            string formulaB = hasData ? $"COUNTIF({detailsRef}!$E$2:$E${lastDataRow},A{r})" : string.Empty;
            WriteKpiDataRow(writer, r, status, hasData, formulaB, $"IF(B{statusTotalRow}>0,B{r}/B{statusTotalRow},0)", zebra);
            r++;
        }

        // Status Total Row
        WriteKpiTotalRow(writer, r, "إجمالي الشكاوى", $"SUM(B{statusFirstRow}:B{statusTotalRow - 1})", $"IF(B{r}>0,1,0)");
        int grandTotalRow = r;
        r++;

        // Active vs Terminal executive highlights
        WriteKpiHighlightRow(writer, r, "الشكاوى النشطة (جديدة + قيد التنفيذ)", $"B{statusFirstRow}+B{statusFirstRow + 1}", $"IF(B{grandTotalRow}>0,B{r}/B{grandTotalRow},0)", isGreen: false);
        r++;
        WriteKpiHighlightRow(writer, r, "الشكاوى المنجزة (تم حلها + مغلقة)", $"B{statusFirstRow + 2}+B{statusFirstRow + 3}", $"IF(B{grandTotalRow}>0,B{r}/B{grandTotalRow},0)", isGreen: true);
        r += 2;

        // Section 2: Priority Breakdown
        var priorities = CasePriorities.All.OrderBy(CasePriorities.GetSortOrder).ToList();
        WriteKpiSectionHeaderRows(writer, merges, ref r, "توزيع الشكاوى حسب الأولوية", "الأولوية", "عدد الشكاوى", "النسبة");
        int priorityFirstRow = r;
        int priorityTotalRow = priorityFirstRow + priorities.Count;

        for (int i = 0; i < priorities.Count; i++)
        {
            string formulaB = hasData ? $"COUNTIF({detailsRef}!$F$2:$F${lastDataRow},A{r})" : string.Empty;
            WriteKpiDataRow(writer, r, priorities[i], hasData, formulaB, $"IF(B{priorityTotalRow}>0,B{r}/B{priorityTotalRow},0)", i % 2 == 1);
            r++;
        }

        WriteKpiTotalRow(writer, r, "الإجمالي", $"SUM(B{priorityFirstRow}:B{priorityTotalRow - 1})", $"IF(B{r}>0,1,0)");
        r += 2;

        // Section 3: Category Breakdown
        var categories = agg.Categories
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key)
            .ToList();
        if (categories.Count == 0)
        {
            categories.Add("غير مصنف");
        }

        WriteKpiSectionHeaderRows(writer, merges, ref r, "توزيع الشكاوى حسب التصنيف", "تصنيف الشكوى", "عدد الشكاوى", "النسبة");
        int categoryFirstRow = r;
        int categoryTotalRow = categoryFirstRow + categories.Count;

        for (int i = 0; i < categories.Count; i++)
        {
            var catLabel = categories[i];
            string formulaB = !hasData
                ? string.Empty
                : string.Equals(catLabel, "غير مصنف", StringComparison.Ordinal)
                    ? $"COUNTBLANK({detailsRef}!$D$2:$D${lastDataRow})"
                    : CaseExportService.NeedsExactCountFormula(catLabel)
                        ? $"SUMPRODUCT(--({detailsRef}!$D$2:$D${lastDataRow}=A{r}))"
                        : $"COUNTIF({detailsRef}!$D$2:$D${lastDataRow},A{r})";

            WriteKpiDataRow(writer, r, catLabel, hasData, formulaB, $"IF(B{categoryTotalRow}>0,B{r}/B{categoryTotalRow},0)", i % 2 == 1);
            r++;
        }

        WriteKpiTotalRow(writer, r, "الإجمالي", $"SUM(B{categoryFirstRow}:B{categoryTotalRow - 1})", $"IF(B{r}>0,1,0)");
        r += 2;

        // Section 4: Responsible Employee Breakdown
        var employees = agg.Employees
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => kv.Key)
            .ToList();
        if (employees.Count == 0)
        {
            employees.Add("غير محدد");
        }

        WriteKpiSectionHeaderRows(writer, merges, ref r, "توزيع الشكاوى حسب الموظف المسؤول", "الموظف المسؤول", "عدد الشكاوى", "النسبة");
        int empFirstRow = r;
        int empTotalRow = empFirstRow + employees.Count;

        for (int i = 0; i < employees.Count; i++)
        {
            var empLabel = employees[i];
            string formulaB = !hasData
                ? string.Empty
                : string.Equals(empLabel, "غير محدد", StringComparison.Ordinal)
                    ? $"COUNTBLANK({detailsRef}!$K$2:$K${lastDataRow})"
                    : CaseExportService.NeedsExactCountFormula(empLabel)
                        ? $"SUMPRODUCT(--({detailsRef}!$K$2:$K${lastDataRow}=A{r}))"
                        : $"COUNTIF({detailsRef}!$K$2:$K${lastDataRow},A{r})";

            WriteKpiDataRow(writer, r, empLabel, hasData, formulaB, $"IF(B{empTotalRow}>0,B{r}/B{empTotalRow},0)", i % 2 == 1);
            r++;
        }

        WriteKpiTotalRow(writer, r, "الإجمالي", $"SUM(B{empFirstRow}:B{empTotalRow - 1})", $"IF(B{r}>0,1,0)");
        r += 2;

        // Section 5: Active Complaint Aging Breakdown
        WriteKpiSectionHeaderRows(writer, merges, ref r, "توزيع الشكاوى النشطة حسب الشريحة العمرية", "الشريحة العمرية", "عدد الشكاوى النشطة", "النسبة");
        var agingRowsData = new List<(string Label, int Count)>();
        for (int i = 0; i < CaseAgingHelper.AllBuckets.Count; i++)
        {
            var bucket = CaseAgingHelper.AllBuckets[i];
            int count = agg.AgingBuckets.TryGetValue(bucket, out int cnt) ? cnt : 0;
            agingRowsData.Add((bucket, count));
        }

        if (agg.UnknownAgeCount > 0)
        {
            agingRowsData.Add(("غير محدد التاريخ", agg.UnknownAgeCount));
        }

        int agingFirstRow = r;
        int agingTotalRow = agingFirstRow + agingRowsData.Count;

        for (int i = 0; i < agingRowsData.Count; i++)
        {
            bool zebra = i % 2 == 1;
            writer.WriteStartElement(new Row { RowIndex = (uint)r, Height = 22D, CustomHeight = true });
            WriteSafeStyledTextCell(writer, $"A{r}", agingRowsData[i].Label, zebra ? StyleKpiLabelZebra : StyleKpiLabel, zebra ? StyleKpiLabelZebraQuote : StyleKpiLabelQuote);
            WriteNumericCell(writer, $"B{r}", agingRowsData[i].Count, zebra ? StyleKpiCountZebra : StyleKpiCount);
            WriteFormulaCell(writer, $"C{r}", $"IF(B{agingTotalRow}>0,B{r}/B{agingTotalRow},0)", zebra ? StyleKpiPercentZebra : StyleKpiPercent);
            writer.WriteEndElement();
            r++;
        }

        WriteKpiTotalRow(writer, r, "إجمالي الشكاوى النشطة المصنفة عمرياً", $"SUM(B{agingFirstRow}:B{agingTotalRow - 1})", $"IF(B{r}>0,1,0)");

        writer.WriteEndElement(); // SheetData

        // 5. MergeCells (must come AFTER SheetData per ECMA-376!)
        if (merges.Count > 0)
        {
            writer.WriteStartElement(new MergeCells { Count = (uint)merges.Count });
            foreach (var mergeRef in merges)
            {
                writer.WriteElement(new MergeCell { Reference = mergeRef });
            }
            writer.WriteEndElement();
        }

        writer.WriteEndElement(); // Worksheet
        writer.Close();
    }

    private static void WriteKpiSectionHeaderRows(
        OpenXmlWriter writer,
        List<string> merges,
        ref int row,
        string sectionTitle,
        string col1,
        string col2,
        string col3)
    {
        merges.Add($"A{row}:C{row}");
        writer.WriteStartElement(new Row { RowIndex = (uint)row, Height = 24D, CustomHeight = true });
        WriteInlineStringCell(writer, $"A{row}", sectionTitle, StyleKpiSectionTitle);
        WriteEmptyStyledCell(writer, $"B{row}", StyleKpiSectionTitle);
        WriteEmptyStyledCell(writer, $"C{row}", StyleKpiSectionTitle);
        writer.WriteEndElement();
        row++;

        writer.WriteStartElement(new Row { RowIndex = (uint)row, Height = 26D, CustomHeight = true });
        WriteInlineStringCell(writer, $"A{row}", col1, StyleKpiTableHeader);
        WriteInlineStringCell(writer, $"B{row}", col2, StyleKpiTableHeader);
        WriteInlineStringCell(writer, $"C{row}", col3, StyleKpiTableHeader);
        writer.WriteEndElement();
        row++;
    }

    private static void WriteKpiDataRow(
        OpenXmlWriter writer,
        int row,
        string label,
        bool hasFormula,
        string formulaB,
        string formulaC,
        bool zebra)
    {
        writer.WriteStartElement(new Row { RowIndex = (uint)row, Height = 22D, CustomHeight = true });
        WriteSafeStyledTextCell(
            writer,
            $"A{row}",
            label,
            zebra ? StyleKpiLabelZebra : StyleKpiLabel,
            zebra ? StyleKpiLabelZebraQuote : StyleKpiLabelQuote);

        if (hasFormula)
        {
            WriteFormulaCell(writer, $"B{row}", formulaB, zebra ? StyleKpiCountZebra : StyleKpiCount);
        }
        else
        {
            WriteNumericCell(writer, $"B{row}", 0, zebra ? StyleKpiCountZebra : StyleKpiCount);
        }

        WriteFormulaCell(writer, $"C{row}", formulaC, zebra ? StyleKpiPercentZebra : StyleKpiPercent);
        writer.WriteEndElement();
    }

    private static void WriteKpiTotalRow(OpenXmlWriter writer, int row, string label, string formulaB, string formulaC)
    {
        writer.WriteStartElement(new Row { RowIndex = (uint)row, Height = 24D, CustomHeight = true });
        WriteInlineStringCell(writer, $"A{row}", label, StyleKpiTotalLabel);
        WriteFormulaCell(writer, $"B{row}", formulaB, StyleKpiTotalCount);
        WriteFormulaCell(writer, $"C{row}", formulaC, StyleKpiTotalPercent);
        writer.WriteEndElement();
    }

    private static void WriteKpiHighlightRow(OpenXmlWriter writer, int row, string label, string formulaB, string formulaC, bool isGreen)
    {
        writer.WriteStartElement(new Row { RowIndex = (uint)row, Height = 23D, CustomHeight = true });
        WriteInlineStringCell(writer, $"A{row}", label, isGreen ? StyleKpiHighlightGreenLabel : StyleKpiHighlightAmberLabel);
        WriteFormulaCell(writer, $"B{row}", formulaB, isGreen ? StyleKpiHighlightGreenCount : StyleKpiHighlightAmberCount);
        WriteFormulaCell(writer, $"C{row}", formulaC, isGreen ? StyleKpiHighlightGreenPercent : StyleKpiHighlightAmberPercent);
        writer.WriteEndElement();
    }

    private static void WriteSafeStyledTextCell(
        OpenXmlWriter writer,
        string cellRef,
        string? rawValue,
        uint normalStyle,
        uint quotePrefixStyle)
    {
        string raw = rawValue ?? string.Empty;
        string sanitized = CaseExportService.SanitizeXmlString(raw);
        bool needsQuote = CaseExportService.StartsWithFormulaTrigger(sanitized) ||
                          CaseExportService.StartsWithFormulaTrigger(raw);
        WriteInlineStringCell(writer, cellRef, sanitized, needsQuote ? quotePrefixStyle : normalStyle);
    }

    private static void WriteInlineStringCellFast(
        OpenXmlWriter writer,
        string cellRef,
        string text,
        uint styleIndex,
        List<OpenXmlAttribute> cellAttrs,
        List<OpenXmlAttribute> textPreserveAttrs)
    {
        cellAttrs.Clear();
        cellAttrs.Add(new OpenXmlAttribute("r", string.Empty, cellRef));
        cellAttrs.Add(new OpenXmlAttribute("s", string.Empty, CachedStyleStrings[styleIndex]));
        cellAttrs.Add(InlineStrDataTypeAttr);

        writer.WriteStartElement(CellPrototype, cellAttrs);
        writer.WriteStartElement(InlineStringPrototype);
        if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
        {
            writer.WriteStartElement(TextPrototype, textPreserveAttrs);
        }
        else
        {
            writer.WriteStartElement(TextPrototype);
        }

        if (text.Length > 0)
        {
            writer.WriteString(text);
        }

        writer.WriteEndElement(); // Text
        writer.WriteEndElement(); // InlineString
        writer.WriteEndElement(); // Cell
    }

    private static void WriteInlineStringCell(OpenXmlWriter writer, string cellRef, string text, uint styleIndex)
    {
        writer.WriteStartElement(new Cell
        {
            CellReference = cellRef,
            StyleIndex = styleIndex,
            DataType = CellValues.InlineString
        });
        writer.WriteStartElement(new InlineString());
        var textElement = new Text(text);
        if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
        {
            textElement.Space = SpaceProcessingModeValues.Preserve;
        }
        writer.WriteElement(textElement);
        writer.WriteEndElement(); // InlineString
        writer.WriteEndElement(); // Cell
    }

    private static void WriteEmptyStyledCell(OpenXmlWriter writer, string cellRef, uint styleIndex)
    {
        writer.WriteElement(new Cell
        {
            CellReference = cellRef,
            StyleIndex = styleIndex
        });
    }

    private static void WriteNumericCell(OpenXmlWriter writer, string cellRef, int value, uint styleIndex)
    {
        writer.WriteStartElement(new Cell
        {
            CellReference = cellRef,
            StyleIndex = styleIndex
        });
        writer.WriteElement(new CellValue(value.ToString(CultureInfo.InvariantCulture)));
        writer.WriteEndElement();
    }

    private static void WriteFormulaCell(OpenXmlWriter writer, string cellRef, string formula, uint styleIndex)
    {
        writer.WriteStartElement(new Cell
        {
            CellReference = cellRef,
            StyleIndex = styleIndex
        });
        writer.WriteElement(new CellFormula(formula));
        writer.WriteEndElement();
    }

    private static void FillStandardExportRowBuffer(Case caseItem, string[] buffer)
    {
        buffer[0] = caseItem.CaseNumber?.Trim() ?? string.Empty;
        buffer[1] = caseItem.CustomerName ?? string.Empty;
        buffer[2] = SubscriberNumberFormatter.FormatForDisplay(caseItem.SubscriberNumber);
        buffer[3] = caseItem.Category?.CategoryName ?? string.Empty;
        buffer[4] = caseItem.Status ?? string.Empty;
        buffer[5] = CasePriorities.Normalize(caseItem.Priority);
        buffer[6] = CaseExportService.FormatExportDate(caseItem.CreatedDate);
        buffer[7] = CaseExportService.FormatExportDate(caseItem.ModifiedDate);
        buffer[8] = caseItem.CreatedBy?.Name ?? string.Empty;
        buffer[9] = caseItem.ModifiedBy?.Name ?? string.Empty;
        buffer[10] = caseItem.ResponsibleEmployee?.Name ?? string.Empty;
        buffer[11] = caseItem.Phone ?? string.Empty;
        buffer[12] = CaseExportService.FormatExportDate(caseItem.ReceivedDate);
        buffer[13] = CaseExportService.FormatExportDate(caseItem.SolvedDate);
        buffer[14] = caseItem.Title?.Trim() ?? string.Empty;
        buffer[15] = caseItem.Address?.Trim() ?? string.Empty;
        buffer[16] = caseItem.ProblemDescription?.Trim() ?? string.Empty;
        buffer[17] = caseItem.ActionsTaken?.Trim() ?? string.Empty;
        buffer[18] = FormatDecimal(caseItem.LastMeterReading);
        buffer[19] = CaseExportService.FormatExportDate(caseItem.LastReadingDate);
        buffer[20] = FormatDecimal(caseItem.DebtAmount);
        if (buffer.Length > 21) buffer[21] = CaseV2ExportFormatter.FormatSubscriberType(caseItem.SubscriberType, string.Empty);
        if (buffer.Length > 22) buffer[22] = CaseV2ExportFormatter.FormatBusinessActivity(caseItem, string.Empty);
        if (buffer.Length > 23) buffer[23] = CaseV2ExportFormatter.FormatMeterNumber(caseItem.MeterNumber, string.Empty);
        if (buffer.Length > 24) buffer[24] = CaseV2ExportFormatter.FormatMeterCode(caseItem, string.Empty);
    }

    private static void FillKpiExportRowBuffer(Case caseItem, string[] buffer)
    {
        buffer[0] = caseItem.CaseNumber?.Trim() ?? string.Empty;
        buffer[1] = caseItem.CustomerName ?? string.Empty;
        buffer[2] = SubscriberNumberFormatter.FormatForDisplay(caseItem.SubscriberNumber);
        buffer[3] = caseItem.Category?.CategoryName?.Trim() ?? string.Empty;
        buffer[4] = caseItem.Status?.Trim() ?? string.Empty;
        buffer[5] = CasePriorities.Normalize(caseItem.Priority);
        buffer[6] = DateDisplayFormatter.FormatDate(caseItem.CreatedDate);
        buffer[7] = DateDisplayFormatter.FormatDate(caseItem.ModifiedDate);
        buffer[8] = caseItem.CreatedBy?.Name?.Trim() ?? string.Empty;
        buffer[9] = caseItem.ModifiedBy?.Name?.Trim() ?? string.Empty;
        buffer[10] = caseItem.ResponsibleEmployee?.Name?.Trim() ?? string.Empty;
        buffer[11] = caseItem.Phone?.Trim() ?? string.Empty;
        buffer[12] = DateDisplayFormatter.FormatDate(caseItem.ReceivedDate);
        buffer[13] = DateDisplayFormatter.FormatDate(caseItem.SolvedDate);
        buffer[14] = caseItem.Title?.Trim() ?? string.Empty;
        buffer[15] = caseItem.Address?.Trim() ?? string.Empty;
        buffer[16] = caseItem.ProblemDescription?.Trim() ?? string.Empty;
        buffer[17] = caseItem.ActionsTaken?.Trim() ?? string.Empty;
        buffer[18] = FormatDecimal(caseItem.LastMeterReading);
        buffer[19] = DateDisplayFormatter.FormatDate(caseItem.LastReadingDate);
        buffer[20] = FormatDecimal(caseItem.DebtAmount);
        if (buffer.Length > 21) buffer[21] = CaseV2ExportFormatter.FormatSubscriberType(caseItem.SubscriberType, string.Empty);
        if (buffer.Length > 22) buffer[22] = CaseV2ExportFormatter.FormatBusinessActivity(caseItem, string.Empty);
        if (buffer.Length > 23) buffer[23] = CaseV2ExportFormatter.FormatMeterNumber(caseItem.MeterNumber, string.Empty);
        if (buffer.Length > 24) buffer[24] = CaseV2ExportFormatter.FormatMeterCode(caseItem, string.Empty);
    }

    private static string FormatDecimal(decimal? value) =>
        value.HasValue
            ? value.Value.ToString("0.##", CultureInfo.InvariantCulture)
            : string.Empty;

    private static Stylesheet BuildStylesheet()
    {
        var numberingFormats = new NumberingFormats(
            new NumberingFormat { NumberFormatId = CustomTextFormatId, FormatCode = "@" },
            new NumberingFormat { NumberFormatId = CustomIntegerFormatId, FormatCode = "#,##0" },
            new NumberingFormat { NumberFormatId = CustomPercentFormatId, FormatCode = "0.0%" })
        { Count = 3U };

        // Fonts:
        // 0: Segoe UI 11 Regular
        // 1: Segoe UI 11 Bold White
        // 2: Segoe UI 14 Bold White (Banner)
        // 3: Segoe UI 11 Bold Default
        // 4: Segoe UI 11.5 Bold Navy (#0F294A)
        var fonts = new Fonts(
            CreateFont(11, bold: false, colorHex: null),
            CreateFont(11, bold: true, colorHex: "FFFFFFFF"),
            CreateFont(14, bold: true, colorHex: "FFFFFFFF"),
            CreateFont(11, bold: true, colorHex: null),
            CreateFont(11.5, bold: true, colorHex: "FF0F294A"))
        { Count = 5U };

        // Fills (0 = None, 1 = Gray125 are mandatory per ECMA-376!)
        // 2: #2B579A (Details header)
        // 3: #0F294A (KPI banner)
        // 4: #F1F5F9 (KPI metadata)
        // 5: #DBEAFE (KPI section title)
        // 6: #1E3A5F (KPI table header)
        // 7: #F8FAFC (KPI zebra)
        // 8: #E2E8F0 (KPI total)
        // 9: #FEF3C7 (KPI amber highlight)
        // 10: #DCFCE7 (KPI green highlight)
        var fills = new Fills(
            new Fill(new PatternFill { PatternType = PatternValues.None }),
            new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
            CreateSolidFill("FF2B579A"),
            CreateSolidFill("FF0F294A"),
            CreateSolidFill("FFF1F5F9"),
            CreateSolidFill("FFDBEAFE"),
            CreateSolidFill("FF1E3A5F"),
            CreateSolidFill("FFF8FAFC"),
            CreateSolidFill("FFE2E8F0"),
            CreateSolidFill("FFFEF3C7"),
            CreateSolidFill("FFDCFCE7"))
        { Count = 11U };

        // Borders:
        // 0: None
        // 1: Thin #D9D9D9 (Details data)
        // 2: Thin #1F4E79 (Details header)
        // 3: Thin #CBD5E1 (KPI data/meta/highlight)
        // 4: Thin #94A3B8 (KPI total)
        // 5: Thin #93C5FD (KPI section title)
        var borders = new Borders(
            new Border(),
            CreateThinBorder("FFD9D9D9"),
            CreateThinBorder("FF1F4E79"),
            CreateThinBorder("FFCBD5E1"),
            CreateThinBorder("FF94A3B8"),
            CreateThinBorder("FF93C5FD"))
        { Count = 6U };

        var cellStyleFormats = new CellStyleFormats(
            new CellFormat { NumberFormatId = 0U, FontId = 0U, FillId = 0U, BorderId = 0U })
        { Count = 1U };

        var cellFormats = new CellFormats(
            // 0: Default
            new CellFormat { NumberFormatId = 0U, FontId = 0U, FillId = 0U, BorderId = 0U, FormatId = 0U },
            // 1: Details Header
            CreateCellFormat(CustomTextFormatId, fontId: 1, fillId: 2, borderId: 2, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 2: Details Right
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 0, borderId: 1, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: false),
            // 3: Details Right + QuotePrefix
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 0, borderId: 1, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: true),
            // 4: Details Center
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 0, borderId: 1, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 5: Details Center + QuotePrefix
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 0, borderId: 1, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: true),
            // 6: Details Right + WrapText
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 0, borderId: 1, HorizontalAlignmentValues.Right, wrapText: true, quotePrefix: false),
            // 7: Details Right + WrapText + QuotePrefix
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 0, borderId: 1, HorizontalAlignmentValues.Right, wrapText: true, quotePrefix: true),
            // 8: KPI Banner
            CreateCellFormat(CustomTextFormatId, fontId: 2, fillId: 3, borderId: 0, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 9: KPI Banner + QuotePrefix
            CreateCellFormat(CustomTextFormatId, fontId: 2, fillId: 3, borderId: 0, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: true),
            // 10: KPI Meta Label
            CreateCellFormat(CustomTextFormatId, fontId: 3, fillId: 4, borderId: 3, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: false),
            // 11: KPI Meta Value
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 4, borderId: 3, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: false),
            // 12: KPI Meta Value + QuotePrefix
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 4, borderId: 3, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: true),
            // 13: KPI Section Title
            CreateCellFormat(CustomTextFormatId, fontId: 4, fillId: 5, borderId: 5, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: false),
            // 14: KPI Table Header
            CreateCellFormat(CustomTextFormatId, fontId: 1, fillId: 6, borderId: 3, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 15: KPI Label
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 0, borderId: 3, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: false),
            // 16: KPI Label + QuotePrefix
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 0, borderId: 3, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: true),
            // 17: KPI Label Zebra
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 7, borderId: 3, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: false),
            // 18: KPI Label Zebra + QuotePrefix
            CreateCellFormat(CustomTextFormatId, fontId: 0, fillId: 7, borderId: 3, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: true),
            // 19: KPI Count
            CreateCellFormat(CustomIntegerFormatId, fontId: 0, fillId: 0, borderId: 3, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 20: KPI Count Zebra
            CreateCellFormat(CustomIntegerFormatId, fontId: 0, fillId: 7, borderId: 3, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 21: KPI Percent
            CreateCellFormat(CustomPercentFormatId, fontId: 0, fillId: 0, borderId: 3, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 22: KPI Percent Zebra
            CreateCellFormat(CustomPercentFormatId, fontId: 0, fillId: 7, borderId: 3, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 23: KPI Total Label
            CreateCellFormat(CustomTextFormatId, fontId: 3, fillId: 8, borderId: 4, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: false),
            // 24: KPI Total Count
            CreateCellFormat(CustomIntegerFormatId, fontId: 3, fillId: 8, borderId: 4, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 25: KPI Total Percent
            CreateCellFormat(CustomPercentFormatId, fontId: 3, fillId: 8, borderId: 4, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 26: KPI Amber Highlight Label
            CreateCellFormat(CustomTextFormatId, fontId: 3, fillId: 9, borderId: 3, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: false),
            // 27: KPI Amber Highlight Count
            CreateCellFormat(CustomIntegerFormatId, fontId: 3, fillId: 9, borderId: 3, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 28: KPI Amber Highlight Percent
            CreateCellFormat(CustomPercentFormatId, fontId: 3, fillId: 9, borderId: 3, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 29: KPI Green Highlight Label
            CreateCellFormat(CustomTextFormatId, fontId: 3, fillId: 10, borderId: 3, HorizontalAlignmentValues.Right, wrapText: false, quotePrefix: false),
            // 30: KPI Green Highlight Count
            CreateCellFormat(CustomIntegerFormatId, fontId: 3, fillId: 10, borderId: 3, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false),
            // 31: KPI Green Highlight Percent
            CreateCellFormat(CustomPercentFormatId, fontId: 3, fillId: 10, borderId: 3, HorizontalAlignmentValues.Center, wrapText: false, quotePrefix: false))
        { Count = 32U };

        return new Stylesheet(numberingFormats, fonts, fills, borders, cellStyleFormats, cellFormats);
    }

    private static Font CreateFont(double size, bool bold, string? colorHex)
    {
        var font = new Font();
        if (bold)
        {
            font.AppendChild(new Bold());
        }
        font.AppendChild(new FontSize { Val = size });
        if (!string.IsNullOrEmpty(colorHex))
        {
            font.AppendChild(new Color { Rgb = HexBinaryValue.FromString(colorHex) });
        }
        font.AppendChild(new FontName { Val = "Segoe UI" });
        return font;
    }

    private static Fill CreateSolidFill(string argbHex)
    {
        return new Fill(
            new PatternFill(
                new ForegroundColor { Rgb = HexBinaryValue.FromString(argbHex) })
            {
                PatternType = PatternValues.Solid
            });
    }

    private static Border CreateThinBorder(string argbHex)
    {
        return new Border(
            new LeftBorder(new Color { Rgb = HexBinaryValue.FromString(argbHex) }) { Style = BorderStyleValues.Thin },
            new RightBorder(new Color { Rgb = HexBinaryValue.FromString(argbHex) }) { Style = BorderStyleValues.Thin },
            new TopBorder(new Color { Rgb = HexBinaryValue.FromString(argbHex) }) { Style = BorderStyleValues.Thin },
            new BottomBorder(new Color { Rgb = HexBinaryValue.FromString(argbHex) }) { Style = BorderStyleValues.Thin },
            new DiagonalBorder());
    }

    private static CellFormat CreateCellFormat(
        uint numFmtId,
        uint fontId,
        uint fillId,
        uint borderId,
        HorizontalAlignmentValues horizontal,
        bool wrapText,
        bool quotePrefix)
    {
        var cf = new CellFormat
        {
            NumberFormatId = numFmtId,
            FontId = fontId,
            FillId = fillId,
            BorderId = borderId,
            FormatId = 0U,
            ApplyNumberFormat = true,
            ApplyFont = true,
            ApplyFill = fillId > 0,
            ApplyBorder = borderId > 0,
            ApplyAlignment = true
        };

        if (quotePrefix)
        {
            cf.QuotePrefix = true;
        }

        var alignment = new Alignment
        {
            Horizontal = horizontal,
            Vertical = VerticalAlignmentValues.Center
        };
        if (wrapText)
        {
            alignment.WrapText = true;
        }

        cf.AppendChild(alignment);
        return cf;
    }
}
