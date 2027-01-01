using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomerIssuesManager;

/// <summary>
/// عنصر اختيار موحّد للقوائم المرجعية (النشاط التجاري، كود العداد، وغيرها) في WPF،
/// يعرض العناصر النشطة فقط للشكاوى الجديدة ويحتفظ بالعنصر المعطّل المرتبط بشكوى قديمة بصيغة «{الاسم} (غير نشط)».
/// </summary>
public sealed class LookupPickerOption
{
    public const string UnspecifiedLabel = CaseFilterHelper.UnassignedSentinel;

    public int? Id { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string ActualName { get; init; } = string.Empty;
    public bool IsActive { get; init; } = true;

    public override string ToString() => DisplayName;

    public static List<LookupPickerOption> BuildOptions(
        IEnumerable<LookupItemSummary>? activeItems,
        int? currentAssignedId = null,
        string? currentAssignedName = null,
        IEnumerable<LookupItemSummary>? allItems = null,
        bool includeUnspecifiedOption = true,
        string fallbackPrefix = "عنصر")
    {
        var options = new List<LookupPickerOption>();

        if (includeUnspecifiedOption)
        {
            options.Add(new LookupPickerOption
            {
                Id = null,
                DisplayName = UnspecifiedLabel,
                ActualName = string.Empty,
                IsActive = true
            });
        }

        var activeList = (activeItems ?? Enumerable.Empty<LookupItemSummary>())
            .Where(item => item != null && item.IsActive)
            .OrderBy(item => item.Name, StringComparer.CurrentCulture)
            .ToList();

        foreach (var item in activeList)
        {
            options.Add(new LookupPickerOption
            {
                Id = item.Id,
                DisplayName = item.Name,
                ActualName = item.Name,
                IsActive = true
            });
        }

        if (currentAssignedId.HasValue &&
            currentAssignedId.Value > 0 &&
            options.All(o => o.Id != currentAssignedId.Value))
        {
            var resolvedName = !string.IsNullOrWhiteSpace(currentAssignedName)
                ? currentAssignedName.Trim()
                : allItems?.FirstOrDefault(i => i.Id == currentAssignedId.Value)?.Name?.Trim();

            var actualName = !string.IsNullOrWhiteSpace(resolvedName)
                ? resolvedName
                : $"{fallbackPrefix} #{currentAssignedId.Value}";

            options.Add(new LookupPickerOption
            {
                Id = currentAssignedId.Value,
                DisplayName = $"{actualName} (غير نشط)",
                ActualName = actualName,
                IsActive = false
            });
        }

        return options;
    }
}

/// <summary>
/// عنصر اختيار لنوع المشترك في واجهة المستخدم (غير محدد / منزلي / تجاري).
/// </summary>
public sealed class SubscriberTypePickerOption
{
    public int? Value { get; init; }
    public string DisplayName { get; init; } = string.Empty;

    public override string ToString() => DisplayName;

    public static IReadOnlyList<SubscriberTypePickerOption> AllOptions { get; } = new[]
    {
        new SubscriberTypePickerOption { Value = null, DisplayName = SubscriberTypes.UnspecifiedDisplay },
        new SubscriberTypePickerOption { Value = SubscriberTypes.Residential, DisplayName = SubscriberTypes.ResidentialDisplay },
        new SubscriberTypePickerOption { Value = SubscriberTypes.Commercial, DisplayName = SubscriberTypes.CommercialDisplay }
    };
}
