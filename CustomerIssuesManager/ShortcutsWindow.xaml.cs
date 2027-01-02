using System.Windows;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace CustomerIssuesManager;

public partial class ShortcutsWindow : Window
{
    public ShortcutsWindow()
        : this(testResources: null)
    {
    }

    internal ShortcutsWindow(ResourceDictionary? testResources)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        using (StaTestResourceContext.Push(testResources))
        {
            InitializeComponent();
        }

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        PreviewKeyDown += ShortcutsWindow_PreviewKeyDown;
    }

    private void ShortcutsWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
