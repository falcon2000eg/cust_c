using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class PrintPreviewWindow : Window
    {
        private readonly IPrintService _printService;
        private readonly Case? _singleCase;
        private readonly List<Case> _casesToPrint;
        private readonly string? _reportTitle;
        private bool _isPrinting;

        public PrintPreviewWindow(IPrintService printService, Case caseToPrint)
        {
            InitializeComponent();
            _printService = printService ?? throw new ArgumentNullException(nameof(printService));
            _singleCase = caseToPrint ?? throw new ArgumentNullException(nameof(caseToPrint));
            _casesToPrint = new List<Case> { caseToPrint };
            _reportTitle = string.IsNullOrWhiteSpace(caseToPrint.CustomerName)
                ? $"تقرير مشكلة رقم {caseToPrint.Id}"
                : $"تقرير حالة العميل: {caseToPrint.CustomerName}";

            PreviewSubtitleTextBlock.Text = _reportTitle;
            LoadPrintPreview();
        }

        public PrintPreviewWindow(IPrintService printService, List<Case> casesToPrint, string? reportTitle = null)
        {
            InitializeComponent();
            _printService = printService ?? throw new ArgumentNullException(nameof(printService));
            _singleCase = null;
            _casesToPrint = casesToPrint?.ToList() ?? new List<Case>();
            _reportTitle = string.IsNullOrWhiteSpace(reportTitle) ? "تقرير قائمة المشاكل" : reportTitle.Trim();

            PreviewSubtitleTextBlock.Text = $"{_reportTitle} — عدد المشاكل: {_casesToPrint.Count}";
            LoadPrintPreview();
        }

        private void LoadPrintPreview()
        {
            try
            {
                var document = _singleCase != null
                    ? _printService.BuildCaseReportDocument(_singleCase)
                    : _printService.BuildCasesListDocument(_casesToPrint, _reportTitle);

                PrintPreviewViewer.Document = document;
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"حدث خطأ أثناء تجهيز معاينة الطباعة:\n{ex.Message}",
                    "خطأ في المعاينة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void PrintButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isPrinting)
            {
                return;
            }

            _isPrinting = true;
            PrintButton.IsEnabled = false;

            try
            {
                PrintResult result = _singleCase != null
                    ? await _printService.PrintCaseAsync(_singleCase)
                    : await _printService.PrintCasesAsync(_casesToPrint, _reportTitle);

                switch (result.Status)
                {
                    case PrintStatus.Success:
                        WpfMessageBox.Show(
                            result.Message,
                            "تمت الطباعة",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                        Close();
                        break;

                    case PrintStatus.Cancelled:
                        WpfMessageBox.Show(
                            result.Message,
                            "إلغاء الطباعة",
                            MessageBoxButton.OK,
                            MessageBoxImage.Information);
                        break;

                    case PrintStatus.NoPrinter:
                        WpfMessageBox.Show(
                            result.Message,
                            "لا توجد طابعة متاحة",
                            MessageBoxButton.OK,
                            MessageBoxImage.Warning);
                        break;

                    default:
                        WpfMessageBox.Show(
                            result.Message,
                            "تعذرت الطباعة",
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                        break;
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"حدث خطأ غير متوقع أثناء الطباعة:\n{ex.Message}",
                    "خطأ في الطباعة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _isPrinting = false;
                PrintButton.IsEnabled = true;
            }
        }

        private void ZoomInButton_Click(object sender, RoutedEventArgs e)
        {
            PrintPreviewViewer.IncreaseZoom();
        }

        private void ZoomOutButton_Click(object sender, RoutedEventArgs e)
        {
            PrintPreviewViewer.DecreaseZoom();
        }

        private void ResetZoomButton_Click(object sender, RoutedEventArgs e)
        {
            PrintPreviewViewer.Zoom = 100;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
