using CustomerIssuesManager.Core.Services;
using System;
using System.Windows;
using System.Windows.Input;

namespace CustomerIssuesManager;

public enum LargeAttachmentDecision
{
    Cancel = 0,
    AttachAsIs = 1,
    CompressAndAttach = 2
}

public partial class LargeAttachmentWarningDialog : Window
{
    private bool _decisionCommitted;

    public LargeAttachmentDecision Decision { get; private set; } = LargeAttachmentDecision.Cancel;

    public LargeAttachmentWarningDialog(string fileName, long fileSizeBytes, bool isCompressibleImage)
        : this(fileName, fileSizeBytes, isCompressibleImage, testResources: null)
    {
    }

    internal LargeAttachmentWarningDialog(
        string fileName,
        long fileSizeBytes,
        bool isCompressibleImage,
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

        var safeName = string.IsNullOrWhiteSpace(fileName) ? "ملف غير معروف" : fileName.Trim();
        var formattedSize = FileManagerService.FormatFileSizeBytes(fileSizeBytes);
        var thresholdText = FileManagerService.FormatFileSizeBytes(FileManagerService.LargeAttachmentWarningThresholdBytes);

        FileNameTextBlock.Text = $"اسم الملف: {safeName}";
        FileSizeTextBlock.Text = $"الحجم الحالي: {formattedSize} (الحد الموصى به: {thresholdText})";

        if (isCompressibleImage)
        {
            CompressAndAttachButton.Visibility = Visibility.Visible;
            AttachAsIsButtonTextBlock.Text = "إرفاق كما هو";
            AttachAsIsButton.Style = (Style)FindResource("SecondaryButtonStyle");
            GuidanceTextBlock.Text =
                "حجم هذه الصورة كبير وقد يزيد من حجم النسخ الاحتياطية ويبطئ النسخ.\n" +
                "يمكنك اختيار «ضغط الصورة وإرفاقها» لتقليل الحجم تلقائياً مع الحفاظ على وضوح القراءة، أو إرفاقها كما هي، أو إلغاء إرفاق هذا الملف.";
        }
        else
        {
            CompressAndAttachButton.Visibility = Visibility.Collapsed;
            AttachAsIsButtonTextBlock.Text = "متابعة الإرفاق";
            GuidanceTextBlock.Text =
                "حجم هذا الملف يتجاوز 25 ميجابايت وقد يزيد من حجم مجلد المرفقات ووقت النسخ الاحتياطي.\n" +
                "هل ترغب في متابعة إرفاق الملف كما هو أم إلغاء إرفاقه؟";
        }

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        PreviewKeyDown += LargeAttachmentWarningDialog_PreviewKeyDown;
    }

    private void LargeAttachmentWarningDialog_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            CommitDecision(LargeAttachmentDecision.Cancel);
        }
    }

    private void CommitDecision(LargeAttachmentDecision decision)
    {
        if (_decisionCommitted)
        {
            return;
        }

        _decisionCommitted = true;
        Decision = decision;
        try
        {
            DialogResult = decision != LargeAttachmentDecision.Cancel;
        }
        catch (InvalidOperationException)
        {
            Close();
        }
    }

    private void CompressAndAttachButton_Click(object sender, RoutedEventArgs e) =>
        CommitDecision(LargeAttachmentDecision.CompressAndAttach);

    private void AttachAsIsButton_Click(object sender, RoutedEventArgs e) =>
        CommitDecision(LargeAttachmentDecision.AttachAsIs);

    private void CancelDialogButton_Click(object sender, RoutedEventArgs e) =>
        CommitDecision(LargeAttachmentDecision.Cancel);
}
