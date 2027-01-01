using CustomerIssuesManager.Core.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// واجهة خدمة التفاصيل الفنية للشكوى (1:0..1): خطأ القراءة (Sprint 36)، والعبث بالعداد ونقل رقم المشترك وسجله الزمني (Sprint 37).
/// </summary>
public interface ICaseTechnicalDetailsService
{
    Task<CaseMeterReadingErrorDto?> GetReadingErrorForCaseAsync(
        int caseId,
        CancellationToken cancellationToken = default);

    Task<CaseMeterReadingErrorDto> SaveReadingErrorAsync(
        int caseId,
        SaveMeterReadingErrorRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteReadingErrorAsync(
        int caseId,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<CaseMeterTamperingDto?> GetTamperingForCaseAsync(
        int caseId,
        CancellationToken cancellationToken = default);

    Task<CaseMeterTamperingDto> SaveTamperingAsync(
        SaveCaseMeterTamperingRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteTamperingAsync(
        int caseId,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<CaseSubscriberTransferDto?> GetTransferForCaseAsync(
        int caseId,
        CancellationToken cancellationToken = default);

    Task<CaseSubscriberTransferDto> SaveTransferAsync(
        SaveCaseSubscriberTransferRequest request,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteTransferAsync(
        int caseId,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<List<SubscriberTransferHistoryItemDto>> GetTransferHistoryBySubscriberNumberAsync(
        string subscriberNumber,
        CancellationToken cancellationToken = default);

    Task<SubscriberTransferHistoryItemDto?> GetLatestTransferForSubscriberAsync(
        string subscriberNumber,
        CancellationToken cancellationToken = default);
}
