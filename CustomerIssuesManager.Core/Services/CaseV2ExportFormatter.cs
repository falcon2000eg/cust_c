using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// مساعد داخلي موحّد لتنسيق حقول v2.0 (نوع المشترك، النشاط التجاري، بيانات العداد، التفاصيل الفنية،
/// والسجل الزمني للإجراءات) عبر جميع مخارج الطباعة والتقارير والتصدير (Word / Print / PDF / Excel / CSV / Summary).
/// يفلتر السجلات المحذوفة مؤقتاً (!IsDeleted) دفاعياً ويعيد استخدام حاسبات Core الآمنة من انحراف الساعة (AUD-011).
/// </summary>
internal static class CaseV2ExportFormatter
{
    internal sealed record FormattedMeterFaultRow(
        string FaultTypeName,
        string StartDate,
        string ReturnDateOrOngoing,
        string BillingPeriod,
        string DaysDisplay,
        string Notes,
        bool IsOngoing,
        int Days);

    internal sealed record FormattedReadingErrorInfo(
        string WrongReading,
        string CorrectReading,
        string Difference,
        string Direction,
        string CausedBy,
        string StartDate,
        string CorrectDate,
        string Duration,
        string HandlingNotes);

    internal sealed record FormattedTamperingInfo(
        string TamperingTypeName,
        string DetectedDate,
        string Details);

    internal sealed record FormattedTransferInfo(
        string TransferredSubscriberNumber,
        string PreviousCustomerName,
        string PreviousContractDate,
        string NewCustomerName,
        string NewContractDate,
        string TransferDate,
        string ActualConsumptionStartDate,
        string Notes);

    internal sealed record FormattedCaseActionRow(
        string ActionDate,
        string ActionType,
        string PerformedByName,
        string Notes);

    internal static string FormatSubscriberType(int? subscriberType, string emptyFallback = "—")
    {
        if (!subscriberType.HasValue)
        {
            return emptyFallback;
        }

        return SubscriberTypes.GetArabicDisplayName(subscriberType);
    }

    internal static string FormatBusinessActivity(Case caseData, string emptyFallback = "—")
    {
        ArgumentNullException.ThrowIfNull(caseData);
        if (caseData.SubscriberType != SubscriberTypes.Commercial)
        {
            return emptyFallback;
        }

        var name = caseData.BusinessActivity?.Name?.Trim();
        return string.IsNullOrWhiteSpace(name) ? emptyFallback : name;
    }

    internal static string FormatMeterNumber(string? meterNumber, string emptyFallback = "—")
    {
        var trimmed = meterNumber?.Trim();
        return string.IsNullOrWhiteSpace(trimmed) ? emptyFallback : trimmed;
    }

    internal static string FormatMeterCode(Case caseData, string emptyFallback = "—")
    {
        ArgumentNullException.ThrowIfNull(caseData);
        var name = caseData.MeterCode?.Name?.Trim();
        return string.IsNullOrWhiteSpace(name) ? emptyFallback : name;
    }

    internal static bool HasAnySubscriberOrMeterV2Fields(Case caseData)
    {
        ArgumentNullException.ThrowIfNull(caseData);
        return caseData.SubscriberType.HasValue ||
               !string.IsNullOrWhiteSpace(caseData.BusinessActivity?.Name) ||
               !string.IsNullOrWhiteSpace(caseData.MeterNumber) ||
               !string.IsNullOrWhiteSpace(caseData.MeterCode?.Name);
    }

    internal static IReadOnlyList<CaseMeterFault> GetActiveMeterFaults(Case caseData)
    {
        ArgumentNullException.ThrowIfNull(caseData);
        if (caseData.MeterFaults == null || caseData.MeterFaults.Count == 0)
        {
            return Array.Empty<CaseMeterFault>();
        }

        return caseData.MeterFaults
            .Where(f => f != null && !f.IsDeleted)
            .OrderBy(f => f.FaultStartDate)
            .ThenBy(f => f.Id)
            .ToList();
    }

