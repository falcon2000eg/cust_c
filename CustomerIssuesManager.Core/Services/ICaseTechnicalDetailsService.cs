using CustomerIssuesManager.Core.Models;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// واجهة خدمة التفاصيل الفنية للشكوى (1:0..1): خطأ القراءة (Sprint 36) وقابلة للتوسع بالعبث ونقل المشترك (Sprint 37).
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
}
