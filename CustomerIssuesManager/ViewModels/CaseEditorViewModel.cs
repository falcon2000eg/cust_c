using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace CustomerIssuesManager.ViewModels;

public static class CaseFormFieldKeys
{
    public const string CustomerName = nameof(CustomerName);
    public const string Title = nameof(Title);
    public const string SubscriberNumber = nameof(SubscriberNumber);
    public const string Phone = nameof(Phone);
    public const string SubscriberType = nameof(SubscriberType);
    public const string BusinessActivity = nameof(BusinessActivity);
    public const string MeterNumber = nameof(MeterNumber);
    public const string MeterCode = nameof(MeterCode);
    public const string ProblemDescription = nameof(ProblemDescription);
    public const string Category = nameof(Category);
    public const string Status = nameof(Status);
    public const string Priority = nameof(Priority);
    public const string LastMeterReading = nameof(LastMeterReading);
    public const string DebtAmount = nameof(DebtAmount);
    public const string ReceivedDate = nameof(ReceivedDate);
    public const string LastReadingDate = nameof(LastReadingDate);
}

public sealed record CaseFormInput(
    string? CustomerName,
    string? Title,
    string? SubscriberNumber,
    bool AllowUnchangedLegacySubscriberNumber,
    string? Phone,
    string? Address,
    string? ProblemDescription,
    string? ActionsTaken,
    int? SelectedCategoryId,
    string? SelectedStatus,
    string? SelectedPriority,
    int? SelectedResponsibleEmployeeId,
    string? LastMeterReadingText,
    DateTime? LastReadingDate,
    string? DebtAmountText,
    DateTime? ReceivedDate,
    int? SelectedSubscriberType = null,
    int? SelectedBusinessActivityId = null,
    string? MeterNumber = null,
    int? SelectedMeterCodeId = null);

public sealed record CaseFormValidationResult(
    bool IsValid,
    IReadOnlyDictionary<string, string> FieldErrors,
    IReadOnlyList<string> SummaryErrors,
    string? FirstInvalidFieldKey,
    string? ResolvedSubscriberNumber,
    string? ResolvedPhone,
    decimal? ParsedLastMeterReading,
    decimal? ParsedDebtAmount,
    int? ResolvedSubscriberType = null,
    int? ResolvedBusinessActivityId = null,
    string? ResolvedMeterNumber = null,
    int? ResolvedMeterCodeId = null)
{
    public string BannerSummaryText => IsValid
        ? string.Empty
        : $"يرجى تصحيح الحقول المحددة بالأسفل ({SummaryErrors.Count} خطأ) ثم إعادة المحاولة.";
}

public sealed record CaseActionControlState(
    bool HasSavedCase,
    bool HasSubscriberNumber,
    string ViewSubscriberProfileToolTip,
    string SaveButtonToolTip,
    string PrintButtonToolTip,
    string ExportPdfButtonToolTip,
    bool HasAttachmentSelection,
    string AttachButtonToolTip,
    string OpenCaseFolderButtonToolTip,
    string BackupAttachmentsZipButtonToolTip,
    string OpenAttachmentFileButtonToolTip,
    string OpenAttachmentLocationButtonToolTip,
    string AttachmentDetailsButtonToolTip,
    string MoveAttachmentButtonToolTip,
    string DeleteAttachmentButtonToolTip,
    bool HasCorrespondenceSelection,
    string AddCorrespondenceButtonToolTip,
    string EditCorrespondenceButtonToolTip,
    string DeleteCorrespondenceButtonToolTip,
    string ExportCaseCorrespondencesPdfButtonToolTip,
    bool HasAuditSelection,
    string ViewCaseAuditDetailsButtonToolTip);

/// <summary>
/// Unit-testable ViewModel owning MainWindow's complaint editor state, dirty-flag tracking,
/// legacy-safe field preservation, unified validation, detached concurrency payload construction,
/// save/delete operations, and action-button enablement/tooltips.
/// </summary>
public sealed class CaseEditorViewModel : ViewModelBase
{
    private readonly ICaseService _caseService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;