    internal static IReadOnlyList<FormattedMeterFaultRow> FormatMeterFaults(Case caseData, DateTime referenceToday)
    {
        var activeFaults = GetActiveMeterFaults(caseData);
        if (activeFaults.Count == 0)
        {
            return Array.Empty<FormattedMeterFaultRow>();
        }

        var rows = new List<FormattedMeterFaultRow>(activeFaults.Count);
        foreach (var fault in activeFaults)
        {
            int days = CaseMeterFaultCalculator.ComputeFaultDaysSafe(fault.FaultStartDate, fault.MeterReturnDate, referenceToday);
            bool isOngoing = !fault.MeterReturnDate.HasValue;
            string faultTypeName = !string.IsNullOrWhiteSpace(fault.FaultType?.Name)
                ? fault.FaultType!.Name.Trim()
                : $"نوع عطل #{fault.FaultTypeId}";

            string startDate = DateDisplayFormatter.FormatDate(fault.FaultStartDate, "—");
            string returnDisplay = isOngoing
                ? CaseMeterFaultDto.OngoingDisplay
                : DateDisplayFormatter.FormatDate(fault.MeterReturnDate, "—");

            string billingFrom = DateDisplayFormatter.FormatDate(fault.BillingPeriodFrom, string.Empty);
            string billingTo = DateDisplayFormatter.FormatDate(fault.BillingPeriodTo, string.Empty);
            string billingPeriod = (!string.IsNullOrEmpty(billingFrom) || !string.IsNullOrEmpty(billingTo))
                ? $"{(string.IsNullOrEmpty(billingFrom) ? "—" : billingFrom)} إلى {(string.IsNullOrEmpty(billingTo) ? "—" : billingTo)}"
                : "—";

            string daysDisplay = isOngoing
                ? $"{days.ToString(CultureInfo.InvariantCulture)} يوم ({CaseMeterFaultDto.OngoingDisplay})"
                : $"{days.ToString(CultureInfo.InvariantCulture)} يوم";

            string notes = string.IsNullOrWhiteSpace(fault.Notes) ? "—" : fault.Notes.Trim();

            rows.Add(new FormattedMeterFaultRow(
                faultTypeName,
                startDate,
                returnDisplay,
                billingPeriod,
                daysDisplay,
                notes,
                isOngoing,
                days));
        }

        return rows;
    }

    internal static FormattedReadingErrorInfo? FormatReadingError(Case caseData)
    {
        ArgumentNullException.ThrowIfNull(caseData);
        var err = caseData.MeterReadingError;
        if (err == null)
        {
            return null;
        }

        string difference;
        string direction;
        string duration;
        try
        {
            var calc = MeterReadingErrorCalculator.Calculate(
                err.WrongReading,
                err.CorrectReading,
                err.ErrorStartDate,
                err.CorrectReadingDate);
            difference = FormatDecimal(calc.AbsoluteDifference);
            direction = calc.DirectionDisplayArabic;
            duration = calc.DurationDisplayArabic;
        }
        catch (ArgumentException)
        {
            difference = FormatDecimal(Math.Abs(err.WrongReading - err.CorrectReading));
            direction = MeterReadingErrorCalculator.GetDirectionArabicLabel(
                MeterReadingErrorCalculator.DetermineDirection(err.WrongReading, err.CorrectReading));
            duration = "—";
        }

        return new FormattedReadingErrorInfo(
            WrongReading: FormatDecimal(err.WrongReading),
            CorrectReading: FormatDecimal(err.CorrectReading),
            Difference: difference,
            Direction: direction,
            CausedBy: string.IsNullOrWhiteSpace(err.CausedBy) ? "—" : err.CausedBy.Trim(),
            StartDate: DateDisplayFormatter.FormatDate(err.ErrorStartDate, "—"),
            CorrectDate: DateDisplayFormatter.FormatDate(err.CorrectReadingDate, "—"),
            Duration: duration,
            HandlingNotes: string.IsNullOrWhiteSpace(err.ConsumptionDifferenceHandling) ? "—" : err.ConsumptionDifferenceHandling.Trim());
    }

    internal static FormattedTamperingInfo? FormatTampering(Case caseData)
    {
        ArgumentNullException.ThrowIfNull(caseData);
        var tampering = caseData.MeterTampering;
        if (tampering == null)
        {
            return null;
        }

        string typeName = !string.IsNullOrWhiteSpace(tampering.TamperingType?.Name)
            ? tampering.TamperingType!.Name.Trim()
            : $"نوع عبث #{tampering.TamperingTypeId}";

        return new FormattedTamperingInfo(
            TamperingTypeName: typeName,
            DetectedDate: DateDisplayFormatter.FormatDate(tampering.DetectedDate, "—"),
            Details: string.IsNullOrWhiteSpace(tampering.Details) ? "—" : tampering.Details.Trim());
    }

