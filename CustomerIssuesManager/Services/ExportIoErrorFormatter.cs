using System.IO;

namespace CustomerIssuesManager.Services;

/// <summary>
/// يميز أخطاء فقدان الملف أو المجلد (FileNotFoundException / DirectoryNotFoundException)
/// عن أخطاء القفل الفعلية (IOException) برسائل عربية دقيقة وموحّدة.
/// </summary>
public static class ExportIoErrorFormatter
{
    public static (string Title, string Message, string Hint) Describe(IOException ex, string fileTypeLabel = "الملف", string appHint = "البرنامج الآخر")
    {
        return ex switch
        {
            FileNotFoundException => (
                $"ملف {fileTypeLabel} غير موجود",
                $"تعذر العثور على الملف المطلوب (قد يكون تم نقله أو حذفه أو تغيير اسمه).\n{ex.Message}",
                "تأكد من وجود الملف أو اختر مساراً آخر ثم أعد المحاولة"),
            DirectoryNotFoundException => (
                "المجلد المستهدف غير موجود",
                $"تعذر العثور على المجلد المحدد لحفظ {fileTypeLabel} (قد يكون تم حذفه أو فصل القرص/الشبكة).\n{ex.Message}",
                "تأكد من وجود المجلد وتوفر القرص أو اختر مجلداً آخر"),
            _ => (
                $"تعذر حفظ {fileTypeLabel}",
                $"الملف مفتوح حالياً في برنامج آخر (مثل {appHint}) أو يتعذر الوصول إليه. يرجى إغلاقه والمحاولة مرة أخرى.",
                "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى")
        };
    }
}
