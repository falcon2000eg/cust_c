using CustomerIssuesManager.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Threading;
using CoreNotificationType = CustomerIssuesManager.Core.Services.NotificationType;
using WpfApplication = System.Windows.Application;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfColor = System.Windows.Media.Color;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace CustomerIssuesManager.Services
{
    public class NotificationService : INotificationService
    {
        private readonly Window _parentWindow;
        private readonly ISettingsService? _settingsService;
        private Border? _notificationBorder;
        private TextBlock? _notificationText;
        private DispatcherTimer? _hideTimer;

        public NotificationService(Window parentWindow, ISettingsService? settingsService = null)
        {
            _parentWindow = parentWindow;
            _settingsService = settingsService
                ?? (WpfApplication.Current as App)?.Services.GetService<ISettingsService>();
            _parentWindow.Closed += ParentWindow_Closed;
        }

        private void ParentWindow_Closed(object? sender, EventArgs e)
        {
            _parentWindow.Closed -= ParentWindow_Closed;

            _hideTimer?.Stop();
            _hideTimer = null;

            var borderToRemove = _notificationBorder;
            _notificationBorder = null;
            _notificationText = null;

            if (borderToRemove?.Parent is Panel parentPanel)
            {
                parentPanel.Children.Remove(borderToRemove);
            }
        }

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
            var errorMessage = "خطأ في التحقق من صحة البيانات";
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
            // Respect ShowNotifications setting for non-critical Info/Success toasts; always show Warning/Error
            if ((type == CoreNotificationType.Info || type == CoreNotificationType.Success) &&
                _settingsService != null &&
                !_settingsService.GetShowNotifications())
            {
                return;
            }

            HideNotification();

            var config = GetNotificationConfig(type);

            var border = new Border
            {
                Background = new WpfSolidColorBrush(config.BackgroundColor),
                BorderBrush = new WpfSolidColorBrush(config.BorderColor),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Padding = new Thickness(12, 8, 10, 8),
                MaxWidth = 420,
                HorizontalAlignment = WpfHorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(16, 0, 16, 58),
                Focusable = false,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "اضغط لإخفاء الإشعار",
                Effect = new DropShadowEffect
                {
                    Color = WpfColor.FromArgb(90, 0, 0, 0),
                    Direction = 270,
                    ShadowDepth = 3,
                    BlurRadius = 8
                }
            };
            KeyboardNavigation.SetIsTabStop(border, false);
            AutomationProperties.SetName(border, $"{config.Title}: {message}");
            AutomationProperties.SetLiveSetting(border, type == CoreNotificationType.Error
                ? AutomationLiveSetting.Assertive
                : AutomationLiveSetting.Polite);
            border.MouseLeftButtonUp += (_, _) => HideNotification();

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var iconPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse(config.IconPathData),
                Fill = WpfBrushes.White,
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 8, 0),
                IsHitTestVisible = false
            };
            Grid.SetColumn(iconPath, 0);
            grid.Children.Add(iconPath);

            var contentPanel = new StackPanel();
            Grid.SetColumn(contentPanel, 1);

            var titleText = new TextBlock
            {
                Text = config.Title,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                Foreground = WpfBrushes.White,
                Margin = new Thickness(0, 0, 0, 2)
            };
            contentPanel.Children.Add(titleText);

            _notificationText = new TextBlock
            {
                Text = message,
                FontFamily = new System.Windows.Media.FontFamily("Segoe UI"),
                FontSize = 12,
                Foreground = WpfBrushes.White,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 16
            };
            AutomationProperties.SetLiveSetting(_notificationText, type == CoreNotificationType.Error
                ? AutomationLiveSetting.Assertive
                : AutomationLiveSetting.Polite);
            contentPanel.Children.Add(_notificationText);

            var closeButton = new System.Windows.Controls.Button
            {
                Content = "×",
                Foreground = WpfBrushes.White,
                Background = WpfBrushes.Transparent,
                BorderThickness = new Thickness(0),
                FontSize = 15,
                FontWeight = FontWeights.Bold,
                Padding = new Thickness(6, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Top,
                Focusable = false,
                IsTabStop = false,
                Cursor = System.Windows.Input.Cursors.Hand,
                ToolTip = "إغلاق الإشعار"
            };
            AutomationProperties.SetName(closeButton, "إغلاق الإشعار");
            closeButton.Click += (_, ev) =>
            {
                ev.Handled = true;
                HideNotification();
            };
            Grid.SetColumn(closeButton, 2);

            grid.Children.Add(contentPanel);
            grid.Children.Add(closeButton);
            border.Child = grid;
            _notificationBorder = border;

            if (_parentWindow.Content is Grid mainGrid)
            {
                Grid.SetRow(border, 0);
                Grid.SetColumn(border, 0);
                Grid.SetRowSpan(border, Math.Max(1, mainGrid.RowDefinitions.Count));
                Grid.SetColumnSpan(border, Math.Max(1, mainGrid.ColumnDefinitions.Count));
                Panel.SetZIndex(border, 1100);
                mainGrid.Children.Add(border);
            }
            else if (_parentWindow.Content is Panel panel)
            {
                Panel.SetZIndex(border, 1100);
                panel.Children.Add(border);
            }

            if (UIElementAutomationPeer.CreatePeerForElement(_notificationText) is AutomationPeer peer)
            {
                peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
            }

            AnimateIn(border);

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
            _hideTimer?.Stop();
            _hideTimer = null;

            var borderToRemove = _notificationBorder;
            _notificationBorder = null;
            _notificationText = null;

            if (borderToRemove != null)
            {
                AnimateOut(borderToRemove, () =>
                {
                    if (borderToRemove.Parent is Panel parentPanel)
                    {
                        parentPanel.Children.Remove(borderToRemove);
                    }
                });
            }
        }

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
                ShowNotification(message, CoreNotificationType.Info, 0);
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
            notification.RenderTransform = new TranslateTransform(0, 24);

            var opacityAnimation = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(220),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };

            var translateAnimation = new DoubleAnimation
            {
                From = 24,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(220),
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
                Duration = TimeSpan.FromMilliseconds(180),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };

            var translateAnimation = new DoubleAnimation
            {
                From = 0,
                To = 20,
                Duration = TimeSpan.FromMilliseconds(180),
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
                    IconPathData = "M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12A10,10 0 0,0 12,2M10,17L5,12L6.41,10.59L10,14.17L17.59,6.58L19,8L10,17Z",
                    Title = "نجح"
                },
                CoreNotificationType.Error => new NotificationConfig
                {
                    BackgroundColor = WpfColor.FromRgb(0xB9, 0x1C, 0x1C), // #B91C1C (6.47:1 with White)
                    BorderColor = WpfColor.FromRgb(0x99, 0x1B, 0x1B),
                    IconPathData = "M12,2C17.53,2 22,6.47 22,12C22,17.53 17.53,22 12,22C6.47,22 2,17.53 2,12C2,6.47 6.47,2 12,2M15.59,7L12,10.59L8.41,7L7,8.41L10.59,12L7,15.59L8.41,17L12,13.41L15.59,17L17,15.59L13.41,12L17,8.41L15.59,7Z",
                    Title = "خطأ"
                },
                CoreNotificationType.Warning => new NotificationConfig
                {
                    BackgroundColor = WpfColor.FromRgb(0xB4, 0x53, 0x09), // #B45309 (5.02:1 with White)
                    BorderColor = WpfColor.FromRgb(0x92, 0x40, 0x0E),
                    IconPathData = "M13,14H11V10H13M13,18H11V16H13M1,21H23L12,2L1,21Z",
                    Title = "تحذير"
                },
                _ => new NotificationConfig
                {
                    BackgroundColor = WpfColor.FromRgb(0x1D, 0x4E, 0xD8), // #1D4ED8 (6.70:1 with White)
                    BorderColor = WpfColor.FromRgb(0x1E, 0x40, 0xAF),
                    IconPathData = "M11,9H13V7H11M12,20C7.59,20 4,16.41 4,12C4,7.59 7.59,4 12,4C16.41,4 20,7.59 20,12C20,16.41 16.41,20 12,20M12,2A10,10 0 0,0 2,12A10,10 0 0,0 12,22A10,10 0 0,0 22,12A10,10 0 0,0 12,2M11,17H13V11H11V17Z",
                    Title = "معلومات"
                }
            };
        }

        private class NotificationConfig
        {
            public WpfColor BackgroundColor { get; set; }
            public WpfColor BorderColor { get; set; }
            public string IconPathData { get; set; } = string.Empty;
            public string Title { get; set; } = string.Empty;
        }
    }
}
