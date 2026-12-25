using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Infrastructure;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using WpfApplication = System.Windows.Application;

namespace CustomerIssuesManager;

public partial class App : WpfApplication
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ICurrentUserSession _currentUserSession;
    private int _handlingUnhandledException;
    private bool _isSwitchingUser;

    public static Employee? CurrentUser { get; private set; }
    public IServiceProvider Services => _serviceProvider;

    public App()
    {
        // Keep explicit shutdown during startup/splash/auth transitions; restored to OnLastWindowClose once Dashboard opens
        this.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Add global exception handling (single subscription)
        this.DispatcherUnhandledException += App_DispatcherUnhandledException;

        IServiceCollection services = new ServiceCollection();

        // Register Core Security & Session Singletons first
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ICurrentUserSession, CurrentUserSession>();

        // Register Core Singleton Configuration, Logging, and Settings Services BEFORE DbContextFactory
        // (avoids captive-dependency issues when resolving ISettingsService inside AddDbContextFactory)
        services.AddSingleton<IConfigurationService, ConfigurationService>();
        services.AddSingleton<ILoggingService, LoggingService>();
        services.AddSingleton<ISettingsService>(provider =>
            new SettingsService(provider.GetRequiredService<ICurrentUserSession>()));

        // Register IDbContextFactory<AppDbContext> using the unified DatabasePathResolver path
        // so every operation runs inside a short-lived DbContext instead of a shared session-wide instance
        services.AddDbContextFactory<AppDbContext>((serviceProvider, options) =>
        {
            var settingsService = serviceProvider.GetRequiredService<ISettingsService>();
            var databasePath = DatabasePathResolver.ResolveDatabasePath(settingsService.GetDatabasePath());
            DatabasePathResolver.EnsureDatabaseDirectoryExists(databasePath);
            options.UseSqlite(DatabasePathResolver.BuildConnectionString(databasePath));
        });

        // Initialize QuestPDF Community License (personal use)
        QuestPDF.Settings.License = LicenseType.Community;

        // Register File Manager as Singleton before CaseService so CaseService receives it via DI
        services.AddSingleton<IFileManagerService>(provider =>
            new FileManagerService(provider.GetRequiredService<ISettingsService>()));

        // Register Stateless Factory-Backed Services as Singletons (explicitly binding to IDbContextFactory<AppDbContext>)
        services.AddSingleton<ICaseService>(provider =>
            new CaseService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<IFileManagerService>()));
        services.AddSingleton<IAuthService>(provider =>
            new AuthService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<IPasswordHasher>(),
                provider.GetRequiredService<ICurrentUserSession>()));
        services.AddSingleton<IEmployeeService>(provider =>
            new EmployeeService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>()));
        services.AddSingleton<IBackupService>(provider =>
            new BackupService(
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetService<ILoggingService>()));
        services.AddSingleton<IDatabaseMigrationService>(provider =>
            new DatabaseMigrationService(
                provider.GetRequiredService<IBackupService>(),
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetService<ILoggingService>()));
        services.AddSingleton<IDatabaseMaintenanceService>(provider =>
            new DatabaseMaintenanceService(
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetRequiredService<IBackupService>(),
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetService<ILoggingService>()));
        services.AddSingleton<IPrintService, PrintService>();
        services.AddSingleton<IPdfReportService, PdfReportService>();

        // Register Windows with factories to resolve dependencies
        services.AddTransient<MainWindow>(provider =>
            new MainWindow(
                provider.GetRequiredService<ICaseService>(),
                provider
            ));
        services.AddTransient<LoginWindow>(provider =>
            new LoginWindow(
                provider,
                provider.GetRequiredService<IAuthService>(),
                provider.GetRequiredService<IPasswordHasher>()
            ));
        services.AddTransient<InitialAdminSetupDialog>(provider =>
            new InitialAdminSetupDialog(
                provider.GetRequiredService<IAuthService>(),
                provider.GetRequiredService<IPasswordHasher>()
            ));
        services.AddTransient<CaseDetailWindow>();
        services.AddTransient<DashboardWindow>();
        services.AddTransient<AllCasesWindow>();
        services.AddTransient<ManageEmployeesWindow>();
        services.AddTransient<SettingsWindow>(provider =>
            new SettingsWindow(
                provider.GetRequiredService<IBackupService>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetRequiredService<IDatabaseMaintenanceService>(),
                provider
            ));
        services.AddTransient<AdvancedSearchWindow>();
        services.AddTransient<PrintPreviewWindow>();
        services.AddTransient<CorrespondenceDialog>();
        services.AddTransient<SplashScreen>();
        services.AddTransient<DiagnosticWindow>();

        _serviceProvider = services.BuildServiceProvider();
        _currentUserSession = _serviceProvider.GetRequiredService<ICurrentUserSession>();
        _currentUserSession.SessionChanged += (_, _) => CurrentUser = _currentUserSession.CurrentUser;
    }

    private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Prevent cascading modal dialogs if another UI/layout exception fires while handling or shutting down
        if (Interlocked.Exchange(ref _handlingUnhandledException, 1) == 1)
        {
            e.Handled = true;
            return;
        }

        e.Handled = true;
        bool isShuttingDown = false;

        try
        {
            System.Diagnostics.Debug.WriteLine($"Unhandled Exception: {e.Exception.Message}");
            System.Diagnostics.Debug.WriteLine($"Stack Trace: {e.Exception.StackTrace}");

            try
            {
                var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
                loggingService.LogError("Unhandled exception occurred", e.Exception);
            }
            catch
            {
                // If logging fails, just continue
            }

            System.Windows.MessageBox.Show(
                $"حدث خطأ غير متوقع:\n{e.Exception.Message}\n\nسيتم إغلاق التطبيق.",
                "خطأ في النظام",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);

            isShuttingDown = true;
            this.Shutdown();
        }
        catch
        {
            System.Windows.MessageBox.Show(
                "حدث خطأ خطير في النظام. سيتم إغلاق التطبيق.",
                "خطأ خطير",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
            isShuttingDown = true;
            this.Shutdown();
        }
        finally
        {
            if (!isShuttingDown)
            {
                Interlocked.Exchange(ref _handlingUnhandledException, 0);
            }
        }
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            base.OnStartup(e);

            var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
            var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();

            loggingService.LogInformation("Application starting...");

            var splash = _serviceProvider.GetRequiredService<SplashScreen>();
            splash.Show();

            try
            {
                if (settingsService.GetAutoBackup())
                {
                    splash.SetStatus("جاري إنشاء نسخة احتياطية...");
                    var backupService = _serviceProvider.GetRequiredService<IBackupService>();
                    await backupService.CreateAutomaticBackupAsync();
                    backupService.CleanupOldBackupsOnStartup();
                    loggingService.LogInformation("Automatic startup backup completed successfully");
                }
            }
            catch (Exception ex)
            {
                loggingService.LogError("Failed to create automatic startup backup", ex);
                // Continue startup even if backup fails
            }

            try
            {
                splash.SetStatus("جاري تهيئة وتحديث قاعدة البيانات...");
                var migrationService = _serviceProvider.GetRequiredService<IDatabaseMigrationService>();
                await migrationService.InitializeDatabaseAsync();

                loggingService.LogInformation("Database initialized successfully");
            }
            catch (Exception ex)
            {
                loggingService.LogError("Failed to initialize database", ex);
                splash.Close();
                System.Windows.MessageBox.Show(
                    $"فشل في تهيئة أو تحديث قاعدة البيانات:\n{ex.Message}\n\nيرجى التحقق من الصلاحيات وإعادة تشغيل التطبيق.",
                    "خطأ في قاعدة البيانات",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
                Shutdown();
                return;
            }

            splash.SetStatus("جاهز لبدء التشغيل...");
            await Task.Delay(1200);

            splash.Close();

            await ShowAuthFlowAsync();
            loggingService.LogInformation("Application started successfully");
        }
        catch (Exception ex)
        {
            try
            {
                var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
                loggingService.LogCritical("Application failed to start", ex);
            }
            catch
            {
                System.Diagnostics.Debug.WriteLine($"Critical error during startup: {ex.Message}");
            }

            System.Windows.MessageBox.Show(
                $"حدث خطأ أثناء بدء التطبيق:\n{ex.Message}",
                "خطأ في بدء التطبيق",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);

            Shutdown();
        }
    }

    public async Task ShowAuthFlowAsync()
    {
        this.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var authService = _serviceProvider.GetRequiredService<IAuthService>();
        if (!await authService.HasActiveAdminAsync())
        {
            var setupDialog = _serviceProvider.GetRequiredService<InitialAdminSetupDialog>();
            var setupResult = setupDialog.ShowDialog();
            if (setupResult != true)
            {
                Shutdown();
                return;
            }
        }

        var loginWindow = _serviceProvider.GetRequiredService<LoginWindow>();
        loginWindow.Show();
    }

    public void CompleteLoginAndOpenDashboard(Employee employee, Window loginWindow)
    {
        this.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SetCurrentUser(employee);

        var dashboardWindow = _serviceProvider.GetRequiredService<DashboardWindow>();
        dashboardWindow.Show();

        // Restore normal shutdown behavior once the new session window is open
        this.ShutdownMode = ShutdownMode.OnLastWindowClose;
        loginWindow.Close();
    }

    public async Task<bool> SwitchUserAsync()
    {
        if (_isSwitchingUser)
        {
            return false;
        }

        _isSwitchingUser = true;
        try
        {
            // Step 1: Resolve unsaved changes on any open MainWindow before closing anything
            var openMainWindows = Windows.OfType<MainWindow>().ToList();
            foreach (var mainWindow in openMainWindows)
            {
                var canProceed = await mainWindow.EnsureUnsavedChangesResolvedForSwitchAsync();
                if (!canProceed)
                {
                    return false;
                }
            }

            // Step 2: Switch to explicit shutdown before closing all open windows so WPF does not terminate the app
            this.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var openWindows = Windows.OfType<Window>().ToList();
            foreach (var window in openWindows)
            {
                switch (window)
                {
                    case MainWindow mainWindow:
                        mainWindow.PrepareForForceCloseWithoutShutdown();
                        break;
                    case DashboardWindow dashboardWindow:
                        dashboardWindow.PrepareForForceCloseWithoutShutdown();
                        break;
                }

                window.Close();
            }

            ClearCurrentUser();
            await ShowAuthFlowAsync();
            return true;
        }
        finally
        {
            _isSwitchingUser = false;
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        try
        {
            var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
            var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
            var backupService = _serviceProvider.GetRequiredService<IBackupService>();

            loggingService.LogInformation("Application shutting down...");

            if (settingsService.GetAutoBackup())
            {
                await backupService.CreateAutomaticBackupAsync();
            }

            loggingService.LogInformation("Application shutdown completed");
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Error during shutdown: {ex.Message}");
        }

        base.OnExit(e);
    }

    public static void SetCurrentUser(Employee employee)
    {
        if (WpfApplication.Current is App currentApp)
        {
            currentApp._currentUserSession.SetCurrentUser(employee);
            CurrentUser = currentApp._currentUserSession.CurrentUser;
        }
        else
        {
            CurrentUser = employee;
        }
    }

    public static void ClearCurrentUser()
    {
        if (WpfApplication.Current is App currentApp)
        {
            currentApp._currentUserSession.Clear();
        }

        CurrentUser = null;
    }

    public async Task<BackupRestoreResult> RestoreDatabaseAndRefreshAsync(string backupFilePath)
    {
        var backupService = _serviceProvider.GetRequiredService<IBackupService>();
        var migrationService = _serviceProvider.GetRequiredService<IDatabaseMigrationService>();
        var preparedMainWindows = new List<MainWindow>();
        var preparedForRestore = false;

        try
        {
            var result = await backupService.RestoreBackupAsync(
                backupFilePath,
                releaseConnectionsAsync: async () =>
                {
                    preparedForRestore = true;

                    var openMainWindows = await Dispatcher.InvokeAsync(() =>
                        WpfApplication.Current?.Windows.OfType<MainWindow>().ToList() ?? new List<MainWindow>());

                    foreach (var mainWindow in openMainWindows)
                    {
                        await mainWindow.PrepareForDatabaseRestoreAsync();
                        preparedMainWindows.Add(mainWindow);
                    }

                    SqliteConnection.ClearAllPools();
                },
                runPostRestoreMigrationsAsync: async () =>
                {
                    var migrationResult = await migrationService.InitializeDatabaseAsync();
                    SqliteConnection.ClearAllPools();
                    return migrationResult;
                });

            SqliteConnection.ClearAllPools();

            var requiresReauthentication = await RefreshCurrentUserFromRestoredDatabaseAsync();
            if (requiresReauthentication)
            {
                await TransitionToReLoginAfterRestoreAsync();
            }
            else
            {
                await ReloadOpenWindowsAfterRestoreAsync();
            }

            return result;
        }
        catch
        {
            if (preparedForRestore)
            {
                try
                {
                    SqliteConnection.ClearAllPools();
                    await ReloadOpenWindowsAfterRestoreAsync();
                }
                catch
                {
                    foreach (var mainWindow in preparedMainWindows)
                    {
                        mainWindow.CancelDatabaseRestore();
                    }
                }
            }

            throw;
        }
    }

    private async Task<bool> RefreshCurrentUserFromRestoredDatabaseAsync()
    {
        var authService = _serviceProvider.GetRequiredService<IAuthService>();
        var hasActiveAdmin = await authService.HasActiveAdminAsync();
        if (!hasActiveAdmin)
        {
            return true;
        }

        var contextFactory = _serviceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await contextFactory.CreateDbContextAsync();

        Employee? refreshedUser = null;
        if (CurrentUser != null)
        {
            if (!string.IsNullOrWhiteSpace(CurrentUser.PerformanceNumber))
            {
                refreshedUser = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.IsActive && e.PerformanceNumber == CurrentUser.PerformanceNumber);
            }

            if (refreshedUser == null)
            {
                refreshedUser = await context.Employees
                    .AsNoTracking()
                    .FirstOrDefaultAsync(e => e.IsActive && e.Id == CurrentUser.Id);
            }
        }

        await context.Database.CloseConnectionAsync();

        if (refreshedUser == null)
        {
            return true;
        }

        SetCurrentUser(refreshedUser);
        return false;
    }

    private async Task TransitionToReLoginAfterRestoreAsync()
    {
        await Dispatcher.InvokeAsync(async () =>
        {
            this.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            System.Windows.MessageBox.Show(
                "تمت استعادة النسخة الاحتياطية بنجاح. نظراً لاختلاف بيانات المستخدمين أو صلاحيات المدير في النسخة المستعادة، سيتم توجيهك لإعادة تسجيل الدخول.",
                "إعادة تسجيل الدخول مطلوبة",
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            var openWindows = Windows.OfType<Window>().ToList();
            foreach (var window in openWindows)
            {
                switch (window)
                {
                    case MainWindow mainWindow:
                        mainWindow.PrepareForForceCloseWithoutShutdown();
                        break;
                    case DashboardWindow dashboardWindow:
                        dashboardWindow.PrepareForForceCloseWithoutShutdown();
                        break;
                    case SettingsWindow settingsWindow:
                        settingsWindow.PrepareForForceCloseWithoutShutdown();
                        break;
                }

                window.Close();
            }

            ClearCurrentUser();
            await ShowAuthFlowAsync();
        }).Task.Unwrap();
    }

    private async Task ReloadOpenWindowsAfterRestoreAsync()
    {
        var openWindows = await Dispatcher.InvokeAsync(() =>
            WpfApplication.Current?.Windows.OfType<Window>().ToList() ?? new List<Window>());

        foreach (var window in openWindows)
        {
            switch (window)
            {
                case MainWindow mainWindow:
                    await mainWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case DashboardWindow dashboardWindow:
                    await dashboardWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case ManageEmployeesWindow employeesWindow:
                    await employeesWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case AllCasesWindow allCasesWindow:
                    await allCasesWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case AdvancedSearchWindow searchWindow:
                    await searchWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case CaseDetailWindow detailWindow:
                    await Dispatcher.InvokeAsync(() => detailWindow.Close());
                    break;
            }
        }
    }
}
