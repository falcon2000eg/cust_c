using CustomerIssuesManager.Core.Models;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface ICaseStatisticsService
{
    Task<CaseStatistics> GetCaseStatisticsAsync();
}
