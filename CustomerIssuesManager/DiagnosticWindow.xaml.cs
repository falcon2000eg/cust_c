using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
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
        private readonly ILoggingService? _loggingService;
        private readonly StringBuilder _logBuilder;
        private bool _isClosingDueToDemotion;

        public DiagnosticWindow(IServiceProvider serviceProvider)
            : this(serviceProvider, testResources: null)
        {
        }

        internal DiagnosticWindow(IServiceProvider serviceProvider, ResourceDictionary? testResources)
        {
            if (testResources != null)
            {
                Resources.MergedDictionaries.Add(testResources);
            }

            using (StaTestResourceContext.Push(testResources))
            {
                InitializeComponent();
            }

            _serviceProvider = serviceProvider;
            _currentUserSession = serviceProvider.GetService<ICurrentUserSession>();
            _loggingService = serviceProvider.GetService<ILoggingService>();
            _logBuilder = new StringBuilder();

            if (_currentUserSession != null)
            {
                _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
            }

            SourceInitialized += (_, _) => WindowBoundsHelper.ClampToWorkArea(this);
            Loaded += DiagnosticWindow_Loaded;
            Closed += DiagnosticWindow_Closed;
            PreviewKeyDown += DiagnosticWindow_PreviewKeyDown;

            LoadStoragePathsSummary();

            LogMessage("[معلومة] تم فتح نافذة التشخيص");
            LogMessage($"[معلومة] إصدار البرنامج: {AppVersionHelper.GetDisplayVersion()}");
            LogMessage($"[معلومة] الوقت: {DateDisplayFormatter.FormatDateTimeWithSeconds(DateTime.Now)}");
            LogMessage($"[معلومة] وضع التخزين: {DatabasePathResolver.StorageModeDisplayName}");
            LogMessage($"[معلومة] مجلد البيانات الرئيسي: {DatabasePathResolver.DataRootPath}");
            LogMessage("[معلومة] اضغط على أحد أزرار الاختبار بالأسفل لفحص قاعدة البيانات أو الخدمات.");
            LogMessage(string.Empty);
        }

        private void LoadStoragePathsSummary()
        {
            var settingsService = _serviceProvider.GetService<ISettingsService>();
            var fileManagerService = _serviceProvider.GetService<IFileManagerService>();
            var backupService = _serviceProvider.GetService<IBackupService>();

            StorageModeTextBox.Text = DatabasePathResolver.StorageModeDisplayName;
            DataRootPathTextBox.Text = DatabasePathResolver.DataRootPath;
            DatabasePathTextBox.Text = DatabasePathResolver.ResolveDatabasePath(settingsService?.GetDatabasePath());
            AttachmentsPathTextBox.Text = fileManagerService?.GetManagedAttachmentsBasePath()
                ?? DatabasePathResolver.AttachmentsPath;
            BackupsPathTextBox.Text = backupService?.GetBackupDirectory()
                ?? DatabasePathResolver.BackupsPath;
            LogsPathTextBox.Text = ResolveLogsDirectory();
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
            LogMessage("[معلومة] بدء اختبار قاعدة البيانات...");

            using var _ = BusyScope.Enter(TestDatabaseButton, TestServicesButton);
            try
            {
                var contextFactory = _serviceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
                await using var context = await contextFactory.CreateDbContextAsync();

                LogMessage("[معلومة] جاري التحقق من الاتصال بقاعدة البيانات...");
                var canConnect = await context.Database.CanConnectAsync();
                if (!canConnect)
                {
                    LogMessage("[خطأ] تعذر الاتصال بقاعدة البيانات.");
                    return;
                }
                LogMessage("[نجاح] تم الاتصال بقاعدة البيانات بنجاح");

                LogMessage("[معلومة] جاري قراءة إحصائيات الجداول...");
                var caseCount = await context.Cases.AsNoTracking().CountAsync();
                LogMessage($"[نجاح] عدد الشكاوى المسجلة: {caseCount}");

                var categoryCount = await context.IssueCategories.AsNoTracking().CountAsync();
                LogMessage($"[نجاح] عدد التصنيفات: {categoryCount}");

                var employeeCount = await context.Employees.AsNoTracking().CountAsync();
                LogMessage($"[نجاح] عدد الموظفين: {employeeCount}");

                LogMessage("[نجاح] اكتمل اختبار قاعدة البيانات بنجاح");
            }
            catch (Exception ex)
            {
                LogMessage($"[خطأ] خطأ في اختبار قاعدة البيانات: {ex.Message}");
            }
        }

        private async void TestServicesButton_Click(object sender, RoutedEventArgs e)
        {
            LogMessage("[معلومة] بدء اختبار الخدمات...");

            using var busy = BusyScope.Enter(TestDatabaseButton, TestServicesButton);
            try
            {
                using var scope = _serviceProvider.CreateScope();

                LogMessage("[معلومة] اختبار خدمة الشكاوى...");
                var caseService = scope.ServiceProvider.GetRequiredService<ICaseService>();
                var stats = await caseService.GetCaseStatisticsAsync();
                LogMessage($"[نجاح] تم التحقق من {stats.TotalCases} شكوى بنجاح");

                LogMessage("[معلومة] اختبار خدمة المصادقة...");
                _ = scope.ServiceProvider.GetRequiredService<IAuthService>();
                LogMessage("[نجاح] خدمة المصادقة جاهزة");

                LogMessage("[معلومة] اختبار خدمة الموظفين...");
                var employeeService = scope.ServiceProvider.GetRequiredService<IEmployeeService>();
                var employees = await employeeService.GetAllEmployeesAsync();
                LogMessage($"[نجاح] تم تحميل {employees.Count()} موظف بنجاح");

                LogMessage("[معلومة] اختبار خدمة النسخ الاحتياطي...");
                _ = scope.ServiceProvider.GetRequiredService<IBackupService>();
                LogMessage("[نجاح] خدمة النسخ الاحتياطي جاهزة");

                LogMessage("[نجاح] اكتمل اختبار جميع الخدمات بنجاح");
            }
            catch (Exception ex)
            {
                LogMessage($"[خطأ] خطأ في اختبار الخدمات: {ex.Message}");
            }
        }

        private void ClearButton_Click(object sender, RoutedEventArgs e)
        {
            _logBuilder.Clear();
            LogTextBox.Clear();
            LogMessage("[معلومة] تم مسح السجل");
        }

        private void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Services.ClipboardHelper.TrySetText(_logBuilder.ToString(), out var clipboardError))
                {
                    LogMessage("[نجاح] تم نسخ السجل إلى الحافظة");
                }
                else
                {
                    LogMessage($"[تنبيه] {clipboardError ?? "تعذر نسخ السجل إلى الحافظة."}");
                }
            }
            catch (Exception ex)
            {
                LogMessage($"[خطأ] تعذر نسخ السجل: {ex.Message}");
            }
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private string ResolveLogsDirectory()
        {
            return _loggingService?.LogDirectory ?? DatabasePathResolver.LogsPath;
        }

        private void OpenDataFolderButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dataRoot = DatabasePathResolver.DataRootPath;
                Directory.CreateDirectory(dataRoot);
                Process.Start(new ProcessStartInfo
                {
                    FileName = dataRoot,
                    UseShellExecute = true
                });
                LogMessage($"[معلومة] تم فتح مجلد البيانات الرئيسي: {dataRoot}");
            }
            catch (Exception ex)
            {
                LogMessage($"[خطأ] تعذر فتح مجلد البيانات: {ex.Message}");
                WpfMessageBox.Show(
                    $"تعذر فتح مجلد البيانات في مستكشف الملفات:\n{ex.Message}",
                    "خطأ في فتح المجلد",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private string ResolveTodayLogFilePath()
        {
            return _loggingService?.GetCurrentLogFilePath()
                ?? Path.Combine(ResolveLogsDirectory(), $"app_{DateTime.Now:yyyy-MM-dd}.log");
        }

        private void ViewTodayLogButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var logPath = ResolveTodayLogFilePath();
                if (!File.Exists(logPath))
                {
                    LogMessage($"[معلومة] لا يوجد ملف سجل لليوم بعد في المسار: {logPath}");
                    return;
                }

                string content;
                using (var stream = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var reader = new StreamReader(stream, Encoding.UTF8))
                {
                    content = reader.ReadToEnd();
                }

                LogMessage($"[معلومة] --- بداية سجل اليوم ({Path.GetFileName(logPath)}) ---");
                if (string.IsNullOrWhiteSpace(content))
                {
                    LogMessage("(ملف السجل فارغ حالياً)");
                }
                else
                {
                    // Display last 200 lines to keep the diagnostic viewer responsive
                    var lines = content.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                    var tail = lines.Length > 200 ? lines.Skip(lines.Length - 200) : lines;
                    if (lines.Length > 200)
                    {
                        LogMessage($"(تم عرض آخر 200 سطر من إجمالي {lines.Length} سطر)");
                    }

                    foreach (var line in tail)
                    {
                        _logBuilder.AppendLine(line);
                    }

                    Dispatcher.Invoke(() =>
                    {
                        LogTextBox.AppendText(string.Join(Environment.NewLine, tail) + Environment.NewLine);
                        LogTextBox.ScrollToEnd();
                    });
                }

                LogMessage("[معلومة] --- نهاية سجل اليوم ---");
            }
            catch (Exception ex)
            {
                LogMessage($"[خطأ] تعذر قراءة ملف سجل اليوم: {ex.Message}");
            }
        }

        private void OpenLogsFolderButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var logsDir = ResolveLogsDirectory();
                Directory.CreateDirectory(logsDir);
                Process.Start(new ProcessStartInfo
                {
                    FileName = logsDir,
                    UseShellExecute = true
                });
                LogMessage($"[معلومة] تم فتح مجلد السجلات: {logsDir}");
            }
            catch (Exception ex)
            {
                LogMessage($"[خطأ] تعذر فتح مجلد السجلات: {ex.Message}");
                WpfMessageBox.Show(
                    $"تعذر فتح مجلد السجلات:\n{ex.Message}",
                    "خطأ",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }
    }
}
