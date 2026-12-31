using CustomerIssuesManager.Core.Models;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface IRecycleBinService
{
    Task<List<DeletedCaseItem>> GetDeletedCasesAsync();
    Task<List<DeletedCorrespondenceItem>> GetDeletedCorrespondencesAsync();
    Task RestoreCaseAsync(int caseId, int? actorId = null);
    Task RestoreCorrespondenceAsync(int correspondenceId, int? actorId = null);
    Task<PermanentDeleteResult> PermanentDeleteCaseAsync(int caseId, int? actorId = null);
    Task PermanentDeleteCorrespondenceAsync(int correspondenceId, int? actorId = null);
    Task<PermanentDeleteResult> EmptyRecycleBinAsync(int? actorId = null);
}
