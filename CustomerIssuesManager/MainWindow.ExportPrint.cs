using CustomerIssuesManager.Converters;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class MainWindow
    {
        // ============================================================
        // Export, PDF & Printing Handlers (via CaseExportPrintCoordinator)
        // ============================================================
        private List<CaseListItem> GetCurrentlyDisplayedCaseItems()
        {
            return CasesListBox == null
                ? new List<CaseListItem>()
                : CasesListBox.Items.OfType<CaseListItem>().ToList();
        }

        private async Task<List<Case>> LoadCurrentlyDisplayedFullCasesAsync(CancellationToken cancellationToken = default)
        {
            var ids = GetCurrentlyDisplayedCaseItems().Select(c => c.Id).ToList();
            return ids.Count == 0
                ? new List<Case>()
                : await _caseService.GetCasesByIdsForExportAsync(ids, cancellationToken);
        }

        private void ExportButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var displayedIds = GetCurrentlyDisplayedCaseItems().Select(c => c.Id).ToList();
                if (displayedIds.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً للتصدير");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "تصدير البيانات",
                    Filter = "ملف Excel (*.xlsx)|*.xlsx|ملف CSV (*.csv)|*.csv",
                    FilterIndex = 1,
                    DefaultExt = ".xlsx",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultTabularExportFileName()
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var target = CaseExportPrintCoordinator.ResolveTabularExportTarget(
                    saveFileDialog.FileName,
                    saveFileDialog.FilterIndex);

                SyncViewModelFromSidebarControls();
                var filterSummary = _listFilterViewModel.BuildActiveFilterSummaryForPdf();

                var progressDialog = new ExportProgressDialog(
                    target.ExportAsCsv ? "تصدير البيانات إلى CSV" : "تصدير البيانات إلى Excel (مؤشرات وتفاصيل)",
                    async (progress, token) =>
                    {
                        progress.Report(new ExportProgressInfo
                        {
                            ProcessedRows = 0,
                            TotalRows = displayedIds.Count,
                            StageMessage = "جاري قراءة تفاصيل الشكاوى للتصدير...",
                            IsIndeterminate = true
                        });
                        var fullCases = await _caseService.GetCasesByIdsForExportAsync(displayedIds, token);
                        return await _exportPrintCoordinator.ExportCasesTabularAsync(
                            fullCases,
                            target.ResolvedFilePath,
                            target.ExportAsCsv,
                            progress,
                            token,
                            reportTitle: "ملخص مؤشرات الشكاوى المعروضة",
                            filterSummary: filterSummary);
                    })
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService.ShowWarning("تم إلغاء عملية التصدير ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService.ShowError(
                            "تعذر حفظ ملف التصدير",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Excel)، برجاء إغلاقه والمحاولة مرة أخرى.",
                            "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
                        return;
                    }

                    _notificationService.ShowFileError("تصدير البيانات", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    _notificationService.ShowSuccess($"تم تصدير {displayedIds.Count} شكوى بنجاح إلى {target.ResolvedFilePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowFileError("تصدير البيانات", ex);
            }
        }

        private async void ExportSingleCaseWord_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصدير بطاقتها بصيغة Word");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(ExportSingleCaseWordMenuItem))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ بطاقة الشكوى بصيغة Word",
                    Filter = "مستند Word (*.docx)|*.docx",
                    DefaultExt = ".docx",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultCaseCardWordFileName(fullCase)
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsureDocxExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportSingleCaseWordMenuItem))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء بطاقة الشكوى بصيغة Word...");
                    try
                    {
                        await _exportPrintCoordinator.ExportSingleCaseWordAsync(fullCase, filePath, actorId: App.CurrentUser?.Id);
                        _notificationService.ShowSuccess(
                            "تم تصدير بطاقة الشكوى بصيغة Word بنجاح",
                            $"تم حفظ بطاقة الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} في:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء بطاقة الشكوى بصيغة Word...");
            }
            catch (IOException ioEx)
            {
                SetStatus(StatusReady);
                var err = ExportIoErrorFormatter.Describe(ioEx, "ملف Word", "Microsoft Word");
                _notificationService.ShowError(err.Title, err.Message, err.Hint);
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير بطاقة الشكوى بصيغة Word", ex);
            }
        }

        private void ExportManagementSummaryWord_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var displayedIds = GetCurrentlyDisplayedCaseItems().Select(c => c.Id).ToList();
                if (displayedIds.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً لتصدير الملخص الإداري");
                    return;
                }

                SyncViewModelFromSidebarControls();
                var filterSummary = _listFilterViewModel.BuildActiveFilterSummaryForPdf();

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ الملخص الإداري للشكاوى بصيغة Word",
                    Filter = "مستند Word (*.docx)|*.docx",
                    DefaultExt = ".docx",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultManagementSummaryWordFileName()
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsureDocxExtension(saveFileDialog.FileName);

                var progressDialog = new ExportProgressDialog(
                    "تصدير الملخص الإداري بصيغة Word",
                    async (progress, token) =>
                    {
                        var filteredCases = await _caseService.GetCasesByIdsForExportAsync(displayedIds, token);
                        return await _exportPrintCoordinator.ExportManagementSummaryWordAsync(
                            filteredCases,
                            filePath,
                            reportTitle: "الملخص الإداري للشكاوى المعروضة",
                            filterSummary: filterSummary,
                            statistics: null,
                            progress: progress,
                            cancellationToken: token,
                            actorId: App.CurrentUser?.Id);
                    })
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService.ShowWarning("تم إلغاء تصدير الملخص الإداري ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService.ShowError(
                            "تعذر حفظ ملف Word",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Microsoft Word)، يرجى إغلاقه والمحاولة مرة أخرى.",
                            "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
                        return;
                    }

                    _notificationService.ShowFileError("تصدير الملخص الإداري بصيغة Word", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    _notificationService.ShowSuccess(
                        "تم تصدير الملخص الإداري Word بنجاح",
                        $"تم تصدير {displayedIds.Count} شكوى إلى:\n{filePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowFileError("تصدير الملخص الإداري بصيغة Word", ex);
            }
        }

        private async void GenerateWordLetter_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لإنشاء خطاب Word من قالب");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(GenerateWordLetterMenuItem))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var dialog = _serviceProvider.GetRequiredService<GenerateWordLetterDialog>();
                dialog.Owner = this;
                dialog.SetComplaintContext(fullCase);

                if (dialog.ShowDialog() == true && dialog.GenerationResult != null)
                {
                    var res = dialog.GenerationResult;
                    if (dialog.HasDataChanges)
                    {
                        await SelectCaseAsync(fullCase.Id);
                        await LoadPendingCorrespondencesCountAsync();
                    }

                    var details = $"تم حفظ الخطاب في:\n{res.OutputFilePath}";
                    if (res.LoggedCorrespondence != null)
                    {
                        details += $"\nتم تسجيل المراسلة الصادرة رقم {res.LoggedCorrespondence.YearlySequenceNumber}";
                    }
                    if (res.AddedAttachment != null)
                    {
                        details += $"\nتم إرفاق الملف بالشكوى: {res.AddedAttachment.FileName}";
                    }

                    _notificationService.ShowSuccess("تم إنشاء خطاب Word بنجاح", details);
                }
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("إنشاء خطاب Word من قالب", ex);
            }
        }

        private async void ExportCaseDossier_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصدير ملفها الشامل");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(ExportCaseDossierMenuItem))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ ملف الشكوى الشامل (ZIP)",
                    Filter = "حزمة ملف الشكوى المضغوطة (*.zip)|*.zip",
                    DefaultExt = ".zip",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultCaseDossierZipFileName(fullCase)
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsureZipExtension(saveFileDialog.FileName);
                CaseDossierExportResult? dossierResult = null;

                var progressDialog = new ExportProgressDialog(
                    "تصدير ملف الشكوى الشامل (ZIP)",
                    async (progress, token) =>
                    {
                        dossierResult = await _exportPrintCoordinator.ExportCaseDossierAsync(fullCase, filePath, progress, token);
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
                            $"تم تصدير ملف الشكوى الشامل مع تنبيه: تعذر تضمين {dossierResult.MissingOrUnreadableAttachments.Count + dossierResult.SkippedBlockedFiles.Count} ملف (التفاصيل في ملخص_حزمة_الشكوى.txt).");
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
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير ملف الشكوى الشامل", ex);
            }
        }

        private async void ExportSingleCasePdf_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصديرها بصيغة PDF");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(ExportSingleCasePdfMenuItem))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير الشكوى بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultSingleCasePdfFileName(fullCase.Id)
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportSingleCasePdfMenuItem))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير PDF...");
                    try
                    {
                        await _exportPrintCoordinator.ExportSingleCasePdfAsync(fullCase, filePath, App.CurrentUser?.Id);
                        _notificationService.ShowSuccess("تم تصدير تقرير PDF بنجاح", $"تم حفظ تقرير الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} في:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء تقرير الشكوى بصيغة PDF...");
            }
            catch (IOException ioEx)
            {
                SetStatus(StatusReady);
                var err = ExportIoErrorFormatter.Describe(ioEx, "ملف PDF", "Edge أو Adobe Reader");
                _notificationService.ShowError(err.Title, err.Message, err.Hint);
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير تقرير الشكوى بصيغة PDF", ex);
            }
        }

        private async void ExportFilteredCasesPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var displayedIds = GetCurrentlyDisplayedCaseItems().Select(c => c.Id).ToList();
                if (displayedIds.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً لتصديرها إلى PDF");
                    return;
                }

                SyncViewModelFromSidebarControls();
                var filterSummary = _listFilterViewModel.BuildActiveFilterSummaryForPdf();

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير ملخص الشكاوى المفلترة بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultFilteredCasesPdfFileName()
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsurePdfExtension(saveFileDialog.FileName);

                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير PDF...");
                    try
                    {
                        var filteredCases = await _caseService.GetCasesByIdsForExportAsync(displayedIds);
                        await _exportPrintCoordinator.ExportFilteredCasesPdfAsync(
                            filteredCases,
                            filePath,
                            filterSummary,
                            App.CurrentUser?.Id);
                        _notificationService.ShowSuccess("تم تصدير تقرير PDF بنجاح", $"تم تصدير {filteredCases.Count} شكوى إلى:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء تقرير ملخص الشكاوى بصيغة PDF...");
            }
            catch (IOException ioEx)
            {
                SetStatus(StatusReady);
                var err = ExportIoErrorFormatter.Describe(ioEx, "ملف PDF", "Edge أو Adobe Reader");
                _notificationService.ShowError(err.Title, err.Message, err.Hint);
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير ملخص الشكاوى بصيغة PDF", ex);
            }
        }

        private async void ExportCaseCorrespondencesPdf_Click(object? sender, EventArgs e)
        {
            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى اختيار شكوى أولاً لتصدير مراسلاتها بصيغة PDF");
                return;
            }

            try
            {
                SetStatus(StatusLoading);
                Case fullCase;
                using (BusyScope.Enter(CorrespondencesPanel.ExportPdfActionButton))
                {
                    try { fullCase = await LoadFullCaseForPrintAsync(_editorViewModel.SelectedCase.Id, _editorViewModel.SelectedCase); }
                    finally { SetStatus(StatusReady); }
                }

                var correspondences = fullCase.Correspondences?.ToList() ?? new List<Correspondence>();
                if (correspondences.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد مراسلات مسجلة لهذه الشكوى لتصديرها إلى PDF");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير مراسلات الشكوى بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultCaseCorrespondencesPdfFileName(fullCase.Id)
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(CorrespondencesPanel.ExportPdfActionButton))
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير المراسلات PDF...");
                    try
                    {
                        await _exportPrintCoordinator.ExportCaseCorrespondencesPdfAsync(
                            fullCase,
                            correspondences,
                            filePath,
                            App.CurrentUser?.Id);
                        _notificationService.ShowSuccess("تم تصدير تقرير المراسلات بنجاح", $"تم تصدير {correspondences.Count} مراسلة إلى:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء تقرير المراسلات بصيغة PDF...");
            }
            catch (IOException ioEx)
            {
                SetStatus(StatusReady);
                var err = ExportIoErrorFormatter.Describe(ioEx, "ملف PDF", "Edge أو Adobe Reader");
                _notificationService.ShowError(err.Title, err.Message, err.Hint);
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير تقرير المراسلات بصيغة PDF", ex);
            }
        }

        private async void ExportAllCorrespondencesPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                List<Correspondence> correspondences = new();
                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus(StatusLoading);
                    try { correspondences = await _exportPrintCoordinator.GetAllCorrespondencesAsync(); }
                    finally { SetStatus(StatusReady); }
                }, "جاري تحميل المراسلات...");

                if (correspondences.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد مراسلات مسجلة في النظام لتصديرها إلى PDF");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير المراسلات بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = _exportPrintCoordinator.GetDefaultAllCorrespondencesPdfFileName()
                };

                if (saveFileDialog.ShowDialog(this) != true) return;

                var filePath = CaseExportPrintCoordinator.EnsurePdfExtension(saveFileDialog.FileName);

                await _loadingService.ExecuteWithLoadingAsync(async () =>
                {
                    SetStatus("جاري إنشاء تقرير المراسلات PDF...");
                    try
                    {
                        await _exportPrintCoordinator.ExportAllCorrespondencesPdfAsync(
                            correspondences,
                            filePath,
                            App.CurrentUser?.Id);
                        _notificationService.ShowSuccess("تم تصدير تقرير المراسلات بنجاح", $"تم تصدير {correspondences.Count} مراسلة إلى:\n{filePath}");
                    }
                    finally { SetStatus(StatusReady); }
                }, "جاري إنشاء تقرير المراسلات بصيغة PDF...");
            }
            catch (IOException ioEx)
            {
                SetStatus(StatusReady);
                var err = ExportIoErrorFormatter.Describe(ioEx, "ملف PDF", "Edge أو Adobe Reader");
                _notificationService.ShowError(err.Title, err.Message, err.Hint);
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowFileError("تصدير تقرير المراسلات بصيغة PDF", ex);
            }
        }

        private async Task<Case> LoadFullCaseForPrintAsync(int caseId, Case fallbackCase)
        {
            Case fullCase = fallbackCase;
            await _loadingService.ExecuteWithLoadingAsync(async () =>
            {
                await _caseDataLoadLock.WaitAsync();
                try
                {
                    fullCase = await _exportPrintCoordinator.LoadFullCaseForPrintAsync(caseId, fallbackCase);
                }
                finally
                {
                    _caseDataLoadLock.Release();
                }
            }, "جاري تجهيز التقرير للطباعة...");

            return fullCase;
        }

        private async void PrintAllCasesButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var displayedCases = await LoadCurrentlyDisplayedFullCasesAsync();
                if (displayedCases.Count == 0)
                {
                    _notificationService.ShowWarning("لا توجد شكاوى معروضة حالياً للطباعة");
                    return;
                }

                var printPreviewWindow = new PrintPreviewWindow(_exportPrintCoordinator.PrintService, displayedCases)
                {
                    Owner = this
                };
                printPreviewWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في طباعة قائمة الشكاوى", ex.Message, "تأكد من إعدادات الطباعة وحاول مرة أخرى");
            }
        }

    }
}
