using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// القيم المعتمدة لأنواع الإجراءات في السجل الزمني للشكوى.
/// </summary>
public static class CaseActionTypes
{
    public const string FollowUp = "متابعة";
    public const string TechnicalInspection = "فحص فني";
    public const string SubscriberContact = "تواصل مع المشترك";
    public const string DepartmentTransfer = "تحويل لقسم";
    public const string StatusUpdate = "تحديث حالة";
    public const string AdministrativeAction = "إجراء إداري";
    public const string Other = "أخرى";

    public const string Default = FollowUp;

    public static IReadOnlyList<string> All { get; } = new[]
    {
        FollowUp,
        TechnicalInspection,
        SubscriberContact,
        DepartmentTransfer,
        StatusUpdate,
        AdministrativeAction,
        Other
    };

    public static bool IsValid(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        for (int i = 0; i < All.Count; i++)
        {
            if (string.Equals(All[i], trimmed, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static string Normalize(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return Default;
        }

        for (int i = 0; i < All.Count; i++)
        {
            if (string.Equals(All[i], trimmed, StringComparison.Ordinal))
            {
                return All[i];
            }
        }

        return Other;
    }
}

/// <summary>
/// يمثل إدخالاً في السجل الزمني للإجراءات المتخذة على الشكوى (مع الحفاظ التام على حقل ActionsTaken التاريخي للقراءة).
/// </summary>
public class CaseAction
{
    public const int MaxActionTypeLength = 64;
    public const int MaxNotesLength = 2000;

    [Key]
    public int Id { get; set; }

    [Required]
    public int CaseId { get; set; }

    [ForeignKey(nameof(CaseId))]
    public virtual Case? Case { get; set; }

    [Required]
    public DateTime ActionDate { get; set; }

    [Required]
    [MaxLength(MaxActionTypeLength)]
    public string ActionType { get; set; } = CaseActionTypes.Default;

    [Required]
    [MaxLength(MaxNotesLength)]
    public string Notes { get; set; } = string.Empty;

    public int? PerformedByEmployeeId { get; set; }

    [ForeignKey(nameof(PerformedByEmployeeId))]
    public virtual Employee? PerformedBy { get; set; }

    [Required]
    public DateTime CreatedDate { get; set; }

    public DateTime? ModifiedDate { get; set; }

    public bool IsDeleted { get; set; } = false;
}
