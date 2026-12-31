using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfDataFormats = System.Windows.DataFormats;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;
using WpfTextBox = System.Windows.Controls.TextBox;

namespace CustomerIssuesManager;

/// <summary>
/// مساعد إدخال رقم المشترك في واجهة WPF:
/// يدرج "/" تلقائياً كل رقمين، يتجاهل "/" اليدوية، يحوّل الأرقام العربية (٠-٩) إلى ASCII،
/// ينسّق النصوص الملصقة، ويحافظ على موضع المؤشر المنطقي دون تعديل البيانات القديمة عند التحميل.
/// </summary>
public static class SubscriberNumberInputHelper
{
    private sealed class InputState
    {
        public bool IsSuppressingEvents { get; set; }
        public bool IsModifiedByUser { get; set; }
        public Action<WpfTextBox>? OnUserTextChanged { get; set; }
    }

    private static readonly ConditionalWeakTable<WpfTextBox, InputState> States = new();

    public static void Attach(WpfTextBox textBox, Action<WpfTextBox>? onUserTextChanged = null)
    {
        if (textBox == null)
            throw new ArgumentNullException(nameof(textBox));

        if (States.TryGetValue(textBox, out var existingState))
        {
            existingState.OnUserTextChanged = onUserTextChanged;
            return;
        }

        var state = new InputState
        {
            OnUserTextChanged = onUserTextChanged
        };
        States.Add(textBox, state);

        textBox.PreviewTextInput += OnPreviewTextInput;
        textBox.PreviewKeyDown += OnPreviewKeyDown;
        textBox.TextChanged += OnTextChanged;
        System.Windows.DataObject.AddPastingHandler(textBox, OnPasting);
    }

    /// <summary>
    /// يعرض القيمة المخزنة كما هي (بما في ذلك القيم القديمة غير المطابقة) دون إعادة تنسيق
    /// أو تفعيل أحداث التعديل والتحقق.
    /// </summary>
    public static void SetTextWithoutMasking(WpfTextBox textBox, string? value)
    {
        if (textBox == null)
            return;

        var state = States.GetOrCreateValue(textBox);
        bool previousSuppress = state.IsSuppressingEvents;
        state.IsSuppressingEvents = true;
        try
        {
            textBox.Text = value ?? string.Empty;
            state.IsModifiedByUser = false;
        }
        finally
        {
            state.IsSuppressingEvents = previousSuppress;
        }
    }

    public static bool IsModifiedByUser(WpfTextBox textBox)
    {
        return textBox != null && States.TryGetValue(textBox, out var state) && state.IsModifiedByUser;
    }

    /// <summary>
    /// يتحقق مما إذا كانت الحالة الحالية تحمل رقم مشترك قديم (غير قياسي) لم يقم المستخدم بتعديله.
    /// </summary>
    public static bool IsUnchangedLegacyValue(WpfTextBox textBox, string? originalStoredValue)
    {
        if (textBox == null)
            return false;

        if (IsModifiedByUser(textBox))
            return false;

        string currentText = textBox.Text ?? string.Empty;
        string original = originalStoredValue ?? string.Empty;

        return string.Equals(currentText, original, StringComparison.Ordinal) &&
               !SubscriberNumberFormatter.IsValidCanonical(original);
    }

    /// <summary>
    /// يعرض تحذيراً غير مانع بالعامية المصرية عند تكرار رقم المشترك ويسمح للمستخدم بالمتابعة أو الإلغاء.
    /// </summary>
    public static bool ConfirmDuplicateSubscriberNumber(string subscriberNumber, IReadOnlyList<Case> matchingCases)
    {
        if (matchingCases == null || matchingCases.Count == 0)
        {
            return true;
        }

        var displayNumber = SubscriberNumberFormatter.FormatForDisplay(subscriberNumber);
        var sb = new StringBuilder();
        sb.AppendLine($"رقم المشترك ({displayNumber}) مسجل قبل كده في {matchingCases.Count} حالة سابقة:");
        sb.AppendLine();

        const int maxDetailsToShow = 5;
        foreach (var existing in matchingCases.Take(maxDetailsToShow))
        {
            var categoryName = existing.Category?.CategoryName;
            var line = string.IsNullOrWhiteSpace(categoryName)
                ? $"• حالة رقم {existing.Id} - {existing.CustomerName} ({existing.Status})"
                : $"• حالة رقم {existing.Id} - {existing.CustomerName} - {categoryName} ({existing.Status})";
            sb.AppendLine(line);
        }

        if (matchingCases.Count > maxDetailsToShow)
        {
            sb.AppendLine($"... و {matchingCases.Count - maxDetailsToShow} حالة أخرى");
        }

        sb.AppendLine();
        sb.Append("هل ترغب في المتابعة وحفظ الشكوى رغم ذلك؟");

        return ArabicConfirmDialog.Confirm(
            owner: null,
            title: "تنبيه: رقم مشترك مكرر",
            message: sb.ToString(),
            confirmButtonText: "نعم، حفظ",
            cancelButtonText: "إلغاء",
            tone: ArabicConfirmTone.Warning,
            isDestructive: false);
    }

