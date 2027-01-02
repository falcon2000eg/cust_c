using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// ينشئ ملخصاً نصياً عربياً منظّماً للشكوى جاهزاً للنسخ إلى الحافظة،
/// مع الالتزام الصارم بمصطلح «شكوى» وصيغة التاريخ yyyy/MM/dd والحفاظ الحرفي على رقم المشترك.
/// </summary>
public static class ComplaintSummaryFormatter
{
    public const int DefaultMaxSnippetLength = 240;

    public static string Format(Case caseData, int maxSnippetLength = DefaultMaxSnippetLength)
    {
        ArgumentNullException.ThrowIfNull(caseData);

        int effectiveMaxSnippet = maxSnippetLength > 20 ? maxSnippetLength : DefaultMaxSnippetLength;

        var lines = new List<string>();
        var displayNumber = CaseNumberHelper.GetDisplayNumber(caseData);
        lines.Add($"ملخص الشكوى — {displayNumber}");
        lines.Add(new string('─', 34));

        lines.Add($"اسم العميل: {SafeText(caseData.CustomerName)}");

        // Preserve SubscriberNumber verbatim (canonical or legacy non-conforming) without altering characters
        var verbatimSubscriber = string.IsNullOrWhiteSpace(caseData.SubscriberNumber)
            ? "غير محدد"
            : caseData.SubscriberNumber.Trim();
        lines.Add($"رقم المشترك: {verbatimSubscriber}");

        if (!string.IsNullOrWhiteSpace(caseData.Phone))
        {
            lines.Add($"رقم الهاتف: {caseData.Phone.Trim()}");
        }

        if (!string.IsNullOrWhiteSpace(caseData.Address))
        {
            lines.Add($"عنوان السكن: {caseData.Address.Trim()}");
        }

        var displayDate = caseData.ReceivedDate ?? caseData.CreatedDate;
        var formattedDate = DateDisplayFormatter.IsValidDisplayDate(displayDate)
            ? DateDisplayFormatter.FormatDate(displayDate)
            : "غير محدد";
        lines.Add($"تاريخ الاستلام: {formattedDate}");

        lines.Add($"التصنيف: {SafeText(caseData.Category?.CategoryName, "غير محدد")}");
        lines.Add($"حالة الشكوى: {SafeText(caseData.Status, CaseStatuses.Default)}");
        lines.Add($"الأولوية: {CasePriorities.Normalize(caseData.Priority)}");
        lines.Add($"الموظف المسؤول: {SafeText(caseData.ResponsibleEmployee?.Name, "غير محدد")}");

        if (caseData.SubscriberType.HasValue)
        {
            var activity = CaseV2ExportFormatter.FormatBusinessActivity(caseData, string.Empty);
            var typeLine = string.IsNullOrEmpty(activity)
                ? CaseV2ExportFormatter.FormatSubscriberType(caseData.SubscriberType)
                : $"{CaseV2ExportFormatter.FormatSubscriberType(caseData.SubscriberType)} ({activity})";
            lines.Add($"نوع المشترك: {typeLine}");
        }

        if (!string.IsNullOrWhiteSpace(caseData.MeterNumber) || !string.IsNullOrWhiteSpace(caseData.MeterCode?.Name))
        {
            var meterParts = new List<string>(2);
            if (!string.IsNullOrWhiteSpace(caseData.MeterNumber))
            {
                meterParts.Add($"رقم {caseData.MeterNumber.Trim()}");
            }
            if (!string.IsNullOrWhiteSpace(caseData.MeterCode?.Name))
            {
                meterParts.Add($"كود: {caseData.MeterCode.Name.Trim()}");
            }
            lines.Add($"بيانات العداد: {string.Join(" | ", meterParts)}");
        }

        if (caseData.DebtAmount.HasValue)
        {
            lines.Add($"مبلغ المديونية: {caseData.DebtAmount.Value.ToString("N2", CultureInfo.InvariantCulture)} ج.م");
        }

        if (!string.IsNullOrWhiteSpace(caseData.Title))
        {
            lines.Add($"موضوع الشكوى: {NormalizeSingleLine(caseData.Title, effectiveMaxSnippet)}");
        }

        var descriptionSnippet = NormalizeSingleLine(caseData.ProblemDescription, effectiveMaxSnippet);
        lines.Add($"وصف الشكوى: {(string.IsNullOrEmpty(descriptionSnippet) ? "غير مسجل" : descriptionSnippet)}");

        var resolutionLine = BuildResolutionSummary(caseData, effectiveMaxSnippet);
        if (!string.IsNullOrEmpty(resolutionLine))
        {
            lines.Add(resolutionLine);
        }

        AppendConditionalV2TechnicalSummaries(lines, caseData);

        lines.Add(BuildLatestCorrespondenceSummary(caseData.Correspondences, effectiveMaxSnippet));

        return string.Join(Environment.NewLine, lines);
    }

