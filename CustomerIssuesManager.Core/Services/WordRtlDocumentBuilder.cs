using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// أداة داخلية مساعدة لبناء مستندات Word (.docx) عربية RTL متوافقة مع OOXML
/// باستخدام DocumentFormat.OpenXml بدون أي اعتماد على Microsoft Word COM أو WPF.
/// </summary>
internal static class WordRtlDocumentBuilder
{
    internal const string DefaultArabicFont = "Segoe UI";
    internal const string DefaultMonoFont = "Consolas";

    internal const string ColorNavy = "0F294A";
    internal const string ColorNavyMedium = "1E3A5F";
    internal const string ColorPrimary = "1D4ED8";
    internal const string ColorText = "0F172A";
    internal const string ColorSecondary = "334155";
    internal const string ColorMuted = "475569";
    internal const string ColorBorder = "CBD5E1";
    internal const string ColorLabelBg = "F1F5F9";
    internal const string ColorZebraBg = "F8FAFC";
    internal const string ColorCalloutBg = "EFF6FF";
    internal const string ColorWhite = "FFFFFF";

    internal readonly record struct TextSegment(string Text, bool IsLtr = false, bool Bold = false, string? ColorHex = null, int? HalfPoints = null, string? FontName = null);

    internal static string CreateSameDirectoryTempPath(string targetFullPath)
    {
        var directory = Path.GetDirectoryName(targetFullPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var baseDir = string.IsNullOrWhiteSpace(directory) ? AppContext.BaseDirectory : directory;
        return Path.Combine(baseDir, $".{Path.GetFileName(targetFullPath)}.{Guid.NewGuid():N}.tmp");
    }

    internal static void TryDeleteFileQuietly(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Best-effort cleanup of temp file
        }
    }

    internal static string EnsureDocxExtension(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return string.Equals(Path.GetExtension(filePath), ".docx", StringComparison.OrdinalIgnoreCase)
            ? filePath
            : filePath + ".docx";
    }

