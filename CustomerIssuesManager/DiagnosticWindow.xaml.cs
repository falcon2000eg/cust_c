using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Input;
using WpfKeyEventArgs = System.Windows.Input.KeyEventArgs;
using WpfMessageBox = System.Windows.MessageBox;

namespace CustomerIssuesManager
{
    public partial class DiagnosticWindow : Window
    {
        private readonly IServiceProvider _serviceProvider;
        private readonly ICurrentUserSession? _currentUserSession;
        private readonly StringBuilder _logBuilder;
        private bool _isClosingDueToDemotion;

        public DiagnosticWindow(IServiceProvider serviceProvider)
        {
            InitializeComponent();
            _serviceProvider = serviceProvider;
            _currentUserSession = serviceProvider.GetService<ICurrentUserSession>();
            _logBuilder = new StringBuilder();

            if (_currentUserSession != null)
            {
                _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
            }

            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += DiagnosticWindow_Loaded;
            Closed += DiagnosticWindow_Closed;
            PreviewKeyDown += DiagnosticWindow_PreviewKeyDown;

            LogMessage("🔍 تم فتح نافذة التشخيص");
            LogMessage($"⏰ الوقت: {DateDisplayFormatter.FormatDateTimeWithSeconds(DateTime.Now)}");
            LogMessage("📋 اضغط على أحد أزرار الاختبار بالأسفل لفحص قاعدة البيانات أو الخدمات.");
            LogMessage(string.Empty);
        }

        private bool IsCurrentUserAdmin()
        {
            return _currentUserSession?.IsAdmin ?? EmployeeRoles.IsAdmin(App.CurrentUser?.Role);
        }

        private void DiagnosticWindow_Closed(object? sender, EventArgs e)
        {
            if (_currentUserSession != null)
            {
                _currentUserSession.SessionChanged -= CurrentUserSession_SessionChanged;
            }
        }

        private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
        {
            if (IsCurrentUserAdmin())
            {
                return;
            }

            void CloseOnDemotion()
            {
                if (_isClosingDueToDemotion || !IsLoaded)
                {
                    return;
                }

                _isClosingDueToDemotion = true;
                Close();
            }

            if (Dispatcher.CheckAccess())
            {
                CloseOnDemotion();
            }
            else
            {
                Dispatcher.BeginInvoke((Action)CloseOnDemotion);
            }
        }

        private void DiagnosticWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (!IsCurrentUserAdmin())
            {
                WpfMessageBox.Show(
                    CurrentUserSession.AdminOnlyErrorMessage,
                    "صلاحيات غير كافية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                Close();
                return;
            }

            WindowBoundsHelper.ClampToWorkArea(this);
        }

        private void DiagnosticWindow_PreviewKeyDown(object sender, WpfKeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }

        private void LogMessage(string message)
        {
            var timestamp = DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
            var logEntry = string.IsNullOrEmpty(message) ? string.Empty : $"[{timestamp}] {message}";

            _logBuilder.AppendLine(logEntry);

            Dispatcher.Invoke(() =>
            {
                LogTextBox.AppendText(logEntry + Environment.NewLine);
                LogTextBox.ScrollToEnd();
            });
        }

        private async void TestDatabaseButton_Click(object sender, RoutedEventArgs e)
        {
            LogMessage("🔍 بدء اختبار قاعدة البيانات...");

            using var _ = BusyScope.Enter(TestDatabaseButton, TestServicesButton);
            try
            {
                var contextFactory = _serviceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                await using var context = await contextFactory.CreateDbContextAsync();

                LogMessage("📊 جاري التحقق من الاتصال بقاعدة البيانات...");
                var canConnect = await context.Database.CanConnectAsync();
                if (!canConnect)
                {
                    LogMessage("❌ تعذر الاتصال بقاعدة البيانات.");
                    return;
                }
                LogMessage("✅ تم الاتصال بقاعدة البيانات بنجاح");

                LogMessage("📋 جاري قراءة إحصائيات الجداول...");
                var caseCount = await context.Cases.AsNoTracking().CountAsync();
                LogMessage($"✅ عدد المشاكل المسجلة: {caseCount}");

                var categoryCount = await context.IssueCategories.AsNoTracking().CountAsync();
                LogMessage($"✅ عدد التصنيفات: {categoryCount}");

                var employeeCount = await context.Employees.AsNoTracking().CountAsync();
                LogMessage($"✅ عدد الموظفين: {employeeCount}");

                LogMessage("🎉 اكتمل اختبار قاعدة البيانات بنجاح");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ خطأ في اختبار قاعدة البيانات: {ex.Message}");
            }
        }

        private async void TestServicesButton_Click(object sender, RoutedEventArgs e)
        {
            LogMessage("🔍 بدء اختبار الخدمات...");

            using var busy = BusyScope.Enter(TestDatabaseButton, TestServicesButton);
            try
            {
                using var scope = _serviceProvider.CreateScope();

                LogMessage("📋 اختبار خدمة المشاكل...");
                var caseService = scope.ServiceProvider.GetRequiredService<ICaseService>();
                var cases = await caseService.GetAllCasesAsync();
                LogMessage($"✅ تم تحميل {cases.Count()} مشكلة بنجاح");

                LogMessage("🔐 اختبار خدمة المصادقة...");
                _ = scope.ServiceProvider.GetRequiredService<IAuthService>();
                LogMessage("✅ خدمة المصادقة جاهزة");

                LogMessage("👥 اختبار خدمة الموظفين...");
                var employeeService = scope.ServiceProvider.GetRequiredService<IEmployeeService>();
                var employees = await employeeService.GetAllEmployeesAsync();
                LogMessage($"✅ تم تحميل {employees.Count()} موظف بنجاح");

                LogMessage("💾 اختبار خدمة النسخ الاحتياطي...");
                _ = scope.ServiceProvider.GetRequiredService<IBackupService>();
                LogMessage("✅ خدمة النسخ الاحتياطي جاهزة");

                LogMessage("🎉 اكتمل اختبار جميع الخدمات بنجاح");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ خطأ في اختبار الخدمات: {ex.Message}");
            }
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            _logBuilder.Clear();
            LogTextBox.Clear();
            LogMessage("🧹 تم مسح السجل");
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Windows.Clipboard.SetText(_logBuilder.ToString());
                LogMessage("📋 تم نسخ السجل إلى الحافظة");
            }
            catch (Exception ex)
            {
                LogMessage($"❌ تعذر نسخ السجل: {ex.Message}");
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
