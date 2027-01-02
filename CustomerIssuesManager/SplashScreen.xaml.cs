using System.Windows;

namespace CustomerIssuesManager
{
    public partial class SplashScreen : Window
    {
        public SplashScreen()
            : this(testResources: null)
        {
        }

        internal SplashScreen(ResourceDictionary? testResources)
        {
            if (testResources != null)
            {
                Resources.MergedDictionaries.Add(testResources);
            }

            using (StaTestResourceContext.Push(testResources))
            {
                InitializeComponent();
            }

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
