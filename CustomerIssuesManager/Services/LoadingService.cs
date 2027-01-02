using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using WpfColor = System.Windows.Media.Color;
using WpfFontWeights = System.Windows.FontWeights;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfPoint = System.Windows.Point;
using WpfTextAlignment = System.Windows.TextAlignment;
using WpfVerticalAlignment = System.Windows.VerticalAlignment;

namespace CustomerIssuesManager.Services
{
    public class LoadingService
    {
        private readonly Window _parentWindow;
        private Grid? _loadingOverlay;
        private TextBlock? _loadingText;
        private System.Windows.Controls.ProgressBar? _progressBar;
        private int _activeCount;

        public bool IsLoading => _activeCount > 0;

        public LoadingService(Window parentWindow)
        {
            _parentWindow = parentWindow;
            _parentWindow.Closed += ParentWindow_Closed;
        }

        private void ParentWindow_Closed(object? sender, EventArgs e)
        {
            _parentWindow.Closed -= ParentWindow_Closed;
            _activeCount = 0;
            RemoveOverlayImmediate();
        }

        public void ShowLoading(string message = "جاري التحميل...")
        {
            ShowLoadingOverlay(message);
        }

        public void HideLoading()
        {
            HideLoadingOverlay();
        }

        public void ShowLoadingOverlay(string message = "جاري التحميل...", bool showProgress = false)
        {
            _activeCount++;

            if (_loadingOverlay != null)
            {
                UpdateLoadingMessage(message);
                return;
            }

            _loadingOverlay = new Grid
            {
                Background = new SolidColorBrush(WpfColor.FromArgb(180, 0, 0, 0)),
                HorizontalAlignment = WpfHorizontalAlignment.Stretch,
                VerticalAlignment = WpfVerticalAlignment.Stretch
            };

            var contentPanel = new Border
            {
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = WpfVerticalAlignment.Center,
                Background = new SolidColorBrush(WpfColor.FromRgb(255, 255, 255)),
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(30),
                MinWidth = 300,
                Effect = new DropShadowEffect
                {
                    Color = WpfColor.FromArgb(100, 0, 0, 0),
                    Direction = 270,
                    ShadowDepth = 8,
                    BlurRadius = 16
                }
            };

            var spinnerPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M17.65,6.35C16.2,4.9 14.21,4 12,4A8,8 0 0,0 4,12A8,8 0 0,0 12,20C15.73,20 18.84,17.45 19.73,14H17.65C16.83,16.33 14.61,18 12,18A6,6 0 0,1 6,12A6,6 0 0,1 12,6C13.66,6 15.14,6.69 16.22,7.78L13,11H20V4L17.65,6.35Z"),
                Fill = new SolidColorBrush(WpfColor.FromRgb(0x1D, 0x4E, 0xD8)),
                Width = 32,
                Height = 32,
                Stretch = Stretch.Uniform,
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 16),
                RenderTransformOrigin = new WpfPoint(0.5, 0.5)
            };

            var rotationAnimation = new DoubleAnimation
            {
                From = 0,
                To = 360,
                Duration = TimeSpan.FromSeconds(1.2),
                RepeatBehavior = RepeatBehavior.Forever
            };
            spinnerPath.RenderTransform = new RotateTransform();
            spinnerPath.RenderTransform.BeginAnimation(RotateTransform.AngleProperty, rotationAnimation);

            var stackPanel = new StackPanel();
            stackPanel.Children.Add(spinnerPath);

            _loadingText = new TextBlock
            {
                Text = message,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontSize = 15,
                FontWeight = WpfFontWeights.SemiBold,
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                TextAlignment = WpfTextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                Foreground = new SolidColorBrush(WpfColor.FromRgb(15, 23, 42)),
                Margin = new Thickness(0, 0, 0, 16)
            };
            stackPanel.Children.Add(_loadingText);

            if (showProgress)
            {
                _progressBar = new System.Windows.Controls.ProgressBar
                {
                    IsIndeterminate = true,
                    Height = 4,
                    Margin = new Thickness(0, 8, 0, 0),
                    Background = new SolidColorBrush(WpfColor.FromRgb(229, 231, 235)),
                    Foreground = new SolidColorBrush(WpfColor.FromRgb(59, 130, 246))
                };
                stackPanel.Children.Add(_progressBar);
            }

            contentPanel.Child = stackPanel;
            _loadingOverlay.Children.Add(contentPanel);

            if (_parentWindow.Content is Grid mainGrid)
            {
                Grid.SetRow(_loadingOverlay, 0);
                Grid.SetColumn(_loadingOverlay, 0);
                Grid.SetRowSpan(_loadingOverlay, Math.Max(1, mainGrid.RowDefinitions.Count));
                Grid.SetColumnSpan(_loadingOverlay, Math.Max(1, mainGrid.ColumnDefinitions.Count));
                Panel.SetZIndex(_loadingOverlay, 1000);
                mainGrid.Children.Add(_loadingOverlay);
            }
            else if (_parentWindow.Content is Panel panel)
            {
                Panel.SetZIndex(_loadingOverlay, 1000);
                panel.Children.Add(_loadingOverlay);
            }

            AnimateIn(_loadingOverlay);
        }

        public void UpdateLoadingMessage(string message)
        {
            if (_loadingText != null)
            {
                _loadingText.Text = message;
            }
        }

        public void ShowProgress(double progress, string? message = null)
        {
            if (_progressBar != null)
            {
                _progressBar.IsIndeterminate = false;
                _progressBar.Value = progress;
            }

            if (message != null && _loadingText != null)
            {
                _loadingText.Text = message;
            }
        }

        public void HideLoadingOverlay()
        {
            _activeCount = Math.Max(0, _activeCount - 1);
            if (_activeCount > 0)
            {
                return;
            }

            RemoveOverlayImmediate();
        }

        private void RemoveOverlayImmediate()
        {
            if (_loadingOverlay != null)
            {
                try
                {
                    if (_loadingOverlay.Parent is Panel parentPanel)
                    {
                        parentPanel.Children.Remove(_loadingOverlay);
                    }

                    _loadingOverlay.Children.Clear();
                    _loadingOverlay = null;
                    _loadingText = null;
                    _progressBar = null;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error hiding loading overlay: {ex.Message}");
                }
            }
        }

        private void AnimateIn(Grid overlay)
        {
            overlay.Opacity = 0;
            overlay.RenderTransformOrigin = new WpfPoint(0.5, 0.5);
            overlay.RenderTransform = new ScaleTransform(0.95, 0.95);

            var opacityAnimation = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            var scaleAnimation = new DoubleAnimation
            {
                From = 0.95,
                To = 1.0,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            overlay.BeginAnimation(UIElement.OpacityProperty, opacityAnimation);
            overlay.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnimation);
            overlay.RenderTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnimation);
        }

        public async Task<T> ExecuteWithLoadingAsync<T>(Func<Task<T>> operation, string loadingMessage = "جاري التحميل...")
        {
            using var _ = BusyScope.Enter();
            ShowLoadingOverlay(loadingMessage);

            try
            {
                return await operation();
            }
            finally
            {
                HideLoadingOverlay();
            }
        }

        public async Task ExecuteWithLoadingAsync(Func<Task> operation, string loadingMessage = "جاري التحميل...")
        {
            using var _ = BusyScope.Enter();
            ShowLoadingOverlay(loadingMessage);

            try
            {
                await operation();
            }
            finally
            {
                HideLoadingOverlay();
            }
        }
    }
}