    private Case? _selectedCase;
    private int _selectedCaseIndex = -1;
    private bool _hasUnsavedChanges;
    private bool _isLoadingCase;
    private bool _isSaving;
    private bool _isDeleting;
    private string? _originalSelectedPhone;
    private DateTime? _originalSelectedReceivedDate;
    private DateTime? _originalSelectedLastReadingDate;

    public CaseEditorViewModel(
        ICaseService caseService,
        ICurrentUserSession currentUserSession,
        TimeProvider timeProvider)
    {
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public Case? SelectedCase
    {
        get => _selectedCase;
        private set => SetProperty(ref _selectedCase, value);
    }

    public int SelectedCaseIndex
    {
        get => _selectedCaseIndex;
        set => SetProperty(ref _selectedCaseIndex, value);
    }

    public bool HasUnsavedChanges
    {
        get => _hasUnsavedChanges;
        set => SetProperty(ref _hasUnsavedChanges, value);
    }

    public bool IsLoadingCase
    {
        get => _isLoadingCase;
        set => SetProperty(ref _isLoadingCase, value);
    }

    public bool IsSaving
    {
        get => _isSaving;
        set => SetProperty(ref _isSaving, value);
    }

    public bool IsDeleting
    {
        get => _isDeleting;
        set => SetProperty(ref _isDeleting, value);
    }

    public string? OriginalSelectedPhone => _originalSelectedPhone;
    public DateTime? OriginalSelectedReceivedDate => _originalSelectedReceivedDate;
    public DateTime? OriginalSelectedLastReadingDate => _originalSelectedLastReadingDate;

    public bool HasSavedCase => _selectedCase != null && _selectedCase.Id > 0;

    public void SetSelectedCase(Case caseItem, int indexInAllCases)
    {
        ArgumentNullException.ThrowIfNull(caseItem);

        SelectedCase = caseItem;
        SelectedCaseIndex = indexInAllCases;
        _originalSelectedPhone = caseItem.Phone;
        _originalSelectedReceivedDate = caseItem.ReceivedDate;
        _originalSelectedLastReadingDate = caseItem.LastReadingDate;
        HasUnsavedChanges = false;
    }

    public void ClearSelection()
    {
        SelectedCase = null;
        SelectedCaseIndex = -1;
        _originalSelectedPhone = null;
        _originalSelectedReceivedDate = null;
        _originalSelectedLastReadingDate = null;
        HasUnsavedChanges = false;
    }

    public void MarkUnsavedChanges()
    {
        if (!_isLoadingCase && _selectedCase != null)
        {
            HasUnsavedChanges = true;
        }
    }

    public bool IsUnchangedLegacyPhone(string? currentPhoneText)
    {
        return _selectedCase != null &&
               string.Equals(currentPhoneText ?? string.Empty, _originalSelectedPhone ?? string.Empty, StringComparison.Ordinal);
    }

    public bool IsUnchangedNullLegacyReceivedDate(DateTime? currentReceivedDate)
    {
        return _selectedCase != null &&
               _originalSelectedReceivedDate == null &&
               currentReceivedDate == null;
    }

    public bool TryGetCurrentUserId(out int userId)
    {
        if (_currentUserSession.CurrentUser?.Id is int sessionUserId && sessionUserId > 0)
        {
            userId = sessionUserId;
            return true;
        }

        if (App.CurrentUser?.Id is int appUserId && appUserId > 0)
        {
            userId = appUserId;
            return true;
        }

        userId = 0;
        return false;
    }

    public CaseFormValidationResult ValidateForm(CaseFormInput input)
    {
        ArgumentNullException.ThrowIfNull(input);

        var fieldErrors = new Dictionary<string, string>(StringComparer.Ordinal);
        var summaryErrors = new List<string>();
        string? firstInvalid = null;

        void RecordInvalid(string key, string fieldMessage, string summaryMessage)
        {
            firstInvalid ??= key;
            fieldErrors[key] = fieldMessage;
            summaryErrors.Add(summaryMessage);
        }

        // 1. Customer Name (required)
        if (string.IsNullOrWhiteSpace(input.CustomerName))
        {
            RecordInvalid(CaseFormFieldKeys.CustomerName, "اسم العميل مطلوب", "• اسم العميل مطلوب");
        }

        // 2. Title (optional, max length)
        var candidateTitle = input.Title?.Trim();
        if (!string.IsNullOrEmpty(candidateTitle) && candidateTitle.Length > CaseService.MaxCaseTitleLength)
        {
            var titleError = $"موضوع الشكوى لا يمكن أن يزيد عن {CaseService.MaxCaseTitleLength} حرفاً";
            RecordInvalid(CaseFormFieldKeys.Title, titleError, $"• {titleError}");
        }

        // 3. Subscriber Number (optional; unchanged legacy preserved; otherwise 14-digit canonical)
        string? resolvedSubscriberNumber = null;
        if (input.AllowUnchangedLegacySubscriberNumber)
        {
            resolvedSubscriberNumber = _selectedCase?.SubscriberNumber;
        }
        else if (!string.IsNullOrWhiteSpace(input.SubscriberNumber))
        {
            if (SubscriberNumberFormatter.TryFormat(input.SubscriberNumber, out var canonicalSubscriberNumber))
            {
                resolvedSubscriberNumber = canonicalSubscriberNumber;
            }
            else
            {
                RecordInvalid(
                    CaseFormFieldKeys.SubscriberNumber,
                    $"يجب أن يتكون رقم المشترك من 14 رقماً بالصيغة {SubscriberNumberFormatter.ExampleFormat}",
                    $"• رقم المشترك غير مكتمل أو غير صحيح (يجب أن يتكون من 14 رقماً بالصيغة: {SubscriberNumberFormatter.ExampleFormat})");
            }
        }

        // 4. Phone (optional; unchanged legacy preserved; otherwise 7-15 digits)
        string? resolvedPhone;
        if (IsUnchangedLegacyPhone(input.Phone))
        {
            resolvedPhone = _originalSelectedPhone;
        }
        else
        {
            var trimmedPhone = input.Phone?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(trimmedPhone))
            {
                resolvedPhone = null;
            }
            else if (ValidatePhoneFormat(trimmedPhone, out var phoneError))
            {
                resolvedPhone = trimmedPhone;
            }
            else
            {
                resolvedPhone = null;
                RecordInvalid(
                    CaseFormFieldKeys.Phone,
                    phoneError!,
                    "• رقم الهاتف غير صحيح (يجب أن يتكون من 7 إلى 15 رقماً دون حروف)");
            }
        }

        // 4b. Subscriber Type & Business Activity (conditional: Commercial requires active/assigned BusinessActivityId)
        int? resolvedSubscriberType = input.SelectedSubscriberType;
        int? resolvedBusinessActivityId = null;
        if (!SubscriberTypes.IsValid(resolvedSubscriberType))
        {
            RecordInvalid(
                CaseFormFieldKeys.SubscriberType,
                "نوع المشترك غير صالح",
                "• نوع المشترك غير صالح");
        }
        else if (SubscriberTypes.IsCommercial(resolvedSubscriberType))
        {
            if (!input.SelectedBusinessActivityId.HasValue || input.SelectedBusinessActivityId.Value <= 0)
            {
                RecordInvalid(
                    CaseFormFieldKeys.BusinessActivity,
                    "النشاط التجاري مطلوب عند اختيار نوع المشترك «تجاري»",
                    "• النشاط التجاري مطلوب عند اختيار نوع المشترك «تجاري»");
            }
            else
            {
                resolvedBusinessActivityId = input.SelectedBusinessActivityId.Value;
            }
        }

        // 4c. Meter Number (optional, max 64 chars) & Meter Code (optional)
        var trimmedMeterNumber = input.MeterNumber?.Trim();
        string? resolvedMeterNumber = string.IsNullOrEmpty(trimmedMeterNumber) ? null : trimmedMeterNumber;
        if (resolvedMeterNumber != null && resolvedMeterNumber.Length > CaseService.MaxMeterNumberLength)
        {
            var meterErr = $"رقم العداد لا يمكن أن يزيد عن {CaseService.MaxMeterNumberLength} حرفاً";
            RecordInvalid(CaseFormFieldKeys.MeterNumber, meterErr, $"• {meterErr}");
        }

        int? resolvedMeterCodeId = input.SelectedMeterCodeId is > 0 ? input.SelectedMeterCodeId : null;

        // 5. Problem Description (required)
        if (string.IsNullOrWhiteSpace(input.ProblemDescription))
        {
            RecordInvalid(CaseFormFieldKeys.ProblemDescription, "وصف الشكوى مطلوب", "• وصف الشكوى مطلوب");
        }

        // 6. Category, Status, Priority (required)
        if (!input.SelectedCategoryId.HasValue || input.SelectedCategoryId.Value <= 0)
        {
            RecordInvalid(CaseFormFieldKeys.Category, "تصنيف الشكوى مطلوب", "• تصنيف الشكوى مطلوب");
        }

        if (string.IsNullOrWhiteSpace(input.SelectedStatus))
        {
            RecordInvalid(CaseFormFieldKeys.Status, "حالة الشكوى مطلوب", "• حالة الشكوى مطلوبة");
        }

        if (string.IsNullOrWhiteSpace(input.SelectedPriority))
        {
            RecordInvalid(CaseFormFieldKeys.Priority, "الأولوية مطلوب", "• أولوية الشكوى مطلوبة");
        }

        // 7. Last Meter Reading (optional non-negative numeric)
        decimal? parsedLastMeterReading = null;
        if (!string.IsNullOrWhiteSpace(input.LastMeterReadingText))
        {
            if (ArabicTextNormalizer.TryParseNonNegativeDecimal(input.LastMeterReadingText, out var lastMeter))
            {
                parsedLastMeterReading = lastMeter;
            }
            else
            {
                RecordInvalid(
                    CaseFormFieldKeys.LastMeterReading,
                    "يجب أن تكون قراءة العداد رقماً غير سالب",
                    "• قيمة آخر قراءة للعداد غير صحيحة (يرجى إدخال رقم غير سالب)");
            }
        }

        // 8. Debt Amount (optional non-negative numeric)
        decimal? parsedDebtAmount = null;
        if (!string.IsNullOrWhiteSpace(input.DebtAmountText))
        {
            if (ArabicTextNormalizer.TryParseNonNegativeDecimal(input.DebtAmountText, out var debt))
            {
                parsedDebtAmount = debt;
            }
            else
            {
                RecordInvalid(
                    CaseFormFieldKeys.DebtAmount,
                    "يجب أن تكون المديونية رقماً غير سالب",
                    "• مبلغ المديونية غير صحيح (يرجى إدخال رقم غير سالب)");
            }
        }

        var today = _timeProvider.GetLocalNow().Date;

        // 9. Received Date (required & not future; preserve untouched legacy null/date)
        if (!IsUnchangedNullLegacyReceivedDate(input.ReceivedDate))
        {
            if (!input.ReceivedDate.HasValue)
            {
                RecordInvalid(CaseFormFieldKeys.ReceivedDate, "تاريخ الاستلام مطلوب", "• تاريخ الاستلام مطلوب");
            }
            else
            {
                var dateCheck = CaseDateValidator.ValidateNotFutureDate(
                    input.ReceivedDate,
                    "تاريخ الاستلام",
                    _originalSelectedReceivedDate,
                    today);
                if (!dateCheck.IsValid)
                {
                    var msg = dateCheck.ErrorMessage ?? "تاريخ الاستلام غير صالح";
                    RecordInvalid(CaseFormFieldKeys.ReceivedDate, msg, $"• {msg}");
                }
            }
        }

        // 10. Last Reading Date (optional & not future; preserve untouched legacy date)
        var lastReadingCheck = CaseDateValidator.ValidateNotFutureDate(
            input.LastReadingDate,
            "تاريخ آخر قراءة",
            _originalSelectedLastReadingDate,
            today);
        if (!lastReadingCheck.IsValid)
        {
            var msg = lastReadingCheck.ErrorMessage ?? "تاريخ آخر قراءة غير صالح";
            RecordInvalid(CaseFormFieldKeys.LastReadingDate, msg, $"• {msg}");
        }

        return new CaseFormValidationResult(
            IsValid: fieldErrors.Count == 0,
            FieldErrors: fieldErrors,
            SummaryErrors: summaryErrors,
            FirstInvalidFieldKey: firstInvalid,
            ResolvedSubscriberNumber: resolvedSubscriberNumber,
            ResolvedPhone: resolvedPhone,
            ParsedLastMeterReading: parsedLastMeterReading,
            ParsedDebtAmount: parsedDebtAmount,
            ResolvedSubscriberType: resolvedSubscriberType,
            ResolvedBusinessActivityId: resolvedBusinessActivityId,
            ResolvedMeterNumber: resolvedMeterNumber,
            ResolvedMeterCodeId: resolvedMeterCodeId);
    }

