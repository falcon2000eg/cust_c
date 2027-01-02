using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class AttachmentDetailsWindow : Window
{
    private readonly Attachment _attachment;
    private readonly IFileManagerService _fileManagerService;
    private readonly ICaseService? _caseService;
    private readonly string? _sourceCaseCustomerName;
    private readonly int? _actorId;
    private readonly bool _focusDescriptionOnOpen;

    private bool _isUiReady;
    private bool _isLoading;
    private bool _isSavingDescription;
    private bool _bypassCloseGuard;
    private string? _savedNormalizedDescription;

    public bool AttachmentMoved { get; private set; }
    public Case? MovedToCase { get; private set; }
    public bool HasChanges { get; private set; }
    public string? UpdatedDescription { get; private set; }

    private bool CanEditDescription => _caseService != null && _attachment.Id > 0;

    private bool HasUnsavedDescriptionChanges =>
        CanEditDescription &&
        !string.Equals(NormalizeDescription(DescriptionTextBox?.Text), _savedNormalizedDescription, StringComparison.Ordinal);

    public AttachmentDetailsWindow(
        Attachment attachment,
        IFileManagerService fileManagerService,
        ICaseService? caseService = null,
        string? sourceCaseCustomerName = null,
        int? actorId = null,
        bool focusDescriptionOnOpen = false)
        : this(
            attachment,
            fileManagerService,
            caseService,
            sourceCaseCustomerName,
            testResources: null,
            actorId: actorId,
            focusDescriptionOnOpen: focusDescriptionOnOpen)
    {
    }

    internal AttachmentDetailsWindow(
        Attachment attachment,
        IFileManagerService fileManagerService,
        ICaseService? caseService,
        string? sourceCaseCustomerName,
        ResourceDictionary? testResources,
        int? actorId = null,
        bool focusDescriptionOnOpen = false)
    {
        if (testResources != null)
        {
            Resources.MergedDictionaries.Add(testResources);
        }

        _isLoading = true;
        using (StaTestResourceContext.Push(testResources))
        {
            InitializeComponent();
        }

        _attachment = attachment ?? throw new ArgumentNullException(nameof(attachment));
        _fileManagerService = fileManagerService ?? throw new ArgumentNullException(nameof(fileManagerService));
        _caseService = caseService;
        _sourceCaseCustomerName = sourceCaseCustomerName;
        _actorId = actorId;
        _focusDescriptionOnOpen = focusDescriptionOnOpen;

        InitializeDescriptionEditor();
        _isLoading = false;
        _isUiReady = true;

        SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
        Loaded += AttachmentDetailsWindow_Loaded;
        PreviewKeyDown += AttachmentDetailsWindow_PreviewKeyDown;
    }

    private static string? NormalizeDescription(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void InitializeDescriptionEditor()
    {
        _savedNormalizedDescription = NormalizeDescription(_attachment.Description);
        UpdatedDescription = _savedNormalizedDescription;

        DescriptionTextBox.MaxLength = CaseService.MaxAttachmentDescriptionLength;
        DescriptionTextBox.Text = _savedNormalizedDescription ?? string.Empty;

        if (CanEditDescription)
        {
            DescriptionTextBox.IsReadOnly = false;
            SaveDescriptionButton.Visibility = Visibility.Visible;
            DescriptionStatusTextBlock.Text = string.Empty;
        }
        else
        {
            DescriptionTextBox.IsReadOnly = true;
            DescriptionTextBox.Background = TryFindResource("SurfaceMainBrush") as System.Windows.Media.Brush
                ?? DescriptionTextBox.Background;
            SaveDescriptionButton.Visibility = Visibility.Collapsed;
            DescriptionStatusTextBlock.Text = "وضع العرض فقط";
        }

        UpdateDescriptionUiState();
    }

    private void UpdateDescriptionUiState()
    {
        int currentLength = DescriptionTextBox.Text?.Length ?? 0;
        DescriptionLengthTextBlock.Text = $"{currentLength} / {CaseService.MaxAttachmentDescriptionLength}";

        bool isDirty = HasUnsavedDescriptionChanges;
        SaveDescriptionButton.IsEnabled = CanEditDescription && isDirty && !_isSavingDescription;
        SaveDescriptionButton.ToolTip = isDirty
            ? "حفظ التعديلات على وصف المرفق (Ctrl+S)"
            : "عدّل الوصف أولاً لتفعيل الحفظ (Ctrl+S)";
    }

    private void AttachmentDetailsWindow_Loaded(object sender, RoutedEventArgs e)
    {
        WindowBoundsHelper.ClampToWorkArea(this);
        MoveAttachmentButton.Visibility = _caseService != null && _attachment.Id > 0 && _attachment.CaseId > 0
            ? Visibility.Visible
            : Visibility.Collapsed;
        LoadAttachmentMetadata();

        if (_focusDescriptionOnOpen && CanEditDescription)
        {
            DescriptionTextBox.Focus();
            DescriptionTextBox.CaretIndex = DescriptionTextBox.Text?.Length ?? 0;
        }
    }

    private void AttachmentDetailsWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
    {
        if (e.Key == Key.S && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            if (CanEditDescription && HasUnsavedDescriptionChanges && !_isSavingDescription)
            {
                e.Handled = true;
                _ = SaveDescriptionAsync();
            }
            return;
        }

        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isSavingDescription)
        {
            e.Cancel = true;
            base.OnClosing(e);
            return;
        }

        if (!_bypassCloseGuard && HasUnsavedDescriptionChanges)
        {
            bool discardAndClose = ArabicConfirmDialog.Confirm(
                this,
                "تعديلات غير محفوظة",
                "لديك تعديلات غير محفوظة على وصف المرفق. هل تريد إغلاق النافذة وتجاهل هذه التعديلات؟",
                confirmButtonText: "تجاهل والإغلاق",
                cancelButtonText: "البقاء للتعديل",
                tone: ArabicConfirmTone.Warning,
                isDestructive: false);

            if (!discardAndClose)
            {
                e.Cancel = true;
                base.OnClosing(e);
                return;
            }
        }

        base.OnClosing(e);
    }

    private void DescriptionTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_isUiReady || _isLoading)
        {
            return;
        }

        if (CanEditDescription && HasUnsavedDescriptionChanges)
        {
            DescriptionStatusTextBlock.Text = "توجد تعديلات غير محفوظة";
            DescriptionStatusTextBlock.Foreground = TryFindResource("WarningBannerTextBrush") as System.Windows.Media.Brush
                ?? DescriptionStatusTextBlock.Foreground;
        }
        else if (CanEditDescription)
        {
            DescriptionStatusTextBlock.Text = string.Empty;
            DescriptionStatusTextBlock.Foreground = TryFindResource("TextMutedBrush") as System.Windows.Media.Brush
                ?? DescriptionStatusTextBlock.Foreground;
        }

        UpdateDescriptionUiState();
    }

    private async void SaveDescriptionButton_Click(object sender, RoutedEventArgs e)
    {
        await SaveDescriptionAsync();
    }

    internal async Task<bool> SaveDescriptionAsync()
    {
        if (!CanEditDescription || _caseService == null || _isSavingDescription || !HasUnsavedDescriptionChanges)
        {
            return false;
        }

        _isSavingDescription = true;
        UpdateDescriptionUiState();
        DescriptionTextBox.IsReadOnly = true;

        try
        {
            int? resolvedActorId = _actorId ?? App.CurrentUser?.Id;
            var updated = await _caseService.UpdateAttachmentDescriptionAsync(
                _attachment.Id,
                DescriptionTextBox.Text,
                resolvedActorId);

            _attachment.Description = updated.Description;
            _savedNormalizedDescription = NormalizeDescription(updated.Description);
            UpdatedDescription = updated.Description;
            HasChanges = true;

            _isLoading = true;
            try
            {
                DescriptionTextBox.Text = updated.Description ?? string.Empty;
            }
            finally
            {
                _isLoading = false;
            }

            DescriptionStatusTextBlock.Text = "تم حفظ وصف المرفق بنجاح";
            DescriptionStatusTextBlock.Foreground = TryFindResource("SuccessBrush") as System.Windows.Media.Brush
                ?? DescriptionStatusTextBlock.Foreground;
            return true;
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر حفظ وصف المرفق:\n{ex.Message}",
                "خطأ في حفظ الوصف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return false;
        }
        finally
        {
            _isSavingDescription = false;
            DescriptionTextBox.IsReadOnly = !CanEditDescription;
            UpdateDescriptionUiState();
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

        string displayUploadDate = DateDisplayFormatter.FormatDateTime(_attachment.UploadDate, "غير محدد");

        string displayUploader = !string.IsNullOrWhiteSpace(_attachment.UploadedBy?.Name)
            ? _attachment.UploadedBy.Name.Trim()
            : (!string.IsNullOrWhiteSpace(_attachment.UploadedByName) ? _attachment.UploadedByName.Trim() : "غير محدد");

        string displayPath = !string.IsNullOrWhiteSpace(liveInfo?.FilePath)
            ? liveInfo.FilePath
            : (string.IsNullOrWhiteSpace(savedPath) ? "لا يوجد مسار محفوظ" : savedPath);

        HeaderSubtitleTextBlock.Text = displayFileName;
        FileNameTextBlock.Text = displayFileName;
        FileTypeTextBlock.Text = displayType;
        FileSizeTextBlock.Text = displaySize;
        UploadDateTextBlock.Text = displayUploadDate;
        UploadedByTextBlock.Text = displayUploader;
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
        var savedPath = _attachment.FilePath?.Trim() ?? string.Empty;
        var resolvedPath = _fileManagerService.ResolveAttachmentPath(savedPath);
        if (string.IsNullOrWhiteSpace(resolvedPath))
        {
            UpdateFilePresenceState(false);
            WpfMessageBox.Show(
                "لا يوجد مسار ملف محفوظ لهذا المرفق.",
                "تعذر فتح الملف",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        bool fileExists;
        try
        {
            fileExists = File.Exists(resolvedPath);
        }
        catch
        {
            fileExists = false;
        }

        UpdateFilePresenceState(fileExists);

        if (!fileExists)
        {
            WpfMessageBox.Show(
                $"تعذر العثور على الملف '{_attachment.FileName}'.\n\n" +
                "قد يكون الملف قد حُذف أو نُقل من مكانه، أو كان محفوظاً على وسيط تخزين خارجي غير متصل حالياً.\n\n" +
                $"المسار المحفوظ:\n{resolvedPath}",
                "الملف غير موجود",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = resolvedPath,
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
        var savedPath = _attachment.FilePath?.Trim() ?? string.Empty;
        var resolvedPath = _fileManagerService.ResolveAttachmentPath(savedPath);
        if (string.IsNullOrWhiteSpace(resolvedPath))
        {
            UpdateFilePresenceState(false);
            WpfMessageBox.Show(
                "لا يوجد مسار محفوظ لهذا المرفق لفتح مجلده.",
                "تعذر فتح المجلد",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(resolvedPath);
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
                $"تعذر فتح المجلد لأن الملف ومجلده غير موجودين حالياً على الجهاز.\n\nالمسار المحفوظ:\n{resolvedPath}",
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

    private void MoveAttachmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_caseService == null || _attachment.Id <= 0 || _attachment.CaseId <= 0)
        {
            return;
        }

        if (App.CurrentUser?.Id == null)
        {
            WpfMessageBox.Show(
                "تعذر تحديد المستخدم الحالي. يرجى إعادة تسجيل الدخول والمحاولة مرة أخرى.",
                "خطأ في المستخدم",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            return;
        }

        try
        {
            var moveDialog = new MoveAttachmentDialog(
                _attachment,
                _attachment.CaseId,
                _sourceCaseCustomerName,
                _caseService,
                _fileManagerService,
                App.CurrentUser.Id)
            {
                Owner = this
            };

            if (moveDialog.ShowDialog() == true && moveDialog.SelectedTargetCase != null)
            {
                AttachmentMoved = true;
                MovedToCase = moveDialog.SelectedTargetCase;
                HasChanges = true;
                _bypassCloseGuard = true;
                Close();
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show(
                $"تعذر نقل المرفق:\n{ex.Message}",
                "خطأ في نقل المرفق",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
