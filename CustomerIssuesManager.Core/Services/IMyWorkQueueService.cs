using CustomerIssuesManager.Core.Models;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface IMyWorkQueueService
{
    Task<MyWorkQueueSummary> GetMyWorkQueueAsync(
        MyWorkScope scope = MyWorkScope.AssignedToMe,
        int? employeeId = null,
        CancellationToken cancellationToken = default);
}
