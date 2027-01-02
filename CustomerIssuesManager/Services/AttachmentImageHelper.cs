using CustomerIssuesManager.Core.Services;
using System;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CustomerIssuesManager.Services;

public sealed record ImageCompressionResult(
    string CompressedFilePath,
    long OriginalBytes,
    long CompressedBytes,
    int OriginalWidth,
    int OriginalHeight,
    int NewWidth,
    int NewHeight);

/// <summary>
/// أدوات معالجة وضغط صور المرفقات ولصق صور الحافظة باستخدام WPF Imaging حصراً
/// داخل طبقة الواجهة مع فك التشفير الفوري بدون قفل الملف الأصلي وتنظيف حتمي للملفات المؤقتة.
/// </summary>
public static class AttachmentImageHelper
{
    public const int DefaultMaxDimensionPx = 2400;
    public const int DefaultJpegQuality = 82;
    public const int FallbackMaxDimensionPx = 1920;
    public const int FallbackJpegQuality = 72;

    private const int ClipboardRetries = 3;
    private const int ClipboardRetryDelayMs = 35;

    public static string StagingRootDirectory =>
        Path.Combine(Path.GetTempPath(), "CustomerIssuesManager_AttachmentStaging");

    public static bool IsSupportedCompressibleImage(string? filePath) =>
        FileManagerService.IsCompressibleImageExtension(filePath);

    public static bool TryGetClipboardImage(out BitmapSource? image, out string? errorMessage)
    {
        image = null;
        errorMessage = null;

        for (int attempt = 1; attempt <= ClipboardRetries; attempt++)
        {
            try
            {
                if (!System.Windows.Clipboard.ContainsImage())
                {
                    return false;
                }

                var raw = System.Windows.Clipboard.GetImage();
                if (raw == null)
                {
                    return false;
                }

                // Freeze a decoupled copy immediately so clipboard resources are released cleanly
                var frozen = new WriteableBitmap(raw);
                if (frozen.CanFreeze)
                {
                    frozen.Freeze();
                }

                image = frozen;
                return true;
            }
            catch (COMException) when (attempt < ClipboardRetries)
            {
                Thread.Sleep(attempt * ClipboardRetryDelayMs);
            }
            catch (ExternalException) when (attempt < ClipboardRetries)
            {
                Thread.Sleep(attempt * ClipboardRetryDelayMs);
            }
            catch (Exception ex)
            {
                errorMessage = $"تعذر قراءة الصورة من الحافظة حالياً: {ex.Message}";
                return false;
            }
        }

        errorMessage = "الحافظة مشغولة حالياً بواسطة برنامج آخر. يرجى المحاولة مرة أخرى.";
        return false;
    }

