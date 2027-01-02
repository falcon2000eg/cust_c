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
using WpfCursors = System.Windows.Input.Cursors;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class DashboardWindow
    {
        private async void OpenAdvancedSearch_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var advancedSearchWindow = _serviceProvider.GetRequiredService<AdvancedSearchWindow>();
                advancedSearchWindow.Owner = this;
                if (advancedSearchWindow.ShowDialog() != true)
                {
                    return;
                }

                if (advancedSearchWindow.SelectedCase != null)
                {
                    await OpenCaseDetailFromDashboardAsync(advancedSearchWindow.SelectedCase.Id);
                    return;
                }

                if (advancedSearchWindow.SearchResults.Count > 0)
                {
                    OpenMainWindowWithOptionalSearchResults(advancedSearchWindow.SearchResults);
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح البحث المتقدم: {ex.Message}", NotificationType.Error);
            }
        }

        private async Task OpenCaseDetailFromDashboardAsync(int caseId, int? focusCorrespondenceId = null)
        {
            if (_isOpeningCase)
            {
                return;
            }

            _isOpeningCase = true;
            try
            {
                Case? fullCase;
                using (BusyScope.Enter())
                {
                    fullCase = await _caseService.GetCaseByIdAsync(caseId);
                }

                if (fullCase == null)
                {
                    WpfMessageBox.Show(
                        "هذه الشكوى غير موجودة حالياً في قاعدة البيانات، قد تكون حُذفت.",
                        "الشكوى غير موجودة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                        await LoadPendingCorrespondencesCountAsync();
                    }
                    return;
                }

                var employeeService = _serviceProvider.GetRequiredService<IEmployeeService>();
                var fileManagerService = _serviceProvider.GetRequiredService<IFileManagerService>();
                var settingsService = _serviceProvider.GetService<ISettingsService>();
                var lookupService = _serviceProvider.GetService<ILookupManagementService>();
                var meterFaultService = _serviceProvider.GetService<ICaseMeterFaultService>();
                var technicalDetailsService = _serviceProvider.GetService<ICaseTechnicalDetailsService>();
                var detailWindow = new CaseDetailWindow(
                    _caseService,
                    employeeService,
                    fileManagerService,
                    fullCase,
                    settingsService,
                    lookupManagementService: lookupService,
                    meterFaultService: meterFaultService,
                    technicalDetailsService: technicalDetailsService)
                {
                    Owner = this
                };

                if (focusCorrespondenceId.HasValue)
                {
                    detailWindow.FocusCorrespondenceOnLoad(focusCorrespondenceId.Value);
                }

                var saved = detailWindow.ShowDialog() == true;
                if (saved || detailWindow.HasChildChanges)
                {
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                        await LoadPendingCorrespondencesCountAsync();
                    }
                    _notificationService?.ShowNotification("تم تحديث بيانات لوحة التحكم بعد تعديل الشكوى", NotificationType.Success);
                }
            }
            finally
            {
                _isOpeningCase = false;
            }
        }

        private async void OpenEmployeeManagement_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var employeeManagementWindow = _serviceProvider.GetRequiredService<ManageEmployeesWindow>();
                employeeManagementWindow.Owner = this;
                employeeManagementWindow.ShowDialog();
                if (employeeManagementWindow.HasChanges && System.Windows.Application.Current is App currentApp)
                {
                    await currentApp.RefreshEmployeesAcrossOpenWindowsAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح إدارة الموظفين: {ex.Message}", NotificationType.Error);
            }
        }

        private async void OpenCategoriesManagement_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var categoriesWindow = _serviceProvider.GetRequiredService<ManageCategoriesWindow>();
                categoriesWindow.Owner = this;
                categoriesWindow.ShowDialog();

                if (categoriesWindow.HasChanges)
                {
                    if (System.Windows.Application.Current is App currentApp)
                    {
                        await currentApp.RefreshCategoriesAcrossOpenWindowsAsync();
                    }
                    else
                    {
                        await RefreshAfterCategoryChangesAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح إدارة التصنيفات: {ex.Message}", NotificationType.Error);
            }
        }

        private async void OpenLookupsManagement_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var lookupsWindow = _serviceProvider.GetRequiredService<ManageLookupsWindow>();
                lookupsWindow.Owner = this;
                lookupsWindow.ShowDialog();

                if (lookupsWindow.HasChanges && System.Windows.Application.Current is App currentApp)
                {
                    await currentApp.RefreshLookupsAcrossOpenWindowsAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح إدارة القوائم المرجعية: {ex.Message}", NotificationType.Error);
            }
        }

        private void OpenAuditLog_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var auditLogWindow = _serviceProvider.GetRequiredService<AuditLogWindow>();
                auditLogWindow.Owner = this;
                auditLogWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح سجل التدقيق العام: {ex.Message}", NotificationType.Error);
            }
        }

        private async void OpenRecycleBin_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var recycleBinWindow = _serviceProvider.GetRequiredService<RecycleBinWindow>();
                recycleBinWindow.Owner = this;
                recycleBinWindow.ShowDialog();

                if (recycleBinWindow.HasChanges)
                {
                    await ReloadAfterDatabaseRestoreAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح سلة المحذوفات: {ex.Message}", NotificationType.Error);
            }
        }

        private void OpenMonthlyReport_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var reportDialog = _serviceProvider.GetRequiredService<MonthlyReportDialog>();
                reportDialog.Owner = this;
                reportDialog.ShowDialog();
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open MonthlyReportDialog from DashboardWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService?.ShowError(
                    "فشل في فتح نافذة التقرير الإداري الشهري",
                    detail,
                    "حاول مرة أخرى أو راجع سجل النظام");
            }
        }

        private void OpenFlexibleReportBuilder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var builderWindow = _serviceProvider.GetRequiredService<FlexibleReportBuilderWindow>();
                builderWindow.Owner = this;
                builderWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open FlexibleReportBuilderWindow from DashboardWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService?.ShowError(
                    "فشل في فتح منشئ تقارير Excel المرنة",
                    detail,
                    "حاول مرة أخرى أو راجع سجل النظام");
            }
        }

        private async void OpenExcelImport_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var importWindow = _serviceProvider.GetRequiredService<ExcelImportWindow>();
                importWindow.Owner = this;
                importWindow.ShowDialog();

                if (importWindow.HasImportedCases)
                {
                    await ReloadAfterDatabaseRestoreAsync();
                }
            }
            catch (Exception ex)
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Failed to open ExcelImportWindow from DashboardWindow", ex);
                var detail = ex.InnerException != null && !string.Equals(ex.InnerException.Message, ex.Message, StringComparison.Ordinal)
                    ? $"{ex.Message}\n{ex.InnerException.Message}"
                    : ex.Message;
                _notificationService?.ShowError("فشل في فتح نافذة الاستيراد من Excel", detail, "تأكد من صلاحيات المدير وحاول مرة أخرى");
            }
        }

        private void OpenSettings_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied())
            {
                return;
            }

            try
            {
                var settingsWindow = _serviceProvider.GetRequiredService<SettingsWindow>();
                settingsWindow.Owner = this;
                settingsWindow.ShowDialog();
                RefreshBackupHealthBanner();
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"خطأ في فتح الإعدادات: {ex.Message}", NotificationType.Error);
            }
        }

        private void ChangePassword_Click(object sender, RoutedEventArgs e)
        {
            var currentUser = _currentUserSession?.CurrentUser ?? App.CurrentUser;
            if (currentUser == null)
            {
                return;
            }

            try
            {
                var authService = _serviceProvider.GetRequiredService<IAuthService>();
                var passwordHasher = _serviceProvider.GetRequiredService<IPasswordHasher>();
                var dialog = new ChangePasswordDialog(
                    authService,
                    passwordHasher,
                    currentUser.Id,
                    currentUser.Name,
                    ChangePasswordMode.SelfChange)
                {
                    Owner = this
                };

                if (dialog.ShowDialog() == true)
                {
                    if (dialog.UpdatedEmployee != null)
                    {
                        App.SetCurrentUser(dialog.UpdatedEmployee);
                    }
                    _notificationService?.ShowNotification("تم تغيير كلمة المرور بنجاح", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر تغيير كلمة المرور:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void SwitchUser_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (System.Windows.Application.Current is App currentApp)
                {
                    await currentApp.SwitchUserAsync();
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show($"تعذر تبديل المستخدم:\n{ex.Message}", "خطأ", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private async void RefreshStatistics_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                using (BusyScope.Enter(RefreshButton))
                {
                    await LoadStatistics();
                    await LoadActiveCases();
                    await LoadPendingCorrespondencesCountAsync();
                    RefreshBackupHealthBanner();
                }
                _notificationService?.ShowNotification("تم تحديث البيانات بنجاح", NotificationType.Success);
            }
            catch (Exception ex)
            {
                _notificationService?.ShowNotification($"حدث خطأ أثناء تحديث البيانات: {ex.Message}", NotificationType.Error);
            }
        }

        private static string EnsurePdfExtension(string filePath)
        {
            return string.Equals(Path.GetExtension(filePath), ".pdf", StringComparison.OrdinalIgnoreCase)
                ? filePath
                : filePath + ".pdf";
        }


        private async void ActiveCasesDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_isOpeningCase)
            {
                return;
            }

            if (WpfVisualTreeHelper.FindParent<DataGridRow>(e.OriginalSource as DependencyObject) == null)
            {
                return;
            }

            if (ActiveCasesDataGrid?.SelectedItem is not Case selectedCase)
            {
                return;
            }

            _isOpeningCase = true;
            try
            {
                Case? fullCase;
                using (BusyScope.Enter())
                {
                    fullCase = await _caseService.GetCaseByIdAsync(selectedCase.Id);
                }

                if (fullCase == null)
                {
                    WpfMessageBox.Show(
                        "هذه الشكوى غير موجودة حالياً في قاعدة البيانات، قد تكون حُذفت.",
                        "الشكوى غير موجودة",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                    }
                    return;
                }

                var employeeService = _serviceProvider.GetRequiredService<IEmployeeService>();
                var fileManagerService = _serviceProvider.GetRequiredService<IFileManagerService>();
                var settingsService = _serviceProvider.GetService<ISettingsService>();
                var lookupService = _serviceProvider.GetService<ILookupManagementService>();
                var meterFaultService = _serviceProvider.GetService<ICaseMeterFaultService>();
                var technicalDetailsService = _serviceProvider.GetService<ICaseTechnicalDetailsService>();
                var detailWindow = new CaseDetailWindow(
                    _caseService,
                    employeeService,
                    fileManagerService,
                    fullCase,
                    settingsService,
                    lookupManagementService: lookupService,
                    meterFaultService: meterFaultService,
                    technicalDetailsService: technicalDetailsService)
                {
                    Owner = this
                };

                var saved = detailWindow.ShowDialog() == true;
                if (saved || detailWindow.HasChildChanges)
                {
                    using (BusyScope.Enter(RefreshButton))
                    {
                        await LoadStatistics();
                        await LoadActiveCases();
                        await LoadPendingCorrespondencesCountAsync();
                    }
                    _notificationService?.ShowNotification("تم تحديث بيانات لوحة التحكم بعد تعديل الشكوى", NotificationType.Success);
                }
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"حدث خطأ أثناء فتح تفاصيل الشكوى:\n{ex.Message}",
                    "خطأ في فتح الشكوى",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _isOpeningCase = false;
            }
        }

        private async Task<CaseStatistics?> EnsureStatisticsLoadedAsync()
        {
            if (_latestStatistics != null)
            {
                return _latestStatistics;
            }

            using (BusyScope.Enter())
            {
                var stats = await _caseStatisticsService.GetCaseStatisticsAsync();
                if (stats != null)
                {
                    _latestStatistics = stats;
                }

                return _latestStatistics;
            }
        }

        private async void PrintStatistics_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CaseStatistics? stats;
                using (BusyScope.Enter(PrintStatisticsMenuItem))
                {
                    stats = await EnsureStatisticsLoadedAsync();
                }
                if (stats == null)
                {
                    WpfMessageBox.Show(
                        "بيانات الإحصائيات غير جاهزة حالياً. يرجى الضغط على «تحديث» والمحاولة مرة أخرى.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                var previewWindow = new PrintPreviewWindow(_printService, stats, "تقرير إحصائيات لوحة التحكم")
                {
                    Owner = this
                };
                previewWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                WpfMessageBox.Show(
                    $"تعذر فتح معاينة طباعة الإحصائيات:\n{ex.Message}",
                    "خطأ في الطباعة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void ExportManagementSummaryWord_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CaseStatistics? stats;
                List<Case> allCases;
                using (BusyScope.Enter(ExportManagementSummaryWordMenuItem))
                {
                    stats = await EnsureStatisticsLoadedAsync();
                    allCases = (await _caseService.GetAllCasesAsync()).ToList();
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ الملخص الإداري للشكاوى بصيغة Word",
                    Filter = "مستند Word (*.docx)|*.docx",
                    DefaultExt = ".docx",
                    AddExtension = true,
                    FileName = $"ملخص_إداري_لوحة_التحكم_{DateTime.Now:yyyyMMdd_HHmmss}.docx"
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

                var progressDialog = new ExportProgressDialog(
                    "تصدير الملخص الإداري بصيغة Word",
                    (progress, token) => _wordExportService.ExportManagementSummaryToWordAsync(
                        allCases,
                        filePath,
                        reportTitle: "الملخص الإداري العام للشكاوى",
                        filterSummary: "جميع الشكاوى المسجلة في النظام",
                        statistics: stats,
                        progress: progress,
                        cancellationToken: token))
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService?.ShowWarning("تم إلغاء تصدير الملخص الإداري ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService?.ShowError(
                            "تعذر حفظ ملف Word",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Microsoft Word). يرجى إغلاقه والمحاولة مرة أخرى.",
                            "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
                        return;
                    }

                    _notificationService?.ShowFileError("تصدير الملخص الإداري بصيغة Word", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: $"تم تصدير الملخص الإداري العام ({allCases.Count} شكوى) بصيغة Word",
                        newValues: new
                        {
                            ExportType = "WordManagementSummary",
                            RowCount = allCases.Count,
                            Scope = "لوحة التحكم",
                            FileName = Path.GetFileName(filePath)
                        },
                        actorId: App.CurrentUser?.Id);

                    _notificationService?.ShowSuccess(
                        "تم تصدير الملخص الإداري Word بنجاح",
                        $"تم حفظ الملخص الإداري في:\n{filePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير الملخص الإداري بصيغة Word", ex);
            }
        }

        private async void ExportKpiExcel_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                List<Case> allCases;
                using (BusyScope.Enter(ExportKpiExcelMenuItem))
                {
                    allCases = (await _caseService.GetAllCasesAsync()).ToList();
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "تصدير مصنف Excel بالمؤشرات وتفاصيل الشكاوى",
                    Filter = "ملف Excel (*.xlsx)|*.xlsx",
                    DefaultExt = ".xlsx",
                    AddExtension = true,
                    FileName = $"تقرير_الشكاوى_والمؤشرات_{DateTime.Now:yyyyMMdd_HHmmss}.xlsx"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = saveFileDialog.FileName;
                if (!string.Equals(Path.GetExtension(filePath), ".xlsx", StringComparison.OrdinalIgnoreCase))
                {
                    filePath += ".xlsx";
                }

                var progressDialog = new ExportProgressDialog(
                    "تصدير مصنف Excel (ملخص المؤشرات والتفاصيل)",
                    (progress, token) => _caseExportService.ExportCasesWorkbookWithKpiAsync(
                        allCases,
                        filePath,
                        reportTitle: "ملخص مؤشرات الشكاوى العام",
                        filterSummary: "جميع الشكاوى المسجلة في النظام",
                        progress: progress,
                        cancellationToken: token))
                {
                    Owner = this
                };

                progressDialog.ShowDialog();

                if (progressDialog.WasCancelled)
                {
                    _notificationService?.ShowWarning("تم إلغاء عملية التصدير ولم يتم حفظ أي ملف.");
                    return;
                }

                if (progressDialog.ExportException != null)
                {
                    if (progressDialog.ExportException is IOException)
                    {
                        _notificationService?.ShowError(
                            "تعذر حفظ ملف Excel",
                            "الملف مفتوح حالياً في برنامج آخر (مثل Excel). يرجى إغلاقه والمحاولة مرة أخرى.",
                            "أغلق الملف أو اختر اسماً مختلفاً ثم حاول مرة أخرى");
                        return;
                    }

                    _notificationService?.ShowFileError("تصدير مصنف Excel", progressDialog.ExportException);
                    return;
                }

                if (progressDialog.IsCompleted)
                {
                    _notificationService?.ShowSuccess(
                        "تم تصدير مصنف Excel بنجاح",
                        $"تم تصدير {allCases.Count} شكوى مع ملخص المؤشرات إلى:\n{filePath}");
                }
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير مصنف Excel", ex);
            }
        }

        private async void ExportStatisticsPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                CaseStatistics? stats;
                using (BusyScope.Enter(ExportStatisticsPdfMenuItem))
                {
                    stats = await EnsureStatisticsLoadedAsync();
                }
                if (stats == null)
                {
                    WpfMessageBox.Show(
                        "بيانات الإحصائيات غير جاهزة حالياً. يرجى الضغط على «تحديث» والمحاولة مرة أخرى.",
                        "تنبيه",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير إحصائيات لوحة التحكم بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_إحصائيات_لوحة_التحكم_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportStatisticsPdfMenuItem))
                {
                    await _pdfReportService.GenerateStatisticsReportAsync(
                        stats,
                        filePath,
                        reportTitle: "تقرير إحصائيات لوحة التحكم");
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: "تم تصدير تقرير إحصائيات لوحة التحكم بصيغة PDF",
                        newValues: new
                        {
                            ExportType = "PDF",
                            RowCount = stats.TotalCases,
                            Scope = "إحصائيات لوحة التحكم",
                            FileName = Path.GetFileName(filePath)
                        },
                        actorId: App.CurrentUser?.Id);
                }
                _notificationService?.ShowSuccess(
                    "تم تصدير تقرير الإحصائيات PDF بنجاح",
                    $"تم حفظ التقرير في:\n{filePath}");
            }
            catch (IOException ioEx)
            {
                var err = ExportIoErrorFormatter.Describe(ioEx, "ملف PDF", "Edge أو Adobe Reader");
                _notificationService?.ShowError(err.Title, err.Message, err.Hint);
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير تقرير الإحصائيات بصيغة PDF", ex);
            }
        }

        private async void ExportSelectedCasePdf_Click(object sender, RoutedEventArgs e)
        {
            if (ActiveCasesDataGrid?.SelectedItem is not Case selectedCase)
            {
                _notificationService?.ShowWarning("يرجى اختيار شكوى من جدول الشكاوى النشطة أولاً لتصديرها بصيغة PDF");
                return;
            }

            try
            {
                Case fullCase;
                using (BusyScope.Enter(ExportSelectedCasePdfMenuItem))
                {
                    fullCase = await _caseService.GetCaseByIdAsync(selectedCase.Id) ?? selectedCase;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير الشكوى بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_شكوى_{fullCase.Id}_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportSelectedCasePdfMenuItem))
                {
                    await _pdfReportService.GenerateSingleCaseReportAsync(fullCase, filePath);
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: $"تم تصدير تقرير الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} بصيغة PDF",
                        newValues: new
                        {
                            ExportType = "PDF",
                            RowCount = 1,
                            Scope = $"شكوى واحدة ({CaseNumberHelper.GetDisplayNumber(fullCase)})",
                            FileName = Path.GetFileName(filePath)
                        },
                        caseId: fullCase.Id,
                        actorId: App.CurrentUser?.Id);
                }
                _notificationService?.ShowSuccess(
                    "تم تصدير تقرير PDF بنجاح",
                    $"تم حفظ تقرير الشكوى رقم {CaseNumberHelper.GetDisplayNumber(fullCase)} في:\n{filePath}");
            }
            catch (IOException ioEx)
            {
                var err = ExportIoErrorFormatter.Describe(ioEx, "ملف PDF", "Edge أو Adobe Reader");
                _notificationService?.ShowError(err.Title, err.Message, err.Hint);
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير تقرير الشكوى بصيغة PDF", ex);
            }
        }

        private async void ExportActiveCasesPdf_Click(object sender, RoutedEventArgs e)
        {
            // Snapshot exact displayed rows synchronously on the UI thread
            var displayedCases = ActiveCasesDataGrid?.Items.OfType<Case>().ToList() ?? new List<Case>();
            if (displayedCases.Count == 0)
            {
                _notificationService?.ShowWarning("لا توجد شكاوى نشطة معروضة حالياً لتصديرها إلى PDF");
                return;
            }

            var saveFileDialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "حفظ تقرير الشكاوى النشطة بصيغة PDF",
                Filter = "ملف PDF (*.pdf)|*.pdf",
                DefaultExt = ".pdf",
                AddExtension = true,
                FileName = $"تقرير_الشكاوى_النشطة_{DateTime.Now:yyyyMMdd_HHmmss}"
            };

            if (saveFileDialog.ShowDialog(this) != true)
            {
                return;
            }

            var filePath = EnsurePdfExtension(saveFileDialog.FileName);
            try
            {
                using (BusyScope.Enter(ExportActiveCasesPdfMenuItem))
                {
                    await _pdfReportService.GenerateFilteredCasesSummaryReportAsync(
                        displayedCases,
                        filePath,
                        reportTitle: "تقرير ملخص الشكاوى النشطة",
                        filterSummary: "الشكاوى النشطة (غير محلولة وغير مغلقة)");
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: $"تم تصدير تقرير الشكاوى النشطة ({displayedCases.Count} شكوى) بصيغة PDF",
                        newValues: new
                        {
                            ExportType = "PDF",
                            RowCount = displayedCases.Count,
                            Scope = "الشكاوى النشطة",
                            FileName = Path.GetFileName(filePath)
                        },
                        actorId: App.CurrentUser?.Id);
                }
                _notificationService?.ShowSuccess(
                    "تم تصدير تقرير PDF بنجاح",
                    $"تم تصدير {displayedCases.Count} شكوى إلى:\n{filePath}");
            }
            catch (IOException ioEx)
            {
                var err = ExportIoErrorFormatter.Describe(ioEx, "ملف PDF", "Edge أو Adobe Reader");
                _notificationService?.ShowError(err.Title, err.Message, err.Hint);
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير تقرير الشكاوى النشطة بصيغة PDF", ex);
            }
        }

        private async void ExportCorrespondencesPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                List<Correspondence> correspondences;
                using (BusyScope.Enter(ExportCorrespondencesPdfMenuItem))
                {
                    correspondences = (await _correspondenceService.GetAllCorrespondencesAsync()).ToList();
                }

                if (correspondences.Count == 0)
                {
                    _notificationService?.ShowWarning("لا توجد مراسلات مسجلة في النظام لتصديرها إلى PDF");
                    return;
                }

                var saveFileDialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title = "حفظ تقرير المراسلات بصيغة PDF",
                    Filter = "ملف PDF (*.pdf)|*.pdf",
                    DefaultExt = ".pdf",
                    AddExtension = true,
                    FileName = $"تقرير_المراسلات_{DateTime.Now:yyyyMMdd_HHmmss}"
                };

                if (saveFileDialog.ShowDialog(this) != true)
                {
                    return;
                }

                var filePath = EnsurePdfExtension(saveFileDialog.FileName);

                using (BusyScope.Enter(ExportCorrespondencesPdfMenuItem))
                {
                    await _pdfReportService.GenerateCorrespondenceReportAsync(
                        correspondences,
                        filePath,
                        reportTitle: "تقرير جميع المراسلات");
                    await _caseService.LogSystemAuditAsync(
                        actionType: "تصدير بيانات",
                        actionDescription: $"تم تصدير تقرير جميع المراسلات ({correspondences.Count} مراسلة) بصيغة PDF",
                        newValues: new
                        {
                            ExportType = "PDF",
                            RowCount = correspondences.Count,
                            Scope = "جميع المراسلات",
                            FileName = Path.GetFileName(filePath)
                        },
                        actorId: App.CurrentUser?.Id);
                }
                _notificationService?.ShowSuccess(
                    "تم تصدير تقرير المراسلات بنجاح",
                    $"تم تصدير {correspondences.Count} مراسلة إلى:\n{filePath}");
            }
            catch (IOException ioEx)
            {
                var err = ExportIoErrorFormatter.Describe(ioEx, "ملف PDF", "Edge أو Adobe Reader");
                _notificationService?.ShowError(err.Title, err.Message, err.Hint);
            }
            catch (Exception ex)
            {
                _notificationService?.ShowFileError("تصدير تقرير المراسلات بصيغة PDF", ex);
            }
        }

        private void Help_Click(object sender, RoutedEventArgs e)
        {
            var helpMessage = @"دليل استخدام النظام:

1. إدارة الشكاوى: عرض وإدارة جميع شكاوى العملاء
2. البحث المتقدم: البحث في الشكاوى بمعايير متعددة
3. إدارة الموظفين: إضافة وتعديل وحذف الموظفين
4. الإعدادات: تكوين النظام والنسخ الاحتياطي

للحصول على مساعدة إضافية، يرجى التواصل مع مدير النظام.";

            WpfMessageBox.Show(helpMessage, "دليل الاستخدام", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            var currentYear = DateTime.Now.Year.ToString(CultureInfo.InvariantCulture);
            var version = AppVersionHelper.GetDisplayVersion();
            var aboutMessage = $@"نظام إدارة شكاوى العملاء
الإصدار: {version}
المطور: مصطفى اسماعيل
التاريخ: {currentYear}

هذا النظام مصمم لإدارة شكاوى العملاء وتتبعها بكفاءة.";

            WpfMessageBox.Show(aboutMessage, "حول النظام", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }
}