    private static void OnPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not WpfTextBox textBox || !States.TryGetValue(textBox, out var state))
            return;

        if (string.IsNullOrEmpty(e.Text))
            return;

        // تجاهل "/" والمسافات اليدوية لمنع الشرطات المزدوجة
        if (e.Text.All(c => c == '/' || char.IsWhiteSpace(c)))
        {
            e.Handled = true;
            return;
        }

        var insertedDigits = ExtractNormalizedDigits(e.Text);
        if (insertedDigits.Length == 0)
        {
            e.Handled = true;
            return;
        }

        ApplyDigitInsertion(textBox, state, insertedDigits);
        e.Handled = true;
    }

    private static void OnPreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (sender is not WpfTextBox textBox || !States.TryGetValue(textBox, out var state))
            return;

        if (e.Key == Key.Space)
        {
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Back)
        {
            HandleBackspace(textBox, state);
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete)
        {
            HandleDelete(textBox, state);
            e.Handled = true;
        }
    }

    private static void OnPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (sender is not WpfTextBox textBox || !States.TryGetValue(textBox, out var state))
            return;

        string? pastedText = null;
        if (e.DataObject.GetDataPresent(WpfDataFormats.UnicodeText))
        {
            pastedText = e.DataObject.GetData(WpfDataFormats.UnicodeText) as string;
        }
        else if (e.DataObject.GetDataPresent(WpfDataFormats.Text))
        {
            pastedText = e.DataObject.GetData(WpfDataFormats.Text) as string;
        }

        e.CancelCommand();

        if (string.IsNullOrWhiteSpace(pastedText))
            return;

        if (SubscriberNumberFormatter.TryFormat(pastedText, out var canonical) &&
            (string.IsNullOrEmpty(textBox.Text) || textBox.SelectionLength == textBox.Text.Length))
        {
            UpdateFormattedText(textBox, state, canonical, canonical.Length);
            return;
        }

        var insertedDigits = ExtractNormalizedDigits(pastedText);
        if (insertedDigits.Length == 0)
            return;

        ApplyDigitInsertion(textBox, state, insertedDigits);
    }

    private static void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (sender is not WpfTextBox textBox || !States.TryGetValue(textBox, out var state))
            return;

        if (state.IsSuppressingEvents)
            return;

        state.IsModifiedByUser = true;

        string currentText = textBox.Text ?? string.Empty;
        int digitsBeforeCaret = SubscriberNumberFormatter.CountDigitsBeforeIndex(currentText, textBox.CaretIndex);
        string formatted = SubscriberNumberFormatter.FormatPartialForInput(currentText);

        if (!string.Equals(currentText, formatted, StringComparison.Ordinal))
        {
            int targetCaret = Math.Min(formatted.Length, SubscriberNumberFormatter.MapDigitCountToFormattedIndex(digitsBeforeCaret));
            UpdateFormattedText(textBox, state, formatted, targetCaret);
            return;
        }

        state.OnUserTextChanged?.Invoke(textBox);
    }

    private static void ApplyDigitInsertion(WpfTextBox textBox, InputState state, string insertedDigits)
    {
        string currentText = textBox.Text ?? string.Empty;
        int selStart = textBox.SelectionStart;
        int selLength = textBox.SelectionLength;

        string beforeSelection = currentText[..selStart];
        string afterSelection = currentText[(selStart + selLength)..];

        int existingOutsideSelection =
            SubscriberNumberFormatter.CountDigitsBeforeIndex(beforeSelection, beforeSelection.Length) +
            SubscriberNumberFormatter.CountDigitsBeforeIndex(afterSelection, afterSelection.Length);

        int remainingCapacity = SubscriberNumberFormatter.DigitCount - existingOutsideSelection;
        if (remainingCapacity <= 0)
        {
            return;
        }

        string digitsToInsert = insertedDigits.Length > remainingCapacity
            ? insertedDigits[..remainingCapacity]
            : insertedDigits;

        int digitsBeforeCaret =
            SubscriberNumberFormatter.CountDigitsBeforeIndex(beforeSelection, beforeSelection.Length) +
            digitsToInsert.Length;

        string merged = beforeSelection + digitsToInsert + afterSelection;
        string formatted = SubscriberNumberFormatter.FormatPartialForInput(merged);
        int targetCaret = Math.Min(formatted.Length, SubscriberNumberFormatter.MapDigitCountToFormattedIndex(digitsBeforeCaret));

        UpdateFormattedText(textBox, state, formatted, targetCaret);
    }

    private static void HandleBackspace(WpfTextBox textBox, InputState state)
    {
        string currentText = textBox.Text ?? string.Empty;
        if (currentText.Length == 0)
            return;

        int selStart = textBox.SelectionStart;
        int selLength = textBox.SelectionLength;

        if (selLength > 0)
        {
            int digitsBefore = SubscriberNumberFormatter.CountDigitsBeforeIndex(currentText, selStart);
            string remaining = currentText.Remove(selStart, selLength);
            string formatted = SubscriberNumberFormatter.FormatPartialForInput(remaining);
            int targetCaret = Math.Min(formatted.Length, SubscriberNumberFormatter.MapDigitCountToFormattedIndex(digitsBefore));
            UpdateFormattedText(textBox, state, formatted, targetCaret);
            return;
        }

        if (selStart <= 0)
            return;

        int removeIndex = selStart - 1;
        // إذا كان المؤشر مباشرة بعد "/" نحذف الرقم الذي قبل "/" حتى لا يتوقف Backspace عند الشرط المائل
        if (currentText[removeIndex] == '/' && removeIndex > 0)
        {
            removeIndex--;
        }

        int digitsBeforeDelete = SubscriberNumberFormatter.CountDigitsBeforeIndex(currentText, removeIndex);
        string updated = currentText.Remove(removeIndex, 1);
        string formattedAfterBack = SubscriberNumberFormatter.FormatPartialForInput(updated);
        int caretAfterBack = Math.Min(formattedAfterBack.Length, SubscriberNumberFormatter.MapDigitCountToFormattedIndex(digitsBeforeDelete));

        UpdateFormattedText(textBox, state, formattedAfterBack, caretAfterBack);
    }

    private static void HandleDelete(WpfTextBox textBox, InputState state)
    {
        string currentText = textBox.Text ?? string.Empty;
        if (currentText.Length == 0)
            return;

        int selStart = textBox.SelectionStart;
        int selLength = textBox.SelectionLength;

        if (selLength > 0)
        {
            int digitsBefore = SubscriberNumberFormatter.CountDigitsBeforeIndex(currentText, selStart);
            string remaining = currentText.Remove(selStart, selLength);
            string formatted = SubscriberNumberFormatter.FormatPartialForInput(remaining);
            int targetCaret = Math.Min(formatted.Length, SubscriberNumberFormatter.MapDigitCountToFormattedIndex(digitsBefore));
            UpdateFormattedText(textBox, state, formatted, targetCaret);
            return;
        }

        if (selStart >= currentText.Length)
            return;

        int removeIndex = selStart;
        // إذا كان المؤشر مباشرة قبل "/" نحذف الرقم الذي بعد "/"
        if (currentText[removeIndex] == '/' && removeIndex + 1 < currentText.Length)
        {
            removeIndex++;
        }

        int digitsBeforeDelete = SubscriberNumberFormatter.CountDigitsBeforeIndex(currentText, selStart);
        string updated = currentText.Remove(removeIndex, 1);
        string formattedAfterDel = SubscriberNumberFormatter.FormatPartialForInput(updated);
        int caretAfterDel = Math.Min(formattedAfterDel.Length, SubscriberNumberFormatter.MapDigitCountToFormattedIndex(digitsBeforeDelete));

        UpdateFormattedText(textBox, state, formattedAfterDel, caretAfterDel);
    }

    private static void UpdateFormattedText(WpfTextBox textBox, InputState state, string formatted, int caretIndex)
    {
        state.IsSuppressingEvents = true;
        try
        {
            textBox.Text = formatted;
            textBox.CaretIndex = Math.Clamp(caretIndex, 0, formatted.Length);
            state.IsModifiedByUser = true;
        }
        finally
        {
            state.IsSuppressingEvents = false;
        }

        state.OnUserTextChanged?.Invoke(textBox);
    }

    private static string ExtractNormalizedDigits(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (SubscriberNumberFormatter.TryNormalizeDigit(c, out char asciiDigit))
            {
                sb.Append(asciiDigit);
            }
        }

        return sb.ToString();
    }
}
