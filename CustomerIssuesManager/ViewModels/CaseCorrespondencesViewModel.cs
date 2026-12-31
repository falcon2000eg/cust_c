using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace CustomerIssuesManager.ViewModels;

/// <summary>
/// Unit-testable ViewModel coordinating complaint correspondences and audit-log snapshots,
/// directly injecting Sprint 29A's <see cref="ICorrespondenceService"/>.
/// </summary>
public sealed class CaseCorrespondencesViewModel : ViewModelBase
{
    private readonly ICorrespondenceService _correspondenceService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;

    private IReadOnlyList<Correspondence> _correspondences = Array.Empty<Correspondence>();
    private IReadOnlyList<AuditLog> _auditLogs = Array.Empty<AuditLog>();
    private Correspondence? _selectedCorrespondence;
    private AuditLog? _selectedAuditLog;
    private bool _hasSelectedCase;
    private int _pendingCorrespondencesCount;

    public CaseCorrespondencesViewModel(
        ICorrespondenceService correspondenceService,
        ICurrentUserSession currentUserSession,
        TimeProvider timeProvider)
    {
        _correspondenceService = correspondenceService ?? throw new ArgumentNullException(nameof(correspondenceService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public IReadOnlyList<Correspondence> Correspondences
    {
        get => _correspondences;
        private set
        {
            _correspondences = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsCorrespondencesEmptyStateVisible));
            OnPropertyChanged(nameof(CorrespondencesEmptyStateTitle));
            OnPropertyChanged(nameof(CorrespondencesEmptyStateHint));
        }
    }

    public IReadOnlyList<AuditLog> AuditLogs
    {
        get => _auditLogs;
        private set
        {
            _auditLogs = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsAuditLogEmptyStateVisible));
            OnPropertyChanged(nameof(AuditLogEmptyStateTitle));
            OnPropertyChanged(nameof(AuditLogEmptyStateHint));
        }
    }

    public Correspondence? SelectedCorrespondence
    {
        get => _selectedCorrespondence;
        set => SetProperty(ref _selectedCorrespondence, value);
    }

    public AuditLog? SelectedAuditLog
    {
        get => _selectedAuditLog;
        set => SetProperty(ref _selectedAuditLog, value);
    }

    public bool HasSelectedCase
    {
        get => _hasSelectedCase;
        private set
        {
            if (SetProperty(ref _hasSelectedCase, value))
            {
                OnPropertyChanged(nameof(IsCorrespondencesEmptyStateVisible));
                OnPropertyChanged(nameof(CorrespondencesEmptyStateTitle));
                OnPropertyChanged(nameof(CorrespondencesEmptyStateHint));
                OnPropertyChanged(nameof(IsAuditLogEmptyStateVisible));
                OnPropertyChanged(nameof(AuditLogEmptyStateTitle));
                OnPropertyChanged(nameof(AuditLogEmptyStateHint));
            }
        }
    }

    public int PendingCorrespondencesCount
    {
        get => _pendingCorrespondencesCount;
        private set
        {
            if (SetProperty(ref _pendingCorrespondencesCount, value))
            {
                OnPropertyChanged(nameof(PendingButtonLabel));
            }
        }
    }

    public string PendingButtonLabel => _pendingCorrespondencesCount > 0
        ? $"مراسلات بانتظار الرد ({_pendingCorrespondencesCount})"
        : "مراسلات بانتظار الرد";

    public bool IsCorrespondencesEmptyStateVisible => _correspondences.Count == 0;

    public string CorrespondencesEmptyStateTitle => _hasSelectedCase
        ? "لا توجد مراسلات لهذه الشكوى حالياً"
        : "اختر شكوى من القائمة لعرض مراسلاتها";

    public string CorrespondencesEmptyStateHint => _hasSelectedCase
        ? "يمكنك إضافة مراسلة جديدة برقم سنوي تلقائي من زر «إضافة مراسلة» بالأعلى."
        : string.Empty;

    public bool IsAuditLogEmptyStateVisible => _auditLogs.Count == 0;

    public string AuditLogEmptyStateTitle => _hasSelectedCase
        ? "لا توجد حركات مسجلة في سجل التدقيق لهذه الشكوى"
        : "اختر شكوى من القائمة لعرض سجل التدقيق";

    public string AuditLogEmptyStateHint => string.Empty;

    public void LoadFromCase(Case? caseData)
    {
        HasSelectedCase = caseData != null && caseData.Id > 0;
        SelectedCorrespondence = null;
        SelectedAuditLog = null;

        Correspondences = caseData?.Correspondences != null
            ? caseData.Correspondences.OrderBy(c => c.YearlySequenceNumber).ToList()
            : new List<Correspondence>();

        AuditLogs = caseData?.AuditLogs != null
            ? caseData.AuditLogs.OrderByDescending(l => l.Timestamp).ToList()
            : new List<AuditLog>();
    }

    public void Clear()
    {
        HasSelectedCase = false;
        SelectedCorrespondence = null;
        SelectedAuditLog = null;
        Correspondences = Array.Empty<Correspondence>();
        AuditLogs = Array.Empty<AuditLog>();
    }

    public async Task<Correspondence> AddCorrespondenceAsync(
        Correspondence correspondence,
        int modifierUserId,
        int? authorEmployeeId)
    {
        ArgumentNullException.ThrowIfNull(correspondence);
        if (correspondence.CreatedDate == default)
        {
            correspondence.CreatedDate = _timeProvider.GetLocalNow().DateTime;
        }

        return await _correspondenceService.AddCorrespondenceAsync(
            correspondence,
            modifierUserId,
            authorEmployeeId);
    }

    public async Task<Correspondence> UpdateCorrespondenceAsync(
        Correspondence correspondenceToUpdate,
        int modifierUserId,
        int authorEmployeeId)
    {
        ArgumentNullException.ThrowIfNull(correspondenceToUpdate);
        return await _correspondenceService.UpdateCorrespondenceAsync(
            correspondenceToUpdate,
            modifierUserId,
            authorEmployeeId);
    }

    public async Task DeleteCorrespondenceAsync(int correspondenceId, int? deleterUserId = null)
    {
        int? effectiveDeleterId = deleterUserId ?? _currentUserSession.CurrentUser?.Id ?? App.CurrentUser?.Id;
        await _correspondenceService.DeleteCorrespondenceAsync(correspondenceId, effectiveDeleterId);
    }

    public async Task<int> RefreshPendingCountAsync()
    {
        var pending = await _correspondenceService.GetPendingReplyCorrespondencesAsync();
        PendingCorrespondencesCount = pending.Count;
        return PendingCorrespondencesCount;
    }
}
