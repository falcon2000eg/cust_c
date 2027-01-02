using System;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using WpfApplication = System.Windows.Application;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace CustomerIssuesManager;

public enum ArabicConfirmResult
{
    Cancel,
    Primary,
    Secondary
}

public enum ArabicConfirmTone
{
    Question,
    Warning,
    Danger,
    Info
}

public partial class ArabicConfirmDialog : Window
{
    private bool _decisionCommitted;

    public ArabicConfirmResult Result { get; private set; } = ArabicConfirmResult.Cancel;

    private ArabicConfirmDialog(
        string title,
        string message,
        ArabicConfirmTone tone,
        string primaryButtonText,
        string? secondaryButtonText,
        string cancelButtonText,
        bool isPrimaryDestructive,
        bool isSecondaryDestructive)
        : this(title, message, tone, primaryButtonText, secondaryButtonText, cancelButtonText, isPrimaryDestructive, isSecondaryDestructive, testResources: null)
    {
    }

    internal ArabicConfirmDialog(
        string title,
        string message,
        ArabicConfirmTone tone,
        string primaryButtonText,
        string? secondaryButtonText,
        string cancelButtonText,
        bool isPrimaryDestructive,
        bool isSecondaryDestructive,
        ResourceDictionary? testResources)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        using (StaTestResourceContext.Push(testResources))
        {
            InitializeComponent();
        }

        Title = title;
        HeaderTitleTextBlock.Text = title;
        MessageTextBlock.Text = message;
        PrimaryActionButton.Content = primaryButtonText;
        CancelActionButton.Content = cancelButtonText;

        ConfigureTone(tone, isPrimaryDestructive, isSecondaryDestructive);

        if (!string.IsNullOrWhiteSpace(secondaryButtonText))
        {
            SecondaryActionButton.Content = secondaryButtonText;
            SecondaryActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            SecondaryActionButton.Visibility = Visibility.Collapsed;
        }

        // Guardrail: NEVER set IsDefault="True" on destructive buttons
        PrimaryActionButton.IsDefault = false;
        SecondaryActionButton.IsDefault = false;

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += (_, _) =>
        {
            WindowBoundsHelper.ClampToWorkArea(this);
            if (isPrimaryDestructive)
            {
                CancelActionButton.Focus();
            }
            else
            {
                PrimaryActionButton.Focus();
            }
        };
        PreviewKeyDown += ArabicConfirmDialog_PreviewKeyDown;
    }

    private void ConfigureTone(
        ArabicConfirmTone tone,
        bool isPrimaryDestructive,
        bool isSecondaryDestructive)
    {
        var iconKey = tone switch
        {
            ArabicConfirmTone.Danger => "IconAlertGeometry",
            ArabicConfirmTone.Warning => "IconAlertGeometry",
            ArabicConfirmTone.Info => "IconInfoGeometry",
            _ => "IconHelpGeometry"
        };
        if (HeaderIconPath != null && TryFindResource(iconKey) is System.Windows.Media.Geometry iconGeometry)
        {
            HeaderIconPath.Data = iconGeometry;
        }

        var primaryStyleKey = isPrimaryDestructive
            ? "DangerButtonStyle"
            : tone == ArabicConfirmTone.Warning
                ? "WarningButtonStyle"
                : "SuccessButtonStyle";

        if (TryFindResource(primaryStyleKey) is Style primaryStyle)
        {
            PrimaryActionButton.Style = primaryStyle;
        }

        var secondaryStyleKey = isSecondaryDestructive ? "DangerButtonStyle" : "WarningButtonStyle";
        if (TryFindResource(secondaryStyleKey) is Style secondaryStyle)
        {
            SecondaryActionButton.Style = secondaryStyle;
        }

        if (tone == ArabicConfirmTone.Danger && TryFindResource("DangerBrush") is System.Windows.Media.Brush dangerBrush)
        {
            HeaderBorder.Background = dangerBrush;
        }
        else if (tone == ArabicConfirmTone.Warning && TryFindResource("WarningBrush") is System.Windows.Media.Brush warningBrush)
        {
            HeaderBorder.Background = warningBrush;
        }
    }

    private void CommitAndClose(ArabicConfirmResult result, bool dialogResult)
    {
        if (_decisionCommitted)
        {
            return;
        }

        _decisionCommitted = true;
        PrimaryActionButton.IsEnabled = false;
        SecondaryActionButton.IsEnabled = false;
        CancelActionButton.IsEnabled = false;
        Result = result;

        try
        {
            DialogResult = dialogResult;
        }
        catch (InvalidOperationException)
        {
            // Non-modal fallback safety
        }

        Close();
    }

    private void ArabicConfirmDialog_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CommitAndClose(ArabicConfirmResult.Cancel, dialogResult: false);
        }
    }

    private void PrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        CommitAndClose(ArabicConfirmResult.Primary, dialogResult: true);
    }

    private void SecondaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        CommitAndClose(ArabicConfirmResult.Secondary, dialogResult: true);
    }

    private void CancelActionButton_Click(object sender, RoutedEventArgs e)
    {
        CommitAndClose(ArabicConfirmResult.Cancel, dialogResult: false);
    }

    private static Window? ResolveSafeOwner(Window? requestedOwner)
    {
        if (requestedOwner is { IsLoaded: true, IsVisible: true })
        {
            return requestedOwner;
        }

        var active = WpfApplication.Current?.Windows
            .OfType<Window>()
            .FirstOrDefault(w => w.IsActive && w.IsLoaded && w.IsVisible);

        if (active is { IsLoaded: true, IsVisible: true })
        {
            return active;
        }

        return null;
    }

    public static bool Confirm(
        Window? owner,
        string title,
        string message,
        string confirmButtonText = "نعم، تأكيد",
        string cancelButtonText = "إلغاء",
        ArabicConfirmTone tone = ArabicConfirmTone.Warning,
        bool isDestructive = false)
    {
        var dialog = new ArabicConfirmDialog(
            title,
            message,
            tone,
            primaryButtonText: confirmButtonText,
            secondaryButtonText: null,
            cancelButtonText: cancelButtonText,
            isPrimaryDestructive: isDestructive,
            isSecondaryDestructive: false);

        var safeOwner = ResolveSafeOwner(owner);
        if (safeOwner != null)
        {
            dialog.Owner = safeOwner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dialog.ShowDialog();
        return dialog.Result == ArabicConfirmResult.Primary;
    }

    public static ArabicConfirmResult ShowThreeChoice(
        Window? owner,
        string title,
        string message,
        string primaryButtonText = "حفظ التعديلات",
        string secondaryButtonText = "تجاهل",
        string cancelButtonText = "رجوع",
        ArabicConfirmTone tone = ArabicConfirmTone.Warning,
        bool isPrimaryDestructive = false,
        bool isSecondaryDestructive = true)
    {
        var dialog = new ArabicConfirmDialog(
            title,
            message,
            tone,
            primaryButtonText: primaryButtonText,
            secondaryButtonText: secondaryButtonText,
            cancelButtonText: cancelButtonText,
            isPrimaryDestructive: isPrimaryDestructive,
            isSecondaryDestructive: isSecondaryDestructive);

        var safeOwner = ResolveSafeOwner(owner);
        if (safeOwner != null)
        {
            dialog.Owner = safeOwner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dialog.ShowDialog();
        return dialog.Result;
    }
}