    internal static void WriteAtomicDocx(
        string filePath,
        Action<WordprocessingDocument> buildAction,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentNullException.ThrowIfNull(buildAction);
        cancellationToken.ThrowIfCancellationRequested();

        var targetFullPath = Path.GetFullPath(EnsureDocxExtension(filePath));
        var tempPath = CreateSameDirectoryTempPath(targetFullPath);
        var movedToTarget = false;

        try
        {
            using (var tempStream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                using (var document = WordprocessingDocument.Create(tempStream, WordprocessingDocumentType.Document))
                {
                    buildAction(document);
                    document.Save();
                }

                tempStream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            File.Move(tempPath, targetFullPath, overwrite: true);
            movedToTarget = true;
        }
        finally
        {
            if (!movedToTarget)
            {
                TryDeleteFileQuietly(tempPath);
            }
        }
    }

    internal static (MainDocumentPart MainPart, Body Body) InitializeRtlDocument(
        WordprocessingDocument document,
        string headerTitle,
        DateTime generatedAt,
        bool landscape = false)
    {
        var mainPart = document.AddMainDocumentPart();
        mainPart.Document = new Document();
        var body = mainPart.Document.AppendChild(new Body());

        // Document settings (Arabic RTL bidi compatibility)
        var settingsPart = mainPart.AddNewPart<DocumentSettingsPart>();
        settingsPart.Settings = new Settings(
            new Compatibility(),
            new ThemeFontLanguages { Val = "en-US", Bidi = "ar-EG" });

        // Base Normal style configured with Arabic RTL defaults
        var stylesPart = mainPart.AddNewPart<StyleDefinitionsPart>();
        stylesPart.Styles = new Styles(
            new DocDefaults(
                new RunPropertiesDefault(
                    new RunPropertiesBaseStyle(
                        new RunFonts
                        {
                            Ascii = DefaultArabicFont,
                            HighAnsi = DefaultArabicFont,
                            ComplexScript = DefaultArabicFont,
                            EastAsia = DefaultArabicFont
                        },
                        new FontSize { Val = "21" },
                        new FontSizeComplexScript { Val = "21" },
                        new Languages { Val = "en-US", Bidi = "ar-EG" })),
                new ParagraphPropertiesDefault(
                    new ParagraphPropertiesBaseStyle(
                        new BiDi(),
                        new SpacingBetweenLines { After = "80", Line = "260", LineRule = LineSpacingRuleValues.Auto }))));

        // Header part
        var headerPart = mainPart.AddNewPart<HeaderPart>();
        var headerRelId = mainPart.GetIdOfPart(headerPart);
        headerPart.Header = BuildHeader(headerTitle);
        headerPart.Header.Save();

        // Footer part with dynamic PAGE / NUMPAGES fields
        var footerPart = mainPart.AddNewPart<FooterPart>();
        var footerRelId = mainPart.GetIdOfPart(footerPart);
        footerPart.Footer = BuildFooter(generatedAt);
        footerPart.Footer.Save();

        // Attach SectionProperties at end of Body (callers insert before SectionProperties or append and we place at end)
        var sectionProps = CreateSectionProperties(headerRelId, footerRelId, landscape);
        body.AppendChild(sectionProps);

        return (mainPart, body);
    }

    internal static void AppendToBody(Body body, OpenXmlElement element)
    {
        var sectPr = body.Elements<SectionProperties>().LastOrDefault();
        if (sectPr != null)
        {
            body.InsertBefore(element, sectPr);
        }
        else
        {
            body.AppendChild(element);
        }
    }

    internal static SectionProperties CreateSectionProperties(string headerRelId, string footerRelId, bool landscape)
    {
        var pageSize = landscape
            ? new PageSize { Width = 16838U, Height = 11906U, Orient = PageOrientationValues.Landscape }
            : new PageSize { Width = 11906U, Height = 16838U };

        return new SectionProperties(
            new HeaderReference { Type = HeaderFooterValues.Default, Id = headerRelId },
            new FooterReference { Type = HeaderFooterValues.Default, Id = footerRelId },
            pageSize,
            new PageMargin
            {
                Top = 960,
                Right = 960U,
                Bottom = 960,
                Left = 960U,
                Header = 480U,
                Footer = 480U,
                Gutter = 0U
            },
            new BiDi());
    }

    private static Header BuildHeader(string headerTitle)
    {
        var pPr = new ParagraphProperties(
            new ParagraphBorders(
                new BottomBorder { Val = BorderValues.Single, Size = 6U, Space = 4U, Color = ColorBorder }),
            new BiDi(),
            new SpacingBetweenLines { Before = "0", After = "60" },
            new Justification { Val = JustificationValues.Left });

        var paragraph = new Paragraph(pPr);
        paragraph.AppendChild(CreateRun($"نظام إدارة شكاوى العملاء — {Sanitize(headerTitle)}", isLtr: false, bold: true, colorHex: ColorMuted, halfPoints: 18));
        return new Header(paragraph);
    }

    private static Footer BuildFooter(DateTime generatedAt)
    {
        var pPr = new ParagraphProperties(
            new ParagraphBorders(
                new TopBorder { Val = BorderValues.Single, Size = 6U, Space = 4U, Color = ColorBorder }),
            new BiDi(),
            new SpacingBetweenLines { Before = "60", After = "0" },
            new Justification { Val = JustificationValues.Center });

        var paragraph = new Paragraph(pPr);
        paragraph.AppendChild(CreateRun("صفحة ", isLtr: false, bold: false, colorHex: ColorMuted, halfPoints: 17));
        AppendFieldRuns(paragraph, "PAGE", 17, ColorMuted);
        paragraph.AppendChild(CreateRun(" من ", isLtr: false, bold: false, colorHex: ColorMuted, halfPoints: 17));
        AppendFieldRuns(paragraph, "NUMPAGES", 17, ColorMuted);
        paragraph.AppendChild(CreateRun("   |   تاريخ التوليد: ", isLtr: false, bold: false, colorHex: ColorMuted, halfPoints: 17));
        paragraph.AppendChild(CreateRun(DateDisplayFormatter.FormatDateTime(generatedAt), isLtr: true, bold: false, colorHex: ColorMuted, halfPoints: 17));
        return new Footer(paragraph);
    }

    private static void AppendFieldRuns(Paragraph paragraph, string fieldName, int halfPoints, string colorHex)
    {
        paragraph.AppendChild(new Run(
            CreateRunProperties(isLtr: true, bold: false, colorHex: colorHex, halfPoints: halfPoints),
            new FieldChar { FieldCharType = FieldCharValues.Begin }));

        paragraph.AppendChild(new Run(
            CreateRunProperties(isLtr: true, bold: false, colorHex: colorHex, halfPoints: halfPoints),
            new FieldCode($" {fieldName} ") { Space = SpaceProcessingModeValues.Preserve }));

        paragraph.AppendChild(new Run(
            CreateRunProperties(isLtr: true, bold: false, colorHex: colorHex, halfPoints: halfPoints),
            new FieldChar { FieldCharType = FieldCharValues.Separate }));

        paragraph.AppendChild(new Run(
            CreateRunProperties(isLtr: true, bold: false, colorHex: colorHex, halfPoints: halfPoints),
            new Text("1") { Space = SpaceProcessingModeValues.Preserve }));

        paragraph.AppendChild(new Run(
            CreateRunProperties(isLtr: true, bold: false, colorHex: colorHex, halfPoints: halfPoints),
            new FieldChar { FieldCharType = FieldCharValues.End }));
    }

    internal static RunProperties CreateRunProperties(
        bool isLtr,
        bool bold = false,
        string colorHex = ColorText,
        int halfPoints = 21,
        string? fontName = null)
    {
        var font = string.IsNullOrWhiteSpace(fontName) ? DefaultArabicFont : fontName;
        var rPr = new RunProperties();
        rPr.AppendChild(new RunFonts
        {
            Ascii = font,
            HighAnsi = font,
            ComplexScript = DefaultArabicFont,
            EastAsia = font
        });

        if (bold)
        {
            rPr.AppendChild(new Bold());
            rPr.AppendChild(new BoldComplexScript());
        }

        rPr.AppendChild(new Color { Val = colorHex });
        rPr.AppendChild(new FontSize { Val = halfPoints.ToString(CultureInfo.InvariantCulture) });
        rPr.AppendChild(new FontSizeComplexScript { Val = halfPoints.ToString(CultureInfo.InvariantCulture) });
        rPr.AppendChild(isLtr ? new RightToLeftText { Val = false } : new RightToLeftText());
        rPr.AppendChild(new Languages { Val = "en-US", Bidi = "ar-EG" });
        return rPr;
    }

    internal static Run CreateRun(
        string? text,
        bool isLtr = false,
        bool bold = false,
        string colorHex = ColorText,
        int halfPoints = 21,
        string? fontName = null)
    {
        var sanitized = Sanitize(text);
        var run = new Run(CreateRunProperties(isLtr, bold, colorHex, halfPoints, fontName));
        var lines = sanitized.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                run.AppendChild(new Break());
            }

            run.AppendChild(new Text(lines[i]) { Space = SpaceProcessingModeValues.Preserve });
        }

