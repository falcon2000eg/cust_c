using CustomerIssuesManager.Core.Models;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface ICaseStatisticsService
{
    Task<CaseStatistics> GetCaseStatisticsAsync();
    Task<QuickFilterChipCountsSummary> GetQuickFilterChipCountsAsync(CancellationToken cancellationToken = default);
}