    public Case BuildDetachedUpdatePayload(Case targetCase, CaseFormInput input, CaseFormValidationResult validation)
    {
        ArgumentNullException.ThrowIfNull(targetCase);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(validation);

        var newStatus = !string.IsNullOrWhiteSpace(input.SelectedStatus)
            ? input.SelectedStatus.Trim()
            : CaseStatuses.Default;
        var newPriority = CasePriorities.Normalize(input.SelectedPriority);
        var trimmedCustomerName = (input.CustomerName ?? string.Empty).Trim();
        var trimmedTitle = input.Title?.Trim();
        var trimmedAddress = input.Address?.Trim();
        var trimmedProblemDescription = (input.ProblemDescription ?? string.Empty).Trim();
        var trimmedActionsTaken = input.ActionsTaken?.Trim();

        return new Case
        {
            Id = targetCase.Id,
            CaseNumber = targetCase.CaseNumber,
            RowVersion = targetCase.RowVersion,
            CustomerName = trimmedCustomerName,
            Title = string.IsNullOrEmpty(trimmedTitle) ? null : trimmedTitle,
            SubscriberNumber = validation.ResolvedSubscriberNumber,
            Phone = validation.ResolvedPhone,
            Address = string.IsNullOrEmpty(trimmedAddress) ? null : trimmedAddress,
            SubscriberType = validation.ResolvedSubscriberType,
            BusinessActivityId = validation.ResolvedBusinessActivityId,
            BusinessActivity = null,
            MeterNumber = validation.ResolvedMeterNumber,
            MeterCodeId = validation.ResolvedMeterCodeId,
            MeterCode = null,
            CategoryId = input.SelectedCategoryId ?? targetCase.CategoryId,
            Category = null!,
            Status = newStatus,
            Priority = newPriority,
            ProblemDescription = trimmedProblemDescription,
            ActionsTaken = string.IsNullOrEmpty(trimmedActionsTaken) ? null : trimmedActionsTaken,
            LastMeterReading = validation.ParsedLastMeterReading,
            LastReadingDate = input.LastReadingDate,
            DebtAmount = validation.ParsedDebtAmount,
            ReceivedDate = input.ReceivedDate,
            CreatedDate = targetCase.CreatedDate,
            CreatedById = targetCase.CreatedById,
            CreatedBy = null!,
            SolvedDate = targetCase.SolvedDate,
            SolvedById = targetCase.SolvedById,
            ResponsibleEmployeeId = input.SelectedResponsibleEmployeeId,
            ResponsibleEmployee = null
        };
    }

