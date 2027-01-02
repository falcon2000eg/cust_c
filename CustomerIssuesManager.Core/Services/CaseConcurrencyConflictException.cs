using System;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// استثناء تعارض التعديل المتزامن عند محاولة حفظ حالة تم تعديلها بالفعل من نافذة أو جلسة أخرى.
/// </summary>
public sealed class CaseConcurrencyConflictException : Exception
{
    public const string DefaultArabicMessage =
        "تم تعديل البيانات من نافذة أو جلسة أخرى قبل الحفظ. يرجى الضغط على «إعادة تحميل» لجلب أحدث نسخة وتجنّب فقدان التعديلات الأخرى.";

    public int CaseId { get; }
    public int ExpectedRowVersion { get; }
    public int? ActualRowVersion { get; }

    public CaseConcurrencyConflictException(
        int caseId,
        int expectedRowVersion,
        int? actualRowVersion = null,
        string? message = null,
        Exception? innerException = null)
        : base(string.IsNullOrWhiteSpace(message) ? DefaultArabicMessage : message, innerException)
    {
        CaseId = caseId;
        ExpectedRowVersion = expectedRowVersion;
        ActualRowVersion = actualRowVersion;
    }
}
