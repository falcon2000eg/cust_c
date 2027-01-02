using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public enum AuditDiffChangeType
{
    Added,
    Removed,
    Modified,
    Unchanged
}

public sealed class AuditDiffRow
{
    public string FieldKey { get; set; } = string.Empty;
    public string FieldLabel { get; set; } = string.Empty;
    public string OldValue { get; set; } = "—";
    public string NewValue { get; set; } = "—";
    public AuditDiffChangeType ChangeType { get; set; }

    public string ChangeTypeArabic => ChangeType switch
    {
        AuditDiffChangeType.Added => "إضافة",
        AuditDiffChangeType.Removed => "حذف",
        AuditDiffChangeType.Modified => "تعديل",
        _ => "بدون تغيير"
    };
}

public sealed class AuditDiffResult
{
    public List<AuditDiffRow> Rows { get; set; } = new();
    public bool IsLegacyNonJson { get; set; }
    public string? RawOldValues { get; set; }
    public string? RawNewValues { get; set; }
    public string? SummaryNote { get; set; }
}

/// <summary>
/// محلل فروق سجل التدقيق باللغة العربية ومصدّر CSV آمن ضد حقن المعادلات.
/// </summary>
public static class AuditLogDiffHelper
{
    public const string EmptyValueDisplay = "—";
    public const string MaskedSensitiveValue = "***محجوب***";

    private static readonly Regex IsoDatePattern = new(
        @"^\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}:\d{2}(?:\.\d+)?(?:Z|[+-]\d{2}:\d{2})?)?$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> SafePasswordRelatedKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "MustChangePassword",
        "PasswordChanged",
        "TemporaryPasswordAssigned"
    };

    private static readonly string[] SensitiveKeySubstrings =
    {
        "password",
        "passhash",
        "hash",
        "salt",
        "secret",
        "token",
        "privatekey"
    };

