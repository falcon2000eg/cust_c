using System.Text;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// يطبّع أرقام الهواتف (بتحويل الأرقام العربية/الفارسية إلى ASCII وإزالة الفواصل)
/// لأغراض مطابقة الشكاوى المرتبطة بأمان دون تغيير القيمة المخزنة.
/// </summary>
public static class PhoneNumberNormalizer
{
    public static string Normalize(string? rawPhone)
    {
        if (string.IsNullOrWhiteSpace(rawPhone))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(rawPhone.Length);
        foreach (char c in rawPhone)
        {
            if (SubscriberNumberFormatter.TryNormalizeDigit(c, out char asciiDigit))
            {
                sb.Append(asciiDigit);
                continue;
            }

            if (char.IsWhiteSpace(c) || c is '-' or '(' or ')' or '+' or '.' or '/')
            {
                continue;
            }

            sb.Append(char.ToUpperInvariant(c));
        }

        return sb.ToString();
    }
}
