using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WpfControl = System.Windows.Controls.Control;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager;

public partial class CaseDetailWindow
{
    public void FocusCorrespondenceOnLoad(int correspondenceId)
    {
        _pendingFocusCorrespondenceId = correspondenceId;
    }

    public void PrefillSubscriberDetails(
        string? customerName,
        string? subscriberNumber,
        string? phone,
        string? address)
    {
        _prefillCustomerName = customerName?.Trim();
        _prefillSubscriberNumber = subscriberNumber?.Trim();
        _prefillPhone = phone?.Trim();
        _prefillAddress = address?.Trim();
    }

    private void UpdateSubscriberProfileButtonState()
    {
        if (ViewSubscriberProfileButton == null)
        {
            return;
        }

        bool hasSub = !string.IsNullOrWhiteSpace(SubscriberNumberTextBox?.Text);
        ViewSubscriberProfileButton.IsEnabled = hasSub;
        ViewSubscriberProfileButton.ToolTip = hasSub
            ? "عرض ملف المشترك وسجل جميع شكاواه"
            : "أدخل رقم المشترك لعرض ملف المشترك وسجل شكاواه";
    }

    private void ClearTransferAutofillInfoBanner()
    {
        if (TransferAutofillInfoBanner != null)
        {
            TransferAutofillInfoBanner.Visibility = Visibility.Collapsed;
        }

        if (TransferAutofillInfoTextBlock != null)
        {
            TransferAutofillInfoTextBlock.Text = string.Empty;
        }
    }

    private Task TryAutoFillCustomerBySubscriberAsync(string? rawInput)
        => TryAutoFillCustomerBySubscriberInternalAsync(rawInput, bypassIsLoadedCheck: false);

    internal async Task TryAutoFillCustomerBySubscriberInternalAsync(string? rawInput, bool bypassIsLoadedCheck = false)
    {
        if (IsEditMode || _isLoading || _isSaving)
        {
            return;
        }

        if (!SubscriberNumberFormatter.TryFormat(rawInput, out var canonical))
        {
            _lastAutoFilledSubscriberKey = null;
            ClearTransferAutofillInfoBanner();
            return;
        }

        if (string.Equals(_lastAutoFilledSubscriberKey, canonical, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            // Risk #1 mitigation: check latest Subscriber Number Transfer FIRST so post-transfer complaints
            // suggest NewCustomerName without leaking stale Phone/Address from the previous customer in Customers.
            SubscriberTransferHistoryItemDto? latestTransfer = null;
            if (_technicalDetailsService != null)
            {
                latestTransfer = await _technicalDetailsService.GetLatestTransferForSubscriberAsync(canonical);
            }

            if ((!bypassIsLoadedCheck && !IsLoaded) || IsEditMode || _isLoading)
            {
                return;
            }

            if (!string.Equals(
                SubscriberNumberFormatter.NormalizeForLookup(SubscriberNumberTextBox.Text),
                canonical,
                StringComparison.Ordinal))
            {
                return;
            }

            if (latestTransfer != null)
            {
                _lastAutoFilledSubscriberKey = canonical;

                bool prevLoading = _isLoading;
                _isLoading = true;
                try
                {
                    if (string.IsNullOrWhiteSpace(CustomerNameTextBox.Text) &&
                        !string.IsNullOrWhiteSpace(latestTransfer.NewCustomerName))
                    {
                        CustomerNameTextBox.Text = latestTransfer.NewCustomerName;
                    }
                }
                finally
                {
                    _isLoading = prevLoading;
                }

                if (TransferAutofillInfoTextBlock != null && TransferAutofillInfoBanner != null)
                {
                    TransferAutofillInfoTextBlock.Text =
                        $"يوجد سجل نقل لرقم المشترك — آخر مشترك مسجّل: {latestTransfer.NewCustomerName}";
                    TransferAutofillInfoBanner.Visibility = Visibility.Visible;
                }

                return;
            }

            _lastAutoFilledSubscriberKey = null;
            ClearTransferAutofillInfoBanner();

            var existing = await _caseService.GetCustomerBySubscriberNumberAsync(canonical);
            if (existing == null || (!bypassIsLoadedCheck && !IsLoaded) || IsEditMode || _isLoading)
            {
                return;
            }

            if (!string.Equals(
                SubscriberNumberFormatter.NormalizeForLookup(SubscriberNumberTextBox.Text),
                canonical,
                StringComparison.Ordinal))
            {
                return;
            }

            _lastAutoFilledSubscriberKey = canonical;

            bool previousLoading = _isLoading;
            _isLoading = true;
            try
            {
                if (string.IsNullOrWhiteSpace(CustomerNameTextBox.Text) && !string.IsNullOrWhiteSpace(existing.CustomerName))
                {
                    CustomerNameTextBox.Text = existing.CustomerName;
                }

                if (string.IsNullOrWhiteSpace(PhoneTextBox.Text) && !string.IsNullOrWhiteSpace(existing.Phone))
                {
                    PhoneTextBox.Text = existing.Phone;
                }

                if (string.IsNullOrWhiteSpace(AddressTextBox.Text) && !string.IsNullOrWhiteSpace(existing.Address))
                {
                    AddressTextBox.Text = existing.Address;
                }
            }
            finally
            {
                _isLoading = previousLoading;
            }
        }
        catch
        {
            // Non-fatal auto-fill helper
        }
    }

    private void ViewSubscriberProfileButton_Click(object sender, RoutedEventArgs e)
    {
        var rawSub = SubscriberNumberTextBox?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(rawSub))
        {
            return;
        }

        var profileWindow = new SubscriberProfileWindow(
            _caseService,
            _employeeService,
            _fileManagerService,
            _settingsService,
            _currentUserSession,
            _technicalDetailsService)
        {
            Owner = this
        };

        if (_currentCase?.CustomerId is int cid && cid > 0 &&
            string.Equals(
                SubscriberNumberFormatter.NormalizeForLookup(rawSub),
                SubscriberNumberFormatter.NormalizeForLookup(_currentCase.SubscriberNumber),
                StringComparison.Ordinal))
        {
            profileWindow.InitializeForCustomerId(cid, rawSub);
        }
        else
        {
            profileWindow.InitializeForSubscriberNumber(rawSub);
        }

        profileWindow.ShowDialog();
        if (profileWindow.HasChanges)
        {
            HasChildChanges = true;
        }
    }

