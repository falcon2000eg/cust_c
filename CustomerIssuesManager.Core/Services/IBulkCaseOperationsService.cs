using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface IBulkCaseOperationsService
{
    Task<BulkCaseOperationResult> BulkUpdateStatusAsync(
        IReadOnlyCollection<int> caseIds,
        string newStatus,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<BulkCaseOperationResult> BulkAssignEmployeeAsync(
        IReadOnlyCollection<int> caseIds,
        int? responsibleEmployeeId,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<BulkCaseOperationResult> BulkUpdateCategoryAsync(
        IReadOnlyCollection<int> caseIds,
        int categoryId,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<BulkCaseOperationResult> BulkUpdatePriorityAsync(
        IReadOnlyCollection<int> caseIds,
        string newPriority,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);

    Task<BulkCaseOperationResult> BulkSoftDeleteAsync(
        IReadOnlyCollection<int> caseIds,
        IProgress<BulkCaseOperationProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
