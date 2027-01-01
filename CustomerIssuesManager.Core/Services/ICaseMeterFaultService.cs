using CustomerIssuesManager.Core.Models;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// واجهة خدمة إدارة أعطال العداد المرتبطة بالشكاوى (1:N) مع الحساب الديناميكي للأيام.
/// </summary>
public interface ICaseMeterFaultService
{
    Task<CaseMeterFaultsOverviewDto> GetFaultsForCaseAsync(
        int caseId,
        CancellationToken cancellationToken = default);

    Task<CaseMeterFaultDto> AddFaultAsync(
        int caseId,
        SaveCaseMeterFaultRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<CaseMeterFaultDto> UpdateFaultAsync(
        int faultId,
        SaveCaseMeterFaultRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task SoftDeleteFaultAsync(
        int faultId,
        int? actorId = null,
        CancellationToken cancellationToken = default);
}
