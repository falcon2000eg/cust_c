using CustomerIssuesManager.Core.Services;
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using WpfApplication = System.Windows.Application;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using CoreNotificationType = CustomerIssuesManager.Core.Services.NotificationType;

namespace CustomerIssuesManager.Services
{
    public class NotificationService : INotificationService
    {
        private readonly Window _parentWindow;
        private Border? _notificationBorder;
        private TextBlock? _notificationText;
        private DispatcherTimer? _hideTimer;

        public NotificationService(Window parentWindow)
        {
            _parentWindow = parentWindow;
        }

        // Enhanced notification methods with better error details and actionable messages
        public void ShowSuccess(string message, string? details = null)
        {
            var fullMessage = details != null ? $"{message}\n\nالتفاصيل: {details}" : message;
            ShowNotification(fullMessage, CoreNotificationType.Success);
        }
        
        public void ShowError(string message, string? details = null, string? actionHint = null)
        {
            var fullMessage = message;
            if (details != null)
            {
                fullMessage += $"\n\nالتفاصيل: {details}";
            }
            if (actionHint != null)
            {
                fullMessage += $"\n\nاقتراح الحل: {actionHint}";
            }
            ShowNotification(fullMessage, CoreNotificationType.Error);
        }
        
        public void ShowWarning(string message, string? details = null, string? actionHint = null)
        {
            var fullMessage = message;
            if (details != null)
            {
                fullMessage += $"\n\nالتفاصيل: {details}";
            }
            if (actionHint != null)
            {
                fullMessage += $"\n\nاقتراح الحل: {actionHint}";
            }
            ShowNotification(fullMessage, CoreNotificationType.Warning);
        }

        public void ShowInfo(string message) => ShowNotification(message, CoreNotificationType.Info);

        // Enhanced error handling with specific error types
        public void ShowDatabaseError(string operation, Exception ex)
        {
            var message = $"فشل في {operation}";
            var details = $"خطأ في قاعدة البيانات: {ex.Message}";
            var actionHint = "تأكد من اتصال قاعدة البيانات وحاول مرة أخرى";
            ShowError(message, details, actionHint);
        }

        public void ShowFileError(string operation, Exception ex)
        {
            var message = $"فشل في {operation}";
            var details = $"خطأ في الملف: {ex.Message}";
            var actionHint = "تأكد من وجود الملف وصلاحيات الوصول إليه";
            ShowError(message, details, actionHint);
        }

        public void ShowNetworkError(string operation, Exception ex)
        {
            var message = $"فشل في {operation}";
            var details = $"خطأ في الشبكة: {ex.Message}";
            var actionHint = "تأكد من اتصال الإنترنت وحاول مرة أخرى";
            ShowError(message, details, actionHint);
        }

        public void ShowValidationError(string field, string message)
        {
            var errorMessage = $"خطأ في التحقق من صحة البيانات";
            var details = $"الحقل: {field}\nالخطأ: {message}";
            var actionHint = "يرجى تصحيح البيانات وإعادة المحاولة";
            ShowError(errorMessage, details, actionHint);
        }

        public void ShowPermissionError(string operation)
        {
            var message = $"فشل في {operation}";
            var details = "ليس لديك صلاحية لتنفيذ هذه العملية";
            var actionHint = "تواصل مع المسؤول للحصول على الصلاحيات المطلوبة";
            ShowError(message, details, actionHint);
        }

        public void ShowSuccess(string message) => ShowNotification(message, CoreNotificationType.Success);
        public void ShowError(string message) => ShowNotification(message, CoreNotificationType.Error);
        public void ShowWarning(string message) => ShowNotification(message, CoreNotificationType.Warning);

        public void ShowNotification(string message, CoreNotificationType type = CoreNotificationType.Info, int duration = 4000)
        {
            // Hide any existing notification
            HideNotification();

            // Create notification configuration
            var config = GetNotificationConfig(type);

            // Create notification container
            _notificationBorder = new Border
            {
                Background = new WpfSolidColorBrush(config.BackgroundColor),
                BorderBrush = new WpfSolidColorBrush(config.BorderColor),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16),
                MaxWidth = 500, // Increased width for longer messages
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 20, 0, 0),
                Effect = new DropShadowEffect
                {
                    Color = WpfColor.FromArgb(100, 0, 0, 0),
                    Direction = 270,
                    ShadowDepth = 4,
                    BlurRadius = 8
                }
            };

