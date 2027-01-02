using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// الكتالوج الرسمي المطبوع بالأنواع القوية لحقول منشئ تقارير Excel المرنة،
/// متوافق 100% مع مصطلحات ADR-01 (شكوى/شكاوى/موضوع الشكوى/تصنيف الشكوى/حالة الشكوى/عنوان السكن)
/// مع فرض صلاحيات AdminOnly على مستوى Core.
/// </summary>
public static class FlexibleReportFieldCatalog
{
    public const string MainSheetName = "تقرير الشكاوى المرن";
    public const string MeterFaultsSheetName = "أعطال العدادات";
    public const string CaseActionsSheetName = "السجل الزمني للإجراءات";
    public const string AuditActionTypeFlexibleExport = "FlexibleExcelReportExported";

    public static class Keys
    {
        // 1. بيانات الشكوى الأساسية
        public const string CaseNumber = "CaseNumber";
        public const string Title = "Title";
        public const string CategoryName = "CategoryName";
        public const string Status = "Status";
        public const string Priority = "Priority";
        public const string ResponsibleEmployeeName = "ResponsibleEmployeeName";
        public const string ReceivedDate = "ReceivedDate";
        public const string CreatedDate = "CreatedDate";
        public const string ClosedDate = "ClosedDate";
        public const string Description = "Description";
        public const string ActionsTaken = "ActionsTaken";

        // 2. بيانات المشترك والعداد
        public const string CustomerName = "CustomerName";
        public const string SubscriberNumber = "SubscriberNumber";
        public const string Phone = "Phone";
        public const string Address = "Address";
        public const string SubscriberType = "SubscriberType";
        public const string BusinessActivityName = "BusinessActivityName";
        public const string MeterNumber = "MeterNumber";
        public const string MeterCodeName = "MeterCodeName";
        public const string LastMeterReading = "LastMeterReading";
        public const string LastReadingDate = "LastReadingDate";
        public const string DebtAmount = "DebtAmount";

        // 3. ملخص أعطال العداد
        public const string MeterFaultsCount = "MeterFaultsCount";
        public const string TotalMeterFaultDays = "TotalMeterFaultDays";
        public const string HasOngoingMeterFault = "HasOngoingMeterFault";

        // 4. بيانات خطأ القراءة (1:0..1)
        public const string ReadingErrorWrongReading = "ReadingErrorWrongReading";
        public const string ReadingErrorCorrectReading = "ReadingErrorCorrectReading";
        public const string ReadingErrorDifference = "ReadingErrorDifference";
        public const string ReadingErrorDirection = "ReadingErrorDirection";
        public const string ReadingErrorCausedBy = "ReadingErrorCausedBy";
        public const string ReadingErrorStartDate = "ReadingErrorStartDate";
        public const string ReadingErrorCorrectDate = "ReadingErrorCorrectDate";
        public const string ReadingErrorDuration = "ReadingErrorDuration";
        public const string ReadingErrorHandling = "ReadingErrorHandling";

        // 5. بيانات العبث بالعداد (1:0..1)
        public const string TamperingTypeName = "TamperingTypeName";
        public const string TamperingDetectedDate = "TamperingDetectedDate";
        public const string TamperingDetails = "TamperingDetails";

        // 6. بيانات نقل رقم المشترك (1:0..1)
        public const string TransferSubscriberNumber = "TransferSubscriberNumber";
        public const string TransferPreviousCustomerName = "TransferPreviousCustomerName";
        public const string TransferPreviousContractDate = "TransferPreviousContractDate";
        public const string TransferNewCustomerName = "TransferNewCustomerName";
        public const string TransferNewContractDate = "TransferNewContractDate";
        public const string TransferDate = "TransferDate";
        public const string TransferActualConsumptionStartDate = "TransferActualConsumptionStartDate";
        public const string TransferNotes = "TransferNotes";

        // 7. حقول إدارية (AdminOnly = true)
        public const string CaseId = "CaseId";
        public const string CreatedByName = "CreatedByName";
        public const string LastModifiedDate = "LastModifiedDate";
        public const string ModifiedByName = "ModifiedByName";
        public const string SolvedByName = "SolvedByName";
    }