    private static void AppendConditionalV2TechnicalSummaries(List<string> lines, Case caseData)
    {
        var today = DateTime.Today;
        var faultsSummary = CaseV2ExportFormatter.BuildMeterFaultsOneLineSummary(caseData, today, string.Empty);
        if (!string.IsNullOrEmpty(faultsSummary))
        {
            lines.Add($"أعطال العداد: {faultsSummary}");
        }

        var readingErrorSummary = CaseV2ExportFormatter.BuildReadingErrorOneLineSummary(caseData, string.Empty);
        if (!string.IsNullOrEmpty(readingErrorSummary))
        {
            lines.Add($"خطأ القراءة: {readingErrorSummary}");
        }

        var tamperingSummary = CaseV2ExportFormatter.BuildTamperingOneLineSummary(caseData, string.Empty);
        if (!string.IsNullOrEmpty(tamperingSummary))
        {
            lines.Add($"العبث بالعداد: {tamperingSummary}");
        }

        var transferSummary = CaseV2ExportFormatter.BuildTransferOneLineSummary(caseData, string.Empty);
        if (!string.IsNullOrEmpty(transferSummary))
        {
            lines.Add($"نقل المشترك: {transferSummary}");
        }

        var activeActionsCount = CaseV2ExportFormatter.FormatActiveCaseActions(caseData).Count;
        if (activeActionsCount > 0)
        {
            lines.Add($"الإجراءات الزمنية المسجلة: {activeActionsCount.ToString(CultureInfo.InvariantCulture)}");
        }
    }

    private static string BuildResolutionSummary(Case caseData, int maxSnippetLength)
    {
        var parts = new List<string>();

        if (DateDisplayFormatter.IsValidDisplayDate(caseData.SolvedDate))
        {
            var solvedByText = !string.IsNullOrWhiteSpace(caseData.SolvedBy?.Name)
                ? $" بواسطة {caseData.SolvedBy.Name.Trim()}"
                : string.Empty;
            parts.Add($"تاريخ الحل: {DateDisplayFormatter.FormatDate(caseData.SolvedDate)}{solvedByText}");
        }

        var actionsSnippet = NormalizeSingleLine(caseData.ActionsTaken, maxSnippetLength);
        if (!string.IsNullOrEmpty(actionsSnippet))
        {
            parts.Add(actionsSnippet);
        }

        if (parts.Count == 0)
        {
            return string.Empty;
        }

        return $"الإجراءات / الحل: {string.Join(" — ", parts)}";
    }

    private static string BuildLatestCorrespondenceSummary(
        IEnumerable<Correspondence>? correspondences,
        int maxSnippetLength)
    {
        if (correspondences == null)
        {
            return "آخر مراسلة: لا توجد مراسلات مسجلة";
        }

        var latest = correspondences
            .Where(c => !c.IsDeleted)
            .OrderByDescending(c => c.SentDate)
            .ThenByDescending(c => c.Id)
            .FirstOrDefault();

        if (latest == null)
        {
            return "آخر مراسلة: لا توجد مراسلات مسجلة";
        }

        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(latest.YearlySequenceNumber))
        {
            parts.Add($"رقم {latest.YearlySequenceNumber.Trim()}");
        }

        if (DateDisplayFormatter.IsValidDisplayDate(latest.SentDate))
        {
            parts.Add($"بتاريخ {DateDisplayFormatter.FormatDate(latest.SentDate)}");
        }

        var summaryText = !string.IsNullOrWhiteSpace(latest.Subject)
            ? NormalizeSingleLine(latest.Subject, Math.Min(120, maxSnippetLength))
            : NormalizeSingleLine(latest.MessageContent, Math.Min(120, maxSnippetLength));

        if (!string.IsNullOrEmpty(summaryText))
        {
            parts.Add(summaryText);
        }

        string replyStatus;
        if (latest.IsReplyRecorded)
        {
            replyStatus = DateDisplayFormatter.IsValidDisplayDate(latest.ResponseDate)
                ? $"تم الرد ({DateDisplayFormatter.FormatDate(latest.ResponseDate)})"
                : "تم الرد";
        }
        else if (latest.RequiresReply)
        {
            replyStatus = DateDisplayFormatter.IsValidDisplayDate(latest.ExpectedReplyDate)
                ? $"بانتظار الرد (متوقع: {DateDisplayFormatter.FormatDate(latest.ExpectedReplyDate)})"
                : "بانتظار الرد";
        }
        else
        {
            replyStatus = "لا تحتاج رد";
        }

        parts.Add(replyStatus);
        return $"آخر مراسلة: {string.Join(" | ", parts)}";
    }

    private static string SafeText(string? value, string fallback = "—")
    {
        return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
    }

    private static string NormalizeSingleLine(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(Math.Min(value.Length, maxLength + 4));
        bool previousWhitespace = false;

        foreach (char c in value.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                if (!previousWhitespace)
                {
                    sb.Append(' ');
                    previousWhitespace = true;
                }
            }
            else
            {
                sb.Append(c);
                previousWhitespace = false;
            }
        }

        var normalized = sb.ToString().Trim();
        if (normalized.Length <= maxLength)
        {
            return normalized;
        }

        return normalized[..Math.Max(1, maxLength - 1)].TrimEnd() + "…";
    }
}
