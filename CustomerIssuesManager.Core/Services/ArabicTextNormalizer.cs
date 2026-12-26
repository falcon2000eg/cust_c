using System;
using System.Globalization;
using System.Text;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// أدوات توحيد النص العربي والأرقام لأغراض البحث الذكي والتحقق دون تعديل النصوص المخزنة.
/// </summary>
public static class ArabicTextNormalizer
{
    /// <summary>
    /// يوحّد النص للبحث: يزيل التشكيل والتطويل، ويوحّد أشكال الألف (أ/إ/آ/ٱ → ا)،
    /// والتاء المربوطة (ة → ه)، والألف المقصورة (ى → ي)، والأرقام العربية والفارسية (٠-٩ / ۰-۹ → 0-9)،
    /// ويحوّل الحروف اللاتينية إلى أحرف صغيرة.
    /// </summary>
    public static string Normalize(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var trimmed = input.Trim();
        var sb = new StringBuilder(trimmed.Length);

        foreach (char c in trimmed)
        {
            // تجاهل التشكيل (الحركات) والتطويل
            if ((c >= '\u064B' && c <= '\u065F') || c == '\u0670' || c == '\u0640')
            {
                continue;
            }

            if (SubscriberNumberFormatter.TryNormalizeDigit(c, out char asciiDigit))
            {
                sb.Append(asciiDigit);
                continue;
            }

            char normalized = c switch
            {
                '\u0623' or '\u0625' or '\u0622' or '\u0671' => '\u0627', // أ إ آ ٱ -> ا
                '\u0629' => '\u0647',                                     // ة -> ه
                '\u0649' => '\u064A',                                     // ى -> ي
                _ => char.ToLowerInvariant(c)
            };

            sb.Append(normalized);
        }

        return sb.ToString();
    }

    /// <summary>
    /// يتحقق مما إذا كان النص المصدر يحتوي على نص البحث بعد التوحيد العربي والرقمي.
    /// </summary>
    public static bool ContainsNormalized(string? source, string? query)
    {
        var normalizedQuery = Normalize(query);
        if (string.IsNullOrEmpty(normalizedQuery))
        {
            return false;
        }

        var normalizedSource = Normalize(source);
        if (string.IsNullOrEmpty(normalizedSource))
        {
            return false;
        }

        return normalizedSource.Contains(normalizedQuery, StringComparison.Ordinal);
    }

    /// <summary>
    /// يتحقق مما إذا كان النص المصدر يحتوي على نص بحث سبق توحيده بـ <see cref="Normalize"/>.
    /// </summary>
    public static bool ContainsPreNormalized(string? source, string normalizedQuery)
    {
        if (string.IsNullOrEmpty(normalizedQuery) || string.IsNullOrWhiteSpace(source))
        {
            return false;
        }

        return Normalize(source).Contains(normalizedQuery, StringComparison.Ordinal);
    }

    /// <summary>
    /// يحلل رقماً عشرياً غير سالب مع دعم الأرقام العربية (٠-٩) والفارسية (۰-۹)
    /// والفاصل العشري العربي (٫ → .) عبر الثقافة المحايدة وثقافة النظام.
    /// </summary>
    public static bool TryParseNonNegativeDecimal(string? input, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var trimmed = input.Trim();
        var sb = new StringBuilder(trimmed.Length);

        foreach (char c in trimmed)
        {
            if (SubscriberNumberFormatter.TryNormalizeDigit(c, out char asciiDigit))
            {
                sb.Append(asciiDigit);
            }
            else if (c == '\u066B') // Arabic decimal separator ٫
            {
                sb.Append('.');
            }
            else if (c == '\u066C') // Arabic thousands separator ٬
            {
                sb.Append(',');
            }
            else
            {
                sb.Append(c);
            }
        }

        var normalized = sb.ToString();
        const NumberStyles allowedStyles = NumberStyles.AllowDecimalPoint | NumberStyles.AllowThousands | NumberStyles.AllowLeadingSign;

        if (decimal.TryParse(normalized, allowedStyles, CultureInfo.InvariantCulture, out value) && value >= 0m)
        {
            return true;
        }

        if (decimal.TryParse(normalized, allowedStyles, CultureInfo.CurrentCulture, out value) && value >= 0m)
        {
            return true;
        }

        value = 0m;
        return false;
    }
}