    private static readonly HashSet<string> ByteSizeKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "FileSize",
        "FileSizeBytes",
        "ReclaimedBytes",
        "BloatedAuditPayloadBytes",
        "DatabaseSizeBeforeBytes",
        "DatabaseSizeAfterBytes"
    };

    private static readonly Dictionary<string, string> FieldLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        // Case fields
        ["Id"] = "المعرف",
        ["CaseId"] = "معرّف الشكوى",
        ["CaseNumber"] = "رقم الشكوى",
        ["CustomerName"] = "اسم العميل",
        ["CustomerId"] = "رقم ملف المشترك",
        ["NormalizedSubscriberNumber"] = "رقم المشترك الموحّد",
        ["Notes"] = "ملاحظات",
        ["Title"] = "موضوع الشكوى",
        ["SubscriberNumber"] = "رقم المشترك",
        ["Phone"] = "رقم الهاتف",
        ["Address"] = "عنوان السكن",
        ["SubscriberType"] = "نوع المشترك",
        ["BusinessActivityId"] = "معرّف النشاط التجاري",
        ["BusinessActivityName"] = "النشاط التجاري",
        ["MeterNumber"] = "رقم العداد",
        ["MeterCodeId"] = "معرّف كود العداد",
        ["MeterCodeName"] = "كود العداد",
        ["CategoryId"] = "رقم التصنيف",
        ["CategoryName"] = "اسم التصنيف",
        ["Status"] = "حالة الشكوى",
        ["Priority"] = "الأولوية",
        ["ProblemDescription"] = "وصف الشكوى",
        ["ActionsTaken"] = "الإجراءات المتخذة",
        ["LastMeterReading"] = "آخر قراءة عداد",
        ["LastReadingDate"] = "تاريخ آخر قراءة",
        ["DebtAmount"] = "مبلغ المديونية",
        ["ReceivedDate"] = "تاريخ الاستلام",
        ["CreatedDate"] = "تاريخ الإنشاء",
        ["CreatedById"] = "رقم المنشئ",
        ["ModifiedDate"] = "تاريخ التعديل",
        ["ModifiedById"] = "رقم المعدّل",
        ["SolvedDate"] = "تاريخ الحل",
        ["SolvedById"] = "رقم من حل الشكوى",
        ["ResponsibleEmployeeId"] = "رقم الموظف المسؤول",
        ["ResponsibleEmployeeName"] = "الموظف المسؤول",

        // Correspondence fields
        ["CaseSequenceNumber"] = "التسلسل داخل الشكوى",
        ["YearlySequenceNumber"] = "الرقم السنوي للمراسلة",
        ["ManualReferenceNumber"] = "الرقم الورقي / المرجعي",
        ["Sender"] = "المرسل",
        ["Receiver"] = "المستلم",
        ["Subject"] = "الموضوع",
        ["MessageContent"] = "محتوى المراسلة",
        ["SentDate"] = "تاريخ الإرسال",
        ["DateReceived"] = "تاريخ الاستلام",
        ["ResponseContent"] = "محتوى الرد",
        ["ResponseDate"] = "تاريخ الرد",
        ["RequiresReply"] = "تحتاج رد",
        ["ExpectedReplyDate"] = "موعد الرد المتوقع",
        ["AuthorName"] = "كاتب المراسلة",

        // Attachment fields
        ["AttachmentId"] = "رقم المرفق",
        ["CorrespondenceId"] = "معرّف المراسلة المرتبطة",
        ["CorrespondenceYearlyNumber"] = "الرقم السنوي للمراسلة المرتبطة",
        ["PreviousCorrespondenceId"] = "معرّف المراسلة السابقة",
        ["PreviousCorrespondenceYearlyNumber"] = "الرقم السنوي للمراسلة السابقة",
        ["FileName"] = "اسم الملف",
        ["FilePath"] = "مسار الملف",
        ["FileType"] = "نوع الملف",
        ["FileSize"] = "حجم الملف",
        ["StorageMode"] = "وضع الحفظ",
        ["IsManagedCopy"] = "نسخة داخل مجلد البرنامج",
        ["IsManagedFile"] = "ملف مُدار داخل البرنامج",
        ["Description"] = "الوصف",
        ["OldDescription"] = "الوصف السابق",
        ["NewDescription"] = "الوصف الجديد",
        ["UploadedById"] = "رقم رافع المرفق",

        // Category fields
        ["ColorCode"] = "كود اللون",
        ["IsActive"] = "نشط",
        ["SlaTargetDays"] = "مدة الاستجابة المستهدفة (أيام SLA)",

        // Timeline Action fields
        ["ActionDate"] = "تاريخ الإجراء",
        ["ActionType"] = "نوع الإجراء",
        ["PerformedByEmployeeId"] = "رقم الموظف المنفذ",
        ["PerformedByName"] = "الموظف المنفذ",

        // Employee & Auth fields
        ["EmployeeId"] = "رقم الموظف",
        ["targetEmployeeId"] = "رقم الموظف المستهدف",
        ["targetEmployeeName"] = "اسم الموظف المستهدف",
        ["Name"] = "الاسم",
        ["Position"] = "الوظيفة",
        ["PerformanceNumber"] = "رقم الأداء",
        ["Role"] = "الصلاحية",
        ["MustChangePassword"] = "إجبار تغيير كلمة المرور",
        ["PasswordChanged"] = "تم تغيير كلمة المرور",
        ["TemporaryPasswordAssigned"] = "تم تعيين كلمة مرور مؤقتة",
        ["FailedAttemptsCount"] = "عدد المحاولات الفاشلة",
        ["RemainingAttempts"] = "المحاولات المتبقية",
        ["LockoutSeconds"] = "مدة القفل المؤقت (ثانية)",
        ["IsLockedOut"] = "الحساب مقفول مؤقتاً",
        ["flow"] = "مسار العملية",
        ["mode"] = "طريقة التنفيذ",

        // Export / Backup / Restore / Maintenance fields
        ["ExportType"] = "نوع التصدير",
        ["RowCount"] = "عدد السجلات",
        ["Scope"] = "نطاق التصدير",
        ["BackupFileName"] = "اسم ملف النسخة الاحتياطية",
        ["FileSizeBytes"] = "حجم الملف",
        ["AttachmentCount"] = "عدد المرفقات",
        ["MissingAttachmentsCount"] = "عدد المرفقات المفقودة",
        ["RestoredAttachmentsCount"] = "عدد المرفقات المستعادة",
        ["IsFullZipRestore"] = "استعادة كاملة (ZIP)",
        ["MigratedCount"] = "عدد المرفقات المرحّلة",
        ["AlreadyManagedCount"] = "المرفقات المُدارة مسبقاً",
        ["FailedCount"] = "عدد الملفات المتعذرة",
        ["RestoredFromFileName"] = "ملف النسخة المستعادة",
        ["SafetyBackupFileName"] = "ملف نسخة الأمان",
        ["MigrationsApplied"] = "عدد التحديثات المطبّقة",
        ["BloatedLogsSanitized"] = "سجلات متضخمة تم تنظيفها",
        ["SanitizedAuditLogCount"] = "سجلات التدقيق المنظفة",
        ["VacuumExecuted"] = "تنفيذ ضغط القاعدة (VACUUM)",
        ["ReclaimedBytes"] = "المساحة المستعادة",

        // Recycle Bin & Restore Safeguard fields
        ["IsDeleted"] = "في سلة المحذوفات",
        ["DeletedAt"] = "تاريخ الحذف المؤقت",
        ["DeletedById"] = "رقم من نفذ الحذف",
        ["DeletedByName"] = "حُذف بواسطة",
        ["RestoredAt"] = "تاريخ الاسترجاع",
        ["RestoredById"] = "رقم من نفذ الاسترجاع",
        ["RestoredByName"] = "استُرجع بواسطة",
        ["DeletedCasesCount"] = "عدد الشكاوى المحذوفة نهائياً",
        ["DeletedCorrespondencesCount"] = "عدد المراسلات المحذوفة نهائياً",
        ["DeletedAttachmentsCount"] = "عدد المرفقات المحذوفة نهائياً",
        ["DeletedPhysicalFilesCount"] = "عدد الملفات المحذوفة من القرص",
        ["ArchivedUnmatchedFoldersCount"] = "عدد مجلدات المرفقات المؤرشفة",
        ["ArchivedUnmatchedFoldersDirectory"] = "مجلد أرشفة المرفقات الزائدة",

        // Bulk Actions & Controlled Excel Import fields (Sprint 32)
        ["BatchId"] = "معرّف الدفعة",
        ["BulkActionType"] = "نوع العملية الجماعية",
        ["RequestedCount"] = "عدد الشكاوى المطلوبة",
        ["UpdatedCount"] = "عدد الشكاوى المعدّلة",
        ["SkippedCount"] = "عدد الشكاوى المتخطاة",
        ["NotFoundCount"] = "عدد الشكاوى غير الموجودة",
        ["SourceFileName"] = "اسم ملف Excel",
        ["PreImportBackupFileName"] = "ملف النسخة الاحتياطية قبل الاستيراد",
        ["ImportedCount"] = "عدد الشكاوى المستوردة",
        ["SkippedDuplicateCount"] = "عدد التكرارات المتخطاة",
        ["SkippedErrorCount"] = "عدد الصفوف المرفوضة لأخطاء",
        ["SkippedExampleCount"] = "عدد صفوف المثال المتجاهلة",
        ["IncludeDuplicates"] = "تضمين الصفوف المكررة",
        ["TargetValue"] = "القيمة المستهدفة",

        // Monthly Management Reports fields (Sprint 33)
        ["ReportYear"] = "سنة التقرير",
        ["ReportMonth"] = "شهر التقرير",
        ["ReportPeriod"] = "فترة التقرير",
        ["MonthlyCasesCount"] = "عدد شكاوى الشهر",

        // Admin-Managed Lookup fields (Sprint 35 — v2.0)
        ["LookupKind"] = "نوع القائمة المرجعية",
        ["LookupKindLabel"] = "القائمة المرجعية",
        ["LookupItemId"] = "معرّف العنصر المرجعي",
        ["LookupItemName"] = "اسم العنصر المرجعي",

        // Meter Faults & Reading Error fields (Sprint 36 — v2.0)
        ["FaultId"] = "معرّف عطل العداد",
        ["FaultTypeId"] = "معرّف نوع عطل العداد",
        ["FaultTypeName"] = "نوع عطل العداد",
        ["FaultStartDate"] = "تاريخ بداية العطل",
        ["MeterReturnDate"] = "تاريخ عودة العداد",
        ["BillingPeriodFrom"] = "بداية فترة المحاسبة",
        ["BillingPeriodTo"] = "نهاية فترة المحاسبة",
        ["IsOngoing"] = "عطل مستمر",
        ["FaultDays"] = "مدة العطل (أيام)",
        ["ReadingErrorId"] = "معرّف سجل خطأ القراءة",
        ["WrongReading"] = "القراءة الخاطئة",
        ["CorrectReading"] = "القراءة الصحيحة",
        ["CausedBy"] = "المتسبب في الخطأ",
        ["ErrorStartDate"] = "تاريخ بداية الخطأ",
        ["CorrectReadingDate"] = "تاريخ ظهور القراءة الصحيحة",
        ["ConsumptionDifferenceHandling"] = "طريقة معالجة فرق الاستهلاك",
        ["AbsoluteDifference"] = "الفرق الحسابي",
        ["Direction"] = "اتجاه الفرق",
        ["DurationDisplay"] = "مدة الخطأ",

        // Meter Tampering & Subscriber Transfer fields (Sprint 37 — v2.0)
        ["TamperingId"] = "معرّف سجل العبث بالعداد",
        ["TamperingTypeId"] = "معرّف نوع العبث بالعداد",
        ["TamperingTypeName"] = "نوع العبث بالعداد",
        ["DetectedDate"] = "تاريخ ضبط العبث",
        ["Details"] = "تفاصيل الواقعة والملاحظات",
        ["TransferId"] = "معرّف سجل نقل رقم المشترك",
        ["PreviousCustomerName"] = "اسم العميل السابق",
        ["PreviousContractDate"] = "تاريخ تعاقد العميل السابق",
        ["NewCustomerName"] = "اسم العميل الجديد",
        ["NewContractDate"] = "تاريخ تعاقد العميل الجديد",
        ["TransferDate"] = "تاريخ نقل رقم المشترك",
        ["ActualGasConsumptionStartDate"] = "تاريخ بدء الاستهلاك الفعلي للغاز",

        // Flexible Excel Report fields (Sprint 38 — v2.0)
        ["ColumnCount"] = "عدد الأعمدة",
        ["IncludeMeterFaultsSheet"] = "تضمين ورقة أعطال العدادات",
        ["IncludeCaseActionsSheet"] = "تضمين ورقة السجل الزمني للإجراءات",
        ["MeterFaultRowsCount"] = "عدد صفوف أعطال العدادات",
        ["CaseActionRowsCount"] = "عدد صفوف السجل الزمني للإجراءات",
        ["UsedStreamingExport"] = "وضع التدفق السريع (SAX)"
    };

    private static readonly Dictionary<string, string> ActionTypeArabicLabels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["InitialAdminSetup"] = "إعداد مدير النظام",
        ["PasswordChanged"] = "تغيير كلمة المرور",
        ["PasswordResetByAdmin"] = "إعادة تعيين كلمة المرور",
        ["EmployeeRoleChanged"] = "تغيير صلاحية موظف",
        ["DatabaseMaintenance"] = "صيانة قاعدة البيانات",
        ["LookupItemCreated"] = "إضافة عنصر قائمة مرجعية",
        ["LookupItemUpdated"] = "تعديل عنصر قائمة مرجعية",
        ["LookupItemActivated"] = "تفعيل عنصر قائمة مرجعية",
        ["LookupItemDeactivated"] = "تعطيل عنصر قائمة مرجعية",
        ["MeterFaultCreated"] = "إضافة عطل عداد",
        ["MeterFaultUpdated"] = "تعديل عطل عداد",
        ["MeterFaultDeleted"] = "حذف عطل عداد",
        ["MeterReadingErrorCreated"] = "تسجيل خطأ قراءة عداد",
        ["MeterReadingErrorUpdated"] = "تعديل خطأ قراءة عداد",
        ["MeterReadingErrorDeleted"] = "حذف سجل خطأ قراءة عداد",
        ["MeterTamperingCreated"] = "تسجيل واقعة عبث بالعداد",
        ["MeterTamperingUpdated"] = "تعديل بيانات العبث بالعداد",
        ["MeterTamperingDeleted"] = "حذف سجل العبث بالعداد",
        ["SubscriberTransferCreated"] = "تسجيل نقل رقم مشترك",
        ["SubscriberTransferUpdated"] = "تعديل بيانات نقل رقم مشترك",
        ["SubscriberTransferDeleted"] = "حذف سجل نقل رقم مشترك",
        ["FlexibleExcelReportExported"] = "تصدير تقرير Excel مرن"
    };

    private static readonly string[] AuditCsvHeaders =
    {
        "التاريخ",
        "نوع الإجراء",
        "رقم الشكوى",
        "نفذ بواسطة",
        "الوصف",
        "ملخص التغييرات"
    };

    public static string GetArabicActionTypeLabel(string? actionType)
    {
        if (string.IsNullOrWhiteSpace(actionType))
        {
            return EmptyValueDisplay;
        }

        var trimmed = actionType.Trim();
        return ActionTypeArabicLabels.TryGetValue(trimmed, out var arabic) ? arabic : trimmed;
    }

    public static string GetArabicFieldLabel(string fieldKey)
    {
        if (string.IsNullOrWhiteSpace(fieldKey))
        {
            return EmptyValueDisplay;
        }

        return FieldLabels.TryGetValue(fieldKey.Trim(), out var label)
            ? label
            : fieldKey.Trim();
    }

    public static bool IsSensitiveKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var trimmed = key.Trim();
        if (SafePasswordRelatedKeys.Contains(trimmed))
        {
            return false;
        }

        var lower = trimmed.ToLowerInvariant();
        foreach (var sensitive in SensitiveKeySubstrings)
        {
            if (lower.Contains(sensitive, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static AuditDiffResult ComputeDiff(
        string? oldValuesJson,
        string? newValuesJson,
        bool includeUnchanged = false)
    {
        var result = new AuditDiffResult
        {
            RawOldValues = string.IsNullOrWhiteSpace(oldValuesJson) ? null : oldValuesJson,
            RawNewValues = string.IsNullOrWhiteSpace(newValuesJson) ? null : newValuesJson
        };

        var hasOld = !string.IsNullOrWhiteSpace(oldValuesJson);
        var hasNew = !string.IsNullOrWhiteSpace(newValuesJson);

        if (!hasOld && !hasNew)
        {
            result.SummaryNote = "لا توجد بيانات تفصيلية مسجلة لهذه الحركة.";
            return result;
        }

        bool oldParsedOk = TryParseFlatJsonObject(oldValuesJson, out var oldMap, out var oldKeyOrder);
        bool newParsedOk = TryParseFlatJsonObject(newValuesJson, out var newMap, out var newKeyOrder);

        if (!oldParsedOk || !newParsedOk)
        {
            result.IsLegacyNonJson = true;
            result.SummaryNote = "هذا السجل بصيغة نصية قديمة أو غير منظمة، ويتم عرضه كما هو بالأسفل.";
            return result;
        }

        var orderedKeys = new List<string>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var key in oldKeyOrder)
        {
            if (seenKeys.Add(key))
            {
                orderedKeys.Add(key);
            }
        }

        foreach (var key in newKeyOrder)
        {
            if (seenKeys.Add(key))
            {
                orderedKeys.Add(key);
            }
        }

        bool bothSidesPresent = hasOld && hasNew;
        var allRows = new List<AuditDiffRow>(orderedKeys.Count);

        foreach (var key in orderedKeys)
        {
            bool inOld = oldMap.TryGetValue(key, out var oldFormatted);
            bool inNew = newMap.TryGetValue(key, out var newFormatted);

            var oldDisplay = inOld && oldFormatted != null ? oldFormatted : EmptyValueDisplay;
            var newDisplay = inNew && newFormatted != null ? newFormatted : EmptyValueDisplay;

            AuditDiffChangeType changeType;
            if (!hasOld && hasNew)
            {
                changeType = AuditDiffChangeType.Added;
            }
            else if (hasOld && !hasNew)
            {
                changeType = AuditDiffChangeType.Removed;
            }
            else if (!inOld && inNew)
            {
                changeType = string.Equals(newDisplay, EmptyValueDisplay, StringComparison.Ordinal)
                    ? AuditDiffChangeType.Unchanged
                    : AuditDiffChangeType.Added;
            }
            else if (inOld && !inNew)
            {
                changeType = string.Equals(oldDisplay, EmptyValueDisplay, StringComparison.Ordinal)
                    ? AuditDiffChangeType.Unchanged
                    : AuditDiffChangeType.Removed;
            }
            else if (!string.Equals(oldDisplay, newDisplay, StringComparison.Ordinal))
            {
                changeType = AuditDiffChangeType.Modified;
            }
            else
            {
                changeType = AuditDiffChangeType.Unchanged;
            }

            allRows.Add(new AuditDiffRow
            {
                FieldKey = key,
                FieldLabel = GetArabicFieldLabel(key),
                OldValue = oldDisplay,
                NewValue = newDisplay,
                ChangeType = changeType
            });
        }

        if (bothSidesPresent && !includeUnchanged)
        {
            var changedRows = allRows
                .Where(r => r.ChangeType != AuditDiffChangeType.Unchanged)
                .ToList();

            if (changedRows.Count > 0)
            {
                result.Rows = changedRows;
            }
            else
            {
                result.Rows = allRows;
                result.SummaryNote = "لم يتم رصد فروق بين القيم القديمة والجديدة في هذا السجل.";
            }
        }
        else
        {
            result.Rows = allRows;
        }

        return result;
    }

    public static string BuildOneLineDiffSummary(AuditLog? log)
    {
        if (log == null)
        {
            return string.Empty;
        }

        var diff = ComputeDiff(log.OldValues, log.NewValues, includeUnchanged: false);
        if (diff.IsLegacyNonJson)
        {
            return "بيانات نصية قديمة";
        }

        if (diff.Rows.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>(Math.Min(diff.Rows.Count, 8));
        foreach (var row in diff.Rows.Take(8))
        {
            var part = row.ChangeType switch
            {
                AuditDiffChangeType.Added => $"{row.FieldLabel}: {row.NewValue}",
                AuditDiffChangeType.Removed => $"{row.FieldLabel} (محذوف): {row.OldValue}",
                AuditDiffChangeType.Modified => $"{row.FieldLabel}: {row.OldValue} -> {row.NewValue}",
                _ => $"{row.FieldLabel}: {row.NewValue}"
            };
            parts.Add(part);
        }

        if (diff.Rows.Count > 8)
        {
            parts.Add($"(+{diff.Rows.Count - 8} حقول أخرى)");
        }

        return string.Join(" | ", parts);
    }

    public static string FormatCsvField(string? rawValue)
    {
        var value = rawValue ?? string.Empty;
        if (CaseExportService.StartsWithFormulaTrigger(value))
        {
            value = "'" + value;
        }

        if (value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0)
        {
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        return value;
    }

    public static async Task<string> ExportAuditLogsToCsvAsync(IEnumerable<AuditLog> logs, string filePath)
    {
        ArgumentNullException.ThrowIfNull(logs);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        var rows = logs.Select(log => new[]
        {
            DateDisplayFormatter.FormatDateTimeWithSeconds(log.Timestamp, string.Empty),
            GetArabicActionTypeLabel(log.ActionType),
            log.CaseId.HasValue ? log.CaseId.Value.ToString(CultureInfo.InvariantCulture) : "نظام عام",
            !string.IsNullOrWhiteSpace(log.PerformedByName)
                ? log.PerformedByName.Trim()
                : (log.PerformedBy?.Name?.Trim() ?? string.Empty),
            log.ActionDescription?.Trim() ?? string.Empty,
            BuildOneLineDiffSummary(log)
        }).ToList();

        await Task.Run(() =>
        {
            var targetFullPath = Path.GetFullPath(filePath);
            var directory = Path.GetDirectoryName(targetFullPath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempFilePath = Path.Combine(
                directory ?? Path.GetTempPath(),
                $".{Path.GetFileName(targetFullPath)}.{Guid.NewGuid():N}.tmp");

            try
            {
                using (var writer = new StreamWriter(
                    tempFilePath,
                    append: false,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)))
                {
                    writer.NewLine = "\r\n";
                    writer.WriteLine(string.Join(",", AuditCsvHeaders.Select(FormatCsvField)));

                    foreach (var row in rows)
                    {
                        writer.WriteLine(string.Join(",", row.Select(FormatCsvField)));
                    }

                    writer.Flush();
                }

                File.Move(tempFilePath, targetFullPath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempFilePath))
                {
                    try
                    {
                        File.Delete(tempFilePath);
                    }
                    catch
                    {
                        // Best-effort cleanup of temp CSV file
                    }
                }
            }
        });

        return filePath;
    }

    private static bool TryParseFlatJsonObject(
        string? rawJson,
        out Dictionary<string, string> values,
        out List<string> keyOrder)
    {
        values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        keyOrder = new List<string>();

        if (string.IsNullOrWhiteSpace(rawJson))
        {
            return true;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                var key = prop.Name;
                if (!values.ContainsKey(key))
                {
                    keyOrder.Add(key);
                }

                values[key] = IsSensitiveKey(key)
                    ? MaskedSensitiveValue
                    : FormatJsonValue(key, prop.Value);
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string FormatJsonValue(string key, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                return EmptyValueDisplay;

            case JsonValueKind.True:
                return "نعم";

            case JsonValueKind.False:
                return "لا";

            case JsonValueKind.Number:
                if (string.Equals(key, "SubscriberType", StringComparison.OrdinalIgnoreCase) &&
                    element.TryGetInt32(out var subscriberTypeVal))
                {
                    return SubscriberTypes.GetArabicDisplayName(subscriberTypeVal);
                }

                if (ByteSizeKeys.Contains(key) && element.TryGetInt64(out var bytes) && bytes >= 0)
                {
                    return FileManagerService.FormatFileSizeBytes(bytes);
                }

                return element.GetRawText();

            case JsonValueKind.String:
                var str = element.GetString();
                if (string.IsNullOrWhiteSpace(str))
                {
                    return EmptyValueDisplay;
                }

                return FormatStringValue(key, str);

            case JsonValueKind.Array:
            case JsonValueKind.Object:
                return element.GetRawText();

            default:
                return EmptyValueDisplay;
        }
    }

    private static string FormatStringValue(string key, string value)
    {
        var trimmed = value.Trim();

        if (string.Equals(key, "Role", StringComparison.OrdinalIgnoreCase))
        {
            return EmployeeRoles.GetArabicDisplayName(trimmed);
        }

        if (string.Equals(key, "flow", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed switch
            {
                "InitialSetup" => "إعداد أولي",
                "ForcedChange" => "تغيير إجباري",
                "SelfChange" => "تغيير شخصي",
                _ => trimmed
            };
        }

        if (string.Equals(key, "mode", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed switch
            {
                "PromotedExisting" => "ترقية موظف حالي",
                "CreatedNew" => "إنشاء حساب جديد",
                _ => trimmed
            };
        }

        if (IsoDatePattern.IsMatch(trimmed) &&
            DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDate))
        {
            if (!DateDisplayFormatter.IsValidDisplayDate(parsedDate))
            {
                return EmptyValueDisplay;
            }

            return parsedDate.TimeOfDay == TimeSpan.Zero
                ? DateDisplayFormatter.FormatDate(parsedDate, EmptyValueDisplay)
                : DateDisplayFormatter.FormatDateTime(parsedDate, EmptyValueDisplay);
        }

        return trimmed;
    }
}