    internal static FormattedTransferInfo? FormatTransfer(Case caseData)
    {
        ArgumentNullException.ThrowIfNull(caseData);
        var transfer = caseData.SubscriberTransfer;
        if (transfer == null)
        {
            return null;
        }

        var subDisplay = SubscriberNumberFormatter.FormatForDisplay(transfer.SubscriberNumber);
        return new FormattedTransferInfo(
            TransferredSubscriberNumber: string.IsNullOrWhiteSpace(subDisplay) ? "—" : subDisplay,
            PreviousCustomerName: string.IsNullOrWhiteSpace(transfer.PreviousCustomerName) ? "—" : transfer.PreviousCustomerName.Trim(),
            PreviousContractDate: DateDisplayFormatter.FormatDate(transfer.PreviousContractDate, "—"),
            NewCustomerName: string.IsNullOrWhiteSpace(transfer.NewCustomerName) ? "—" : transfer.NewCustomerName.Trim(),
            NewContractDate: DateDisplayFormatter.FormatDate(transfer.NewContractDate, "—"),
            TransferDate: DateDisplayFormatter.FormatDate(transfer.TransferDate, "—"),
            ActualConsumptionStartDate: DateDisplayFormatter.FormatDate(transfer.ActualGasConsumptionStartDate, "—"),
            Notes: string.IsNullOrWhiteSpace(transfer.Notes) ? "—" : transfer.Notes.Trim());
    }

    internal static IReadOnlyList<FormattedCaseActionRow> FormatActiveCaseActions(Case caseData)
    {
        ArgumentNullException.ThrowIfNull(caseData);
        if (caseData.CaseActions == null || caseData.CaseActions.Count == 0)
        {
            return Array.Empty<FormattedCaseActionRow>();
        }

        var activeActions = caseData.CaseActions
            .Where(a => a != null && !a.IsDeleted)
            .OrderBy(a => a.ActionDate)
            .ThenBy(a => a.Id)
            .ToList();

        if (activeActions.Count == 0)
        {
            return Array.Empty<FormattedCaseActionRow>();
        }

        var rows = new List<FormattedCaseActionRow>(activeActions.Count);
        foreach (var action in activeActions)
        {
            rows.Add(new FormattedCaseActionRow(
                ActionDate: DateDisplayFormatter.FormatDate(action.ActionDate, "—"),
                ActionType: string.IsNullOrWhiteSpace(action.ActionType) ? "—" : action.ActionType.Trim(),
                PerformedByName: string.IsNullOrWhiteSpace(action.PerformedBy?.Name) ? "غير محدد" : action.PerformedBy!.Name.Trim(),
                Notes: string.IsNullOrWhiteSpace(action.Notes) ? "—" : action.Notes.Trim()));
        }

        return rows;
    }

    internal static string BuildMeterFaultsOneLineSummary(Case caseData, DateTime referenceToday, string emptyFallback = "—")
    {
        var faults = FormatMeterFaults(caseData, referenceToday);
        if (faults.Count == 0)
        {
            return emptyFallback;
        }

        int totalDays = faults.Sum(f => f.Days);
        bool hasOngoing = faults.Any(f => f.IsOngoing);
        string ongoingText = hasOngoing ? " (يوجد عطل مستمر)" : string.Empty;
        return $"{faults.Count.ToString(CultureInfo.InvariantCulture)} فترة عطل — إجمالي {totalDays.ToString(CultureInfo.InvariantCulture)} يوم{ongoingText}";
    }

    internal static string BuildReadingErrorOneLineSummary(Case caseData, string emptyFallback = "—")
    {
        var info = FormatReadingError(caseData);
        if (info == null)
        {
            return emptyFallback;
        }

        return $"خاطئة: {info.WrongReading} / صحيحة: {info.CorrectReading} | الفرق: {info.Difference} ({info.Direction}) | المدة: {info.Duration}";
    }

    internal static string BuildTamperingOneLineSummary(Case caseData, string emptyFallback = "—")
    {
        var info = FormatTampering(caseData);
        if (info == null)
        {
            return emptyFallback;
        }

        return $"{info.TamperingTypeName} — تاريخ الضبط: {info.DetectedDate}";
    }

    internal static string BuildTransferOneLineSummary(Case caseData, string emptyFallback = "—")
    {
        var info = FormatTransfer(caseData);
        if (info == null)
        {
            return emptyFallback;
        }

        return $"من {info.PreviousCustomerName} إلى {info.NewCustomerName} — رقم المشترك: {info.TransferredSubscriberNumber} (تاريخ النقل: {info.TransferDate})";
    }

    internal static string FormatDecimal(decimal value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);
}
