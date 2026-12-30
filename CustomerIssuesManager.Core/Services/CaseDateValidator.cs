using System;

namespace CustomerIssuesManager.Core.Services;

public readonly struct DateValidationResult
{
    public bool IsValid { get; }
    public string? ErrorMessage { get; }

    private DateValidationResult(bool isValid, string? errorMessage)
    {
        IsValid = isValid;
        ErrorMessage = errorMessage;
    }

    public static DateValidationResult Valid() => new(true, null);
    public static DateValidationResult Invalid(string errorMessage) => new(false, errorMessage);
}

/// <summary>
/// مدقق موحد للتواريخ يمنع اختيار تواريخ مستقبلية (بعد التاريخ المحلي لليوم)
/// مع مقارنة تقويمية صافية (.Date) بدون أخطاء فروق التوقيت واحترام القيم القديمة غير المعدّلة.
/// </summary>
public static class CaseDateValidator
{
    public static DateValidationResult ValidateNotFutureDate(
        DateTime? value,
        string fieldDisplayName,
        DateTime? originalStoredValue = null,
        DateTime? today = null)
    {
        if (!value.HasValue)
        {
            return DateValidationResult.Valid();
        }

        var candidateDate = value.Value.Date;

        // Ignore sentinel/uninitialized legacy dates (handled separately by required checks)
        if (candidateDate == DateTime.MinValue || candidateDate.Year <= 1)
        {
            return DateValidationResult.Valid();
        }

        // Preserve untouched legacy stored future dates when editing unrelated fields
        if (originalStoredValue.HasValue &&
            originalStoredValue.Value != DateTime.MinValue &&
            originalStoredValue.Value.Year > 1 &&
            candidateDate == originalStoredValue.Value.Date)
        {
            return DateValidationResult.Valid();
        }

        var localToday = (today ?? DateTime.Today).Date;
        if (candidateDate > localToday)
        {
            var label = string.IsNullOrWhiteSpace(fieldDisplayName) ? "التاريخ" : fieldDisplayName.Trim();
            return DateValidationResult.Invalid($"{label} لا يمكن أن يكون في المستقبل (بعد تاريخ اليوم).");
        }

        return DateValidationResult.Valid();
    }
}