        return run;
    }

    internal static Paragraph CreateBannerParagraph(string title, string? subtitle = null)
    {
        var pPr = new ParagraphProperties(
            new KeepNext(),
            new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = ColorNavy },
            new BiDi(),
            new SpacingBetweenLines { Before = "0", After = "140", Line = "280", LineRule = LineSpacingRuleValues.Auto },
            new Indentation { Left = "120", Right = "120" },
            new Justification { Val = JustificationValues.Left });

        var p = new Paragraph(pPr);
        p.AppendChild(CreateRun(title, isLtr: false, bold: true, colorHex: ColorWhite, halfPoints: 30));

        if (!string.IsNullOrWhiteSpace(subtitle))
        {
            p.AppendChild(new Run(CreateRunProperties(isLtr: false, bold: false, colorHex: "E2E8F0", halfPoints: 20), new Break()));
            p.AppendChild(CreateRun(subtitle, isLtr: false, bold: false, colorHex: "E2E8F0", halfPoints: 20));
        }

        return p;
    }

    internal static Paragraph CreateSectionHeading(string title)
    {
        var pPr = new ParagraphProperties(
            new KeepNext(),
            new ParagraphBorders(
                new BottomBorder { Val = BorderValues.Single, Size = 10U, Space = 4U, Color = ColorPrimary }),
            new BiDi(),
            new SpacingBetweenLines { Before = "180", After = "90" },
            new Justification { Val = JustificationValues.Left });

        var p = new Paragraph(pPr);
        p.AppendChild(CreateRun(title, isLtr: false, bold: true, colorHex: ColorNavy, halfPoints: 25));
        return p;
    }

    internal static Paragraph CreateBodyParagraph(
        string text,
        bool isLtr = false,
        bool bold = false,
        string colorHex = ColorText,
        int halfPoints = 21,
        bool centered = false,
        string spaceBefore = "40",
        string spaceAfter = "80",
        string? shadingHex = null)
    {
        var pPr = new ParagraphProperties();
        if (!string.IsNullOrWhiteSpace(shadingHex))
        {
            pPr.AppendChild(new ParagraphBorders(
                new TopBorder { Val = BorderValues.Single, Size = 4U, Space = 6U, Color = ColorBorder },
                new LeftBorder { Val = BorderValues.Single, Size = 4U, Space = 8U, Color = ColorBorder },
                new BottomBorder { Val = BorderValues.Single, Size = 4U, Space = 6U, Color = ColorBorder },
                new RightBorder { Val = BorderValues.Single, Size = 12U, Space = 8U, Color = ColorPrimary }));
            pPr.AppendChild(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = shadingHex });
        }

        pPr.AppendChild(new BiDi());
        pPr.AppendChild(new SpacingBetweenLines { Before = spaceBefore, After = spaceAfter, Line = "260", LineRule = LineSpacingRuleValues.Auto });
        pPr.AppendChild(new Justification { Val = centered ? JustificationValues.Center : JustificationValues.Left });

        return new Paragraph(pPr, CreateRun(text, isLtr, bold, colorHex, halfPoints));
    }

    internal static Paragraph CreateMixedParagraph(
        IEnumerable<TextSegment> segments,
        bool centered = false,
        string spaceBefore = "40",
        string spaceAfter = "80")
    {
        var pPr = new ParagraphProperties(
            new BiDi(),
            new SpacingBetweenLines { Before = spaceBefore, After = spaceAfter, Line = "260", LineRule = LineSpacingRuleValues.Auto },
            new Justification { Val = centered ? JustificationValues.Center : JustificationValues.Left });

        var p = new Paragraph(pPr);
        foreach (var seg in segments)
        {
            p.AppendChild(CreateRun(
                seg.Text,
                isLtr: seg.IsLtr,
                bold: seg.Bold,
                colorHex: seg.ColorHex ?? ColorText,
                halfPoints: seg.HalfPoints ?? 21,
                fontName: seg.FontName));
        }

        return p;
    }

    internal static Table CreateRtlTable()
    {
        var tblPr = new TableProperties(
            new BiDiVisual(),
            new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
            new TableBorders(
                new TopBorder { Val = BorderValues.Single, Size = 6U, Space = 0U, Color = ColorBorder },
                new LeftBorder { Val = BorderValues.Single, Size = 6U, Space = 0U, Color = ColorBorder },
                new BottomBorder { Val = BorderValues.Single, Size = 6U, Space = 0U, Color = ColorBorder },
                new RightBorder { Val = BorderValues.Single, Size = 6U, Space = 0U, Color = ColorBorder },
                new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4U, Space = 0U, Color = ColorBorder },
                new InsideVerticalBorder { Val = BorderValues.Single, Size = 4U, Space = 0U, Color = ColorBorder }),
            new TableCellMarginDefault(
                new TopMargin { Width = "80", Type = TableWidthUnitValues.Dxa },
                new TableCellLeftMargin { Width = 110, Type = TableWidthValues.Dxa },
                new BottomMargin { Width = "80", Type = TableWidthUnitValues.Dxa },
                new TableCellRightMargin { Width = 110, Type = TableWidthValues.Dxa }));

        return new Table(tblPr, new TableGrid());
    }

    internal static TableRow CreateTableRow(bool isHeader, params TableCell[] cells)
    {
        var trPr = new TableRowProperties(new CantSplit());
        if (isHeader)
        {
            trPr.AppendChild(new TableHeader());
        }

        var row = new TableRow(trPr);
        foreach (var cell in cells)
        {
            row.AppendChild(cell);
        }

        return row;
    }

    internal static TableCell CreateTableCell(
        string? text,
        int widthPct = 0,
        bool isHeader = false,
        bool isLabel = false,
        bool isLtr = false,
        bool centered = false,
        string? backgroundHex = null,
        int gridSpan = 1,
        int halfPoints = 19,
        string? fontName = null)
    {
        var tcPr = new TableCellProperties();
        if (widthPct > 0)
        {
            tcPr.AppendChild(new TableCellWidth { Width = (widthPct * 50).ToString(CultureInfo.InvariantCulture), Type = TableWidthUnitValues.Pct });
        }

        if (gridSpan > 1)
        {
            tcPr.AppendChild(new GridSpan { Val = gridSpan });
        }

        var fill = backgroundHex ?? (isHeader ? ColorNavyMedium : isLabel ? ColorLabelBg : null);
        if (!string.IsNullOrWhiteSpace(fill))
        {
            tcPr.AppendChild(new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = fill });
        }

        tcPr.AppendChild(new TableCellVerticalAlignment { Val = TableVerticalAlignmentValues.Center });

        var colorHex = isHeader ? ColorWhite : isLabel ? ColorNavy : ColorText;
        var bold = isHeader || isLabel;

        var pPr = new ParagraphProperties(
            new BiDi(),
            new SpacingBetweenLines { Before = "20", After = "20", Line = "240", LineRule = LineSpacingRuleValues.Auto },
            new Justification { Val = (centered || isHeader) ? JustificationValues.Center : JustificationValues.Left });

        var p = new Paragraph(pPr, CreateRun(text, isLtr, bold, colorHex, halfPoints, fontName));
        return new TableCell(tcPr, p);
    }

    internal static string Sanitize(string? value) => CaseExportService.SanitizeXmlString(value);

    internal static string SafeText(string? value, string fallback = "—")
    {
        var cleaned = Sanitize(value).Trim();
        return string.IsNullOrEmpty(cleaned) ? fallback : cleaned;
    }
}