    public static string GetGroupArabicTitle(FlexibleReportFieldGroup group) => group switch
    {
        FlexibleReportFieldGroup.BasicCaseInfo => "بيانات الشكوى الأساسية",
        FlexibleReportFieldGroup.SubscriberAndMeter => "بيانات المشترك والعداد",
        FlexibleReportFieldGroup.MeterFaultSummary => "ملخص أعطال العداد",
        FlexibleReportFieldGroup.MeterReadingError => "بيانات خطأ القراءة",
        FlexibleReportFieldGroup.MeterTampering => "بيانات العبث بالعداد",
        FlexibleReportFieldGroup.SubscriberTransfer => "بيانات نقل رقم المشترك",
        FlexibleReportFieldGroup.AdminMetadata => "حقول إدارية (للمدير فقط)",
        _ => "بيانات أخرى"
    };

    private static readonly IReadOnlyList<FlexibleReportFieldDefinition> AllDefinitions = new[]
    {
        // 1. بيانات الشكوى الأساسية
        Field(Keys.CaseNumber, "رقم الشكوى", FlexibleReportFieldGroup.BasicCaseInfo, isDefault: true, width: 18, centered: true),
        Field(Keys.Title, "موضوع الشكوى", FlexibleReportFieldGroup.BasicCaseInfo, isDefault: true, width: 28, wrap: true),
        Field(Keys.CategoryName, "تصنيف الشكوى", FlexibleReportFieldGroup.BasicCaseInfo, isDefault: true, width: 20),
        Field(Keys.Status, "حالة الشكوى", FlexibleReportFieldGroup.BasicCaseInfo, isDefault: true, width: 16, centered: true),
        Field(Keys.Priority, "الأولوية", FlexibleReportFieldGroup.BasicCaseInfo, isDefault: true, width: 14, centered: true),
        Field(Keys.ResponsibleEmployeeName, "الموظف المسؤول", FlexibleReportFieldGroup.BasicCaseInfo, isDefault: true, width: 20),
        Field(Keys.ReceivedDate, "تاريخ الاستلام", FlexibleReportFieldGroup.BasicCaseInfo, isDefault: true, width: 16, centered: true),
        Field(Keys.CreatedDate, "تاريخ التسجيل", FlexibleReportFieldGroup.BasicCaseInfo, width: 16, centered: true),
        Field(Keys.ClosedDate, "تاريخ الإغلاق", FlexibleReportFieldGroup.BasicCaseInfo, width: 16, centered: true),
        Field(Keys.Description, "تفاصيل الشكوى", FlexibleReportFieldGroup.BasicCaseInfo, width: 36, wrap: true),
        Field(Keys.ActionsTaken, "الإجراءات المتخذة النصية", FlexibleReportFieldGroup.BasicCaseInfo, width: 36, wrap: true),

        // 2. بيانات المشترك والعداد
        Field(Keys.CustomerName, "اسم العميل", FlexibleReportFieldGroup.SubscriberAndMeter, isDefault: true, width: 24),
        Field(Keys.SubscriberNumber, "رقم المشترك", FlexibleReportFieldGroup.SubscriberAndMeter, isDefault: true, width: 22, centered: true),
        Field(Keys.Phone, "رقم الهاتف", FlexibleReportFieldGroup.SubscriberAndMeter, width: 16, centered: true),
        Field(Keys.Address, "عنوان السكن", FlexibleReportFieldGroup.SubscriberAndMeter, width: 28, wrap: true),
        Field(Keys.SubscriberType, "نوع المشترك", FlexibleReportFieldGroup.SubscriberAndMeter, isDefault: true, width: 15, centered: true),
        Field(Keys.BusinessActivityName, "النشاط التجاري", FlexibleReportFieldGroup.SubscriberAndMeter, width: 20),
        Field(Keys.MeterNumber, "رقم العداد", FlexibleReportFieldGroup.SubscriberAndMeter, isDefault: true, width: 18, centered: true),
        Field(Keys.MeterCodeName, "كود العداد", FlexibleReportFieldGroup.SubscriberAndMeter, width: 18),
        Field(Keys.LastMeterReading, "آخر قراءة للعداد", FlexibleReportFieldGroup.SubscriberAndMeter, width: 16, centered: true),
        Field(Keys.LastReadingDate, "تاريخ آخر قراءة", FlexibleReportFieldGroup.SubscriberAndMeter, width: 16, centered: true),
        Field(Keys.DebtAmount, "مبلغ المديونية", FlexibleReportFieldGroup.SubscriberAndMeter, width: 16, centered: true),

        // 3. ملخص أعطال العداد
        Field(Keys.MeterFaultsCount, "عدد فترات العطل", FlexibleReportFieldGroup.MeterFaultSummary, width: 16, centered: true),
        Field(Keys.TotalMeterFaultDays, "إجمالي أيام العطل", FlexibleReportFieldGroup.MeterFaultSummary, width: 18, centered: true),
        Field(Keys.HasOngoingMeterFault, "عطل مستمر حالياً", FlexibleReportFieldGroup.MeterFaultSummary, width: 16, centered: true),

        // 4. بيانات خطأ القراءة (1:0..1)
        Field(Keys.ReadingErrorWrongReading, "القراءة الخاطئة", FlexibleReportFieldGroup.MeterReadingError, width: 16, centered: true),
        Field(Keys.ReadingErrorCorrectReading, "القراءة الصحيحة", FlexibleReportFieldGroup.MeterReadingError, width: 16, centered: true),
        Field(Keys.ReadingErrorDifference, "الفرق الحسابي", FlexibleReportFieldGroup.MeterReadingError, width: 16, centered: true),
        Field(Keys.ReadingErrorDirection, "اتجاه الفرق", FlexibleReportFieldGroup.MeterReadingError, width: 22, centered: true),
        Field(Keys.ReadingErrorCausedBy, "المتسبب في الخطأ", FlexibleReportFieldGroup.MeterReadingError, width: 22),
        Field(Keys.ReadingErrorStartDate, "تاريخ بداية الخطأ", FlexibleReportFieldGroup.MeterReadingError, width: 18, centered: true),
        Field(Keys.ReadingErrorCorrectDate, "تاريخ ظهور القراءة الصحيحة", FlexibleReportFieldGroup.MeterReadingError, width: 20, centered: true),
        Field(Keys.ReadingErrorDuration, "مدة الخطأ", FlexibleReportFieldGroup.MeterReadingError, width: 24),
        Field(Keys.ReadingErrorHandling, "طريقة معالجة فرق الاستهلاك", FlexibleReportFieldGroup.MeterReadingError, width: 34, wrap: true),

        // 5. بيانات العبث بالعداد (1:0..1)
        Field(Keys.TamperingTypeName, "نوع العبث", FlexibleReportFieldGroup.MeterTampering, width: 22),
        Field(Keys.TamperingDetectedDate, "تاريخ ضبط العبث", FlexibleReportFieldGroup.MeterTampering, width: 18, centered: true),
        Field(Keys.TamperingDetails, "تفاصيل واقعة العبث", FlexibleReportFieldGroup.MeterTampering, width: 36, wrap: true),

        // 6. بيانات نقل رقم المشترك (1:0..1)
        Field(Keys.TransferSubscriberNumber, "رقم المشترك المنقول", FlexibleReportFieldGroup.SubscriberTransfer, width: 22, centered: true),
        Field(Keys.TransferPreviousCustomerName, "العميل السابق", FlexibleReportFieldGroup.SubscriberTransfer, width: 24),
        Field(Keys.TransferPreviousContractDate, "تاريخ تعاقد العميل السابق", FlexibleReportFieldGroup.SubscriberTransfer, width: 20, centered: true),
        Field(Keys.TransferNewCustomerName, "العميل الجديد", FlexibleReportFieldGroup.SubscriberTransfer, width: 24),
        Field(Keys.TransferNewContractDate, "تاريخ تعاقد العميل الجديد", FlexibleReportFieldGroup.SubscriberTransfer, width: 20, centered: true),
        Field(Keys.TransferDate, "تاريخ النقل", FlexibleReportFieldGroup.SubscriberTransfer, width: 16, centered: true),
        Field(Keys.TransferActualConsumptionStartDate, "تاريخ بدء الاستهلاك الفعلي", FlexibleReportFieldGroup.SubscriberTransfer, width: 22, centered: true),
        Field(Keys.TransferNotes, "ملاحظات النقل", FlexibleReportFieldGroup.SubscriberTransfer, width: 32, wrap: true),

        // 7. حقول إدارية (AdminOnly = true)
        Field(Keys.CaseId, "المعرف الداخلي للشكوى", FlexibleReportFieldGroup.AdminMetadata, adminOnly: true, width: 16, centered: true),
        Field(Keys.CreatedByName, "أنشئت بواسطة", FlexibleReportFieldGroup.AdminMetadata, adminOnly: true, width: 20),
        Field(Keys.LastModifiedDate, "تاريخ آخر تعديل", FlexibleReportFieldGroup.AdminMetadata, adminOnly: true, width: 18, centered: true),
        Field(Keys.ModifiedByName, "عُدّلت بواسطة", FlexibleReportFieldGroup.AdminMetadata, adminOnly: true, width: 20),
        Field(Keys.SolvedByName, "تم الحل بواسطة", FlexibleReportFieldGroup.AdminMetadata, adminOnly: true, width: 20)
    };

