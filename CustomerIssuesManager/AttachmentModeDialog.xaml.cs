using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;

namespace CustomerIssuesManager
{
    public partial class AttachmentModeDialog : Window
    {
        public bool CopyToCaseFolder { get; private set; } = true;
        public string AttachmentDescription { get; private set; } = string.Empty;

        public AttachmentModeDialog(string fileName, string formattedFileSize, bool defaultIsCopy = true)
            : this(fileName, formattedFileSize, defaultIsCopy, testResources: null)
        {
        }

        internal AttachmentModeDialog(
            string fileName,
            string formattedFileSize,
            bool defaultIsCopy,
            ResourceDictionary? testResources)
        {
            if (testResources != null)
            {
                Resources.MergedDictionaries.Add(testResources);
            }

            using (StaTestResourceContext.Push(testResources))
            {
                InitializeComponent();
            }

            InitializeCommon(isBatch: false);

            FileNameTextBlock.Text = $"الملف: {fileName}";
            FileSizeTextBlock.Text = $"الحجم: {formattedFileSize}";
        }

        public AttachmentModeDialog(
            IReadOnlyList<string> filePaths,
            bool defaultIsCopy = true,
            IFileManagerService? fileManagerService = null)
        {
            if (filePaths == null || filePaths.Count == 0)
            {
                throw new ArgumentException("يجب اختيار ملف واحد على الأقل.", nameof(filePaths));
            }

            InitializeComponent();
            bool isBatch = filePaths.Count > 1;
            InitializeCommon(isBatch);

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

            Title = "تأكيد إضافة المرفقات";
            HeaderTitleTextBlock.Text = "تأكيد إضافة المرفقات";
            HeaderSubtitleTextBlock.Text = "سيتم نسخ جميع الملفات المحددة بأمان داخل مجلد مرفقات البرنامج";
            CopyModeTitleTextBlock.Text = "سيتم نسخ جميع الملفات المحددة إلى مجلد مرفقات الشكوى تلقائياً";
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
            Height = 490;
        }

        private void InitializeCommon(bool isBatch)
        {
            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);

            // Sprint 23 (3.1): Copy mode is mandatory for all new attachments to ensure full portability & backup safety.
            CopyToCaseFolder = true;
            DescriptionTextBox.Text = $"مرفق تم إضافته في {DateDisplayFormatter.FormatDateTime(DateTime.Now)}";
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
            CopyToCaseFolder = true;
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
