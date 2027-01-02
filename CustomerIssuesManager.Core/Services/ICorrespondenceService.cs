using CustomerIssuesManager.Core.Models;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface ICorrespondenceService
{
    Task<Correspondence> AddCorrespondenceAsync(Correspondence correspondence);
    Task<Correspondence> AddCorrespondenceAsync(Correspondence correspondence, int modifierId, int? authorEmployeeId = null);
    Task<Correspondence> UpdateCorrespondenceAsync(Correspondence correspondenceToUpdate, int modifierId);
    Task<Correspondence> UpdateCorrespondenceAsync(Correspondence correspondenceToUpdate, int modifierId, int authorEmployeeId);
    Task DeleteCorrespondenceAsync(int correspondenceId);
    Task DeleteCorrespondenceAsync(int correspondenceId, int? deleterId);
    Task<string> GetNextYearlySequenceNumberAsync(int year);
    Task<IEnumerable<Correspondence>> SearchCorrespondencesByYearlyNumberAsync(string yearlyNumber);
    Task<IEnumerable<Correspondence>> GetAllCorrespondencesAsync();
    Task<List<PendingCorrespondenceItem>> GetPendingReplyCorrespondencesAsync();
    Task<Correspondence?> GetCorrespondenceByIdAsync(int correspondenceId);
    Task<List<Attachment>> GetCorrespondenceAttachmentsAsync(int correspondenceId);
}
