using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة منشئ تقارير Excel المرنة (Zero Raw SQL، متوافقة مع صلاحيات RBAC،
/// معاينة محدودة بـ 200 صف + تصدير متعدد الأوراق بـ ClosedXML أو SAX Streaming).
/// </summary>
public interface IFlexibleExcelReportService
{
    /// <summary>
    /// يرجع كتالوج الحقول المتاحة للمستخدم الحالي حسب صلاحيته (مدير / موظف).
    /// </summary>
    IReadOnlyList<FlexibleReportFieldDefinition> GetAvailableFields();

    /// <summary>
    /// ينفّذ معاينة حية محدودة (أول <paramref name="maxPreviewRows"/> صف افتراضياً 200)
    /// مع إجمالي عدد الشكاوى المطابقة الدقيق وعدادات أوراق التفاصيل المرتبطة إن كانت مفعّلة.
    /// </summary>
    Task<FlexibleReportPreviewResult> PreviewReportAsync(
        FlexibleExcelReportRequest request,
        int maxPreviewRows = 200,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// يصدّر التقرير المرن إلى ملف Excel (.xlsx) بكتابة ذرية (.tmp ثم استبدال)،
    /// مع حماية Formula-Injection الكاملة على كل الأوراق وتبديل تلقائي لوضع التدفق السريع SAX فوق 10,000 صف.
    /// </summary>
    Task<FlexibleReportExportResult> ExportReportToExcelAsync(
        FlexibleExcelReportRequest request,
        string outputFilePath,
        IProgress<ExportProgressInfo>? progress = null,
        CancellationToken cancellationToken = default);
}
