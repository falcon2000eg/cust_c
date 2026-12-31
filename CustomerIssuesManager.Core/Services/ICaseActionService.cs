using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface ICaseActionService
{
    Task<List<CaseAction>> GetActionsByCaseIdAsync(int caseId, CancellationToken cancellationToken = default);

    Task<CaseAction> AddActionAsync(
        int caseId,
        DateTime actionDate,
        string actionType,
        string notes,
        int? performedByEmployeeId = null,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<CaseAction> UpdateActionAsync(
        int actionId,
        DateTime actionDate,
        string actionType,
        string notes,
        int? performedByEmployeeId = null,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task DeleteActionAsync(
        int actionId,
        int? actorId = null,
        CancellationToken cancellationToken = default);
}
