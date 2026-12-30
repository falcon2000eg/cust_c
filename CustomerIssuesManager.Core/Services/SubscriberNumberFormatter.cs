using System;
using System.Text;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// أدوات تنسيق والتحقق من رقم المشترك بالصيغة القياسية (7 مجموعات كل منها رقمان مفصولة بـ /).
/// </summary>
public static class SubscriberNumberFormatter
{
    public const int DigitCount = 14;
    public const int GroupSize = 2;
    public const int GroupCount = 7;
    public const int CanonicalLength = 20; // 14 digits + 6 slashes
    public const string ExampleFormat = "01/09/15/15/01/01/00";

    /// <summary>
    /// يحاول تحويل رقم digit ASCII أو عربي شرقي (٠-٩) إلى رقم ASCII (0-9).
    /// </summary>
    public static bool TryNormalizeDigit(char c, out char asciiDigit)
    {
        if (c >= '0' && c <= '9')
        {
            asciiDigit = c;
            return true;
        }

        if (c >= '\u0660' && c <= '\u0669')
        {
            asciiDigit = (char)('0' + (c - '\u0660'));
            return true;
        }

        if (c >= '\u06F0' && c <= '\u06F9')
        {
            asciiDigit = (char)('0' + (c - '\u06F0'));
            return true;
        }

        asciiDigit = default;
        return false;
    }

    /// <summary>
    /// يقبل 14 رقماً (مع أو بدون شرطات مائلة أو مسافات، مع دعم الأرقام العربية ٠-٩)
    /// ويخرج الصيغة القياسية XX/XX/XX/XX/XX/XX/XX. يرفض أي إدخال آخر.
    /// </summary>
    public static bool TryFormat(string? input, out string canonical)
    {
        canonical = string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        Span<char> digits = stackalloc char[DigitCount];
        int count = 0;

        foreach (char c in input)
        {
            if (c == '/' || char.IsWhiteSpace(c))
            {
                continue;
            }

            if (!TryNormalizeDigit(c, out char asciiDigit))
            {
                return false;
            }

            if (count >= DigitCount)
            {
                return false;
            }

            digits[count++] = asciiDigit;
        }

        if (count != DigitCount)
        {
            return false;
        }

        canonical = FormatDigitsSpan(digits);
        return true;
    }