    public static byte[] EncodeBitmapSourceToPngBytes(BitmapSource image)
    {
        ArgumentNullException.ThrowIfNull(image);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));

        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    public static string SaveClipboardImageToTempPng(
        BitmapSource image,
        TimeProvider? timeProvider = null,
        string? stagingDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(image);

        var targetDir = string.IsNullOrWhiteSpace(stagingDirectory)
            ? StagingRootDirectory
            : Path.GetFullPath(stagingDirectory);
        Directory.CreateDirectory(targetDir);

        var now = (timeProvider ?? TimeProvider.System).GetLocalNow().DateTime;
        var timestamp = now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..6];
        var fileName = $"clipboard_image_{timestamp}_{uniqueSuffix}.png";
        var fullPath = Path.Combine(targetDir, fileName);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));

        using (var fs = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            encoder.Save(fs);
            fs.Flush(flushToDisk: true);
        }

        return fullPath;
    }

    public static ImageCompressionResult CompressImageToTempJpeg(
        string sourcePath,
        int maxDimensionPx = DefaultMaxDimensionPx,
        int jpegQuality = DefaultJpegQuality,
        TimeProvider? timeProvider = null,
        string? stagingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            throw new FileNotFoundException("ملف الصورة المطلوب ضغطه غير موجود.", sourcePath);
        }

        long originalBytes = new FileInfo(sourcePath).Length;

        // Decode with BitmapCacheOption.OnLoad and close stream immediately so source file is NEVER locked
        BitmapImage decoded = LoadBitmapWithoutLockingFile(sourcePath);
        int origWidth = decoded.PixelWidth;
        int origHeight = decoded.PixelHeight;

        var targetDir = string.IsNullOrWhiteSpace(stagingDirectory)
            ? StagingRootDirectory
            : Path.GetFullPath(stagingDirectory);
        Directory.CreateDirectory(targetDir);

        var now = (timeProvider ?? TimeProvider.System).GetLocalNow().DateTime;
        var timestamp = now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        var stem = SanitizeFileStem(Path.GetFileNameWithoutExtension(sourcePath));
        var uniqueSuffix = Guid.NewGuid().ToString("N")[..6];
        var outputPath = Path.Combine(targetDir, $"{stem}_compressed_{timestamp}_{uniqueSuffix}.jpg");

        var (newWidth, newHeight, compressedBytes) = EncodeScaledJpeg(
            decoded,
            outputPath,
            maxDimensionPx,
            Math.Clamp(jpegQuality, 40, 95));

        // If still above the 25 MB threshold after the first pass, step down once more while preserving readability
        if (FileManagerService.IsLargeAttachment(compressedBytes) &&
            (maxDimensionPx > FallbackMaxDimensionPx || jpegQuality > FallbackJpegQuality))
        {
            (newWidth, newHeight, compressedBytes) = EncodeScaledJpeg(
                decoded,
                outputPath,
                Math.Min(maxDimensionPx, FallbackMaxDimensionPx),
                Math.Min(jpegQuality, FallbackJpegQuality));
        }

        return new ImageCompressionResult(
            CompressedFilePath: outputPath,
            OriginalBytes: originalBytes,
            CompressedBytes: compressedBytes,
            OriginalWidth: origWidth,
            OriginalHeight: origHeight,
            NewWidth: newWidth,
            NewHeight: newHeight);
    }

    public static void TryDeleteStagingFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return;
        }

        try
        {
            if (File.Exists(filePath))
            {
                File.Delete(filePath);
            }
        }
        catch
        {
            // Best-effort cleanup of temp staging file
        }
    }

    private static BitmapImage LoadBitmapWithoutLockingFile(string sourcePath)
    {
        var bitmap = new BitmapImage();
        using (var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            bitmap.StreamSource = fs;
            bitmap.EndInit();
        }

        if (bitmap.CanFreeze)
        {
            bitmap.Freeze();
        }

        return bitmap;
    }

    private static (int NewWidth, int NewHeight, long BytesWritten) EncodeScaledJpeg(
        BitmapSource source,
        string outputPath,
        int maxDimensionPx,
        int jpegQuality)
    {
        BitmapSource processed = source;
        int origW = source.PixelWidth;
        int origH = source.PixelHeight;
        int newW = origW;
        int newH = origH;

        if (maxDimensionPx > 0 && (origW > maxDimensionPx || origH > maxDimensionPx))
        {
            double scale = Math.Min((double)maxDimensionPx / origW, (double)maxDimensionPx / origH);
            var scaled = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            if (scaled.CanFreeze)
            {
                scaled.Freeze();
            }

            processed = scaled;
            newW = scaled.PixelWidth;
            newH = scaled.PixelHeight;
        }

        var encoder = new JpegBitmapEncoder
        {
            QualityLevel = jpegQuality
        };
        encoder.Frames.Add(BitmapFrame.Create(processed));

        using (var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            encoder.Save(fs);
            fs.Flush(flushToDisk: true);
        }

        long bytesWritten = new FileInfo(outputPath).Length;
        return (newW, newH, bytesWritten);
    }

    private static string SanitizeFileStem(string? stem)
    {
        if (string.IsNullOrWhiteSpace(stem))
        {
            return "image";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(Array.FindAll(stem.Trim().ToCharArray(), c => Array.IndexOf(invalid, c) < 0));
        if (string.IsNullOrWhiteSpace(clean))
        {
            return "image";
        }

        return clean.Length > 40 ? clean[..40] : clean;
    }
}
