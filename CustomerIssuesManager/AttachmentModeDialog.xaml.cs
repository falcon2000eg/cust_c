using CustomerIssuesManager.Core.Services;
using System;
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
            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);

            FileNameTextBlock.Text = $"الملف: {fileName}";
            FileSizeTextBlock.Text = $"الحجم: {formattedFileSize}";

            if (defaultIsCopy)
            {
                CopyRadioLabel.Text = "نسخ الملف لمجلد المشكلة (الافتراضي حسب الإعدادات)";
                CopyRadioButton.IsChecked = true;
            }
            else
            {
                LinkRadioLabel.Text = "ربط بالملف الأصلي في مكانه (الافتراضي حسب الإعدادات)";
                LinkRadioButton.IsChecked = true;
            }

            DescriptionTextBox.Text = $"مرفق تم إضافته في {DateDisplayFormatter.FormatDateTime(DateTime.Now)}";
            CopyToCaseFolder = defaultIsCopy;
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