    private static readonly Dictionary<string, FlexibleReportFieldDefinition> DefinitionsByKey =
        AllDefinitions.ToDictionary(d => d.Key, StringComparer.OrdinalIgnoreCase);

    private static readonly IReadOnlyList<FlexibleReportFieldDefinition> EmployeeDefinitions =
        AllDefinitions.Where(d => !d.AdminOnly).ToList();

    private static readonly IReadOnlyList<string> DefaultFieldKeys =
        AllDefinitions.Where(d => d.IsDefaultSelected && !d.AdminOnly).Select(d => d.Key).ToList();

    /// <summary>
    /// يرجع قائمة الحقول المتاحة للمستخدم حسب صلاحيته (مدير / موظف).
    /// </summary>
    public static IReadOnlyList<FlexibleReportFieldDefinition> GetAvailableFields(bool isAdmin) =>
        isAdmin ? AllDefinitions : EmployeeDefinitions;

    /// <summary>
    /// يرجع جميع تعريفات الكتالوج (للاختبارات الداخلية فقط).
    /// </summary>
    public static IReadOnlyList<FlexibleReportFieldDefinition> GetAllFields() => AllDefinitions;

    /// <summary>
    /// يرجع مفاتيح الأعمدة الافتراضية الموصى بها للتقرير المرن.
    /// </summary>
    public static IReadOnlyList<string> GetDefaultFieldKeys() => DefaultFieldKeys;

