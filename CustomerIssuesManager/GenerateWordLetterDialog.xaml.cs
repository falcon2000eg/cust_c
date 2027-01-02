using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using WpfClipboard = System.Windows.Clipboard;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class GenerateWordLetterDialog : Window
{
    private readonly IWordTemplateService _wordTemplateService;
    private readonly IEmployeeService _employeeService;
    private readonly ICurrentUserSession _currentUserSession;
    private readonly TimeProvider _timeProvider;

    private Case? _complaint;
    private bool _isGenerating;

    public WordLetterGenerationResult? GenerationResult { get; private set; }
    public bool HasDataChanges =>
        GenerationResult?.LoggedCorrespondence != null ||
        GenerationResult?.AddedAttachment != null;

    public GenerateWordLetterDialog(
        IWordTemplateService wordTemplateService,
        IEmployeeService employeeService,
        ICurrentUserSession currentUserSession,
        TimeProvider timeProvider)
        : this(wordTemplateService, employeeService, currentUserSession, timeProvider, testResources: null)
    {
    }

    internal GenerateWordLetterDialog(
        IWordTemplateService wordTemplateService,
        IEmployeeService employeeService,
        ICurrentUserSession currentUserSession,
        TimeProvider timeProvider,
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

        _wordTemplateService = wordTemplateService ?? throw new ArgumentNullException(nameof(wordTemplateService));
        _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));
        _currentUserSession = currentUserSession ?? throw new ArgumentNullException(nameof(currentUserSession));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += GenerateWordLetterDialog_Loaded;
        Closing += GenerateWordLetterDialog_Closing;
    }

    private void GenerateWordLetterDialog_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isGenerating)
        {
            e.Cancel = true;
            StatusTextBlock.Text = "يرجى الانتظار حتى يكتمل توليد الخطاب...";
        }
    }

    public void SetComplaintContext(Case complaint)
    {
        _complaint = complaint ?? throw new ArgumentNullException(nameof(complaint));
    }

    private async void GenerateWordLetterDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);

        if (_complaint != null)
        {
            var caseNum = CaseNumberHelper.GetDisplayNumber(_complaint);
            ComplaintContextTextBlock.Text = $"الشكوى رقم {caseNum} — العميل: {_complaint.CustomerName}";
            ReceiverTextBox.Text = _complaint.CustomerName;
        }

        SenderTextBox.Text = _currentUserSession.CurrentUser?.Name ?? App.CurrentUser?.Name ?? "إدارة خدمة العملاء";
        PlaceholdersDataGrid.ItemsSource = _wordTemplateService.GetSupportedPlaceholders();

        LoadTemplatesList();
        await LoadActiveEmployeesAsync();
        UpdateCorrespondencePanelState();
    }

    private void LoadTemplatesList()
    {
        try
        {
            var templates = _wordTemplateService.GetAvailableTemplates();
            TemplateComboBox.ItemsSource = templates;
            if (templates.Count > 0)
            {
                TemplateComboBox.SelectedIndex = 0;
            }

            TemplatesPathHintTextBlock.Text = $"مجلد القوالب النشط: {_wordTemplateService.GetTemplatesDirectory()} (يمكنك تعديل أي قالب أو إضافة قوالب .docx جديدة مباشرة عبر Word)";
            UpdateDefaultSubjectFromSelection();
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"تعذر قراءة مجلد القوالب: {ex.Message}";
        }
    }

    private async Task LoadActiveEmployeesAsync()
    {
        try
        {
            var employees = (await _employeeService.GetAllEmployeesAsync())
                .Where(emp => emp.IsActive)
                .OrderBy(emp => emp.Name, StringComparer.Ordinal)
                .ToList();

            AuthorComboBox.ItemsSource = employees;
            var currentId = _currentUserSession.CurrentUserId ?? App.CurrentUser?.Id;
            if (currentId.HasValue && employees.Any(emp => emp.Id == currentId.Value))
            {
                AuthorComboBox.SelectedValue = currentId.Value;
            }
            else if (employees.Count > 0)
            {
                AuthorComboBox.SelectedIndex = 0;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"GenerateWordLetterDialog.LoadActiveEmployeesAsync error: {ex.Message}");
            StatusTextBlock.Text = "تعذر تحميل قائمة الموظفين، يمكنك المتابعة دون تحديد كاتب";
        }
    }

    private void UpdateDefaultSubjectFromSelection()
    {
        if (TemplateComboBox.SelectedItem is not WordTemplateInfo selected)
        {
            return;
        }

        var caseNum = _complaint != null ? CaseNumberHelper.GetDisplayNumber(_complaint) : string.Empty;
        SubjectTextBox.Text = string.IsNullOrWhiteSpace(caseNum)
            ? selected.Name
            : $"{selected.Name} — شكوى {caseNum}";
    }

    private void UpdateCorrespondencePanelState()
    {
        bool logEnabled = LogCorrespondenceCheckBox.IsChecked == true;
        CorrespondenceFieldsPanel.IsEnabled = logEnabled;
        CorrespondenceFieldsPanel.Opacity = logEnabled ? 1.0 : 0.6;
        ExpectedReplyDatePicker.IsEnabled = logEnabled && RequiresReplyCheckBox.IsChecked == true;
    }

    private void TemplateComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateDefaultSubjectFromSelection();
    }

    private void RefreshTemplatesButton_Click(object sender, RoutedEventArgs e)
    {
        LoadTemplatesList();
        StatusTextBlock.Text = "تم تحديث قائمة القوالب";
    }

    private void OpenTemplatesFolderButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            _wordTemplateService.EnsureStarterTemplatesSeeded();
            var dir = _wordTemplateService.GetTemplatesDirectory();
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo(dir) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر فتح مجلد القوالب:\n{ex.Message}",
                "تعذر فتح المجلد",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private void LogCorrespondenceCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            UpdateCorrespondencePanelState();
        }
    }

    private void RequiresReplyCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            UpdateCorrespondencePanelState();
        }
    }

    private void PlaceholdersDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (WpfVisualTreeHelper.FindParent<System.Windows.Controls.DataGridRow>(e.OriginalSource as DependencyObject) == null)
        {
            return;
        }

        if (PlaceholdersDataGrid.SelectedItem is WordTemplatePlaceholderInfo info)
        {
            if (CustomerIssuesManager.Services.ClipboardHelper.TrySetText(info.Token, out _))
            {
                StatusTextBlock.Text = $"تم نسخ المتغير {info.Token} إلى الحافظة";
            }
        }
    }


    private async void GenerateButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isGenerating)
        {
            return;
        }

        if (_complaint == null)
        {
            WpfMessageBox.Show("لم يتم تحديد شكوى لإنشاء الخطاب لها.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (TemplateComboBox.SelectedItem is not WordTemplateInfo selectedTemplate)
        {
            WpfMessageBox.Show("يرجى اختيار قالب خطاب أولاً.", "تنبيه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var now = _timeProvider.GetLocalNow().DateTime;
        var safeCaseNum = CaseDossierExportService.SanitizeFileNameSegment(CaseNumberHelper.GetDisplayNumber(_complaint, _complaint.Id.ToString()));
        var safeTemplateName = CaseDossierExportService.SanitizeFileNameSegment(selectedTemplate.Name, "خطاب");

        var saveDialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "حفظ خطاب Word الناتج",
            Filter = "مستند Word (*.docx)|*.docx",
            DefaultExt = ".docx",
            AddExtension = true,
            FileName = $"{safeTemplateName}_{safeCaseNum}_{now:yyyyMMdd_HHmmss}.docx"
        };

        if (saveDialog.ShowDialog(this) != true)
        {
            return;
        }

        int? selectedAuthorId = AuthorComboBox.SelectedValue is int id ? id : null;
        var options = new WordLetterGenerationOptions
        {
            LogAsOutgoingCorrespondence = LogCorrespondenceCheckBox.IsChecked == true,
            AttachToComplaint = AttachToComplaintCheckBox.IsChecked == true,
            Sender = SenderTextBox.Text?.Trim(),
            Receiver = ReceiverTextBox.Text?.Trim(),
            CorrespondenceSubject = SubjectTextBox.Text?.Trim(),
            RequiresReply = RequiresReplyCheckBox.IsChecked == true,
            ExpectedReplyDate = RequiresReplyCheckBox.IsChecked == true ? ExpectedReplyDatePicker.SelectedDate : null,
            AuthorEmployeeId = selectedAuthorId,
            ActorEmployeeId = _currentUserSession.CurrentUserId ?? App.CurrentUser?.Id
        };

        _isGenerating = true;
        try
        {
            using (BusyScope.Enter(GenerateButton, CancelButton, TemplateComboBox, RefreshTemplatesButton, OpenTemplatesFolderButton))
            {
                StatusTextBlock.Text = "جاري توليد الخطاب وتعبئة بيانات الشكوى...";
                GenerationResult = await _wordTemplateService.GenerateLetterFromTemplateAsync(
                    selectedTemplate.FullPath,
                    _complaint,
                    saveDialog.FileName,
                    options);
            }

            DialogResult = true;
            Close();
        }
        catch (IOException ioEx)
        {
            var err = CustomerIssuesManager.Services.ExportIoErrorFormatter.Describe(ioEx, "ملف Word", "Microsoft Word");
            StatusTextBlock.Text = err.Title;
            WpfMessageBox.Show(err.Message, err.Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = "فشل توليد الخطاب";
            WpfMessageBox.Show(
                $"تعذر إنشاء الخطاب من القالب:\n{ex.Message}",
                "خطأ في توليد الخطاب",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
        finally
        {
            _isGenerating = false;
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