    /// <summary>
    /// يتحقق من مطابقة النص للصيغة القياسية الدقيقة XX/XX/XX/XX/XX/XX/XX (14 رقم ASCII + 6 شرطات مائلة).
    /// </summary>
    public static bool IsValidCanonical(string? input)
    {
        if (string.IsNullOrEmpty(input) || input.Length != CanonicalLength)
        {
            return false;
        }

        for (int i = 0; i < CanonicalLength; i++)
        {
            if (i % 3 == 2)
            {
                if (input[i] != '/')
                {
                    return false;
                }
            }
            else
            {
                if (input[i] < '0' || input[i] > '9')
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// يزيل الشرطات المائلة والمسافات ويحوّل الأرقام العربية (٠-٩) إلى أرقام ASCII لأغراض البحث ومطابقة التكرار.
    /// </summary>
    public static string StripSlashes(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c == '/' || char.IsWhiteSpace(c))
            {
                continue;
            }

            sb.Append(TryNormalizeDigit(c, out char asciiDigit) ? asciiDigit : c);
        }

        return sb.ToString();
    }

    /// <summary>
    /// ينسّق الإدخال الجزئي أثناء الكتابة أو اللصق بإدراج "/" تلقائياً كل رقمين بحد أقصى 14 رقماً.
    /// </summary>
    public static string FormatPartialForInput(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        Span<char> digits = stackalloc char[DigitCount];
        int count = 0;

        foreach (char c in input)
        {
            if (TryNormalizeDigit(c, out char asciiDigit))
            {
                if (count < DigitCount)
                {
                    digits[count++] = asciiDigit;
                }
            }
        }

        return FormatDigitsSpan(digits[..count]);
    }

    /// <summary>
    /// يحوّل عدد الأرقام السابقة لمؤشر الكتابة إلى الموضع الصحيح للمؤشر داخل النص المنسّق.
    /// </summary>
    public static int MapDigitCountToFormattedIndex(int digitCount)
    {
        if (digitCount <= 0)
        {
            return 0;
        }

        int clamped = Math.Min(digitCount, DigitCount);
        int slashesBefore = (clamped - 1) / GroupSize;
        return clamped + slashesBefore;
    }

    /// <summary>
    /// يحسب عدد الأرقام (ASCII أو عربية) الموجودة قبل موضع مؤشر محدد داخل النص.
    /// </summary>
    public static int CountDigitsBeforeIndex(string? text, int index)
    {
        if (string.IsNullOrEmpty(text) || index <= 0)
        {
            return 0;
        }

        int limit = Math.Min(index, text.Length);
        int count = 0;
        for (int i = 0; i < limit; i++)
        {
            if (TryNormalizeDigit(text[i], out _))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// يعرض رقم المشترك بالصيغة القياسية إذا كان 14 رقماً، ويحافظ على القيم القديمة غير المطابقة كما هي دون تعديل.
    /// </summary>
    public static string FormatForDisplay(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        return TryFormat(input, out var canonical) ? canonical : input.Trim();
    }

    /// <summary>
    /// يوحّد رقم المشترك لأغراض الفهرسة والمطابقة في جدول المشتركين (متطابق حرفياً مع الترحيل SQL):
    /// يحوّل الأرقام العربية والفارسية إلى ASCII ويزيل الفواصل (/ و - والمسافات)،
    /// فإذا كان الناتج 14 رقماً يعيد الصيغة القياسية XX/XX/XX/XX/XX/XX/XX، وإلا يعيد النص القديم بعد قص المسافات وتحويله لأحرف كبيرة.
    /// </summary>
    public static string NormalizeForLookup(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var asciiBuilder = new StringBuilder(input.Length);
        var strippedBuilder = new StringBuilder(input.Length);

        foreach (char c in input)
        {
            char normalizedChar = TryNormalizeDigit(c, out char asciiDigit) ? asciiDigit : c;
            asciiBuilder.Append(normalizedChar);

            if (normalizedChar is '/' or '-' or ' ' or '\t' or '\r' or '\n')
            {
                continue;
            }

            strippedBuilder.Append(normalizedChar);
        }

        var stripped = strippedBuilder.ToString();
        if (stripped.Length == DigitCount)
        {
            bool allDigits = true;
            for (int i = 0; i < DigitCount; i++)
            {
                if (stripped[i] < '0' || stripped[i] > '9')
                {
                    allDigits = false;
                    break;
                }
            }

            if (allDigits)
            {
                return FormatDigitsSpan(stripped.AsSpan());
            }
        }

        return asciiBuilder.ToString().Trim().ToUpperInvariant();
    }

    /// <summary>
    /// يطابق رقم المشترك المخزن مع نص البحث سواء كُتب بالشرطات المائلة أو بدونها.
    /// </summary>
    public static bool MatchesSearch(string? storedSubscriberNumber, string? searchTerm)
    {
        if (string.IsNullOrWhiteSpace(storedSubscriberNumber) || string.IsNullOrWhiteSpace(searchTerm))
        {
            return false;
        }

        var trimmedSearch = searchTerm.Trim();
        if (storedSubscriberNumber.Contains(trimmedSearch, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var normalizedSearch = StripSlashes(trimmedSearch);
        if (string.IsNullOrEmpty(normalizedSearch))
        {
            return false;
        }

        return StripSlashes(storedSubscriberNumber)
            .Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase);
    }

    private static string FormatDigitsSpan(ReadOnlySpan<char> digits)
    {
        if (digits.IsEmpty)
        {
            return string.Empty;
        }

        int slashCount = (digits.Length - 1) / GroupSize;
        var sb = new StringBuilder(digits.Length + slashCount);

        for (int i = 0; i < digits.Length; i++)
        {
            if (i > 0 && i % GroupSize == 0)
            {
                sb.Append('/');
            }

            sb.Append(digits[i]);
        }

        return sb.ToString();
    }
}
