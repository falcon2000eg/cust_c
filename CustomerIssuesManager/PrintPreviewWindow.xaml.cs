using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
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
        private readonly CaseStatistics? _statisticsToPrint;
        private readonly DateTime _generatedAt;
        private readonly string? _reportTitle;
        private bool _isPrinting;

        public PrintPreviewWindow(IPrintService printService, Case caseToPrint)
            : this(printService, caseToPrint, testResources: null)
        {
        }

        internal PrintPreviewWindow(IPrintService printService, Case caseToPrint, ResourceDictionary? testResources)
        {
            if (testResources != null)
            {
                Resources.MergedDictionaries.Add(testResources);
            }

            using (StaTestResourceContext.Push(testResources))
            {
                InitializeComponent();
            }

            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            _printService = printService ?? throw new ArgumentNullException(nameof(printService));
            _singleCase = caseToPrint ?? throw new ArgumentNullException(nameof(caseToPrint));
            _casesToPrint = new List<Case> { caseToPrint };
            _statisticsToPrint = null;
            _generatedAt = DateTime.Now;
            _reportTitle = string.IsNullOrWhiteSpace(caseToPrint.CustomerName)
                ? $"تقرير شكوى رقم {caseToPrint.Id}"
                : $"تقرير شكوى العميل: {caseToPrint.CustomerName}";

            PreviewSubtitleTextBlock.Text = _reportTitle;
            LoadPrintPreview();
        }

        public PrintPreviewWindow(IPrintService printService, List<Case> casesToPrint, string? reportTitle = null)
        {
            InitializeComponent();
            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            _printService = printService ?? throw new ArgumentNullException(nameof(printService));
            _singleCase = null;
            _casesToPrint = casesToPrint?.ToList() ?? new List<Case>();
            _statisticsToPrint = null;
            _generatedAt = DateTime.Now;
            _reportTitle = string.IsNullOrWhiteSpace(reportTitle) ? "تقرير قائمة الشكاوى" : reportTitle.Trim();

            PreviewSubtitleTextBlock.Text = $"{_reportTitle} — عدد الشكاوى: {_casesToPrint.Count}";
            LoadPrintPreview();
        }

        public PrintPreviewWindow(IPrintService printService, CaseStatistics statisticsToPrint, string? reportTitle = null)
        {
            InitializeComponent();
            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            _printService = printService ?? throw new ArgumentNullException(nameof(printService));
            _singleCase = null;
            _casesToPrint = new List<Case>();
            _statisticsToPrint = statisticsToPrint ?? throw new ArgumentNullException(nameof(statisticsToPrint));
            _generatedAt = DateTime.Now;
            _reportTitle = string.IsNullOrWhiteSpace(reportTitle) ? "تقرير إحصائيات لوحة التحكم" : reportTitle.Trim();

            PreviewSubtitleTextBlock.Text = $"{_reportTitle} — إجمالي الشكاوى: {_statisticsToPrint.TotalCases}";
            LoadPrintPreview();
        }

        private void LoadPrintPreview()
        {
            try
            {
                var document = _singleCase != null
                    ? _printService.BuildCaseReportDocument(_singleCase)
                    : (_statisticsToPrint != null
                        ? _printService.BuildStatisticsReportDocument(_statisticsToPrint, _generatedAt, _reportTitle)
                        : _printService.BuildCasesListDocument(_casesToPrint, _reportTitle));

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
                    : (_statisticsToPrint != null
                        ? await _printService.PrintStatisticsAsync(_statisticsToPrint, _generatedAt, _reportTitle)
                        : await _printService.PrintCasesAsync(_casesToPrint, _reportTitle));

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
