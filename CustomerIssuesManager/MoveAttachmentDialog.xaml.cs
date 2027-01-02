using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class MoveAttachmentDialog : Window
{
    private readonly Attachment _attachment;
    private readonly int _sourceCaseId;
    private readonly string _sourceCaseCustomerName;
    private readonly ICaseService _caseService;
    private readonly IFileManagerService _fileManagerService;
    private readonly int _modifierId;
    private readonly bool _isManagedFile;

    private List<Case> _candidateCases = new();
    private bool _isMoving;

    public Case? SelectedTargetCase { get; private set; }
    public Attachment? MovedAttachment { get; private set; }

    public MoveAttachmentDialog(
        Attachment attachment,
        int sourceCaseId,
        string? sourceCaseCustomerName,
        ICaseService caseService,
        IFileManagerService fileManagerService,
        int modifierId)
        : this(attachment, sourceCaseId, sourceCaseCustomerName, caseService, fileManagerService, modifierId, testResources: null)
    {
    }

    internal MoveAttachmentDialog(
        Attachment attachment,
        int sourceCaseId,
        string? sourceCaseCustomerName,
        ICaseService caseService,
        IFileManagerService fileManagerService,
        int modifierId,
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

        _attachment = attachment ?? throw new ArgumentNullException(nameof(attachment));
        _sourceCaseId = sourceCaseId;
        _sourceCaseCustomerName = string.IsNullOrWhiteSpace(sourceCaseCustomerName)
            ? $"شكوى #{sourceCaseId}"
            : sourceCaseCustomerName.Trim();
        _caseService = caseService ?? throw new ArgumentNullException(nameof(caseService));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        _modifierId = modifierId;
        _isManagedFile = _fileManagerService.IsManagedAttachmentPath(_attachment.FilePath);

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += MoveAttachmentDialog_Loaded;
        Closing += MoveAttachmentDialog_Closing;
    }

    private void MoveAttachmentDialog_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_isMoving)
        {
            e.Cancel = true;
        }
    }

    private async void MoveAttachmentDialog_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);

        AttachmentNameTextBlock.Text = !string.IsNullOrWhiteSpace(_attachment.FileName)
            ? _attachment.FileName.Trim()
            : Path.GetFileName(_attachment.FilePath ?? string.Empty);

        SourceCaseTextBlock.Text = $"شكوى رقم {_sourceCaseId} — {_sourceCaseCustomerName}";
        MoveModeHintTextBlock.Text = _isManagedFile
            ? "ملف محفوظ داخل مجلد البرنامج — سيتم نقله فعلياً إلى مجلد الشكوى المستهدفة وتحديث سجله."
            : "رابط لملف خارجي — سيتم نقل الربط في قاعدة البيانات فقط دون نقل أو تعديل الملف الأصلي على الجهاز.";

        await LoadCandidateCasesAsync();
        SearchTextBox.Focus();
    }

    private async Task LoadCandidateCasesAsync()
    {
        try
        {
            IEnumerable<Case> allCases;
            using (BusyScope.Enter(SearchTextBox, ClearSearchButton, MoveButton))
            {
                allCases = await _caseService.GetAllCasesAsync();
            }

            _candidateCases = allCases
                .Where(c => c.Id != _sourceCaseId)
                .OrderByDescending(c => c.Id)
                .ToList();

            ApplyFilter();
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر تحميل قائمة الشكاوى المتاحة للنقل:\n{ex.Message}",
                "خطأ في التحميل",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            _candidateCases = new List<Case>();
            ApplyFilter();
        }
    }

    private void ApplyFilter()
    {
        string rawQuery = SearchTextBox.Text?.Trim() ?? string.Empty;
        string normalizedQuery = ArabicTextNormalizer.Normalize(rawQuery);

        List<Case> filtered;
        if (string.IsNullOrEmpty(normalizedQuery))
        {
            filtered = _candidateCases.ToList();
        }
        else
        {
            filtered = _candidateCases.Where(c =>
                CaseNumberHelper.MatchesSearch(c.CaseNumber, rawQuery) ||
                c.Id.ToString().Contains(normalizedQuery, StringComparison.OrdinalIgnoreCase) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normalizedQuery) ||
                ArabicTextNormalizer.ContainsPreNormalized(c.Title, normalizedQuery) ||
                SubscriberNumberFormatter.MatchesSearch(c.SubscriberNumber, rawQuery))
                .ToList();
        }

        TargetCasesDataGrid.ItemsSource = filtered;
        UpdateEmptyStateAndCount(filtered.Count, rawQuery);
        UpdateMoveButtonState();
    }

    private void UpdateEmptyStateAndCount(int displayedCount, string rawQuery)
    {
        CountTextBlock.Text = $"عرض {displayedCount} من إجمالي {_candidateCases.Count} شكوى متاحة";

        if (displayedCount > 0)
        {
            EmptyStatePanel.Visibility = Visibility.Collapsed;
            return;
        }

        if (_candidateCases.Count == 0)
        {
            EmptyStateTitleTextBlock.Text = "لا توجد شكاوى أخرى لنقل المرفق إليها";
            EmptyStateHintTextBlock.Text = "أضف شكوى أخرى أولاً ثم أعد المحاولة.";
        }
        else if (!string.IsNullOrWhiteSpace(rawQuery))
        {
            EmptyStateTitleTextBlock.Text = "لا توجد شكاوى مطابقة لنتيجة البحث";
            EmptyStateHintTextBlock.Text = "جرّب البحث برقم الشكوى أو اسم العميل أو رقم المشترك، أو اضغط «مسح البحث».";
        }

        EmptyStatePanel.Visibility = Visibility.Visible;
    }

    private void UpdateMoveButtonState()
    {
        MoveButton.IsEnabled = !_isMoving && TargetCasesDataGrid.SelectedItem is Case;
    }

    private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        ApplyFilter();
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchTextBox.Text = string.Empty;
        SearchTextBox.Focus();
    }

    private void TargetCasesDataGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateMoveButtonState();
    }

    private async void TargetCasesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        try
        {
            if (FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
            {
                return;
            }

            if (TargetCasesDataGrid.SelectedItem is Case)
            {
                await ExecuteMoveAsync();
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء تنفيذ نقل المرفق:\n{ex.Message}",
                "خطأ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void MoveButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await ExecuteMoveAsync();
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"حدث خطأ أثناء تنفيذ نقل المرفق:\n{ex.Message}",
                "خطأ",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async Task ExecuteMoveAsync()
    {
        if (_isMoving)
        {
            return;
        }

        if (TargetCasesDataGrid.SelectedItem is not Case targetCase)
        {
            WpfMessageBox.Show(
                "يرجى اختيار الشكوى المستهدفة من القائمة أولاً.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        string fileName = !string.IsNullOrWhiteSpace(_attachment.FileName)
            ? _attachment.FileName.Trim()
            : Path.GetFileName(_attachment.FilePath ?? string.Empty);

        string modeNote = _isManagedFile
            ? "سيتم نقل الملف فعلياً إلى مجلد الشكوى المستهدفة وتحديث سجل التدقيق للشكويين."
            : "هذا المرفق مرتبط بملف خارجي؛ سيتم نقل الربط فقط دون نقل أو تعديل الملف الأصلي على الجهاز.";

        var targetCaseDisplay = CaseNumberHelper.GetDisplayNumber(targetCase);
        _isMoving = true;
        UpdateMoveButtonState();
        bool confirmed;
        try
        {
            confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تأكيد نقل المرفق",
                $"هل أنت متأكد من نقل المرفق '{fileName}'؟\n\n" +
                $"من الشكوى رقم: {_sourceCaseId} ({_sourceCaseCustomerName})\n" +
                $"إلى الشكوى رقم: {targetCaseDisplay} ({targetCase.CustomerName})\n\n" +
                modeNote,
                confirmButtonText: "نعم، نقل المرفق",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Question,
                isDestructive: false);
        }
        catch
        {
            _isMoving = false;
            UpdateMoveButtonState();
            throw;
        }

        if (!confirmed)
        {
            _isMoving = false;
            UpdateMoveButtonState();
            return;
        }

        string? errorTitle = null;
        string? errorMessage = null;
        MessageBoxImage errorIcon = MessageBoxImage.Error;
        Attachment? movedAttachment = null;

        try
        {
            using (BusyScope.Enter(MoveButton, CancelButton, SearchTextBox, ClearSearchButton, TargetCasesDataGrid))
            {
                movedAttachment = await _caseService.MoveAttachmentToCaseAsync(
                    _attachment.Id,
                    targetCase.Id,
                    _modifierId);
            }
        }
        catch (FileNotFoundException fnfEx)
        {
            errorTitle = "الملف غير موجود";
            errorMessage = fnfEx.Message;
            errorIcon = MessageBoxImage.Warning;
        }
        catch (IOException ioEx)
        {
            errorTitle = "الملف قيد الاستخدام";
            errorMessage = ioEx.Message;
            errorIcon = MessageBoxImage.Warning;
        }
        catch (Exception ex)
        {
            errorTitle = "تعذر نقل المرفق";
            errorMessage = $"حدث خطأ أثناء نقل المرفق:\n{ex.Message}";
            errorIcon = MessageBoxImage.Error;
        }
        finally
        {
            _isMoving = false;
            UpdateMoveButtonState();
        }

        if (!string.IsNullOrEmpty(errorMessage))
        {
            WpfMessageBox.Show(errorMessage, errorTitle ?? "خطأ", MessageBoxButton.OK, errorIcon);
            return;
        }

        SelectedTargetCase = targetCase;
        MovedAttachment = movedAttachment;
        if (IsLoaded)
        {
            try
            {
                DialogResult = true;
            }
            catch (InvalidOperationException)
            {
                // Window is not open modally or already closing
            }

            Close();
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isMoving)
        {
            return;
        }

        if (IsLoaded)
        {
            try
            {
                DialogResult = false;
            }
            catch (InvalidOperationException)
            {
                // Ignore if already closing
            }

            Close();
        }
    }

    private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
    {
        var current = child;
        while (current != null)
        {
            if (current is T parent)
            {
                return parent;
            }

            current = current is Visual || current is System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }
}