    public static bool TryGetField(string? key, out FlexibleReportFieldDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            definition = null!;
            return false;
        }

        return DefinitionsByKey.TryGetValue(key.Trim(), out definition!);
    }

    /// <summary>
    /// يتحقق من الأعمدة المطلوبة، يحافظ على الترتيب الذي حدده المستخدم بدقة، يزيل التكرارات،
    /// ويرفض أي حقل غير معروف أو حقل إداري (<c>AdminOnly</c>) عند طلبه بواسطة موظف غير مدير.
    /// </summary>
    public static IReadOnlyList<FlexibleReportFieldDefinition> ValidateAndResolveFields(
        IEnumerable<string>? requestedKeys,
        bool isAdmin)
    {
        if (requestedKeys == null)
        {
            throw new ArgumentException("يرجى اختيار عمود واحد على الأقل للتقرير.", nameof(requestedKeys));
        }

        var resolved = new List<FlexibleReportFieldDefinition>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rawKey in requestedKeys)
        {
            if (string.IsNullOrWhiteSpace(rawKey))
            {
                continue;
            }

            var trimmed = rawKey.Trim();
            if (!DefinitionsByKey.TryGetValue(trimmed, out var def))
            {
                throw new ArgumentException($"الحقل المطلوب غير معروف في كتالوج التقرير: {trimmed}", nameof(requestedKeys));
            }

            if (def.AdminOnly && !isAdmin)
            {
                throw new UnauthorizedAccessException(
                    $"لا تملك صلاحية الوصول إلى الحقل الإداري «{def.ArabicHeader}». هذا الحقل متاح لمدير النظام فقط.");
            }

            if (seen.Add(def.Key))
            {
                resolved.Add(def);
            }
        }

        if (resolved.Count == 0)
        {
            throw new ArgumentException("يرجى اختيار عمود واحد على الأقل للتقرير.", nameof(requestedKeys));
        }

        return resolved;
    }

    private static FlexibleReportFieldDefinition Field(
        string key,
        string arabicHeader,
        FlexibleReportFieldGroup group,
        bool adminOnly = false,
        bool isDefault = false,
        double width = 20D,
        bool centered = false,
        bool wrap = false) =>
        new(
            Key: key,
            ArabicHeader: arabicHeader,
            Group: group,
            GroupArabicTitle: GetGroupArabicTitle(group),
            AdminOnly: adminOnly,
            IsDefaultSelected: isDefault,
            DefaultColumnWidth: width,
            IsCentered: centered,
            WrapText: wrap);
}
