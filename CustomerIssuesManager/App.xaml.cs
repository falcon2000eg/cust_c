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
    private int _handlingUnhandledException;
    public static Employee? CurrentUser { get; private set; }
    public IServiceProvider Services => _serviceProvider;

public App()
{
    // Prevent app from closing when windows are closed unless explicitly called
    this.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
    
    // Add global exception handling (single subscription)
    this.DispatcherUnhandledException += App_DispatcherUnhandledException;
    
    IServiceCollection services = new ServiceCollection();

    // Register Configuration Service first
    services.AddSingleton<IConfigurationService, ConfigurationService>();
    services.AddSingleton<ILoggingService, LoggingService>();

    // Register DbContext and configure the provider using the unified database path
    services.AddDbContext<AppDbContext>((serviceProvider, options) =>
    {
        var settingsService = serviceProvider.GetService<ISettingsService>();
        var databasePath = DatabasePathResolver.ResolveDatabasePath(settingsService?.GetDatabasePath());
        DatabasePathResolver.EnsureDatabaseDirectoryExists(databasePath);
        options.UseSqlite(DatabasePathResolver.BuildConnectionString(databasePath));
    });

    // Initialize QuestPDF Community License (personal use)
    QuestPDF.Settings.License = LicenseType.Community;

    // Register Services
    services.AddScoped<ICaseService, CaseService>();
    services.AddScoped<IAuthService, AuthService>();
    services.AddScoped<IEmployeeService, EmployeeService>();
    services.AddScoped<IBackupService, BackupService>();
    services.AddScoped<IDatabaseMigrationService, DatabaseMigrationService>();
    services.AddScoped<IPrintService, PrintService>();
    services.AddSingleton<IPdfReportService, PdfReportService>();

    // Register Settings Service as Singleton for better performance
    services.AddSingleton<ISettingsService, SettingsService>();

    // Register File Manager as Singleton for better performance
    services.AddSingleton<IFileManagerService>(provider =>
        new FileManagerService(provider.GetRequiredService<ISettingsService>()));



    // Register Windows with factories to resolve dependencies
    services.AddTransient<MainWindow>(provider =>
        new MainWindow(
            provider.GetRequiredService<ICaseService>(),
            provider
        ));
    services.AddTransient<LoginWindow>(provider =>
        new LoginWindow(
            provider,
            provider.GetRequiredService<IAuthService>()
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
            provider
        ));
    services.AddTransient<AdvancedSearchWindow>();
    services.AddTransient<PrintPreviewWindow>();
    services.AddTransient<CorrespondenceDialog>();
    services.AddTransient<SplashScreen>();
    services.AddTransient<DiagnosticWindow>();

    _serviceProvider = services.BuildServiceProvider();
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
        // Log the exception
        System.Diagnostics.Debug.WriteLine($"Unhandled Exception: {e.Exception.Message}");
        System.Diagnostics.Debug.WriteLine($"Stack Trace: {e.Exception.StackTrace}");
        
        // Try to log to file if logging service is available
        try
        {
            var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
            loggingService.LogError("Unhandled exception occurred", e.Exception);
        }
        catch
        {
            // If logging fails, just continue
        }
        
        // Show user-friendly error message
        System.Windows.MessageBox.Show(
            $"حدث خطأ غير متوقع:\n{e.Exception.Message}\n\nسيتم إغلاق التطبيق.",
            "خطأ في النظام",
            System.Windows.MessageBoxButton.OK,
            System.Windows.MessageBoxImage.Error);
        
        // Shutdown the application (keep guard latched during shutdown)
        isShuttingDown = true;
        this.Shutdown();
    }
    catch
    {
        // If error handling itself fails, just show basic message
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
    // ...existing code...
        try
        {
            base.OnStartup(e);

            var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
            var configurationService = _serviceProvider.GetRequiredService<IConfigurationService>();

            loggingService.LogInformation("Application starting...");

            var splash = _serviceProvider.GetRequiredService<SplashScreen>();
            splash.Show();

            try
            {
                splash.SetStatus("جاري إنشاء نسخة احتياطية...");
                var backupService = _serviceProvider.GetRequiredService<IBackupService>();
                await backupService.CreateBackupAsync();
                backupService.CleanupOldBackups();
                loggingService.LogInformation("Backup completed successfully");
            }
            catch (Exception ex)
            {
                loggingService.LogError("Failed to create backup", ex);
                // Continue startup even if backup fails
            }

            try
            {
                splash.SetStatus("جاري تهيئة وتحديث قاعدة البيانات...");
                using (var scope = _serviceProvider.CreateScope())
                {
                    var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var migrationService = scope.ServiceProvider.GetRequiredService<IDatabaseMigrationService>();
                    await migrationService.InitializeDatabaseAsync(context);
                }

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
            await Task.Delay(2000); // Keep splash screen for a bit longer

            splash.Close();

            try
            {
                loggingService.LogInformation("Creating LoginWindow...");
                var loginWindow = _serviceProvider.GetRequiredService<LoginWindow>();
                loggingService.LogInformation("LoginWindow created successfully");
                
                loggingService.LogInformation("Showing LoginWindow...");
                loginWindow.Show();
                loggingService.LogInformation("LoginWindow shown successfully");

                loggingService.LogInformation("Application started successfully");
            }
            catch (Exception ex)
            {
                loggingService.LogCritical($"Failed to create or show LoginWindow: {ex.Message}", ex);
                loggingService.LogCritical($"Stack trace: {ex.StackTrace}", ex);
                
                System.Windows.MessageBox.Show(
                    $"حدث خطأ أثناء إنشاء نافذة تسجيل الدخول:\n{ex.Message}\n\nStack Trace:\n{ex.StackTrace}",
                    "خطأ في إنشاء النافذة",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
                
                Shutdown();
                return;
            }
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
                // If logging fails, at least show the error
                System.Diagnostics.Debug.WriteLine($"Critical error during startup: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"Stack trace: {ex.StackTrace}");
            }
            
            System.Windows.MessageBox.Show(
                $"حدث خطأ أثناء بدء التطبيق:\n{ex.Message}\n\nStack Trace:\n{ex.StackTrace}",
                "خطأ في بدء التطبيق",
                System.Windows.MessageBoxButton.OK,
                System.Windows.MessageBoxImage.Error);
            
            Shutdown();
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        try
        {
            var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
            var backupService = _serviceProvider.GetRequiredService<IBackupService>();
            
            loggingService.LogInformation("Application shutting down...");
            
            // Perform a final backup on exit
            await backupService.CreateBackupAsync();
            
            loggingService.LogInformation("Application shutdown completed");
        }
        catch (Exception ex)
        {
            // Log but don't prevent shutdown
            System.Diagnostics.Debug.WriteLine($"Error during shutdown: {ex.Message}");
        }

        base.OnExit(e);
    }

    public static void SetCurrentUser(Employee employee)
    {
        CurrentUser = employee;
    }

    public async Task<BackupRestoreResult> RestoreDatabaseAndRefreshAsync(string backupFilePath)
    {
        var backupService = _serviceProvider.GetRequiredService<IBackupService>();
        var rootDbContext = _serviceProvider.GetRequiredService<AppDbContext>();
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

                    rootDbContext.ChangeTracker.Clear();
                    await rootDbContext.Database.CloseConnectionAsync();
                    SqliteConnection.ClearAllPools();
                },
                runPostRestoreMigrationsAsync: async () =>
                {
                    using var migrationScope = _serviceProvider.CreateScope();
                    var migrationContext = migrationScope.ServiceProvider.GetRequiredService<AppDbContext>();
                    var migrationService = migrationScope.ServiceProvider.GetRequiredService<IDatabaseMigrationService>();
                    var migrationResult = await migrationService.InitializeDatabaseAsync(migrationContext);
                    await migrationContext.Database.CloseConnectionAsync();
                    SqliteConnection.ClearAllPools();
                    return migrationResult;
                });

            rootDbContext.ChangeTracker.Clear();
            await rootDbContext.Database.CloseConnectionAsync();
            rootDbContext.Database.SetConnectionString(DatabasePathResolver.BuildConnectionString(result.TargetDatabasePath));
            SqliteConnection.ClearAllPools();

            await RefreshCurrentUserFromRestoredDatabaseAsync();
            await ReloadOpenWindowsAfterRestoreAsync();

            return result;
        }
        catch
        {
            if (preparedForRestore)
            {
                try
                {
                    rootDbContext.ChangeTracker.Clear();
                    await rootDbContext.Database.CloseConnectionAsync();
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

    private async Task RefreshCurrentUserFromRestoredDatabaseAsync()
    {
        using var scope = _serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();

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

        refreshedUser ??= await context.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.IsActive && e.PerformanceNumber == "1")
            ?? await context.Employees
                .AsNoTracking()
                .OrderBy(e => e.Id)
                .FirstOrDefaultAsync(e => e.IsActive);

        if (refreshedUser != null)
        {
            SetCurrentUser(refreshedUser);
        }

        await context.Database.CloseConnectionAsync();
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