    private bool IsEditMode => _currentCase != null && _currentCase.Id > 0;


    private void CopyCaseSummaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditMode || _currentCase == null)
        {
            return;
        }

        try
        {
            var summary = ComplaintSummaryFormatter.Format(_currentCase);
            if (ClipboardHelper.TrySetText(summary, out var errorMessage))
            {
                _notificationService.ShowSuccess("تم نسخ ملخص الشكوى إلى الحافظة بنجاح");
            }
            else
            {
                _notificationService.ShowWarning(errorMessage ?? "تعذر النسخ إلى الحافظة حالياً");
            }
        }
        catch (Exception ex)
        {
            _notificationService.ShowError("تعذر نسخ ملخص الشكوى", ex.Message);
        }
    }

    private async void RelatedCasesPanel_RelatedCaseActivated(object? sender, RelatedCaseItem item)
    {
        if (item == null || item.CaseId <= 0 || _isLoading || _isSaving || _isProcessingChildAction)
        {
            return;
        }

        // Honor Dirty Flag / Unsaved-Changes Guard before navigating to a related complaint
        if (HasAnyUnsavedChanges())
        {
            var choice = ArabicConfirmDialog.ShowThreeChoice(
                this,
                "تعديلات غير محفوظة",
                "توجد تعديلات غير محفوظة على الشكوى الحالية.\nهل ترغب في حفظها قبل فتح الشكوى المرتبطة؟",
                primaryButtonText: "حفظ التعديلات",
                secondaryButtonText: "تجاهل والمتابعة",
                cancelButtonText: "رجوع",
                tone: ArabicConfirmTone.Warning,
                isPrimaryDestructive: false,
                isSecondaryDestructive: true);

            if (choice == ArabicConfirmResult.Cancel)
            {
                return;
            }

            if (choice == ArabicConfirmResult.Secondary)
            {
                _hasUnsavedChanges = false;
                TechnicalDetailsPanel?.DiscardUnsavedChanges();
        CaseActionsPanel?.DiscardUnsavedChanges();
            }
            else if (choice == ArabicConfirmResult.Primary)
            {
                if (_hasUnsavedChanges)
                {
                    bool saved = await SaveCaseAsync(openNewAfterSave: false);
                    if (!saved)
                    {
                        return;
                    }
                    _hasUnsavedChanges = false;
                }

                if (TechnicalDetailsPanel?.HasUnsavedChanges == true)
                {
                    bool savedTech = await TechnicalDetailsPanel.TrySavePendingChangesAsync();
                    if (!savedTech)
                    {
                        return;
                    }
                }
            }
        }

        try
        {
            var relatedCase = await _caseService.GetCaseByIdAsync(item.CaseId);
            if (relatedCase == null)
            {
                _notificationService.ShowWarning("لم يتم العثور على الشكوى المرتبطة (قد تكون حُذفت).");
                return;
            }

            var detailWindow = new CaseDetailWindow(
                _caseService,
                _employeeService,
                _fileManagerService,
                relatedCase,
                _settingsService,
                _wordExportService,
                _wordTemplateService,
                _caseDossierExportService,
                _currentUserSession,
                _timeProvider,
                _caseActionService,
                _lookupManagementService,
                _meterFaultService,
                _technicalDetailsService)
            {
                Owner = this
            };

            if (detailWindow.ShowDialog() == true || detailWindow.HasChildChanges)
            {
                HasChildChanges = true;
                if (_currentCase != null)
                {
                    await LoadRelatedCasesForCurrentAsync(_currentCase);
                }
            }
        }
        catch (Exception ex)
        {
            WpfMessageBox.Show($"تعذر فتح الشكوى المرتبطة:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }


    private async void ExportCaseWordButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0 || _wordExportService == null)
        {
            return;
        }

        try
        {
            Case fullCase;
            using (BusyScope.Enter(ExportCaseWordMenuItem))
            {
                fullCase = await _caseService.GetCaseByIdAsync(_currentCase.Id) ?? _currentCase;
            }

            var now = _timeProvider.GetLocalNow().DateTime;
            var safeNum = CaseDossierExportService.SanitizeFileNameSegment(CaseNumberHelper.GetDisplayNumber(fullCase, fullCase.Id.ToString()));
            var saveFileDialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "حفظ بطاقة الشكوى بصيغة Word",
                Filter = "مستند Word (*.docx)|*.docx",
                DefaultExt = ".docx",
                AddExtension = true,
                FileName = $"بطاقة_شكوى_{safeNum}_{now:yyyyMMdd_HHmmss}.docx"
            };

            if (saveFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var filePath = saveFileDialog.FileName;
            if (!string.Equals(Path.GetExtension(filePath), ".docx", StringComparison.OrdinalIgnoreCase))
            {
                filePath += ".docx";
            }

            using (BusyScope.Enter(ExportCaseWordMenuItem))
            {
                await _wordExportService.ExportCaseCardToWordAsync(fullCase, filePath);
                await _caseService.LogSystemAuditAsync(
                    actionType: "تصدير بيانات",
                    actionDescription: $"تم تصدير بطاقة الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} بصيغة Word",
                    newValues: new { ExportType = "WordCard", FileName = Path.GetFileName(filePath) },
                    caseId: fullCase.Id,
                    actorId: _currentUserSession?.CurrentUserId ?? App.CurrentUser?.Id);
            }

            _notificationService.ShowSuccess(
                "تم تصدير بطاقة الشكوى بصيغة Word بنجاح",
                $"تم حفظ الملف في:\n{filePath}");
        }
        catch (IOException ioEx)
        {
            var err = ExportIoErrorFormatter.Describe(ioEx, "ملف Word", "Microsoft Word");
            _notificationService.ShowError(err.Title, err.Message, err.Hint);
        }
        catch (Exception ex)
        {
            _notificationService.ShowFileError("تصدير بطاقة الشكوى بصيغة Word", ex);
        }
    }

    private async void GenerateCaseLetterButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0 || _wordTemplateService == null)
        {
            return;
        }

        try
        {
            Case fullCase;
            using (BusyScope.Enter(GenerateCaseLetterMenuItem))
            {
                fullCase = await _caseService.GetCaseByIdAsync(_currentCase.Id) ?? _currentCase;
            }

            var session = _currentUserSession ?? (System.Windows.Application.Current as App)?.Services.GetService<ICurrentUserSession>() ?? new CurrentUserSession();
            var dialog = new GenerateWordLetterDialog(_wordTemplateService, _employeeService, session, _timeProvider)
            {
                Owner = this
            };
            dialog.SetComplaintContext(fullCase);

            if (dialog.ShowDialog() == true && dialog.GenerationResult != null)
            {
                var res = dialog.GenerationResult;
                if (dialog.HasDataChanges)
                {
                    HasChildChanges = true;
                    await ReloadSavedChildCollectionsAsync();
                }

                var msg = $"تم حفظ الخطاب في:\n{res.OutputFilePath}";
                if (res.LoggedCorrespondence != null)
                {
                    msg += $"\nتم تسجيل المراسلة رقم {res.LoggedCorrespondence.YearlySequenceNumber}";
                }
                if (res.AddedAttachment != null)
                {
                    msg += $"\nتم إرفاق الملف بالشكوى: {res.AddedAttachment.FileName}";
                }

                _notificationService.ShowSuccess("تم إنشاء خطاب Word بنجاح", msg);
            }
        }
        catch (Exception ex)
        {
            _notificationService.ShowFileError("إنشاء خطاب Word من قالب", ex);
        }
    }

    private async void ExportCaseDossierButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0 || _caseDossierExportService == null)
        {
            return;
        }

        try
        {
            Case fullCase;
            using (BusyScope.Enter(ExportCaseDossierMenuItem))
            {
                fullCase = await _caseService.GetCaseByIdAsync(_currentCase.Id) ?? _currentCase;
            }

            var now = _timeProvider.GetLocalNow().DateTime;
            var safeNum = CaseDossierExportService.SanitizeFileNameSegment(CaseNumberHelper.GetDisplayNumber(fullCase, fullCase.Id.ToString()));
            var saveFileDialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "حفظ ملف الشكوى الشامل (ZIP)",
                Filter = "حزمة ملف الشكوى المضغوطة (*.zip)|*.zip",
                DefaultExt = ".zip",
                AddExtension = true,
                FileName = $"ملف_الشكوى_الشامل_{safeNum}_{now:yyyyMMdd_HHmmss}.zip"
            };

            if (saveFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var filePath = saveFileDialog.FileName;
            if (!string.Equals(Path.GetExtension(filePath), ".zip", StringComparison.OrdinalIgnoreCase))
            {
                filePath += ".zip";
            }

            CaseDossierExportResult? dossierResult = null;
            var progressDialog = new ExportProgressDialog(
                "تصدير ملف الشكوى الشامل (ZIP)",
                async (progress, token) =>
                {
                    dossierResult = await _caseDossierExportService.ExportCaseDossierToZipAsync(fullCase, filePath, progress, token);
                    return dossierResult.ZipFilePath;
                })
            {
                Owner = this
            };

            progressDialog.ShowDialog();

            if (progressDialog.WasCancelled)
            {
                _notificationService.ShowWarning("تم إلغاء تصدير ملف الشكوى الشامل ولم يتم حفظ أي ملف.");
                return;
            }

            if (progressDialog.ExportException != null)
            {
                if (progressDialog.ExportException is IOException)
                {
                    _notificationService.ShowError(
                        "تعذر حفظ حزمة ملف الشكوى",
                        "الملف مفتوح حالياً في برنامج آخر، يرجى إغلاقه أو اختيار اسم مختلف ثم المحاولة مرة أخرى.",
                        "أغلق الملف ثم أعد المحاولة");
                    return;
                }

                _notificationService.ShowFileError("تصدير ملف الشكوى الشامل", progressDialog.ExportException);
                return;
            }

            if (progressDialog.IsCompleted && dossierResult != null)
            {
                if (dossierResult.HasWarnings)
                {
                    _notificationService.ShowWarning(
                        $"تم تصدير ملف الشكوى الشامل مع تنبيه: تعذر تضمين {dossierResult.MissingOrUnreadableAttachments.Count + dossierResult.SkippedBlockedFiles.Count} ملف (راجع ملخص_حزمة_الشكوى.txt).");
                }
                else
                {
                    _notificationService.ShowSuccess(
                        "تم تصدير ملف الشكوى الشامل بنجاح",
                        $"تم حفظ الحزمة ({dossierResult.ExportedAttachmentsCount} مرفق و{dossierResult.CorrespondencesCount} مراسلة) في:\n{dossierResult.ZipFilePath}");
                }
            }
        }
        catch (Exception ex)
        {
            _notificationService.ShowFileError("تصدير ملف الشكوى الشامل", ex);
        }
    }

    private void OpenCaseFolderButton_Click(object sender, RoutedEventArgs e)
    {
        if (_currentCase == null || _currentCase.Id <= 0)
        {
            WpfMessageBox.Show(
                "لا يمكن فتح مجلد لشكوى جديدة قبل حفظها أولاً.",
                "تنبيه",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!_fileManagerService.TryOpenCaseFolder(_currentCase.Id, out var errorMessage))
        {
            WpfMessageBox.Show(
                errorMessage ?? "مجلد مرفقات الشكوى غير موجود حالياً على الجهاز.",
                "مجلد الشكوى غير موجود",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

}