    public static void ApplySavedPayloadToCase(
        Case targetCase,
        Case casePayload,
        CategoryPickerOption? selectedCategory,
        IReadOnlyList<IssueCategory> allCategories)
    {
        ArgumentNullException.ThrowIfNull(targetCase);
        ArgumentNullException.ThrowIfNull(casePayload);

        targetCase.CustomerName = casePayload.CustomerName;
        targetCase.Title = casePayload.Title;
        targetCase.SubscriberNumber = casePayload.SubscriberNumber;
        targetCase.Phone = casePayload.Phone;
        targetCase.Address = casePayload.Address;
        targetCase.SubscriberType = casePayload.SubscriberType;
        targetCase.BusinessActivityId = casePayload.BusinessActivityId;
        targetCase.BusinessActivity = casePayload.BusinessActivity;
        targetCase.MeterNumber = casePayload.MeterNumber;
        targetCase.MeterCodeId = casePayload.MeterCodeId;
        targetCase.MeterCode = casePayload.MeterCode;
        targetCase.CategoryId = casePayload.CategoryId;
        if (selectedCategory != null)
        {
            targetCase.Category = allCategories.FirstOrDefault(c => c.Id == selectedCategory.Id)
                ?? new IssueCategory
                {
                    Id = selectedCategory.Id,
                    CategoryName = selectedCategory.CategoryName,
                    ColorCode = selectedCategory.ColorCode,
                    IsActive = selectedCategory.IsActive
                };
        }
        targetCase.Status = casePayload.Status;
        targetCase.Priority = casePayload.Priority;
        targetCase.ProblemDescription = casePayload.ProblemDescription;
        targetCase.ActionsTaken = casePayload.ActionsTaken;
        targetCase.LastMeterReading = casePayload.LastMeterReading;
        targetCase.LastReadingDate = casePayload.LastReadingDate;
        targetCase.DebtAmount = casePayload.DebtAmount;
        targetCase.ReceivedDate = casePayload.ReceivedDate;
        targetCase.ResponsibleEmployeeId = casePayload.ResponsibleEmployeeId;
        targetCase.ResponsibleEmployee = casePayload.ResponsibleEmployee;
        targetCase.ModifiedDate = casePayload.ModifiedDate;
        targetCase.ModifiedById = casePayload.ModifiedById;
        targetCase.ModifiedBy = casePayload.ModifiedBy;
        targetCase.SolvedDate = casePayload.SolvedDate;
        targetCase.SolvedById = casePayload.SolvedById;
        targetCase.SolvedBy = casePayload.SolvedBy;
        targetCase.RowVersion = casePayload.RowVersion;
    }

