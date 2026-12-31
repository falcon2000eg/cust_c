using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace CustomerIssuesManager.Services;

/// <summary>
/// يوفر نسخاً آمناً إلى حافظة Windows مع إعادة محاولة محدودة لتجاوز قفل الحافظة العابر (COMException).
/// </summary>
public static class ClipboardHelper
{
    private const int MaxRetries = 4;
    private const int RetryDelayStepMs = 35;

    public static bool TrySetText(string text, out string? errorMessage)
    {
        if (text == null)
        {
            errorMessage = "لا يوجد نص لنسخه إلى الحافظة.";
            return false;
        }

        for (int attempt = 1; attempt <= MaxRetries; attempt++)
        {
            try
            {
                System.Windows.Clipboard.SetDataObject(text, copy: true);
                errorMessage = null;
                return true;
            }
            catch (COMException ex) when (attempt < MaxRetries)
            {
                System.Diagnostics.Debug.WriteLine($"Clipboard busy (attempt {attempt}): {ex.Message}");
                Thread.Sleep(attempt * RetryDelayStepMs);
            }
            catch (ExternalException ex) when (attempt < MaxRetries)
            {
                System.Diagnostics.Debug.WriteLine($"Clipboard busy (attempt {attempt}): {ex.Message}");
                Thread.Sleep(attempt * RetryDelayStepMs);
            }
            catch (Exception ex)
            {
                errorMessage = $"تعذر النسخ إلى الحافظة لأنها مشغولة حالياً بواسطة تطبيق آخر.\nالتفاصيل: {ex.Message}";
                return false;
            }
        }

        errorMessage = "الحافظة مشغولة حالياً بواسطة برنامج آخر. يرجى المحاولة مرة أخرى بعد لحظة.";
        return false;
    }
}
