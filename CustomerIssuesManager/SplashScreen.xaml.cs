using System.Windows;

namespace CustomerIssuesManager
{
    public partial class SplashScreen : Window
    {
        public SplashScreen()
        {
            InitializeComponent();
            VersionTextBlock.Text = $"الإصدار {AppVersionHelper.GetDisplayVersion()}";
            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        }

        public void SetStatus(string status)
        {
            StatusText.Text = status;
        }
    }
}