    public async Task<IReadOnlyList<Case>> FindDuplicateSubscriberCasesAsync(string subscriberNumber, int excludeCaseId)
    {
        return await _caseService.FindCasesBySubscriberNumberAsync(subscriberNumber, excludeCaseId);
    }

    public async Task SaveCaseAsync(Case casePayload, int modifierUserId)
    {
        await _caseService.UpdateCaseAsync(casePayload, modifierUserId);
    }

    public async Task<Case?> GetFreshCaseByIdAsync(int caseId)
    {
        return await _caseService.GetCaseByIdAsync(caseId);
    }

    public async Task DeleteCaseAsync(int caseId, int deleterUserId)
    {
        await _caseService.DeleteCaseAsync(caseId, deleterUserId);
    }

    public CaseActionControlState ComputeActionControlState(
        string? currentSubscriberNumberText,
        bool hasAttachmentSelection,
        bool hasCorrespondenceSelection,
        bool hasAuditSelection)
    {
        bool hasSavedCase = HasSavedCase;
        bool hasSubNumber = hasSavedCase && !string.IsNullOrWhiteSpace(currentSubscriberNumberText);
        bool attachmentSelected = hasSavedCase && hasAttachmentSelection;
        bool correspondenceSelected = hasSavedCase && hasCorrespondenceSelection;
        bool auditSelected = hasSavedCase && hasAuditSelection;

        return new CaseActionControlState(
            HasSavedCase: hasSavedCase,
            HasSubscriberNumber: hasSubNumber,
            ViewSubscriberProfileToolTip: hasSubNumber
                ? "عرض ملف المشترك وسجل جميع شكاواه"
                : "اختر شكوى تحتوي على رقم مشترك لعرض ملف المشترك وسجل شكاواه",
            SaveButtonToolTip: hasSavedCase
                ? "حفظ التغييرات على الشكوى المحددة (Ctrl+S)"
                : "اختر شكوى من القائمة أولاً لتعديلها وحفظ التغييرات",
            PrintButtonToolTip: hasSavedCase
                ? "معاينة وطباعة تقرير الشكوى المحددة"
                : "اختر شكوى من القائمة أولاً لطباعة تقريرها",
            ExportPdfButtonToolTip: hasSavedCase
                ? "تصدير تقرير الشكوى المحددة بصيغة PDF"
                : "اختر شكوى من القائمة أولاً لتصدير تقريرها PDF",
            HasAttachmentSelection: attachmentSelected,
            AttachButtonToolTip: hasSavedCase
                ? "إرفاق ملف أو عدة ملفات بالشكوى المحددة (أو اسحب الملفات وأفلتها بالأسفل)"
                : "اختر شكوى من القائمة أولاً لإضافة مرفقات",
            OpenCaseFolderButtonToolTip: hasSavedCase
                ? "فتح مجلد مرفقات الشكوى المحددة على الجهاز"
                : "اختر شكوى من القائمة أولاً لفتح مجلد مرفقاتها",
            BackupAttachmentsZipButtonToolTip: hasSavedCase
                ? "حفظ جميع مرفقات هذه الشكوى في ملف مضغوط ZIP"
                : "اختر شكوى من القائمة أولاً لعمل نسخة مضغوطة من مرفقاتها",
            OpenAttachmentFileButtonToolTip: attachmentSelected
                ? "فتح المرفق المحدد مباشرة (Enter)"
                : "اختر مرفقاً من الجدول لفتحه",
            OpenAttachmentLocationButtonToolTip: attachmentSelected
                ? "فتح المجلد المحتوي على الملف وتحديده في المستكشف"
                : "اختر مرفقاً من الجدول لفتح موقعه",
            AttachmentDetailsButtonToolTip: attachmentSelected
                ? "عرض بيانات ومسار المرفق المحدد أو فتحه"
                : "اختر مرفقاً من الجدول لعرض تفاصيله",
            MoveAttachmentButtonToolTip: attachmentSelected
                ? "نقل المرفق المحدد إلى شكوى أخرى مع تحديث سجل التدقيق"
                : "اختر مرفقاً من الجدول لنقله إلى شكوى أخرى",
            DeleteAttachmentButtonToolTip: attachmentSelected
                ? "حذف المرفق المحدد من الشكوى"
                : "اختر مرفقاً من الجدول لحذفه",
            HasCorrespondenceSelection: correspondenceSelected,
            AddCorrespondenceButtonToolTip: hasSavedCase
                ? "إضافة مراسلة جديدة برقم سنوي تلقائي"
                : "اختر شكوى من القائمة أولاً لإضافة مراسلة",
            EditCorrespondenceButtonToolTip: correspondenceSelected
                ? "تعديل بيانات المراسلة المحددة أو تسجيل الرد"
                : "اختر مراسلة من الجدول لتعديلها",
            DeleteCorrespondenceButtonToolTip: correspondenceSelected
                ? "حذف المراسلة المحددة"
                : "اختر مراسلة من الجدول لحذفها",
            ExportCaseCorrespondencesPdfButtonToolTip: hasSavedCase
                ? "تصدير مراسلات هذه الشكوى بصيغة PDF"
                : "اختر شكوى من القائمة أولاً لتصدير مراسلاتها PDF",
            HasAuditSelection: auditSelected,
            ViewCaseAuditDetailsButtonToolTip: auditSelected
                ? "عرض فروق القيم القديمة والجديدة باللغة العربية (أو انقر مرتين على الصف)"
                : "اختر حركة من سجل التدقيق لعرض تفاصيلها");
    }

    private static bool ValidatePhoneFormat(string phone, out string? errorMessage)
    {
        int digitCount = 0;
        foreach (char c in phone)
        {
            if (SubscriberNumberFormatter.TryNormalizeDigit(c, out _))
            {
                digitCount++;
                continue;
            }

            if (c == '+' || c == '-' || c == ' ' || c == '(' || c == ')')
            {
                continue;
            }

            errorMessage = "يجب أن يحتوي رقم الهاتف على أرقام فقط (ويُسمح بالرموز + و - والمسافات)";
            return false;
        }

        if (digitCount < 7 || digitCount > 15)
        {
            errorMessage = "رقم الهاتف غير صحيح (يجب أن يتكون من 7 إلى 15 رقماً)";
            return false;
        }

        errorMessage = null;
        return true;
    }
}
