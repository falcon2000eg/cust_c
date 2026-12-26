using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class AttachmentModeDialog : Window
    {
        public bool CopyToCaseFolder { get; private set; }
        public string AttachmentDescription { get; private set; } = string.Empty;

        public AttachmentModeDialog(string fileName, string formattedFileSize, bool defaultIsCopy)
        {
            InitializeComponent();
            InitializeCommon(defaultIsCopy, isBatch: false);

            FileNameTextBlock.Text = $"الملف: {fileName}";
            FileSizeTextBlock.Text = $"الحجم: {formattedFileSize}";
        }

        public AttachmentModeDialog(
            IReadOnlyList<string> filePaths,
            bool defaultIsCopy,
            IFileManagerService? fileManagerService = null)
        {
            if (filePaths == null || filePaths.Count == 0)
            {
                throw new ArgumentException("يجب اختيار ملف واحد على الأقل.", nameof(filePaths));
            }

            InitializeComponent();
            bool isBatch = filePaths.Count > 1;
            InitializeCommon(defaultIsCopy, isBatch);

            if (!isBatch)
            {
                string singlePath = filePaths[0];
                string fileName = Path.GetFileName(singlePath);
                long? sizeBytes = TryGetFileSize(singlePath, fileManagerService);
                string formattedSize = sizeBytes.HasValue
                    ? FormatSize(sizeBytes.Value, fileManagerService)
                    : "غير معروف";

                FileNameTextBlock.Text = $"الملف: {fileName}";
                FileSizeTextBlock.Text = $"الحجم: {formattedSize}";
                return;
            }

            Title = "طريقة إضافة المرفقات";
            HeaderTitleTextBlock.Text = "📎 اختار طريقة إضافة المرفقات";
            HeaderSubtitleTextBlock.Text = "سيتم تطبيق الاختيار مرة واحدة على جميع الملفات المحددة";
            DescriptionLabelTextBlock.Text = "وصف موحّد للمرفقات (اختياري):";

            long totalBytes = 0;
            bool hasKnownSize = false;
            var previewLines = new List<string>(filePaths.Count);

            foreach (var path in filePaths)
            {
                string name = Path.GetFileName(path);
                long? sizeBytes = TryGetFileSize(path, fileManagerService);
                if (sizeBytes.HasValue)
                {
                    totalBytes += sizeBytes.Value;
                    hasKnownSize = true;
                    previewLines.Add($"• {name} ({FormatSize(sizeBytes.Value, fileManagerService)})");
                }
                else
                {
                    previewLines.Add($"• {name}");
                }
            }

            FileNameTextBlock.Text = $"عدد الملفات المحددة: {filePaths.Count} ملفات";
            FileSizeTextBlock.Text = hasKnownSize
                ? $"الحجم الإجمالي: {FormatSize(totalBytes, fileManagerService)}"
                : "الحجم الإجمالي: غير معروف";

            BatchFilesListBox.ItemsSource = previewLines;
            BatchFilesListBox.Visibility = Visibility.Visible;
            Height = 540;
        }

        private void InitializeCommon(bool defaultIsCopy, bool isBatch)
        {
            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);

            if (isBatch)
            {
                CopyRadioLabel.Text = defaultIsCopy
                    ? "نسخ جميع الملفات لمجلد المشكلة (الافتراضي حسب الإعدادات)"
                    : "نسخ جميع الملفات لمجلد المشكلة";
                LinkRadioLabel.Text = defaultIsCopy
                    ? "ربط جميع الملفات بمساراتها الأصلية"
                    : "ربط جميع الملفات بمساراتها الأصلية (الافتراضي حسب الإعدادات)";
            }
            else
            {
                if (defaultIsCopy)
                {
                    CopyRadioLabel.Text = "نسخ الملف لمجلد المشكلة (الافتراضي حسب الإعدادات)";
                }
                else
                {
                    LinkRadioLabel.Text = "ربط بالملف الأصلي في مكانه (الافتراضي حسب الإعدادات)";
                }
            }

            if (defaultIsCopy)
            {
                CopyRadioButton.IsChecked = true;
            }
            else
            {
                LinkRadioButton.IsChecked = true;
            }

            DescriptionTextBox.Text = $"مرفق تم إضافته في {DateDisplayFormatter.FormatDateTime(DateTime.Now)}";
            CopyToCaseFolder = defaultIsCopy;
        }

        private static long? TryGetFileSize(string filePath, IFileManagerService? fileManagerService)
        {
            try
            {
                if (fileManagerService != null)
                {
                    return fileManagerService.GetFileInfo(filePath)?.Length;
                }

                return File.Exists(filePath) ? new FileInfo(filePath).Length : null;
            }
            catch
            {
                return null;
            }
        }

        private static string FormatSize(long bytes, IFileManagerService? fileManagerService)
        {
            return fileManagerService != null
                ? fileManagerService.FormatFileSize(bytes)
                : FileManagerService.FormatFileSizeBytes(bytes);
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            if (CopyRadioButton.IsChecked != true && LinkRadioButton.IsChecked != true)
            {
                WpfMessageBox.Show(
                    "يرجى اختيار طريقة إضافة المرفق (نسخ أو ربط).",
                    "تنبيه",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            CopyToCaseFolder = CopyRadioButton.IsChecked == true;
            AttachmentDescription = DescriptionTextBox.Text?.Trim() ?? string.Empty;
            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }
    }
}
