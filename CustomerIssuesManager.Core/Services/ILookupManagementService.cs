using CustomerIssuesManager.Core.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة إدارة القوائم المرجعية الأربعة (الأنشطة التجارية، أكواد العدادات، أنواع أعطال العدادات، أنواع العبث بالعدادات).
/// القراءة متاحة لجميع المستخدمين، بينما الإضافة والتعديل والتفعيل/التعطيل مقيدة بمدير النظام فقط.
/// </summary>
public interface ILookupManagementService
{
    Task<List<LookupItemSummary>> GetLookupItemsAsync(
        LookupEntityKind kind,
        bool includeInactive = false,
        CancellationToken cancellationToken = default);

    Task<LookupItemSummary> CreateAsync(
        LookupEntityKind kind,
        string name,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<LookupItemSummary> UpdateNameAsync(
        LookupEntityKind kind,
        int itemId,
        string newName,
        int? actorId = null,
        CancellationToken cancellationToken = default);

    Task<LookupItemSummary> ToggleActiveAsync(
        LookupEntityKind kind,
        int itemId,
        bool isActive,
        int? actorId = null,
        CancellationToken cancellationToken = default);
}
