using Microsoft.EntityFrameworkCore.Storage;
using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// Centralized transaction rollback helper that guarantees rollback exceptions are always logged
/// and never silently swallowed or allowed to mask the original business/database exception.
/// </summary>
internal static class TransactionRollbackHelper
{
    public static async Task RollbackSafelyAsync(
        IDbContextTransaction? transaction,
        Exception originalException,
        string operationName,
        ILoggingService? loggingService = null,
        bool rethrowAsAggregateOnRollbackFailure = false)
    {
        if (transaction == null)
        {
            return;
        }

        try
        {
            await transaction.RollbackAsync();
        }
        catch (Exception rollbackEx)
        {
            var message =
                $"Failed to rollback database transaction during {operationName} " +
                $"(original error: {originalException.GetType().Name}: {originalException.Message}).";

            if (loggingService != null)
            {
                loggingService.LogError(message, rollbackEx);
            }
            else
            {
                Debug.WriteLine($"{message}\n{rollbackEx}");
            }

            if (rethrowAsAggregateOnRollbackFailure)
            {
                throw new AggregateException(
                    $"فشل التراجع عن معاملة قاعدة البيانات أثناء {operationName}.",
                    originalException,
                    rollbackEx);
            }
        }
    }
}
