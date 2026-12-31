using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace CustomerIssuesManager.ViewModels;

public sealed record AttachmentDeleteOutcome(
    bool Deleted,
    string? ManagedFileDeleteWarning);

/// <summary>
/// Unit-testable ViewModel coordinating complaint attachments state, empty states,
/// managed-vs-linked delete rules, and case-folder lookup.
/// </summary>
public sealed class CaseAttachmentsViewModel : ViewModelBase
{
    private readonly ICaseService _caseService;
    private readonly IFileManagerService _fileManagerService;
    private readonly ISettingsService _settingsService;
    private readonly ICurrentUserSession _currentUserSession;

    private IReadOnlyList<Attachment> _attachments = Array.Empty<Attachment>();
    private Attachment? _selectedAttachment;
    private bool _hasSelectedCase;

    public CaseAttachmentsViewModel(
        ICaseService caseService,
        IFileManagerService fileManagerService,
        ISettingsService settingsService,
        ICurrentUserSession currentUserSession)
    {
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        _settingsService = settingsService ?? throw new ArgumentNullException(nameof(settingsService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
    }

    public IFileManagerService FileManager => _fileManagerService;

    public IReadOnlyList<Attachment> Attachments
    {
        get => _attachments;
        private set
        {
            _attachments = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsEmptyStateVisible));
            OnPropertyChanged(nameof(EmptyStateTitle));
            OnPropertyChanged(nameof(EmptyStateHint));
        }
    }

    public Attachment? SelectedAttachment
    {
        get => _selectedAttachment;
        set => SetProperty(ref _selectedAttachment, value);
    }

    public bool HasSelectedCase
    {
        get => _hasSelectedCase;
        private set
        {
            if (SetProperty(ref _hasSelectedCase, value))
            {
                OnPropertyChanged(nameof(IsEmptyStateVisible));
                OnPropertyChanged(nameof(EmptyStateTitle));
                OnPropertyChanged(nameof(EmptyStateHint));
            }
        }
    }

    public bool IsEmptyStateVisible => _attachments.Count == 0;

    public string EmptyStateTitle => _hasSelectedCase
        ? "لا توجد مرفقات لهذه الشكوى حالياً"
        : "اختر شكوى من القائمة لعرض مرفقاتها";

    public string EmptyStateHint => _hasSelectedCase
        ? "يمكنك إضافة ملفات من زر «إضافة مرفق» أو سحبها وإفلاتها هنا مباشرة أو لصق صورة من الحافظة (Ctrl+V)."
        : string.Empty;

    public void LoadFromCase(Case? caseData)
    {
        HasSelectedCase = caseData != null && caseData.Id > 0;
        SelectedAttachment = null;
        Attachments = caseData?.Attachments != null
            ? caseData.Attachments.ToList()
            : new List<Attachment>();
    }

    public void Clear()
    {
        HasSelectedCase = false;
        SelectedAttachment = null;
        Attachments = Array.Empty<Attachment>();
    }

    public bool GetDefaultCopyMode()
    {
        return _fileManagerService.IsCopyMode(_settingsService.GetAttachmentManagementMode());
    }

    public bool IsManagedAttachment(Attachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        return _fileManagerService.IsManagedAttachmentPath(attachment.FilePath);
    }

    public string BuildDeleteConfirmationMessage(Attachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        return IsManagedAttachment(attachment)
            ? $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل وحذف النسخة المحفوظة داخل مجلد مرفقات البرنامج."
            : $"هل أنت متأكد من حذف المرفق '{attachment.FileName}'؟\nسيتم حذف السجل من البرنامج فقط، وسيبقى الملف الأصلي في مكانه دون حذف.";
    }

    public async Task<AttachmentDeleteOutcome> DeleteAttachmentAsync(Attachment attachment, int? actorUserId = null)
    {
        ArgumentNullException.ThrowIfNull(attachment);

        bool isManagedCopy = IsManagedAttachment(attachment);
        int? effectiveActorId = actorUserId ?? _currentUserSession.CurrentUser?.Id ?? App.CurrentUser?.Id;

        await _caseService.DeleteAttachmentAsync(attachment.Id, effectiveActorId);

        string? managedFileDeleteWarning = null;
        if (isManagedCopy)
        {
            try
            {
                _fileManagerService.DeleteManagedFile(attachment.FilePath);
            }
            catch (Exception fileEx)
            {
                managedFileDeleteWarning =
                    $"تم حذف المرفق من سجل الشكوى، لكن تعذر حذف نسخة الملف من المجلد (قد يكون مفتوحاً في برنامج آخر).\n\nالتفاصيل: {fileEx.Message}";
            }
        }

        return new AttachmentDeleteOutcome(true, managedFileDeleteWarning);
    }

    public bool TryOpenCaseFolder(int caseId, out string? errorMessage)
    {
        return _fileManagerService.TryOpenCaseFolder(caseId, out errorMessage);
    }
}
