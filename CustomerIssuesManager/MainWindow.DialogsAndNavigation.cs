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
        // Navigation, CRUD & Modal Dialog Handlers
        // ============================================================
        private async void AddButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!await ConfirmUnsavedChangesBeforeNavigationAsync()) return;

                var caseDetailWindow = _serviceProvider.GetRequiredService<CaseDetailWindow>();
                caseDetailWindow.Owner = this;
                var saved = caseDetailWindow.ShowDialog() == true;
                var createdCase = caseDetailWindow.SavedCase;
                if (saved || createdCase != null || caseDetailWindow.CreatedCases.Count > 0)
                {
                    await RefreshCasesPreservingFiltersAsync(StatusAdded, selectCaseId: createdCase?.Id);
                    if (createdCase != null)
                    {
                        var count = Math.Max(1, caseDetailWindow.CreatedCases.Count);
                        var msg = count > 1
                            ? $"تم إضافة {count} شكاوى جديدة وفتح آخر شكوى في المحرر."
                            : $"تم إضافة الشكوى الجديدة ({CaseNumberHelper.GetDisplayNumber(createdCase)}) وفتحها للمتابعة.";
                        _notificationService.ShowSuccess(msg);
                    }
                }
            }
            catch (Exception ex)
            {
                SetStatus(StatusReady);
                _notificationService.ShowDatabaseError("إضافة شكوى جديدة", ex);
            }
        }

        private async void DeleteButton_Click(object sender, RoutedEventArgs e)
        {
            if (_editorViewModel.IsDeleting) return;

            if (_editorViewModel.SelectedCase == null)
            {
                _notificationService.ShowWarning("يرجى تحديد شكوى للحذف");
                return;
            }

            if (!TryGetCurrentUserId(out int currentUserId)) return;

            _editorViewModel.IsDeleting = true;
            try
            {
                var targetCase = _editorViewModel.SelectedCase;
                var confirmed = ArabicConfirmDialog.Confirm(
                    this,
                    "تأكيد نقل الشكوى إلى سلة المحذوفات",
                    $"هل تريد نقل الشكوى رقم '{CaseNumberHelper.GetDisplayNumber(targetCase)}' الخاصة بالعميل '{targetCase.CustomerName}' إلى سلة المحذوفات؟\n\n" +
                    "• ستختفي الشكوى من القوائم النشطة والتقارير، مع الاحتفاظ بملفات مرفقاتها سليمة على الجهاز حتى يتم حذفها نهائياً.\n" +
                    "• يمكن لمدير النظام استرجاعها لاحقاً من سلة المحذوفات، ولن يُعاد استخدام رقم الشكوى أبداً.",
                    confirmButtonText: "نعم، نقل لسلة المحذوفات",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Warning,
                    isDestructive: true);

                if (confirmed)
                {
                    using (BusyScope.Enter(DeleteCaseMenuItem, SaveButton, RefreshButton))
                    await _loadingService.ExecuteWithLoadingAsync(async () =>
                    {
                        SetStatus(StatusDeleting);
                        try
                        {
                            await _editorViewModel.DeleteCaseAsync(targetCase.Id, currentUserId);
                            Interlocked.Increment(ref _selectCaseVersion);
                            _editorViewModel.ClearSelection();
                            SetCasesListSelectionSilently(null);
                            ClearCaseDisplay();
                            await RefreshCasesPreservingFiltersAsync(StatusDeleted);
                            await LoadPendingCorrespondencesCountAsync();
                            _notificationService.ShowSuccess("تم نقل الشكوى إلى سلة المحذوفات بنجاح");
                        }
                        catch (Exception ex)
                        {
                            SetStatus(StatusReady);
                            _notificationService.ShowDatabaseError("حذف الشكوى", ex);
                        }
                    }, "جاري نقل الشكوى إلى سلة المحذوفات...");
                }
            }
            finally
            {
                _editorViewModel.IsDeleting = false;
            }
        }

        private async void ManageEmployeesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<ManageEmployeesWindow>();
                window.Owner = this;
                window.ShowDialog();
                if (window.HasChanges && System.Windows.Application.Current is App currentApp)
                {
                    await currentApp.RefreshEmployeesAcrossOpenWindowsAsync();
                }
                else
                {
                    await LoadEmployeesAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة إدارة الموظفين", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private async void ManageCategoriesButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<ManageCategoriesWindow>();
                window.Owner = this;
                window.ShowDialog();

                if (window.HasChanges)
                {
                    if (System.Windows.Application.Current is App currentApp)
                    {
                        await currentApp.RefreshCategoriesAcrossOpenWindowsAsync();
                    }
                    else
                    {
                        await RefreshCategoriesAfterManagementAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة إدارة التصنيفات", ex.Message, "حاول مرة أخرى");
            }
        }

        private async void ManageLookupsButton_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<ManageLookupsWindow>();
                window.Owner = this;
                window.ShowDialog();

                if (window.HasChanges)
                {
                    if (System.Windows.Application.Current is App currentApp)
                    {
                        await currentApp.RefreshLookupsAcrossOpenWindowsAsync();
                    }
                    else
                    {
                        await RefreshLookupsAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة إدارة القوائم المرجعية", ex.Message, "حاول مرة أخرى");
            }
        }

        private void AuditLogMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<AuditLogWindow>();
                window.Owner = this;
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة سجل التدقيق العام", ex.Message, "حاول مرة أخرى");
            }
        }

        private async void RecycleBinMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<RecycleBinWindow>();
                window.Owner = this;
                window.ShowDialog();

                if (window.HasChanges)
                {
                    await RefreshAfterRecycleBinChangesAsync();
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح سلة المحذوفات", ex.Message, "حاول مرة أخرى");
            }
        }

        private void OpenSelectedCaseAuditDetails()
        {
            var selectedLog = AuditLogPanel.SelectedAuditLog;
            if (selectedLog == null)
            {
                _notificationService.ShowWarning("يرجى اختيار حركة من سجل التدقيق أولاً لعرض تفاصيلها");
                return;
            }

            var caseLabel = _editorViewModel.SelectedCase != null
                ? $"شكوى {CaseNumberHelper.GetDisplayNumber(_editorViewModel.SelectedCase)}"
                : null;

            var dialog = new AuditLogDetailsDialog(selectedLog, caseLabel) { Owner = this };
            dialog.ShowDialog();
        }

        private void ChangePassword_Click(object sender, RoutedEventArgs e)
        {
            var currentUser = _currentUserSession?.CurrentUser ?? App.CurrentUser;
            if (currentUser == null) return;

            try
            {
                var dialog = new ChangePasswordDialog(
                    _serviceProvider.GetRequiredService<IAuthService>(),
                    _serviceProvider.GetRequiredService<IPasswordHasher>(),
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
                    _notificationService.ShowSuccess("تم تغيير كلمة المرور بنجاح");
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

        private void BackToDashboard_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosingInProgress) return;
            _isNavigatingToDashboard = true;
            _shutdownAfterClose = false;
            this.Close();
        }

        private void Exit_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosingInProgress) return;
            _shutdownAfterClose = true;
            _isNavigatingToDashboard = false;
            this.Close();
        }

        private void ShortcutsButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                new ShortcutsWindow { Owner = this }.ShowDialog();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة الاختصارات", ex.Message);
            }
        }

        private void HelpGuide_Click(object sender, RoutedEventArgs e)
        {
            const string helpText = @"دليل استخدام النظام

الوظائف الأساسية:
• إضافة شكوى جديدة: Ctrl+N
• حفظ التغييرات: Ctrl+S
• حذف الشكوى: Ctrl+Delete (خارج حقول الكتابة)
• تحديث البيانات: F5
• التركيز على البحث السريع: Ctrl+F
• التنقل بين الشكاوى: Ctrl+↑ / Ctrl+↓
• مسح التحديد: Esc

البحث والفلترة:
• استخدم حقل البحث السريع للبحث برقم الشكوى أو اسم العميل أو رقم المشترك (بشرطات أو بدون)
• افتح «فلاتر متقدمة» لتصفية القائمة حسب الحالة والتصنيف والأولوية والسنة والموظف المسؤول
• يمكنك فتح «المزيد ← اختصارات لوحة المفاتيح» في أي وقت لعرض كل الاختصارات الفعّالة.

هل تريد فتح نافذة اختصارات لوحة المفاتيح الآن؟";

            if (ArabicConfirmDialog.Confirm(
                this,
                "دليل الاستخدام",
                helpText,
                confirmButtonText: "فتح الاختصارات",
                cancelButtonText: "إغلاق",
                tone: ArabicConfirmTone.Info,
                isDestructive: false))
            {
                ShortcutsButton_Click(sender, e);
            }
        }

        private void Diagnostic_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureAdminOrShowDenied()) return;
            try
            {
                var window = _serviceProvider.GetRequiredService<DiagnosticWindow>();
                window.Owner = this;
                window.Show();
            }
            catch (Exception ex)
            {
                _notificationService.ShowError("فشل في فتح نافذة التشخيص", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
            }
        }

        private void About_Click(object sender, RoutedEventArgs e)
        {
            var version = AppVersionHelper.GetDisplayVersion();
            var aboutText = $@"نظام إدارة شكاوى العملاء

الإصدار: {version}
المطور: مصطفى اسماعيل

المميزات:
• إدارة ومتابعة شكاوى العملاء والمرفقات والمراسلات
• ترقيم سنوي تلقائي للمراسلات وسجل تدقيق شامل
• تصدير إلى Excel و CSV وتقارير PDF وطباعة مباشرة
• نسخ احتياطي واستعادة آمنة لقاعدة البيانات

تم التطوير باستخدام:
• .NET 10.0 / WPF
• Entity Framework Core & SQLite";

            WpfMessageBox.Show(aboutText, "حول النظام", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private static string? GetComboBoxSelectedText(System.Windows.Controls.ComboBox? comboBox)
        {
            if (comboBox?.SelectedItem == null) return null;
            if (comboBox.SelectedItem is string str) return str;
            if (comboBox.SelectedItem is ComboBoxItem item) return item.Content?.ToString();
            return comboBox.SelectedItem.ToString();
        }

        private void HeaderCaseNumberButton_Click(object sender, RoutedEventArgs e)
        {
            var caseNumber = _editorViewModel.SelectedCase?.CaseNumber?.Trim();
            if (string.IsNullOrWhiteSpace(caseNumber)) return;

            try
            {
                if (Services.ClipboardHelper.TrySetText(caseNumber, out var clipboardError))
                {
                    _notificationService.ShowSuccess("تم النسخ", $"تم نسخ رقم الشكوى: {caseNumber}");
                }
                else
                {
                    _notificationService.ShowWarning("تعذر النسخ إلى الحافظة", clipboardError ?? "تعذر نسخ رقم الشكوى إلى الحافظة.");
                }
            }
            catch (Exception ex)
            {
                _notificationService.ShowWarning("تعذر النسخ إلى الحافظة", ex.Message);
            }
        }


        // ============================================================
        // Case Card, Quick Actions & Window Lifecycle
        // ============================================================
        private async void CaseCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (sender is Border border && border.DataContext is CaseListItem caseItem)
            {
                e.Handled = true;
                try
                {
                    await SwitchToCaseAsync(caseItem.Id);
                }
                catch (Exception ex)
                {
                    _notificationService.ShowError("خطأ في تحميل بيانات الشكوى", ex.Message);
                }
            }
        }

        private async void QuickView_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button && button.Tag is int caseId)
            {
                try
                {
                    await SwitchToCaseAsync(caseId);
                    if (_editorViewModel.SelectedCase?.Id == caseId)
                    {
                        _notificationService.ShowInfo("تم عرض تفاصيل الشكوى");
                    }
                }
                catch (Exception ex)
                {
                    _notificationService.ShowError("خطأ في عرض تفاصيل الشكوى", ex.Message);
                }
            }
        }

        private async void QuickEdit_Click(object sender, RoutedEventArgs e)
        {
            if (sender is System.Windows.Controls.Button button && button.Tag is int caseId)
            {
                try
                {
                    await SwitchToCaseAsync(caseId);
                    if (_editorViewModel.SelectedCase?.Id != caseId) return;

                    var selectedCase = _editorViewModel.SelectedCase;

                    if (selectedCase != null)
                    {
                        var caseDetailWindow = new CaseDetailWindow(
                            _caseService,
                            _serviceProvider.GetRequiredService<IEmployeeService>(),
                            _attachmentsViewModel.FileManager,
                            selectedCase,
                            _serviceProvider.GetService<ISettingsService>(),
                            lookupManagementService: _lookupManagementService,
                            meterFaultService: _serviceProvider.GetService<ICaseMeterFaultService>(),
                            technicalDetailsService: _serviceProvider.GetService<ICaseTechnicalDetailsService>())
                        {
                            Owner = this
                        };

                        var saved = caseDetailWindow.ShowDialog() == true;
                        if (saved || caseDetailWindow.HasChildChanges)
                        {
                            await RefreshCasesPreservingFiltersAsync(StatusSaved, selectCaseId: caseId);
                        }
                    }
                }
                catch (Exception ex)
                {
                    SetStatus(StatusReady);
                    _notificationService.ShowError("فشل في فتح نافذة التعديل", ex.Message, "تأكد من أن النافذة متاحة وحاول مرة أخرى");
                }
            }
        }

    }
}