            // Create content grid
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // Icon
            var iconText = new TextBlock
            {
                Text = config.Icon,
                FontSize = 20,
                Foreground = WpfBrushes.White,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 12, 0)
            };
            Grid.SetColumn(iconText, 0);
            grid.Children.Add(iconText);

            // Content stack panel
            var contentPanel = new StackPanel();
            Grid.SetColumn(contentPanel, 1);

            // Title
            var titleText = new TextBlock
            {
                Text = config.Title,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontWeight = FontWeights.Bold,
                FontSize = 14,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0, 0, 0, 4)
            };
            contentPanel.Children.Add(titleText);

            // Message
            _notificationText = new TextBlock
            {
                Text = message,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontSize = 13,
                Foreground = WpfBrushes.White,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 18
            };
            contentPanel.Children.Add(_notificationText);

            grid.Children.Add(contentPanel);
            _notificationBorder.Child = grid;

            // Add to parent window - use a more flexible approach
            if (_parentWindow.Content is Grid mainGrid)
            {
                // Try to add to the first row and span all columns
                try
                {
                    Grid.SetRow(_notificationBorder, 0);
                    if (mainGrid.ColumnDefinitions.Count > 0)
                    {
                        Grid.SetColumnSpan(_notificationBorder, mainGrid.ColumnDefinitions.Count);
                    }
                    mainGrid.Children.Add(_notificationBorder);
                }
                catch
                {
                    // If that fails, just add it as a child
                    mainGrid.Children.Add(_notificationBorder);
                }
            }
            else if (_parentWindow.Content is System.Windows.Controls.Panel panel)
            {
                // For other panel types, just add as child
                panel.Children.Add(_notificationBorder);
            }

            // Animate in
            AnimateIn(_notificationBorder);

            // Set timer to hide (only if duration > 0)
            if (duration > 0)
            {
                _hideTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(duration)
                };
                _hideTimer.Tick += (s, e) => HideNotification();
                _hideTimer.Start();
            }
        }

        public void HideNotification()
        {
            if (_notificationBorder != null)
            {
                AnimateOut(_notificationBorder, () =>
                {
                    if (_parentWindow.Content is Grid mainGrid)
                    {
                        mainGrid.Children.Remove(_notificationBorder);
                    }
                    else if (_parentWindow.Content is System.Windows.Controls.Panel panel)
                    {
                        panel.Children.Remove(_notificationBorder);
                    }
                    _notificationBorder = null;
                    _notificationText = null;
                });
            }

            _hideTimer?.Stop();
            _hideTimer = null;
        }

        // Interface implementation methods
        public async Task ShowNotificationAsync(string message, CoreNotificationType type = CoreNotificationType.Info)
        {
            await WpfApplication.Current.Dispatcher.InvokeAsync(() =>
            {
                ShowNotification(message, type);
            });
        }

        public async Task ShowLoadingIndicatorAsync(string message = "جاري التحميل...")
        {
            await WpfApplication.Current.Dispatcher.InvokeAsync(() =>
            {
                ShowNotification(message, CoreNotificationType.Info, 0); // No auto-hide
            });
        }

        public async Task HideLoadingIndicatorAsync()
        {
            await WpfApplication.Current.Dispatcher.InvokeAsync(() =>
            {
                HideNotification();
            });
        }

        private void AnimateIn(Border notification)
        {
            notification.Opacity = 0;
            notification.RenderTransform = new TranslateTransform(0, -50);

            var opacityAnimation = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            var translateAnimation = new DoubleAnimation
            {
                From = -50,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            notification.BeginAnimation(UIElement.OpacityProperty, opacityAnimation);
            notification.RenderTransform.BeginAnimation(TranslateTransform.YProperty, translateAnimation);
        }

        private void AnimateOut(Border notification, Action onComplete)
        {
            var opacityAnimation = new DoubleAnimation
            {
                From = 1,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };

            var translateAnimation = new DoubleAnimation
            {
                From = 0,
                To = -30,
                Duration = TimeSpan.FromMilliseconds(200),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };

            opacityAnimation.Completed += (s, e) => onComplete?.Invoke();

            notification.BeginAnimation(UIElement.OpacityProperty, opacityAnimation);
            notification.RenderTransform.BeginAnimation(TranslateTransform.YProperty, translateAnimation);
        }

        private NotificationConfig GetNotificationConfig(CoreNotificationType type)
        {
            return type switch
            {
                CoreNotificationType.Success => new NotificationConfig
                {
                    BackgroundColor = WpfColor.FromRgb(0x15, 0x80, 0x3D), // #15803D (5.02:1 with White)
                    BorderColor = WpfColor.FromRgb(0x16, 0x65, 0x34),
                    Icon = "✅",
                    Title = "نجح"
                },
                CoreNotificationType.Error => new NotificationConfig
                {
                    BackgroundColor = WpfColor.FromRgb(0xB9, 0x1C, 0x1C), // #B91C1C (6.47:1 with White)
                    BorderColor = WpfColor.FromRgb(0x99, 0x1B, 0x1B),
                    Icon = "❌",
                    Title = "خطأ"
                },
                CoreNotificationType.Warning => new NotificationConfig
                {
                    BackgroundColor = WpfColor.FromRgb(0xB4, 0x53, 0x09), // #B45309 (5.02:1 with White)
                    BorderColor = WpfColor.FromRgb(0x92, 0x40, 0x0E),
                    Icon = "⚠️",
                    Title = "تحذير"
                },
                _ => new NotificationConfig
                {
                    BackgroundColor = WpfColor.FromRgb(0x1D, 0x4E, 0xD8), // #1D4ED8 (6.70:1 with White)
                    BorderColor = WpfColor.FromRgb(0x1E, 0x40, 0xAF),
                    Icon = "ℹ️",
                    Title = "معلومات"
                }
            };
        }

        private class NotificationConfig
        {
            public WpfColor BackgroundColor { get; set; }
            public WpfColor BorderColor { get; set; }
            public string Icon { get; set; } = string.Empty;
            public string Title { get; set; } = string.Empty;
        }
    }
} 