using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class AttachmentDetailsWindow : Window
{
    private readonly Attachment _attachment;
    private readonly IFileManagerService _fileManagerService;

    public AttachmentDetailsWindow(Attachment attachment, IFileManagerService fileManagerService)
    {
        InitializeComponent();
        _attachment = attachment ?? throw new ArgumentNullException(nameof(attachment));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += AttachmentDetailsWindow_Loaded;
        PreviewKeyDown += AttachmentDetailsWindow_PreviewKeyDown;
    }

    private void AttachmentDetailsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        LoadAttachmentMetadata();
    }

    private void AttachmentDetailsWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void LoadAttachmentMetadata()
    {
        var savedPath = _attachment.FilePath?.Trim() ?? string.Empty;
        var description = _attachment.Description?.Trim() ?? string.Empty;

        // Read live file metadata exclusively through IFileManagerService.GetAttachmentInfo
        var liveInfo = _fileManagerService.GetAttachmentInfo(savedPath, description);

        string displayFileName = !string.IsNullOrWhiteSpace(liveInfo?.FileName)
            ? liveInfo.FileName
            : (!string.IsNullOrWhiteSpace(_attachment.FileName) ? _attachment.FileName.Trim() : "غير محدد");

        string extension = Path.GetExtension(displayFileName);
        if (string.IsNullOrWhiteSpace(extension) && !string.IsNullOrWhiteSpace(_attachment.FileType))
        {
            extension = _attachment.FileType.Trim();
        }

        string displayType;
        if (liveInfo != null)
        {
            displayType = string.IsNullOrWhiteSpace(extension)
                ? liveInfo.FileType
                : $"{liveInfo.FileType} ({extension})";
        }
        else if (!string.IsNullOrWhiteSpace(extension))
        {
            displayType = $"{_fileManagerService.GetFileType(displayFileName)} ({extension})";
        }
        else
        {
            displayType = "غير محدد";
        }

        string displaySize;
        if (liveInfo != null)
        {
            displaySize = liveInfo.Size;
        }
        else if (_attachment.FileSize.HasValue)
        {
            displaySize = $"{_attachment.FormattedFileSize} (آخر حجم مسجل)";
        }
        else
        {
            displaySize = "غير متوفر (الملف غير موجود على الجهاز)";
        }

        string displayUploadDate = _attachment.UploadDate != DateTime.MinValue && _attachment.UploadDate.Year > 1
            ? _attachment.UploadDate.ToString("yyyy/MM/dd HH:mm", CultureInfo.InvariantCulture)
            : "غير محدد";

        string displayUploader = !string.IsNullOrWhiteSpace(_attachment.UploadedBy?.Name)
            ? _attachment.UploadedBy.Name.Trim()
            : (!string.IsNullOrWhiteSpace(_attachment.UploadedByName) ? _attachment.UploadedByName.Trim() : "غير محدد");

        string displayDescription = string.IsNullOrWhiteSpace(description)
            ? "لا يوجد وصف"
            : description;

        string displayPath = !string.IsNullOrWhiteSpace(liveInfo?.FilePath)
            ? liveInfo.FilePath
            : (string.IsNullOrWhiteSpace(savedPath) ? "لا يوجد مسار محفوظ" : savedPath);

        HeaderSubtitleTextBlock.Text = displayFileName;
        FileNameTextBlock.Text = displayFileName;
        FileTypeTextBlock.Text = displayType;
        FileSizeTextBlock.Text = displaySize;
        UploadDateTextBlock.Text = displayUploadDate;
        UploadedByTextBlock.Text = displayUploader;
        DescriptionTextBlock.Text = displayDescription;
        FullPathTextBox.Text = displayPath;

        UpdateFilePresenceState(liveInfo != null);
    }

    private void UpdateFilePresenceState(bool fileExists)
    {
        if (fileExists)
        {
            MissingFileBanner.Visibility = Visibility.Collapsed;
            FileStatusTextBlock.Text = "متاح على الجهاز";
            FileStatusTextBlock.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#15803D"));
        }
        else
        {
            MissingFileBanner.Visibility = Visibility.Visible;
            FileStatusTextBlock.Text = "الملف غير موجود على الجهاز";
            FileStatusTextBlock.Foreground = new SolidColorBrush((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#B45309"));
        }
    }

    private void OpenFileButton_Click(object sender, RoutedEventArgs e)
    {
        var filePath = _attachment.FilePath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            UpdateFilePresenceState(false);
            WpfMessageBox.Show(
                "المرفق ده ملوش مسار ملف محفوظ.",
                "تعذر فتح الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        bool fileExists;
        try
        {
            fileExists = File.Exists(filePath);
        }
        catch
        {
            fileExists = false;
        }

        UpdateFilePresenceState(fileExists);

        if (!fileExists)
        {
            WpfMessageBox.Show(
                $"مش قادرين نلاقي الملف '{_attachment.FileName}'.\n\n" +
                "ممكن يكون الملف اتمسح أو اتنقل من مكانه، أو كان محفوظ على فلاشة أو قرص خارجي مش متوصل دلوقتي.\n\n" +
                $"المسار المحفوظ:\n{filePath}",
                "الملف غير موجود",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = filePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح الملف '{_attachment.FileName}'.\n\nالتفاصيل: {ex.Message}",
                "خطأ في فتح الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var filePath = _attachment.FilePath?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(filePath))
        {
            UpdateFilePresenceState(false);
            WpfMessageBox.Show(
                "المرفق ده ملوش مسار محفوظ لفتح مجلده.",
                "تعذر فتح المجلد",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(filePath);
            bool fileExists = File.Exists(fullPath);
            UpdateFilePresenceState(fileExists);

            if (fileExists)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{fullPath}\"",
                    UseShellExecute = true
                });
                return;
            }

            string? containingDirectory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(containingDirectory) && Directory.Exists(containingDirectory))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = containingDirectory,
                    UseShellExecute = true
                });
                return;
            }

            WpfMessageBox.Show(
                $"تعذر فتح المجلد لأن الملف ومجلده مش موجودين حالياً على الجهاز.\n\nالمسار المحفوظ:\n{filePath}",
                "المجلد غير موجود",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح مجلد المرفق.\n\nالتفاصيل: {ex.Message}",
                "خطأ في فتح المجلد",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
