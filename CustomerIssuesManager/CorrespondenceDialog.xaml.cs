using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class CorrespondenceDialog : Window
    {
        private const int MinAllowedSentYear = 1990;

        private sealed class PaperOriginalEntry
        {
            public required string FileName { get; init; }
            public required string StatusLabel { get; init; }
            public required string SizeLabel { get; init; }
            public required string RemoveButtonLabel { get; init; }
            public Attachment? ExistingAttachment { get; init; }
            public PendingCorrespondenceAttachmentDraft? PendingNewDraft { get; init; }
            public bool IsPendingLinkExisting { get; init; }
        }

        public string? ManualReferenceNumber { get; private set; }
        public int SelectedAuthorEmployeeId { get; private set; }
        public string Sender { get; private set; } = string.Empty;
        public string? Receiver { get; private set; }
        public string? Subject { get; private set; }
        public string MessageContent { get; private set; } = string.Empty;
        public DateTime SentDate { get; private set; } = DateTime.Today;
        public DateTime? DateReceived { get; private set; }
        public string? ResponseContent { get; private set; }
        public DateTime? ResponseDate { get; private set; }
        public bool RequiresReply { get; private set; } = true;
        public DateTime? ExpectedReplyDate { get; private set; }

        public IReadOnlyList<PendingCorrespondenceAttachmentDraft> PendingNewAttachments => _pendingNewAttachments.ToList();
        public IReadOnlyCollection<int> PendingLinkAttachmentIds => _pendingLinkAttachmentIds.ToList();
        public IReadOnlyCollection<int> PendingUnlinkAttachmentIds => _pendingUnlinkAttachmentIds.ToList();
        public bool HasPendingAttachmentChanges =>
            _pendingNewAttachments.Count > 0 ||
            _pendingLinkAttachmentIds.Count > 0 ||
            _pendingUnlinkAttachmentIds.Count > 0;

        private readonly Func<int, Task<string>> _previewNextYearlyNumberAsync;
        private readonly IEmployeeService _employeeService;
        private ICaseService? _caseService;
        private IFileManagerService? _fileManagerService;
        private int? _caseId;
        private int? _currentUserId;
        private List<Attachment>? _availableCaseAttachments;
        private readonly List<Attachment> _originallyLinkedAttachments = new();
        private readonly List<PendingCorrespondenceAttachmentDraft> _pendingNewAttachments = new();
        private readonly HashSet<int> _pendingLinkAttachmentIds = new();
        private readonly HashSet<int> _pendingUnlinkAttachmentIds = new();
        private readonly ObservableCollection<PaperOriginalEntry> _displayedPaperItems = new();
        private readonly List<string> _tempPreviewFiles = new();

        private bool _isEditMode;
        private bool _isInitializing;
        private bool _allowDiscardClose;
        private int? _existingCorrespondenceId;
        private string _existingYearlyNumber = string.Empty;
        private DateTime _existingSentDate = DateTime.Today;
        private DateTime? _existingDateReceived;
        private DateTime? _existingResponseDate;
        private DateTime? _existingExpectedReplyDate;
        private int? _existingAuthorId;
        private Employee? _existingAuthor;
        private int _yearlyNumberRequestVersion;
        private int? _lastPreviewYear;

        public CorrespondenceDialog(ICorrespondenceService correspondenceService, IEmployeeService employeeService)
            : this(
                correspondenceService != null
                    ? correspondenceService.GetNextYearlySequenceNumberAsync
                    : throw new ArgumentNullException(nameof(correspondenceService)),
                employeeService,
                testResources: null)
        {
        }

        internal CorrespondenceDialog(ICaseService caseService, IEmployeeService employeeService)
            : this(
                caseService != null
                    ? caseService.GetNextYearlySequenceNumberAsync
                    : throw new ArgumentNullException(nameof(caseService)),
                employeeService,
                testResources: null)
        {
            _caseService = caseService;
        }

        internal CorrespondenceDialog(
            ICorrespondenceService correspondenceService,
            IEmployeeService employeeService,
            ResourceDictionary? testResources)
            : this(
                correspondenceService != null
                    ? correspondenceService.GetNextYearlySequenceNumberAsync
                    : throw new ArgumentNullException(nameof(correspondenceService)),
                employeeService,
                testResources)
        {
        }

        private CorrespondenceDialog(
            Func<int, Task<string>> previewNextYearlyNumberAsync,
            IEmployeeService employeeService,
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

            _previewNextYearlyNumberAsync = previewNextYearlyNumberAsync ?? throw new ArgumentNullException(nameof(previewNextYearlyNumberAsync));
            _employeeService = employeeService ?? throw new ArgumentNullException(nameof(employeeService));

            PaperOriginalItemsControl.ItemsSource = _displayedPaperItems;

            _isInitializing = true;
            try
            {
                SentDatePicker.SelectedDate = DateTime.Today;
            }
            finally
            {
                _isInitializing = false;
            }

            UpdatePaperOriginalSupportState();
            RefreshPaperOriginalDisplay();

            SourceInitialized += CorrespondenceDialog_SourceInitialized;
            Loaded += CorrespondenceDialog_Loaded;
            PreviewKeyDown += CorrespondenceDialog_PreviewKeyDown;
            Closing += CorrespondenceDialog_Closing;
        }

        /// <summary>
        /// تهيئة دعم «الأصل الورقي للمراسلة» (إرفاق ملفات، لصق صور من الحافظة، ربط/فك ربط مرفقات قائمة)
        /// دون تغيير توقيع الكونستركتور العام المسجل في DI.
        /// </summary>
        public void ConfigureAttachmentSupport(
            int? caseId,
            ICaseService? caseService,
            IFileManagerService? fileManagerService,
            int? currentUserId,
            IReadOnlyList<Attachment>? availableCaseAttachments = null)
        {
            _caseId = caseId.HasValue && caseId.Value > 0 ? caseId.Value : null;
            _caseService = caseService ?? _caseService;
            _fileManagerService = fileManagerService;
            _currentUserId = currentUserId;
            _availableCaseAttachments = availableCaseAttachments?.ToList();

            if (_isEditMode && _existingCorrespondenceId.HasValue && _availableCaseAttachments != null && _originallyLinkedAttachments.Count == 0)
            {
                foreach (var att in _availableCaseAttachments.Where(a => a.CorrespondenceId == _existingCorrespondenceId.Value))
                {
                    if (_originallyLinkedAttachments.All(x => x.Id != att.Id))
                    {
                        _originallyLinkedAttachments.Add(att);
                    }
                }
            }

            UpdatePaperOriginalSupportState();
            RefreshPaperOriginalDisplay();
        }

        private bool IsAttachmentSupportEnabled =>
            _caseId.HasValue && _caseId.Value > 0 && _caseService != null && _fileManagerService != null;

        private void UpdatePaperOriginalSupportState()
        {
            bool enabled = IsAttachmentSupportEnabled;
            string disabledTip = "يتطلب دعم الأصل الورقي ارتباط المراسلة بشكوى محفوظة وتوفر خدمات المرفقات.";

            if (AttachPaperFileButton != null)
            {
                AttachPaperFileButton.IsEnabled = enabled;
                AttachPaperFileButton.ToolTip = enabled
                    ? "إرفاق صورة أو ملف PDF كأصل ورقي للمراسلة (JPG, PNG, BMP, TIF, TIFF, PDF)"
                    : disabledTip;
            }

            if (PastePaperImageButton != null)
            {
                PastePaperImageButton.IsEnabled = enabled;
                PastePaperImageButton.ToolTip = enabled
                    ? "لصق صورة ممسوحة من الحافظة (Ctrl+V)"
                    : disabledTip;
            }

            if (LinkExistingAttachmentButton != null)
            {
                LinkExistingAttachmentButton.IsEnabled = enabled;
                LinkExistingAttachmentButton.ToolTip = enabled
                    ? "ربط مرفق موجود بالفعل في نفس الشكوى بهذه المراسلة"
                    : disabledTip;
            }

            if (PaperOriginalHintTextBlock != null)
            {
                PaperOriginalHintTextBlock.Text = enabled
                    ? "تُحفظ الإضافات والروابط الجديدة فقط عند الضغط على «حفظ»؛ الإلغاء لا يترك أي ملفات يتيمة."
                    : disabledTip;
            }
        }

        private void CorrespondenceDialog_SourceInitialized(object? sender, EventArgs e)
        {
            WindowBoundsHelper.ClampToWorkArea(this);
        }

        public void LoadForEdit(Correspondence correspondence)
        {
            if (correspondence == null)
                throw new ArgumentNullException(nameof(correspondence));

            _isEditMode = true;
            _existingCorrespondenceId = correspondence.Id > 0 ? correspondence.Id : null;
            if (!_caseId.HasValue && correspondence.CaseId > 0)
            {
                _caseId = correspondence.CaseId;
            }

            _existingYearlyNumber = correspondence.YearlySequenceNumber ?? string.Empty;
            _existingSentDate = correspondence.SentDate != default && correspondence.SentDate.Year > 1
                ? correspondence.SentDate
                : DateTime.Today;
            _existingAuthorId = correspondence.CreatedById;
            _existingAuthor = correspondence.CreatedBy;

            Title = "تعديل مراسلة";
            HeaderTextBlock.Text = "تعديل مراسلة";
            YearlyNumberLabel.Content = "الرقم السنوي (ثابت لا يتغير):";
            NextYearlyNumberTextBlock.Text = string.IsNullOrWhiteSpace(_existingYearlyNumber)
                ? "غير محدد"
                : _existingYearlyNumber;

            _isInitializing = true;
            try
            {
                SentDatePicker.SelectedDate = _existingSentDate.Date;
                SentDatePicker.IsEnabled = false;
                SentDatePicker.ToolTip = "تاريخ الإرسال مقفول في وضع التعديل للحفاظ على سلامة الترقيم السنوي للمراسلة.";
            }
            finally
            {
                _isInitializing = false;
            }

            ManualReferenceNumberTextBox.Text = correspondence.ManualReferenceNumber ?? string.Empty;
            SenderTextBox.Text = correspondence.Sender ?? string.Empty;
            ReceiverTextBox.Text = correspondence.Receiver ?? string.Empty;
            SubjectTextBox.Text = correspondence.Subject ?? string.Empty;
            MessageContentTextBox.Text = correspondence.MessageContent ?? string.Empty;
            _existingDateReceived = NormalizeOptionalDate(correspondence.DateReceived);
            _existingResponseDate = NormalizeOptionalDate(correspondence.ResponseDate);
            _existingExpectedReplyDate = NormalizeOptionalDate(correspondence.ExpectedReplyDate);
            DateReceivedPicker.SelectedDate = _existingDateReceived;
            ResponseContentTextBox.Text = correspondence.ResponseContent ?? string.Empty;
            ResponseDatePicker.SelectedDate = _existingResponseDate;
            RequiresReplyCheckBox.IsChecked = correspondence.RequiresReply;
            ExpectedReplyDatePicker.SelectedDate = correspondence.RequiresReply ? _existingExpectedReplyDate : null;
            UpdateExpectedReplyControlsState();

            _originallyLinkedAttachments.Clear();
            if (correspondence.Attachments != null && correspondence.Attachments.Count > 0)
            {
                _originallyLinkedAttachments.AddRange(correspondence.Attachments);
            }
            else if (_existingCorrespondenceId.HasValue && _availableCaseAttachments != null)
            {
                _originallyLinkedAttachments.AddRange(
                    _availableCaseAttachments.Where(a => a.CorrespondenceId == _existingCorrespondenceId.Value));
            }

            UpdatePaperOriginalSupportState();
            RefreshPaperOriginalDisplay();

            if (SaveButtonTextBlock != null)
            {
                SaveButtonTextBlock.Text = "حفظ التعديلات";
            }
            else
            {
                SaveButton.Content = "حفظ التعديلات";
            }
        }

        private async void CorrespondenceDialog_Loaded(object sender, RoutedEventArgs e)
        {
            WindowBoundsHelper.ClampToWorkArea(this);

            SaveButton.IsEnabled = false;
            try
            {
                await LoadAuthorEmployeesAsync();

                if (!_isEditMode)
                {
                    int targetYear = GetSelectedSentYearOrCurrent();
                    int requestVersion = Interlocked.Increment(ref _yearlyNumberRequestVersion);
                    _lastPreviewYear = targetYear;
                    await LoadNextYearlyNumberAsync(targetYear, requestVersion);
                }
                else if (_existingCorrespondenceId.HasValue && _caseService != null)
                {
                    await RefreshExistingCorrespondenceAttachmentsAsync(_existingCorrespondenceId.Value);
                }
            }
            finally
            {
                SaveButton.IsEnabled = true;
            }

            if (_isEditMode)
            {
                MessageContentTextBox.Focus();
                MessageContentTextBox.CaretIndex = MessageContentTextBox.Text.Length;
            }
            else
            {
                SenderTextBox.Focus();
            }
        }

        private async Task RefreshExistingCorrespondenceAttachmentsAsync(int correspondenceId)
        {
            if (_caseService == null)
            {
                return;
            }

            try
            {
                var fresh = await _caseService.GetCorrespondenceAttachmentsAsync(correspondenceId);
                if (fresh != null)
                {
                    _originallyLinkedAttachments.Clear();
                    _originallyLinkedAttachments.AddRange(fresh);
                    RefreshPaperOriginalDisplay();
                }
            }
            catch
            {
                // Keep whatever was passed in LoadForEdit without blocking the dialog
            }
        }

        private void CorrespondenceDialog_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (!IsAttachmentSupportEnabled)
            {
                return;
            }

            if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
            {
                // Allow normal text pasting inside text fields unless the clipboard actually holds an image
                bool clipboardHasImage = false;
                try
                {
                    clipboardHasImage = System.Windows.Clipboard.ContainsImage();
                }
                catch
                {
                    clipboardHasImage = false;
                }

                if (clipboardHasImage)
                {
                    e.Handled = true;
                    PasteImageFromClipboard(showEmptyWarning: false);
                }
                else if (Keyboard.FocusedElement is not TextBoxBase)
                {
                    e.Handled = true;
                    PasteImageFromClipboard(showEmptyWarning: true);
                }
            }
        }

        private void AttachPaperFileButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsAttachmentSupportEnabled)
            {
                return;
            }

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "اختيار صور أو ملفات PDF للأصل الورقي للمراسلة",
                Filter = CorrespondenceAttachmentSyncHelper.ScanFileDialogFilter,
                Multiselect = true
            };

            if (dialog.ShowDialog(this) != true)
            {
                return;
            }

            int added = 0;
            var rejected = new List<string>();
            foreach (var rawPath in dialog.FileNames.Where(p => !string.IsNullOrWhiteSpace(p)))
            {
                var fullPath = Path.GetFullPath(rawPath);
                if (!File.Exists(fullPath))
                {
                    rejected.Add($"{Path.GetFileName(fullPath)} (غير موجود)");
                    continue;
                }

                if (!FileManagerService.IsSupportedCorrespondenceScanExtension(fullPath))
                {
                    rejected.Add($"{Path.GetFileName(fullPath)} (صيغة غير مدعومة)");
                    continue;
                }

                if (_pendingNewAttachments.Any(d =>
                        !d.IsPastedImage &&
                        !string.IsNullOrWhiteSpace(d.SourceFilePath) &&
                        string.Equals(d.SourceFilePath, fullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var info = _fileManagerService?.GetFileInfo(fullPath);
                _pendingNewAttachments.Add(new PendingCorrespondenceAttachmentDraft
                {
                    SourceFilePath = fullPath,
                    FileName = Path.GetFileName(fullPath),
                    FileSize = info?.Length
                });
                added++;
            }

            if (added > 0)
            {
                RefreshPaperOriginalDisplay();
            }

            if (rejected.Count > 0)
            {
                WpfMessageBox.Show(
                    "تعذر إضافة بعض الملفات غير المدعومة:\n" + string.Join("\n", rejected.Select(r => $"• {r}")),
                    "تنبيه بخصوص صيغ الملفات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void PastePaperImageButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsAttachmentSupportEnabled)
            {
                return;
            }

            PasteImageFromClipboard(showEmptyWarning: true);
        }

        internal bool AddPendingPastedPngBytesForTest(byte[] pngBytes, string? suggestedFileName = null)
        {
            if (pngBytes == null || pngBytes.Length == 0)
            {
                return false;
            }

            int pageNumber = _pendingNewAttachments.Count(x => x.IsPastedImage) + 1;
            var fileName = string.IsNullOrWhiteSpace(suggestedFileName)
                ? $"paper_scan_{DateTime.Now:yyyyMMdd_HHmmss}_p{pageNumber}.png"
                : suggestedFileName;

            _pendingNewAttachments.Add(new PendingCorrespondenceAttachmentDraft
            {
                PastedPngBytes = pngBytes,
                FileName = fileName,
                FileSize = pngBytes.Length
            });
            RefreshPaperOriginalDisplay();
            return true;
        }

        internal bool AddPendingDiskFileForTest(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) ||
                !File.Exists(filePath) ||
                !FileManagerService.IsSupportedCorrespondenceScanExtension(filePath))
            {
                return false;
            }

            var fullPath = Path.GetFullPath(filePath);
            var info = new FileInfo(fullPath);
            _pendingNewAttachments.Add(new PendingCorrespondenceAttachmentDraft
            {
                SourceFilePath = fullPath,
                FileName = info.Name,
                FileSize = info.Length
            });
            RefreshPaperOriginalDisplay();
            return true;
        }

        private void PasteImageFromClipboard(bool showEmptyWarning)
        {
            if (!AttachmentImageHelper.TryGetClipboardImage(out var image, out var errorMessage) || image == null)
            {
                if (!string.IsNullOrWhiteSpace(errorMessage))
                {
                    WpfMessageBox.Show(errorMessage, "تعذر قراءة الحافظة", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
                else if (showEmptyWarning)
                {
                    WpfMessageBox.Show(
                        "لا توجد صورة محفوظة في الحافظة حالياً.\nالتقط لقطة شاشة أو انسخ صورة ثم اضغط «لصق صورة» أو Ctrl+V.",
                        "الحافظة لا تحتوي على صورة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                return;
            }

            try
            {
                var pngBytes = AttachmentImageHelper.EncodeBitmapSourceToPngBytes(image);
                AddPendingPastedPngBytesForTest(pngBytes);
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر تحويل صورة الحافظة إلى PNG:\n{ex.Message}",
                    "خطأ في لصق الصورة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void LinkExistingAttachmentButton_Click(object sender, RoutedEventArgs e)
        {
            if (!IsAttachmentSupportEnabled || _caseService == null || !_caseId.HasValue)
            {
                return;
            }

            if (_availableCaseAttachments == null)
            {
                try
                {
                    var fullCase = await _caseService.GetCaseByIdAsync(_caseId.Value);
                    _availableCaseAttachments = fullCase?.Attachments?.ToList() ?? new List<Attachment>();
                }
                catch (Exception ex)
                {
                    WpfMessageBox.Show(
                        $"تعذر تحميل مرفقات الشكوى الحالية:\n{ex.Message}",
                        "خطأ في التحميل",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    return;
                }
            }

            var currentlyShownExistingIds = _originallyLinkedAttachments
                .Where(a => !_pendingUnlinkAttachmentIds.Contains(a.Id))
                .Select(a => a.Id)
                .Concat(_pendingLinkAttachmentIds)
                .ToHashSet();

            var candidates = _availableCaseAttachments
                .Where(a => !currentlyShownExistingIds.Contains(a.Id))
                .OrderByDescending(a => a.UploadDate)
                .ToList();

            if (candidates.Count == 0)
            {
                WpfMessageBox.Show(
                    "لا توجد مرفقات أخرى متاحة للربط داخل هذه الشكوى.\nيمكنك إرفاق ملف جديد أو لصق صورة من الحافظة مباشرة.",
                    "لا توجد مرفقات متاحة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var menu = new ContextMenu
            {
                FlowDirection = System.Windows.FlowDirection.RightToLeft,
                PlacementTarget = LinkExistingAttachmentButton
            };

            var attachGeom = TryFindResource("IconAttachGeometry") as Geometry;
            foreach (var att in candidates)
            {
                var currentLinkHint = att.IsLinkedToCorrespondence
                    ? $" — مرتبط حالياً بـ {att.LinkedCorrespondenceDisplay}"
                    : " — مرفق عام";
                var menuItem = new MenuItem
                {
                    Header = $"{att.FileName}{currentLinkHint}",
                    ToolTip = att.IsLinkedToCorrespondence
                        ? "عند اختيار هذا المرفق سيُنقل ارتباطه إلى هذه المراسلة عند الحفظ"
                        : "ربط هذا المرفق بهذه المراسلة عند الحفظ"
                };
                if (attachGeom != null)
                {
                    var icon = new System.Windows.Shapes.Path { Data = attachGeom };
                    if (TryFindResource("AppMenuIconPathStyle") is Style style)
                    {
                        icon.Style = style;
                    }
                    menuItem.Icon = icon;
                }

                menuItem.Click += (_, _) =>
                {
                    if (_originallyLinkedAttachments.Any(x => x.Id == att.Id))
                    {
                        _pendingUnlinkAttachmentIds.Remove(att.Id);
                    }
                    else
                    {
                        _pendingLinkAttachmentIds.Add(att.Id);
                    }
                    RefreshPaperOriginalDisplay();
                };
                menu.Items.Add(menuItem);
            }

            menu.IsOpen = true;
        }

        private void PreviewPaperOriginalItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Button { Tag: PaperOriginalEntry entry } ||
                _fileManagerService == null)
            {
                return;
            }

            try
            {
                if (entry.ExistingAttachment != null)
                {
                    AttachmentQuickActionHelper.OpenFile(
                        entry.ExistingAttachment.FilePath,
                        entry.ExistingAttachment.FileName,
                        _fileManagerService);
                    return;
                }

                if (entry.PendingNewDraft != null)
                {
                    if (entry.PendingNewDraft.IsPastedImage)
                    {
                        var tempPreviewPath = CorrespondenceAttachmentSyncHelper.WritePreviewStagingPng(
                            entry.PendingNewDraft.PastedPngBytes!);
                        _tempPreviewFiles.Add(tempPreviewPath);
                        AttachmentQuickActionHelper.OpenFile(
                            tempPreviewPath,
                            entry.PendingNewDraft.FileName,
                            _fileManagerService);
                    }
                    else if (!string.IsNullOrWhiteSpace(entry.PendingNewDraft.SourceFilePath))
                    {
                        AttachmentQuickActionHelper.OpenFile(
                            entry.PendingNewDraft.SourceFilePath,
                            entry.PendingNewDraft.FileName,
                            _fileManagerService);
                    }
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر فتح معاينة الملف '{entry.FileName}':\n{ex.Message}",
                    "خطأ في فتح الملف",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void RemovePaperOriginalItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Controls.Button { Tag: PaperOriginalEntry entry })
            {
                return;
            }

            if (entry.PendingNewDraft != null)
            {
                _pendingNewAttachments.Remove(entry.PendingNewDraft);
            }
            else if (entry.IsPendingLinkExisting && entry.ExistingAttachment != null)
            {
                _pendingLinkAttachmentIds.Remove(entry.ExistingAttachment.Id);
            }
            else if (entry.ExistingAttachment != null)
            {
                _pendingUnlinkAttachmentIds.Add(entry.ExistingAttachment.Id);
            }

            RefreshPaperOriginalDisplay();
        }

        private void RefreshPaperOriginalDisplay()
        {
            _displayedPaperItems.Clear();

            foreach (var att in _originallyLinkedAttachments.Where(a => !_pendingUnlinkAttachmentIds.Contains(a.Id)))
            {
                _displayedPaperItems.Add(new PaperOriginalEntry
                {
                    FileName = att.FileName,
                    StatusLabel = "مرتبط حالياً",
                    SizeLabel = att.FormattedFileSize,
                    RemoveButtonLabel = "فك الارتباط",
                    ExistingAttachment = att,
                    IsPendingLinkExisting = false
                });
            }

            foreach (var attId in _pendingLinkAttachmentIds)
            {
                var att = _availableCaseAttachments?.FirstOrDefault(a => a.Id == attId);
                if (att != null)
                {
                    _displayedPaperItems.Add(new PaperOriginalEntry
                    {
                        FileName = att.FileName,
                        StatusLabel = "مرفق قائم (سيُربط عند الحفظ)",
                        SizeLabel = att.FormattedFileSize,
                        RemoveButtonLabel = "إزالة",
                        ExistingAttachment = att,
                        IsPendingLinkExisting = true
                    });
                }
            }

            foreach (var draft in _pendingNewAttachments)
            {
                var sizeText = draft.FileSize.HasValue
                    ? FileManagerService.FormatFileSizeBytes(draft.FileSize.Value)
                    : "—";
                _displayedPaperItems.Add(new PaperOriginalEntry
                {
                    FileName = draft.FileName,
                    StatusLabel = draft.IsPastedImage
                        ? "صورة ملصقة (ستُحفظ عند الحفظ)"
                        : "ملف جديد (سيُحفظ عند الحفظ)",
                    SizeLabel = sizeText,
                    RemoveButtonLabel = "إزالة",
                    PendingNewDraft = draft
                });
            }

            int count = _displayedPaperItems.Count;
            if (PaperOriginalCountTextBlock != null)
            {
                PaperOriginalCountTextBlock.Text = count > 0 ? $"({count})" : string.Empty;
            }

            if (PaperOriginalEmptyBorder != null)
            {
                PaperOriginalEmptyBorder.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }

            if (PaperOriginalItemsControl != null)
            {
                PaperOriginalItemsControl.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private async void SentDatePicker_SelectedDateChanged(object? sender, SelectionChangedEventArgs e)
        {
            if (_isInitializing || _isEditMode || !IsLoaded)
            {
                return;
            }

            var selectedDate = SentDatePicker.SelectedDate;
            if (!selectedDate.HasValue || !IsSentYearWithinBounds(selectedDate.Value.Year))
            {
                return;
            }

            int targetYear = selectedDate.Value.Year;
            if (_lastPreviewYear == targetYear)
            {
                return;
            }

            _lastPreviewYear = targetYear;
            int requestVersion = Interlocked.Increment(ref _yearlyNumberRequestVersion);
            await LoadNextYearlyNumberAsync(targetYear, requestVersion);
        }

        private int GetSelectedSentYearOrCurrent()
        {
            var selected = SentDatePicker.SelectedDate;
            if (selected.HasValue && IsSentYearWithinBounds(selected.Value.Year))
            {
                return selected.Value.Year;
            }

            return DateTime.Today.Year;
        }

        private static int MaxAllowedSentYear => DateTime.Today.Year;

        private static bool IsSentYearWithinBounds(int year)
        {
            return year >= MinAllowedSentYear && year <= MaxAllowedSentYear;
        }

        private async Task LoadAuthorEmployeesAsync()
        {
            try
            {
                var activeEmployees = (await _employeeService.GetActiveEmployeesAsync()).ToList();
                List<Employee>? allEmployees = null;

                if (_isEditMode && _existingAuthorId.HasValue &&
                    activeEmployees.All(emp => emp.Id != _existingAuthorId.Value))
                {
                    allEmployees = (await _employeeService.GetAllEmployeesAsync()).ToList();
                }

                var options = EmployeePickerOption.BuildAuthorOptions(
                    activeEmployees,
                    _isEditMode ? _existingAuthorId : null,
                    _isEditMode ? _existingAuthor : null,
                    allEmployees);

                AuthorEmployeeComboBox.ItemsSource = options;

                if (_isEditMode && _existingAuthorId.HasValue)
                {
                    AuthorEmployeeComboBox.SelectedItem =
                        options.FirstOrDefault(o => o.Id == _existingAuthorId.Value) ?? options.FirstOrDefault();
                }
                else
                {
                    int? currentUserId = _currentUserId ?? App.CurrentUser?.Id;
                    AuthorEmployeeComboBox.SelectedItem =
                        (currentUserId.HasValue ? options.FirstOrDefault(o => o.Id == currentUserId.Value) : null)
                        ?? options.FirstOrDefault();
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر تحميل قائمة الموظفين لاختيار كاتب المراسلة:\n{ex.Message}",
                    "خطأ في التحميل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private async Task LoadNextYearlyNumberAsync(int year, int requestVersion)
        {
            NextYearlyNumberTextBlock.Text = "جاري التحميل...";
            try
            {
                var nextNumber = await _previewNextYearlyNumberAsync(year);
                if (requestVersion != _yearlyNumberRequestVersion || _isEditMode)
                {
                    return;
                }

                NextYearlyNumberTextBlock.Text = nextNumber;
            }
            catch
            {
                if (requestVersion != _yearlyNumberRequestVersion || _isEditMode)
                {
                    return;
                }

                NextYearlyNumberTextBlock.Text = "خطأ في التحميل";
            }
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            System.Windows.Controls.Control? firstInvalid = null;

            if (!_isEditMode)
            {
                if (!SentDatePicker.SelectedDate.HasValue)
                {
                    ValidationHelper.SetFieldError(SentDatePicker, "يرجى اختيار تاريخ الإرسال.");
                    firstInvalid ??= SentDatePicker;
                }
                else
                {
                    var pickedDate = SentDatePicker.SelectedDate.Value.Date;
                    var sentFutureCheck = CaseDateValidator.ValidateNotFutureDate(pickedDate, "تاريخ الإرسال");
                    if (!sentFutureCheck.IsValid)
                    {
                        ValidationHelper.SetFieldError(SentDatePicker, sentFutureCheck.ErrorMessage ?? "تاريخ الإرسال لا يمكن أن يكون في المستقبل.");
                        firstInvalid ??= SentDatePicker;
                    }
                    else if (!IsSentYearWithinBounds(pickedDate.Year))
                    {
                        ValidationHelper.SetFieldError(SentDatePicker, $"يرجى اختيار تاريخ بين سنة {MinAllowedSentYear} وسنة {MaxAllowedSentYear}.");
                        firstInvalid ??= SentDatePicker;
                    }
                    else
                    {
                        ValidationHelper.ClearValidationError(SentDatePicker);
                        SentDate = pickedDate;
                    }
                }
            }
            else
            {
                ValidationHelper.ClearValidationError(SentDatePicker);
                SentDate = _existingSentDate;
            }

            var selectedAuthor = AuthorEmployeeComboBox.SelectedItem as EmployeePickerOption;
            if (selectedAuthor == null ||
                !selectedAuthor.Id.HasValue ||
                selectedAuthor.Id.Value <= 0)
            {
                ValidationHelper.SetFieldError(AuthorEmployeeComboBox, "يرجى اختيار كاتب المراسلة.");
                firstInvalid ??= AuthorEmployeeComboBox;
            }
            else if (!_isEditMode && !selectedAuthor.IsActive)
            {
                ValidationHelper.SetFieldError(AuthorEmployeeComboBox, "لا يمكن اختيار موظف غير نشط ككاتب لمراسلة جديدة.");
                firstInvalid ??= AuthorEmployeeComboBox;
            }
            else
            {
                ValidationHelper.ClearValidationError(AuthorEmployeeComboBox);
            }

            if (!ValidationHelper.ValidateRequiredField(SenderTextBox, "المرسل"))
            {
                firstInvalid ??= SenderTextBox;
            }

            if (!ValidationHelper.ValidateRequiredField(MessageContentTextBox, "محتوى المراسلة"))
            {
                firstInvalid ??= MessageContentTextBox;
            }

            var candidateDateReceived = NormalizeOptionalDate(DateReceivedPicker.SelectedDate);
            var receivedDateCheck = CaseDateValidator.ValidateNotFutureDate(
                candidateDateReceived,
                "تاريخ الاستلام",
                _isEditMode ? _existingDateReceived : null);
            if (!receivedDateCheck.IsValid)
            {
                ValidationHelper.SetFieldError(DateReceivedPicker, receivedDateCheck.ErrorMessage ?? "تاريخ الاستلام لا يمكن أن يكون في المستقبل.");
                firstInvalid ??= DateReceivedPicker;
            }
            else
            {
                ValidationHelper.ClearValidationError(DateReceivedPicker);
            }

            var candidateResponseDate = NormalizeOptionalDate(ResponseDatePicker.SelectedDate);
            var responseDateCheck = CaseDateValidator.ValidateNotFutureDate(
                candidateResponseDate,
                "تاريخ الرد",
                _isEditMode ? _existingResponseDate : null);
            if (!responseDateCheck.IsValid)
            {
                ValidationHelper.SetFieldError(ResponseDatePicker, responseDateCheck.ErrorMessage ?? "تاريخ الرد لا يمكن أن يكون في المستقبل.");
                firstInvalid ??= ResponseDatePicker;
            }
            else
            {
                ValidationHelper.ClearValidationError(ResponseDatePicker);
            }

            if (firstInvalid != null)
            {
                ValidationHelper.FocusFirstInvalidControl(firstInvalid);
                return;
            }

            bool requiresReply = RequiresReplyCheckBox.IsChecked == true;
            DateTime? candidateExpectedReplyDate = requiresReply
                ? NormalizeOptionalDate(ExpectedReplyDatePicker.SelectedDate)
                : null;

            // ExpectedReplyDate explicitly ALLOWS future dates; block only if earlier than SentDate
            if (requiresReply &&
                candidateExpectedReplyDate.HasValue &&
                SentDate != default &&
                SentDate.Year > 1900 &&
                !(_isEditMode && Nullable.Equals(_existingExpectedReplyDate, candidateExpectedReplyDate)) &&
                candidateExpectedReplyDate.Value.Date < SentDate.Date)
            {
                WpfMessageBox.Show(
                    "موعد الرد المتوقع لا يمكن أن يكون أقدم من تاريخ الإرسال.",
                    "تاريخ غير صالح",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                ExpectedReplyDatePicker.Focus();
                return;
            }

            ManualReferenceNumber = NormalizeOptionalText(ManualReferenceNumberTextBox.Text);
            SelectedAuthorEmployeeId = selectedAuthor!.Id!.Value;
            Sender = SenderTextBox.Text.Trim();
            Receiver = NormalizeOptionalText(ReceiverTextBox.Text);
            Subject = NormalizeOptionalText(SubjectTextBox.Text);
            MessageContent = MessageContentTextBox.Text.Trim();
            DateReceived = candidateDateReceived;
            ResponseContent = NormalizeOptionalText(ResponseContentTextBox.Text);
            ResponseDate = candidateResponseDate;
            RequiresReply = requiresReply;
            ExpectedReplyDate = candidateExpectedReplyDate;
            _allowDiscardClose = true;
            DialogResult = true;
            Close();
        }

        private void RequiresReplyCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            UpdateExpectedReplyControlsState();
        }

        private void UpdateExpectedReplyControlsState()
        {
            if (ExpectedReplyDatePicker == null)
            {
                return;
            }

            bool requiresReply = RequiresReplyCheckBox?.IsChecked == true;
            ExpectedReplyDatePicker.IsEnabled = requiresReply;
            ExpectedReplyDatePicker.ToolTip = requiresReply
                ? "حدد موعد الرد المتوقع (اختياري، ويمكن أن يكون تاريخاً مستقبلياً)"
                : "فعّل خيار «تحتاج رد» أولاً لتحديد موعد الرد المتوقع";

            string presetTip = requiresReply
                ? "تحديد موعد الرد المتوقع تلقائياً من تاريخ الإرسال"
                : "فعّل خيار «تحتاج رد» أولاً";

            if (Preset3DaysButton != null) { Preset3DaysButton.IsEnabled = requiresReply; Preset3DaysButton.ToolTip = presetTip; }
            if (Preset7DaysButton != null) { Preset7DaysButton.IsEnabled = requiresReply; Preset7DaysButton.ToolTip = presetTip; }
            if (Preset14DaysButton != null) { Preset14DaysButton.IsEnabled = requiresReply; Preset14DaysButton.ToolTip = presetTip; }
            if (Preset30DaysButton != null) { Preset30DaysButton.IsEnabled = requiresReply; Preset30DaysButton.ToolTip = presetTip; }
            if (ClearExpectedReplyButton != null)
            {
                ClearExpectedReplyButton.IsEnabled = requiresReply;
                ClearExpectedReplyButton.ToolTip = requiresReply ? "مسح موعد الرد المتوقع" : presetTip;
            }
        }

        private void ExpectedReplyPreset_Click(object sender, RoutedEventArgs e)
        {
            if (RequiresReplyCheckBox?.IsChecked != true)
            {
                return;
            }

            if (sender is System.Windows.Controls.Button btn &&
                int.TryParse(btn.Tag?.ToString(), out int daysToAdd) &&
                daysToAdd > 0)
            {
                var baseDate = SentDatePicker.SelectedDate?.Date ?? DateTime.Today;
                ExpectedReplyDatePicker.SelectedDate = baseDate.AddDays(daysToAdd);
            }
        }

        private void ClearExpectedReplyButton_Click(object sender, RoutedEventArgs e)
        {
            ExpectedReplyDatePicker.SelectedDate = null;
        }

        private static string? NormalizeOptionalText(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        private static DateTime? NormalizeOptionalDate(DateTime? value)
        {
            return value.HasValue && value.Value != DateTime.MinValue && value.Value.Year > 1
                ? value.Value.Date
                : null;
        }

        private void CorrespondenceDialog_Closing(object? sender, CancelEventArgs e)
        {
            if (_allowDiscardClose || !HasPendingAttachmentChanges)
            {
                return;
            }

            var confirmed = ArabicConfirmDialog.Confirm(
                this,
                "تغييرات غير محفوظة على الأصل الورقي",
                "توجد إضافات أو روابط أو عمليات فك ارتباط غير محفوظة على الأصل الورقي للمراسلة.\nهل تريد تجاهلها وإغلاق الحوار؟ (لن تُحفظ أي ملفات أو روابط يتيمة.)",
                confirmButtonText: "نعم، تجاهل وإغلاق",
                cancelButtonText: "العودة للحوار",
                tone: ArabicConfirmTone.Warning,
                isDestructive: true);

            if (!confirmed)
            {
                e.Cancel = true;
            }
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            SourceInitialized -= CorrespondenceDialog_SourceInitialized;
            Loaded -= CorrespondenceDialog_Loaded;
            PreviewKeyDown -= CorrespondenceDialog_PreviewKeyDown;
            Closing -= CorrespondenceDialog_Closing;

            foreach (var tempFile in _tempPreviewFiles)
            {
                AttachmentImageHelper.TryDeleteStagingFile(tempFile);
            }
            _tempPreviewFiles.Clear();

            base.OnClosed(e);
        }
    }
}
