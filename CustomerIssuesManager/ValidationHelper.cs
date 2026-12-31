using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Effects;
using WpfApplication = System.Windows.Application;
using WpfBrush = System.Windows.Media.Brush;
using WpfColor = System.Windows.Media.Color;
using WpfComboBox = System.Windows.Controls.ComboBox;
using WpfControl = System.Windows.Controls.Control;
using WpfDatePicker = System.Windows.Controls.DatePicker;
using WpfMessageBox = System.Windows.MessageBox;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace CustomerIssuesManager
{
    public static class ValidationHelper
    {
        private static readonly SolidColorBrush FallbackDangerBrush = CreateFrozenBrush(0xB9, 0x1C, 0x1C);
        private static readonly SolidColorBrush ErrorBackgroundBrush = CreateFrozenBrush(0xFD, 0xEE, 0xEC);
        private static readonly WpfColor DangerGlowColor = WpfColor.FromRgb(0xB9, 0x1C, 0x1C);

        private sealed class SavedToolTipState
        {
            public bool HasLocalToolTip { get; init; }
            public object? ToolTip { get; init; }
            public bool ReplacedToolTip { get; init; }
        }

        private static readonly ConditionalWeakTable<WpfControl, SavedToolTipState> ActiveValidationStates = new();

        /// <summary>
        /// Optional inline error <see cref="TextBlock"/> placed directly beneath/beside a field.
        /// Remains <see cref="Visibility.Collapsed"/> when valid so it never bloats form height.
        /// </summary>
        public static readonly DependencyProperty InlineErrorTargetProperty =
            DependencyProperty.RegisterAttached(
                "InlineErrorTarget",
                typeof(TextBlock),
                typeof(ValidationHelper),
                new PropertyMetadata(null));

        public static TextBlock? GetInlineErrorTarget(DependencyObject obj)
            => obj.GetValue(InlineErrorTargetProperty) as TextBlock;

        public static void SetInlineErrorTarget(DependencyObject obj, TextBlock? value)
            => obj.SetValue(InlineErrorTargetProperty, value);

        private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(WpfColor.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static WpfBrush ResolveDangerBrush()
        {
            if (WpfApplication.Current?.TryFindResource("DangerBrush") is WpfBrush themeBrush)
            {
                return themeBrush;
            }

            return FallbackDangerBrush;
        }

        /// <summary>
        /// Validates a required text field and provides visual + inline feedback.
        /// </summary>
        public static bool ValidateRequiredField(WpfTextBox textBox, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(textBox.Text))
            {
                SetValidationError(textBox, $"{fieldName} مطلوب");
                return false;
            }

            ClearValidationError(textBox);
            return true;
        }

        /// <summary>
        /// Validates a required ComboBox field and provides visual + inline feedback.
        /// </summary>
        public static bool ValidateRequiredComboBox(WpfComboBox comboBox, string fieldName)
        {
            if (comboBox.SelectedItem == null)
            {
                SetValidationError(comboBox, $"{fieldName} مطلوب");
                return false;
            }

            ClearValidationError(comboBox);
            return true;
        }

        /// <summary>
        /// Validates a required DatePicker field and provides visual + inline feedback.
        /// </summary>
        public static bool ValidateRequiredDatePicker(WpfDatePicker datePicker, string fieldName)
        {
            if (datePicker.SelectedDate == null)
            {
                SetValidationError(datePicker, $"{fieldName} مطلوب");
                return false;
            }

            ClearValidationError(datePicker);
            return true;
        }

        /// <summary>
        /// Validates that an optional DatePicker does not hold a future date (after DateTime.Today),
        /// while preserving untouched legacy stored dates.
        /// </summary>
        public static bool ValidateDateNotInFuture(
            WpfDatePicker datePicker,
            string fieldName,
            DateTime? originalStoredValue,
            out string? errorMessage)
        {
            var result = CaseDateValidator.ValidateNotFutureDate(
                datePicker.SelectedDate,
                fieldName,
                originalStoredValue);

            if (!result.IsValid)
            {
                errorMessage = result.ErrorMessage ?? $"{fieldName} لا يمكن أن يكون في المستقبل.";
                SetValidationError(datePicker, errorMessage);
                return false;
            }

            errorMessage = null;
            ClearValidationError(datePicker);
            return true;
        }

        /// <summary>
        /// Validates that a required DatePicker is set and not in the future (after DateTime.Today).
        /// </summary>
        public static bool ValidateRequiredNotFutureDatePicker(
            WpfDatePicker datePicker,
            string fieldName,
            DateTime? originalStoredValue,
            out string? errorMessage)
        {
            if (datePicker.SelectedDate == null)
            {
                errorMessage = $"{fieldName} مطلوب";
                SetValidationError(datePicker, errorMessage);
                return false;
            }

            return ValidateDateNotInFuture(datePicker, fieldName, originalStoredValue, out errorMessage);
        }

        /// <summary>
        /// Validates subscriber number format (7 two-digit groups joined by slashes).
        /// </summary>
        public static bool ValidateSubscriberNumber(WpfTextBox textBox, bool isRequired = true)
        {
            string subscriberNumber = textBox.Text?.Trim() ?? "";

            if (string.IsNullOrEmpty(subscriberNumber))
            {
                if (isRequired)
                {
                    SetValidationError(textBox, "رقم المشترك مطلوب");
                    return false;
                }

                ClearValidationError(textBox);
                return true;
            }

            if (!SubscriberNumberFormatter.TryFormat(subscriberNumber, out _))
            {
                SetValidationError(textBox, $"يجب أن يتكون رقم المشترك من 14 رقماً بالصيغة {SubscriberNumberFormatter.ExampleFormat}");
                return false;
            }

            ClearValidationError(textBox);
            return true;
        }

        /// <summary>
        /// Validates phone number format (supports ASCII and Arabic digits with standard separators).
        /// </summary>
        public static bool ValidatePhoneNumber(WpfTextBox textBox, bool isRequired = false)
        {
            string phone = textBox.Text?.Trim() ?? string.Empty;

            if (string.IsNullOrEmpty(phone))
            {
                if (isRequired)
                {
                    SetValidationError(textBox, "رقم الهاتف مطلوب");
                    return false;
                }

                ClearValidationError(textBox);
                return true;
            }

            int digitCount = 0;
            foreach (char c in phone)
            {
                if (SubscriberNumberFormatter.TryNormalizeDigit(c, out _))
                {
                    digitCount++;
                    continue;
                }

                if (c == '+' || c == '-' || c == ' ' || c == '(' || c == ')')
                {
                    continue;
                }

                SetValidationError(textBox, "يجب أن يحتوي رقم الهاتف على أرقام فقط (ويُسمح بالرموز + و - والمسافات)");
                return false;
            }

            if (digitCount < 7 || digitCount > 15)
            {
                SetValidationError(textBox, "رقم الهاتف غير صحيح (يجب أن يتكون من 7 إلى 15 رقماً)");
                return false;
            }

            ClearValidationError(textBox);
            return true;
        }

        /// <summary>
        /// Parses a non-negative decimal value supporting ASCII, Arabic-Indic (٠-٩),
        /// Persian (۰-۹) digits, and Arabic decimal separator (٫ -> .).
        /// </summary>
        public static bool TryParseNonNegativeDecimal(string? input, out decimal value)
        {
            return ArabicTextNormalizer.TryParseNonNegativeDecimal(input, out value);
        }

        /// <summary>
        /// Validates debt amount format.
        /// </summary>
        public static bool ValidateDebtAmount(WpfTextBox textBox)
        {
            string debtAmount = textBox.Text?.Trim() ?? "";

            if (string.IsNullOrEmpty(debtAmount))
            {
                SetValidationError(textBox, "المديونية مطلوبة");
                return false;
            }

            if (!TryParseNonNegativeDecimal(debtAmount, out _))
            {
                SetValidationError(textBox, "يجب أن تكون المديونية رقماً غير سالب");
                return false;
            }

            ClearValidationError(textBox);
            return true;
        }

        /// <summary>
        /// Validates meter reading format.
        /// </summary>
        public static bool ValidateMeterReading(WpfTextBox textBox)
        {
            string meterReading = textBox.Text?.Trim() ?? "";

            if (string.IsNullOrEmpty(meterReading))
            {
                SetValidationError(textBox, "آخر قراءة عداد مطلوبة");
                return false;
            }

            if (!TryParseNonNegativeDecimal(meterReading, out _))
            {
                SetValidationError(textBox, "يجب أن تكون قراءة العداد رقماً غير سالب");
                return false;
            }

            ClearValidationError(textBox);
            return true;
        }

        /// <summary>
        /// Public entry point for custom validation rules (e.g., max length, password match)
        /// to surface consistent inline error text beneath the field.
        /// </summary>
        public static void SetFieldError(WpfControl control, string errorMessage)
        {
            if (control == null)
            {
                return;
            }

            SetValidationError(control, errorMessage);
        }

        /// <summary>
        /// Brings the first invalid control into view and moves keyboard focus to it.
        /// </summary>
        public static void FocusFirstInvalidControl(WpfControl? control)
        {
            if (control == null)
            {
                return;
            }

            control.BringIntoView();
            control.Focus();
        }

        /// <summary>
        /// Sets high-contrast validation error styling and shows inline error text directly beneath the control
        /// without overlapping ToolTips (#06).
        /// </summary>
        private static void SetValidationError(WpfControl control, string errorMessage)
        {
            var inlineTarget = GetInlineErrorTarget(control);
            bool shouldReplaceToolTip = inlineTarget == null;

            if (!ActiveValidationStates.TryGetValue(control, out _))
            {
                object localToolTip = control.ReadLocalValue(FrameworkElement.ToolTipProperty);
                bool hasLocalToolTip = localToolTip != DependencyProperty.UnsetValue;
                ActiveValidationStates.Add(control, new SavedToolTipState
                {
                    HasLocalToolTip = hasLocalToolTip,
                    ToolTip = hasLocalToolTip ? localToolTip : null,
                    ReplacedToolTip = shouldReplaceToolTip
                });
            }

            control.BorderBrush = ResolveDangerBrush();
            control.BorderThickness = new Thickness(2);
            control.Background = ErrorBackgroundBrush;
            ToolTipService.SetPlacement(control, PlacementMode.Top);

            if (inlineTarget != null)
            {
                inlineTarget.Text = errorMessage;
                inlineTarget.Visibility = Visibility.Visible;
                AutomationProperties.SetLiveSetting(inlineTarget, AutomationLiveSetting.Assertive);
                if (UIElementAutomationPeer.FromElement(inlineTarget) is AutomationPeer peer)
                {
                    peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                }
            }
            else
            {
                control.ToolTip = errorMessage;
            }

            control.Effect = new DropShadowEffect
            {
                Color = DangerGlowColor,
                BlurRadius = 5,
                ShadowDepth = 0,
                Opacity = 0.25
            };
        }

        /// <summary>
        /// Clears validation error styling and collapses any attached inline error TextBlock.
        /// </summary>
        public static void ClearValidationError(WpfControl control)
        {
            if (control == null)
            {
                return;
            }

            var inlineTarget = GetInlineErrorTarget(control);
            if (inlineTarget != null)
            {
                inlineTarget.Text = string.Empty;
                inlineTarget.Visibility = Visibility.Collapsed;
            }

            if (!ActiveValidationStates.TryGetValue(control, out var savedState))
            {
                return;
            }

            ActiveValidationStates.Remove(control);

            control.ClearValue(WpfControl.BorderBrushProperty);
            control.ClearValue(WpfControl.BorderThicknessProperty);
            control.ClearValue(WpfControl.BackgroundProperty);
            control.ClearValue(UIElement.EffectProperty);

            if (savedState.ReplacedToolTip)
            {
                if (savedState.HasLocalToolTip)
                {
                    control.ToolTip = savedState.ToolTip;
                }
                else
                {
                    control.ClearValue(FrameworkElement.ToolTipProperty);
                }
            }
        }

        /// <summary>
        /// Validates all required fields in a form.
        /// </summary>
        public static bool ValidateAllRequiredFields(Dictionary<WpfControl, string> controls)
        {
            bool isValid = true;

            foreach (var control in controls)
            {
                bool fieldValid = false;

                switch (control.Key)
                {
                    case WpfTextBox textBox:
                        fieldValid = ValidateRequiredField(textBox, control.Value);
                        break;
                    case WpfComboBox comboBox:
                        fieldValid = ValidateRequiredComboBox(comboBox, control.Value);
                        break;
                    case WpfDatePicker datePicker:
                        fieldValid = ValidateRequiredDatePicker(datePicker, control.Value);
                        break;
                }

                if (!fieldValid)
                {
                    isValid = false;
                }
            }

            return isValid;
        }

        /// <summary>
        /// Shows an optional validation summary dialog when explicitly requested.
        /// </summary>
        public static void ShowValidationSummary(List<string> errors)
        {
            if (errors.Count > 0)
            {
                string errorMessage = "يرجى تصحيح الأخطاء التالية:\n\n" + string.Join("\n", errors);
                WpfMessageBox.Show(errorMessage, "أخطاء في التحقق", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
