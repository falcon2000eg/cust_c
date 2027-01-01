using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// القيم المعتمدة لنوع المشترك في الشكوى (حقل اختياري، القيمة الفارغة تعني «غير محدد»).
/// </summary>
public static class SubscriberTypes
{
    public const int Residential = 1;
    public const int Commercial = 2;

    public const string UnspecifiedDisplay = "غير محدد";
    public const string ResidentialDisplay = "منزلي";
    public const string CommercialDisplay = "تجاري";

    public static IReadOnlyList<int> ValidValues { get; } = new[]
    {
        Residential,
        Commercial
    };

    public static bool IsValid(int? value) =>
        value is null or Residential or Commercial;

    public static bool IsCommercial(int? value) =>
        value == Commercial;

    public static bool IsResidential(int? value) =>
        value == Residential;

    public static string GetArabicDisplayName(int? value) => value switch
    {
        Residential => ResidentialDisplay,
        Commercial => CommercialDisplay,
        _ => UnspecifiedDisplay
    };
}
