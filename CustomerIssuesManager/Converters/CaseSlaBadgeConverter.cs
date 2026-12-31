using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WpfColor = System.Windows.Media.Color;

namespace CustomerIssuesManager.Converters;

/// <summary>
/// محول عرض شارات SLA عالية التباين (غير تدميرية / بدون أزرار حمراء) لقائمة الشكاوى وشاشة «المطلوب مني».
/// </summary>
public sealed class CaseSlaBadgeConverter : IValueConverter
{
    private static readonly SolidColorBrush OverdueBg = CreateFrozenBrush(0xFE, 0xE2, 0xE2);
    private static readonly SolidColorBrush OverdueBorder = CreateFrozenBrush(0xB9, 0x1C, 0x1C);
    private static readonly SolidColorBrush OverdueText = CreateFrozenBrush(0x99, 0x1B, 0x1B);

    private static readonly SolidColorBrush DueSoonBg = CreateFrozenBrush(0xFE, 0xF3, 0xC7);
    private static readonly SolidColorBrush DueSoonBorder = CreateFrozenBrush(0xB4, 0x53, 0x09);
    private static readonly SolidColorBrush DueSoonText = CreateFrozenBrush(0x92, 0x40, 0x0E);

    private static readonly SolidColorBrush OnTrackBg = CreateFrozenBrush(0xDC, 0xFC, 0xE7);
    private static readonly SolidColorBrush OnTrackBorder = CreateFrozenBrush(0x15, 0x80, 0x3D);
    private static readonly SolidColorBrush OnTrackText = CreateFrozenBrush(0x16, 0x65, 0x34);

    private static readonly SolidColorBrush NeutralBg = CreateFrozenBrush(0xF1, 0xF5, 0xF9);
    private static readonly SolidColorBrush NeutralBorder = CreateFrozenBrush(0xCB, 0xD5, 0xE1);
    private static readonly SolidColorBrush NeutralText = CreateFrozenBrush(0x33, 0x41, 0x55);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var mode = (parameter as string)?.Trim() ?? "Text";

        CaseSlaEvaluation? evaluation = null;
        CaseSlaStatus status;

        switch (value)
        {
            case CaseListItem item:
                evaluation = CaseSlaHelper.Evaluate(item);
                status = evaluation.Status;
                break;
            case Case caseEntity:
                evaluation = CaseSlaHelper.Evaluate(caseEntity);
                status = evaluation.Status;
                break;
            case CaseSlaEvaluation eval:
                evaluation = eval;
                status = eval.Status;
                break;
            case CaseSlaStatus directStatus:
                status = directStatus;
                break;
            default:
                status = CaseSlaStatus.NotConfigured;
                break;
        }

        return mode switch
        {
            "Visibility" => status is CaseSlaStatus.Overdue or CaseSlaStatus.DueSoon
                ? Visibility.Visible
                : Visibility.Collapsed,
            "DetailVisibility" => status is CaseSlaStatus.Overdue or CaseSlaStatus.DueSoon or CaseSlaStatus.OnTrack
                ? Visibility.Visible
                : Visibility.Collapsed,
            "Text" => evaluation?.BadgeText ?? string.Empty,
            "Tooltip" => evaluation?.DetailText ?? string.Empty,
            "Background" => status switch
            {
                CaseSlaStatus.Overdue => OverdueBg,
                CaseSlaStatus.DueSoon => DueSoonBg,
                CaseSlaStatus.OnTrack => OnTrackBg,
                _ => NeutralBg
            },
            "BorderBrush" => status switch
            {
                CaseSlaStatus.Overdue => OverdueBorder,
                CaseSlaStatus.DueSoon => DueSoonBorder,
                CaseSlaStatus.OnTrack => OnTrackBorder,
                _ => NeutralBorder
            },
            "Foreground" => status switch
            {
                CaseSlaStatus.Overdue => OverdueText,
                CaseSlaStatus.DueSoon => DueSoonText,
                CaseSlaStatus.OnTrack => OnTrackText,
                _ => NeutralText
            },
            _ => evaluation?.BadgeText ?? string.Empty
        };
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        System.Windows.Data.Binding.DoNothing;

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
