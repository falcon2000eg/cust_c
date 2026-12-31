using CustomerIssuesManager.Core.Services;
using System;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using WpfDatePicker = System.Windows.Controls.DatePicker;
using WpfFlowDirection = System.Windows.FlowDirection;
using WpfHorizontalAlignment = System.Windows.HorizontalAlignment;

namespace CustomerIssuesManager;

/// <summary>
/// Attached behavior for WPF <see cref="WpfDatePicker"/> controls that:
/// 1) Formats displayed dates strictly as <c>yyyy/MM/dd</c> via <see cref="DateDisplayFormatter"/>.
/// 2) Prevents <c>en-US</c> / <c>ar-SA</c> day/month flips and validation loops via an explicit
///    re-entrancy guard (<see cref="BehaviorState.IsUpdatingText"/>) and invariant parsing.
/// 3) Never modifies global thread culture, database storage, sorting, or serialization.
/// </summary>
public static class DatePickerArabicBehavior
{
    public const string ArabicWatermarkText = "اختر تاريخاً";

    private sealed class BehaviorState
    {
        public bool IsUpdatingText;
        public DatePickerTextBox? AttachedTextBox;
    }

    private static readonly ConditionalWeakTable<WpfDatePicker, BehaviorState> States = new();

    public static readonly DependencyProperty IsEnabledProperty =
        DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(DatePickerArabicBehavior),
            new PropertyMetadata(false, OnIsEnabledChanged));

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    /// <summary>
    /// Pure parsing helper delegating to <see cref="DateDisplayFormatter.TryParseDisplayDate"/>.
    /// </summary>
    public static bool TryParseInput(string? text, out DateTime parsedDate)
        => DateDisplayFormatter.TryParseDisplayDate(text, out parsedDate);

    /// <summary>
    /// Pure formatting helper delegating to <see cref="DateDisplayFormatter.FormatDate(DateTime?, string)"/>.
    /// </summary>
    public static string FormatSelectedDate(DateTime? date)
        => DateDisplayFormatter.FormatDate(date);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not WpfDatePicker datePicker)
        {
            return;
        }

        if ((bool)e.OldValue)
        {
            Detach(datePicker);
        }

        if ((bool)e.NewValue)
        {
            Attach(datePicker);
        }
    }

    private static void Attach(WpfDatePicker datePicker)
    {
        var state = States.GetOrCreateValue(datePicker);

        datePicker.Loaded += DatePicker_Loaded;
        datePicker.Unloaded += DatePicker_Unloaded;
        datePicker.SelectedDateChanged += DatePicker_SelectedDateChanged;
        datePicker.CalendarClosed += DatePicker_CalendarClosed;
        datePicker.DateValidationError += DatePicker_DateValidationError;
        datePicker.PreviewLostKeyboardFocus += DatePicker_PreviewLostKeyboardFocus;
        datePicker.LostKeyboardFocus += DatePicker_LostKeyboardFocus;

        if (datePicker.IsLoaded)
        {
            AttachTextBoxAndSync(datePicker, state);
        }
    }

    private static void Detach(WpfDatePicker datePicker)
    {
        datePicker.Loaded -= DatePicker_Loaded;
        datePicker.Unloaded -= DatePicker_Unloaded;
        datePicker.SelectedDateChanged -= DatePicker_SelectedDateChanged;
        datePicker.CalendarClosed -= DatePicker_CalendarClosed;
        datePicker.DateValidationError -= DatePicker_DateValidationError;
        datePicker.PreviewLostKeyboardFocus -= DatePicker_PreviewLostKeyboardFocus;
        datePicker.LostKeyboardFocus -= DatePicker_LostKeyboardFocus;

        if (States.TryGetValue(datePicker, out var state) && state.AttachedTextBox != null)
        {
            state.AttachedTextBox.PreviewKeyDown -= TextBox_PreviewKeyDown;
            state.AttachedTextBox = null;
        }
    }

    private static void DatePicker_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is WpfDatePicker dp)
        {
            AttachTextBoxAndSync(dp, States.GetOrCreateValue(dp));
        }
    }

    private static void DatePicker_Unloaded(object sender, RoutedEventArgs e)
    {
        if (sender is WpfDatePicker dp && States.TryGetValue(dp, out var state) && state.AttachedTextBox != null)
        {
            state.AttachedTextBox.PreviewKeyDown -= TextBox_PreviewKeyDown;
            state.AttachedTextBox = null;
        }
    }

    private static void DatePicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is WpfDatePicker dp)
        {
            SyncDisplayText(dp, States.GetOrCreateValue(dp));
        }
    }

    private static void DatePicker_CalendarClosed(object sender, RoutedEventArgs e)
    {
        if (sender is WpfDatePicker dp)
        {
            SyncDisplayText(dp, States.GetOrCreateValue(dp));
        }
    }

    private static void DatePicker_PreviewLostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not WpfDatePicker dp)
        {
            return;
        }

        // Only commit when keyboard focus is leaving the entire DatePicker control
        if (e.NewFocus is DependencyObject newFocus && IsDescendantOf(newFocus, dp))
        {
            return;
        }

        CommitTypedTextBeforeWpfParses(dp, States.GetOrCreateValue(dp));
    }

    private static void DatePicker_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not WpfDatePicker dp)
        {
            return;
        }

        if (e.NewFocus is DependencyObject newFocus && IsDescendantOf(newFocus, dp))
        {
            return;
        }

        SyncDisplayText(dp, States.GetOrCreateValue(dp));
    }

    private static void DatePicker_DateValidationError(object? sender, DatePickerDateValidationErrorEventArgs e)
    {
        if (sender is not WpfDatePicker dp)
        {
            return;
        }

        var state = States.GetOrCreateValue(dp);
        if (state.IsUpdatingText)
        {
            e.ThrowException = false;
            return;
        }

        if (string.IsNullOrWhiteSpace(e.Text))
        {
            e.ThrowException = false;
            dp.SelectedDate = null;
            SyncDisplayText(dp, state);
            return;
        }

        if (TryParseInput(e.Text, out var parsedDate))
        {
            e.ThrowException = false;
            state.IsUpdatingText = true;
            try
            {
                dp.SelectedDate = parsedDate;
            }
            finally
            {
                state.IsUpdatingText = false;
            }
            SyncDisplayText(dp, state);
            return;
        }

        e.ThrowException = false;
    }

    private static void TextBox_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not DatePickerTextBox textBox)
        {
            return;
        }

        var dp = FindParentDatePicker(textBox);
        if (dp == null)
        {
            return;
        }

        if (CommitTypedTextBeforeWpfParses(dp, States.GetOrCreateValue(dp)))
        {
            e.Handled = true;
        }
    }

    private static void AttachTextBoxAndSync(WpfDatePicker dp, BehaviorState state)
    {
        dp.ApplyTemplate();
        var textBox = dp.Template?.FindName("PART_TextBox", dp) as DatePickerTextBox;
        if (textBox != null)
        {
            if (!ReferenceEquals(state.AttachedTextBox, textBox))
            {
                if (state.AttachedTextBox != null)
                {
                    state.AttachedTextBox.PreviewKeyDown -= TextBox_PreviewKeyDown;
                }

                state.AttachedTextBox = textBox;
                textBox.PreviewKeyDown += TextBox_PreviewKeyDown;
            }

            textBox.FlowDirection = WpfFlowDirection.LeftToRight;
            textBox.TextAlignment = TextAlignment.Right;
            textBox.HorizontalContentAlignment = WpfHorizontalAlignment.Right;
        }

        SyncDisplayText(dp, state);
    }

    private static bool CommitTypedTextBeforeWpfParses(WpfDatePicker dp, BehaviorState state)
    {
        if (state.IsUpdatingText)
        {
            return false;
        }

        var textBox = state.AttachedTextBox ?? dp.Template?.FindName("PART_TextBox", dp) as DatePickerTextBox;
        if (textBox == null)
        {
            return false;
        }

        var rawText = textBox.Text?.Trim();
        if (string.IsNullOrEmpty(rawText))
        {
            if (dp.SelectedDate.HasValue)
            {
                state.IsUpdatingText = true;
                try
                {
                    dp.SelectedDate = null;
                }
                finally
                {
                    state.IsUpdatingText = false;
                }
            }
            return true;
        }

        if (TryParseInput(rawText, out var parsedDate))
        {
            state.IsUpdatingText = true;
            try
            {
                if (dp.SelectedDate?.Date != parsedDate)
                {
                    dp.SelectedDate = parsedDate;
                }

                var canonical = FormatSelectedDate(parsedDate);
                if (!string.Equals(textBox.Text, canonical, StringComparison.Ordinal))
                {
                    textBox.Text = canonical;
                }
            }
            finally
            {
                state.IsUpdatingText = false;
            }
            return true;
        }

        return false;
    }

    private static void SyncDisplayText(WpfDatePicker dp, BehaviorState state)
    {
        if (state.IsUpdatingText)
        {
            return;
        }

        var textBox = state.AttachedTextBox ?? dp.Template?.FindName("PART_TextBox", dp) as DatePickerTextBox;
        if (textBox == null)
        {
            return;
        }

        var formatted = FormatSelectedDate(dp.SelectedDate);
        if (string.Equals(textBox.Text, formatted, StringComparison.Ordinal))
        {
            return;
        }

        state.IsUpdatingText = true;
        try
        {
            textBox.Text = formatted;
        }
        finally
        {
            state.IsUpdatingText = false;
        }
    }

    private static bool IsDescendantOf(DependencyObject? candidate, DependencyObject ancestor)
    {
        var current = candidate;
        while (current != null)
        {
            if (ReferenceEquals(current, ancestor))
            {
                return true;
            }

            current = System.Windows.Media.VisualTreeHelper.GetParent(current)
                ?? LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    private static WpfDatePicker? FindParentDatePicker(DependencyObject? start)
    {
        var current = start;
        while (current != null)
        {
            if (current is WpfDatePicker dp)
            {
                return dp;
            }

            current = System.Windows.Media.VisualTreeHelper.GetParent(current)
                ?? LogicalTreeHelper.GetParent(current);
        }

        return null;
    }
}
