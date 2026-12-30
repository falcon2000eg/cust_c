using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CustomerIssuesManager;

/// <summary>
/// عنصر اختيار تصنيف المشكلة في قوائم WPF، يعرض التصنيفات النشطة فقط للحالات الجديدة
/// ويحفظ التصنيف المؤرشف (غير النشط) محدداً عند تعديل حالة قديمة دون فقده.
/// </summary>
public sealed class CategoryPickerOption
{
    public int Id { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string CategoryName { get; init; } = string.Empty;
    public string? ColorCode { get; init; }
    public bool IsActive { get; init; } = true;

    public override string ToString() => DisplayName;

    public static List<CategoryPickerOption> BuildOptions(
        IEnumerable<IssueCategory>? activeCategories,
        int? currentAssignedId = null,
        IssueCategory? currentAssignedCategory = null,
        IEnumerable<IssueCategory>? allCategories = null)
    {
        var options = new List<CategoryPickerOption>();

        var activeList = (activeCategories ?? Enumerable.Empty<IssueCategory>())
            .Where(c => c != null && c.IsActive)
            .OrderBy(c => c.CategoryName, StringComparer.CurrentCulture)
            .ToList();

        foreach (var category in activeList)
        {
            options.Add(new CategoryPickerOption
            {
                Id = category.Id,
                DisplayName = category.CategoryName,
                CategoryName = category.CategoryName,
                ColorCode = category.ColorCode,
                IsActive = true
            });
        }

        if (currentAssignedId.HasValue &&
            currentAssignedId.Value > 0 &&
            options.All(o => o.Id != currentAssignedId.Value))
        {
            var inactiveCategory = currentAssignedCategory
                ?? allCategories?.FirstOrDefault(c => c.Id == currentAssignedId.Value);

            var actualName = !string.IsNullOrWhiteSpace(inactiveCategory?.CategoryName)
                ? inactiveCategory.CategoryName.Trim()
                : $"تصنيف #{currentAssignedId.Value}";

            options.Add(new CategoryPickerOption
            {
                Id = currentAssignedId.Value,
                DisplayName = $"{actualName} (غير نشط)",
                CategoryName = actualName,
                ColorCode = inactiveCategory?.ColorCode,
                IsActive = false
            });
        }

        return options;
    }

    public static List<string> BuildFilterOptions(IEnumerable<IssueCategory>? allCategories)
    {
        var result = new List<string> { CaseFilterHelper.AllSentinel };

        if (allCategories != null)
        {
            var names = allCategories
                .Where(c => c != null && !string.IsNullOrWhiteSpace(c.CategoryName))
                .Select(c => c.CategoryName.Trim())
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.CurrentCulture);
            result.AddRange(names);
        }

        return result;
    }
}
