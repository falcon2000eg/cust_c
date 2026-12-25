using System;
using System.Threading.Tasks;
using System.Windows;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Extensions.DependencyInjection;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class CorrespondenceDialog : Window
    {
        public string Sender { get; private set; } = string.Empty;
        public string MessageContent { get; private set; } = string.Empty;
        private readonly ICaseService? _caseService;
        private bool _isEditMode;
        private string _existingYearlyNumber = string.Empty;

        public CorrespondenceDialog()
        {
            InitializeComponent();
            Loaded += CorrespondenceDialog_Loaded;

            // الحصول على خدمة الحالات من مزود الخدمات
            _caseService = ((App)System.Windows.Application.Current).Services.GetRequiredService<ICaseService>();
        }

        public void LoadForEdit(Correspondence correspondence)
        {
            if (correspondence == null)
                throw new ArgumentNullException(nameof(correspondence));

            _isEditMode = true;
            _existingYearlyNumber = correspondence.YearlySequenceNumber ?? string.Empty;

            Title = "تعديل مراسلة";
            HeaderTextBlock.Text = "تعديل مراسلة";
            YearlyNumberLabel.Content = "الرقم السنوي (ثابت لا يتغير):";
            NextYearlyNumberTextBlock.Text = string.IsNullOrWhiteSpace(_existingYearlyNumber)
                ? "غير محدد"
                : _existingYearlyNumber;

            SenderTextBox.Text = correspondence.Sender ?? string.Empty;
            MessageContentTextBox.Text = correspondence.MessageContent ?? string.Empty;
            SaveButton.Content = "حفظ التعديلات";
        }

        private async void CorrespondenceDialog_Loaded(object sender, RoutedEventArgs e)
        {
            if (_isEditMode)
            {
                MessageContentTextBox.Focus();
                MessageContentTextBox.CaretIndex = MessageContentTextBox.Text.Length;
                return;
            }

            SenderTextBox.Focus();

            // عرض الرقم السنوي التالي في وضع الإضافة فقط
            await LoadNextYearlyNumber();
        }

        private async Task LoadNextYearlyNumber()
        {
            try
            {
                if (_caseService != null)
                {
                    var nextNumber = await _caseService.GetNextYearlySequenceNumberAsync(DateTime.Now.Year);
                    NextYearlyNumberTextBlock.Text = nextNumber;
                }
                else
                {
                    NextYearlyNumberTextBlock.Text = "غير متاح";
                }
            }
            catch
            {
                NextYearlyNumberTextBlock.Text = "خطأ في التحميل";
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(SenderTextBox.Text))
            {
                WpfMessageBox.Show(
                    "يرجى إدخال اسم المرسل.",
                    "بيانات ناقصة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                SenderTextBox.Focus();
                return;
            }

            if (string.IsNullOrWhiteSpace(MessageContentTextBox.Text))
            {
                WpfMessageBox.Show(
                    "يرجى إدخال محتوى المراسلة.",
                    "بيانات ناقصة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                MessageContentTextBox.Focus();
                return;
            }

            Sender = SenderTextBox.Text.Trim();
            MessageContent = MessageContentTextBox.Text.Trim();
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
