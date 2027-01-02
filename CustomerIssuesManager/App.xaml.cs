using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuestPDF.Infrastructure;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using WpfApplication = System.Windows.Application;

namespace CustomerIssuesManager;

public partial class App : WpfApplication
{
    private const int SwRestore = 9;

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    private sealed record PreRestoreAuthFingerprint(
        string PerformanceNumber,
        string NormalizedRole,
        byte[]? PasswordHashDigest);

    private readonly IServiceProvider _serviceProvider;
    private readonly ICurrentUserSession _currentUserSession;
    private SingleInstanceGuard? _singleInstanceGuard;
    private int _handlingUnhandledException;
    private int _exitBackupHandled;
    private bool _isSwitchingUser;
    private bool _isRestoringDatabase;
    private bool _isRestoreFlowActive;
    private bool _isHandlingForcedLogout;
    private bool _databaseInitialized;
    private bool _hasAuthenticatedSession;

    public static Employee? CurrentUser { get; private set; }
    public IServiceProvider Services => _serviceProvider;

    public App()
    {
        // Keep explicit shutdown during startup/splash/auth transitions; restored to OnLastWindowClose once Dashboard opens
        this.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        // Add global exception handling (all loggers write strictly to DatabasePathResolver.LogsPath)
        this.DispatcherUnhandledException += App_DispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
        AppDomain.CurrentDomain.UnhandledException += CurrentDomain_UnhandledException;

        // Initialize QuestPDF Community License (personal use)
        QuestPDF.Settings.License = LicenseType.Community;

        IServiceCollection services = new ServiceCollection();
        ConfigureServices(services);

        _serviceProvider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        _currentUserSession = _serviceProvider.GetRequiredService<ICurrentUserSession>();
        _currentUserSession.SessionChanged += CurrentUserSession_SessionChanged;
    }


    private void CurrentUserSession_SessionChanged(object? sender, EventArgs e)
    {
        var previousUser = CurrentUser;
        var updatedUser = _currentUserSession.CurrentUser;
        CurrentUser = updatedUser;

        if (previousUser != null &&
            updatedUser == null &&
            !_isSwitchingUser &&
            !_isRestoringDatabase &&
            !_isHandlingForcedLogout)
        {
            _ = Dispatcher.InvokeAsync(HandleUnexpectedSessionClearedAsync);
        }
    }

    private async Task HandleUnexpectedSessionClearedAsync()
    {
        if (_isHandlingForcedLogout || _isSwitchingUser || _isRestoringDatabase || _currentUserSession.CurrentUser != null)
        {
            return;
        }

        _isHandlingForcedLogout = true;
        try
        {
            this.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            System.Windows.MessageBox.Show(
                "تم إيقاف حسابك الحالي أو إنهاء الجلسة. سيتم توجيهك إلى شاشة تسجيل الدخول.",
                "انتهاء الجلسة",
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
                    case CaseDetailWindow detailWindow:
                        detailWindow.PrepareForForceCloseForRestore();
                        break;
                }

                try
                {
                    window.Close();
                }
                catch
                {
                    // Best-effort close if already closing
                }
            }

            var authFlowShown = await ShowAuthFlowAsync();
            if (!authFlowShown || Windows.Count == 0)
            {
                this.ShutdownMode = ShutdownMode.OnLastWindowClose;
                Shutdown();
            }
        }
        catch
        {
            this.ShutdownMode = ShutdownMode.OnLastWindowClose;
            if (Windows.Count == 0)
            {
                Shutdown();
            }
        }
        finally
        {
            _isHandlingForcedLogout = false;
            if (Windows.Count > 0)
            {
                this.ShutdownMode = ShutdownMode.OnLastWindowClose;
            }
        }
    }


    protected override async void OnStartup(StartupEventArgs e)
    {
        try
        {
            base.OnStartup(e);

            var dataRootPath = DatabasePathResolver.DataRootPath;

            // 1. Single-Instance Guard scoped to Active Data Root (MUST run BEFORE any disk writes or SQLite initialization)
            if (!SingleInstanceGuard.TryAcquire(
                    dataRootPath,
                    out _singleInstanceGuard,
                    out bool recoveredAbandonedMutex))
            {
                TryActivateExistingInstanceWindow();
                System.Windows.MessageBox.Show(
                    "البرنامج مفتوح بالفعل في نافذة أخرى على هذا الجهاز.\n\nلا يمكن تشغيل أكثر من نسخة من البرنامج في نفس الوقت لحماية قاعدة البيانات من التلف.",
                    "البرنامج قيد التشغيل بالفعل",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                Shutdown();
                return;
            }

            // 2. Ensure user-scoped data root directory exists in Standard Mode before migration & validation
            if (!DatabasePathResolver.IsPortableMode)
            {
                try
                {
                    Directory.CreateDirectory(dataRootPath);
                }
                catch (Exception dirEx)
                {
                    System.Windows.MessageBox.Show(
                        $"تعذر إنشاء مجلد بيانات المستخدم:\n{dataRootPath}\n\nالتفاصيل: {dirEx.Message}\n\nتأكد من توفر صلاحية الكتابة على مجلد المستخدم ثم أعد المحاولة.",
                        "خطأ في صلاحيات مجلد البيانات",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                    Shutdown(1);
                    return;
                }
            }

            // 3. Safe Non-Destructive First-Run Legacy Data Migration (Standard Mode only, BEFORE reading settings.json or opening SQLite)
            var legacyMigrationResult = LegacyDataMigrationService.MigrateIfNeeded();
            if (!legacyMigrationResult.Succeeded)
            {
                try
                {
                    var earlyLogger = _serviceProvider.GetRequiredService<ILoggingService>();
                    earlyLogger.LogCritical(
                        $"First-run legacy migration failed: {legacyMigrationResult.TechnicalError ?? legacyMigrationResult.ErrorMessage}");
                }
                catch
                {
                    // Ignore logging failures if LogsPath is not writable yet
                }

                System.Windows.MessageBox.Show(
                    legacyMigrationResult.ErrorMessage ?? "تعذر نقل البيانات القديمة إلى مجلد بيانات المستخدم.",
                    "خطأ في نقل البيانات القديمة",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            // 4. Startup Write-Permission & Path Integrity Probe on Active Data Root (NEVER probes read-only Program Files in Standard Mode)
            var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
            var envCheck = StartupEnvironmentValidator.Validate(
                baseDirectory: dataRootPath,
                configuredDatabasePath: settingsService.GetDatabasePath(),
                configuredAttachmentsFolder: settingsService.GetCustomAttachmentsFolder(),
                configuredBackupsDirectory: DatabasePathResolver.DefaultBackupsFolderName);

            if (!envCheck.IsSuccess)
            {
                try
                {
                    var earlyLogger = _serviceProvider.GetRequiredService<ILoggingService>();
                    earlyLogger.LogCritical($"Startup environment check failed:\n{envCheck.FormattedArabicMessage}");
                }
                catch
                {
                    // Logging itself may fail when the active data directory is read-only; ignore and show user dialog cleanly.
                }

                System.Windows.MessageBox.Show(
                    envCheck.FormattedArabicMessage,
                    "مشكلة في صلاحيات الكتابة أو مسارات البيانات",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                Shutdown(1);
                return;
            }

            DatabasePathResolver.EnsureDataDirectoriesExist(dataRootPath);

            var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
            loggingService.LogInformation(
                $"Application starting... StorageMode='{DatabasePathResolver.StorageModeDisplayName}', DataRoot='{dataRootPath}', AppBase='{DatabasePathResolver.AppBaseDirectory}'.");

            if (loggingService.StartupRotatedLogFilesCount > 0)
            {
                loggingService.LogInformation(
                    $"Startup log rotation pruned {loggingService.StartupRotatedLogFilesCount} expired log file(s).");
            }

            if (recoveredAbandonedMutex)
            {
                loggingService.LogWarning("Recovered abandoned single-instance mutex from a previous unexpected termination.");
            }

            if (legacyMigrationResult.DidMigrate)
            {
                loggingService.LogInformation(
                    $"First-run legacy migration applied (status={legacyMigrationResult.Status}, dbCopied={legacyMigrationResult.DatabaseCopied}, " +
                    $"settingsCopied={legacyMigrationResult.SettingsCopied}, attachmentsCopied={legacyMigrationResult.AttachmentsCopiedCount}, " +
                    $"backupsCopied={legacyMigrationResult.BackupsCopiedCount}, warnings={legacyMigrationResult.Warnings.Count}).");

                foreach (var warning in legacyMigrationResult.Warnings)
                {
                    loggingService.LogWarning($"Legacy migration warning: {warning}");
                }

                if (!string.IsNullOrWhiteSpace(legacyMigrationResult.UserSummaryMessage))
                {
                    System.Windows.MessageBox.Show(
                        legacyMigrationResult.UserSummaryMessage,
                        legacyMigrationResult.Warnings.Count > 0
                            ? "تم نقل البيانات القديمة مع تنبيهات"
                            : "تم نقل البيانات بنجاح",
                        MessageBoxButton.OK,
                        legacyMigrationResult.Warnings.Count > 0
                            ? MessageBoxImage.Warning
                            : MessageBoxImage.Information);
                }
            }

            var settingsLoadWarning = settingsService.GetLastLoadWarning();
            if (!string.IsNullOrWhiteSpace(settingsLoadWarning))
            {
                loggingService.LogWarning($"Settings recovery note: {settingsLoadWarning}");
            }

            var splash = _serviceProvider.GetRequiredService<SplashScreen>();
            splash.Show();

            try
            {
                if (settingsService.GetAutoBackup())
                {
                    splash.SetStatus("جاري فحص النسخ الاحتياطية الحديثة...");
                    var backupService = _serviceProvider.GetRequiredService<IBackupService>();
                    var startupBackupResult = await backupService.CreateStartupBackupIfNeededAsync();
                    if (startupBackupResult.Created)
                    {
                        loggingService.LogInformation(
                            $"Automatic startup backup created and verified at '{startupBackupResult.BackupFilePath}'.");
                    }
                    else
                    {
                        loggingService.LogInformation(
                            $"Automatic startup backup skipped: {startupBackupResult.SkipReason}");
                    }
                }
            }
            catch (Exception ex)
            {
                loggingService.LogError("Failed to create automatic startup backup", ex);
                // Continue startup even if backup fails (failure status is persisted for Dashboard banner)
            }

            try
            {
                splash.SetStatus("جاري تهيئة وتحديث قاعدة البيانات...");
                var migrationService = _serviceProvider.GetRequiredService<IDatabaseMigrationService>();
                await migrationService.InitializeDatabaseAsync();
                _databaseInitialized = true;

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

            await ShowAuthFlowAsync(splash);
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

    public async Task<bool> ShowAuthFlowAsync(SplashScreen? splashToClose = null)
    {
        this.ShutdownMode = ShutdownMode.OnExplicitShutdown;

        var authService = _serviceProvider.GetRequiredService<IAuthService>();
        bool hasActiveAdmin;
        try
        {
            hasActiveAdmin = await authService.HasActiveAdminAsync();
        }
        catch
        {
            splashToClose?.Close();
            throw;
        }

        if (!hasActiveAdmin)
        {
            var setupDialog = _serviceProvider.GetRequiredService<InitialAdminSetupDialog>();
            splashToClose?.Close();
            splashToClose = null;
            var setupResult = setupDialog.ShowDialog();
            if (setupResult != true)
            {
                this.ShutdownMode = ShutdownMode.OnLastWindowClose;
                Shutdown();
                return false;
            }
        }

        var loginWindow = _serviceProvider.GetRequiredService<LoginWindow>();
        loginWindow.Show();
        splashToClose?.Close();
        this.ShutdownMode = ShutdownMode.OnLastWindowClose;
        return true;
    }

    public void CompleteLoginAndOpenDashboard(Employee employee, Window loginWindow)
    {
        this.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SetCurrentUser(employee);
        _hasAuthenticatedSession = true;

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
        bool switchedShutdownMode = false;
        try
        {
            // Step 0: Do not switch user while an import/export operation holds active DB connections
            if (HasActiveImportOrExportWindow())
            {
                System.Windows.MessageBox.Show(
                    "يرجى انتظار انتهاء عملية الاستيراد أو التصدير الجارية قبل تبديل المستخدم.",
                    "عملية جارية",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return false;
            }

            // Step 1: Resolve unsaved changes on any open MainWindow / CaseDetailWindow before closing anything
            var openMainWindows = Windows.OfType<MainWindow>().ToList();
            foreach (var mainWindow in openMainWindows)
            {
                var canProceed = await mainWindow.EnsureUnsavedChangesResolvedForSwitchAsync();
                if (!canProceed)
                {
                    return false;
                }
            }

            var dirtyDetailWindows = Windows.OfType<CaseDetailWindow>()
                .Where(w => w.HasUnsavedChangesForRestore())
                .ToList();
            if (dirtyDetailWindows.Count > 0)
            {
                var owner = dirtyDetailWindows.FirstOrDefault(w => w.IsActive && w.IsLoaded && w.IsVisible)
                    ?? dirtyDetailWindows.FirstOrDefault(w => w.IsLoaded && w.IsVisible);
                var confirmed = ArabicConfirmDialog.Confirm(
                    owner,
                    title: "تعديلات غير محفوظة قبل تبديل المستخدم",
                    message: "توجد تعديلات غير محفوظة في نافذة تفاصيل شكوى مفتوحة.\nستؤدي متابعة تبديل المستخدم إلى تجاهل هذه التعديلات.\n\nهل تريد المتابعة؟",
                    confirmButtonText: "متابعة وتجاهل التعديلات",
                    cancelButtonText: "إلغاء",
                    tone: ArabicConfirmTone.Warning,
                    isDestructive: true);
                if (!confirmed)
                {
                    return false;
                }
            }

            // Step 2: Switch to explicit shutdown before closing all open windows so WPF does not terminate the app
            this.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            switchedShutdownMode = true;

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
                    case CaseDetailWindow detailWindow:
                        detailWindow.PrepareForForceCloseForRestore();
                        break;
                }

                window.Close();
            }

            ClearCurrentUser();
            var authFlowShown = await ShowAuthFlowAsync();
            if (!authFlowShown || Windows.Count == 0)
            {
                Shutdown();
            }
            return authFlowShown;
        }
        finally
        {
            _isSwitchingUser = false;
            if (switchedShutdownMode)
            {
                this.ShutdownMode = ShutdownMode.OnLastWindowClose;
                if (Windows.Count == 0)
                {
                    Shutdown();
                }
            }
        }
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
        if (_isRestoringDatabase || _isRestoreFlowActive)
        {
            throw new InvalidOperationException("توجد عملية استعادة قاعدة بيانات جارية بالفعل. يرجى الانتظار حتى انتهائها.");
        }

        _isRestoreFlowActive = true;
        try
        {
            var backupService = _serviceProvider.GetRequiredService<IBackupService>();
            var migrationService = _serviceProvider.GetRequiredService<IDatabaseMigrationService>();
            var preparedMainWindows = new List<MainWindow>();
            var preparedForRestore = false;

        // R3 Pre-flight Guard 1: Block restore while any import/export holds active SQLite writers/readers
        var hasActiveImportOrExport = await Dispatcher.InvokeAsync(HasActiveImportOrExportWindow);
        if (hasActiveImportOrExport)
        {
            throw new InvalidOperationException(
                "يرجى انتظار انتهاء عملية الاستيراد أو التصدير الجارية قبل استعادة النسخة الاحتياطية.");
        }

        // R3 Pre-flight Guard 2: Warn and confirm before discarding unsaved edits in open MainWindow / CaseDetailWindow
        var confirmedDiscardUnsaved = await Dispatcher.InvokeAsync(() =>
        {
            var openWindows = WpfApplication.Current?.Windows.OfType<Window>().ToList() ?? new List<Window>();
            var hasUnsavedEdits =
                openWindows.OfType<MainWindow>().Any(w => w.HasUnsavedChangesForRestore()) ||
                openWindows.OfType<CaseDetailWindow>().Any(w => w.HasUnsavedChangesForRestore());

            if (!hasUnsavedEdits)
            {
                return true;
            }

            var dialogOwner =
                openWindows.OfType<SettingsWindow>().FirstOrDefault(w => w.IsLoaded && w.IsVisible) ??
                openWindows.FirstOrDefault(w => w.IsActive && w.IsLoaded && w.IsVisible) ??
                openWindows.FirstOrDefault(w => w.IsLoaded && w.IsVisible);

            return ArabicConfirmDialog.Confirm(
                dialogOwner,
                title: "تعديلات غير محفوظة قبل الاستعادة",
                message: "توجد تعديلات غير محفوظة في إحدى نوافذ الشكاوى المفتوحة.\nستؤدي متابعة استعادة النسخة الاحتياطية إلى تجاهل هذه التعديلات غير المحفوظة.\n\nهل أنت متأكد من المتابعة وتجاهل التعديلات؟",
                confirmButtonText: "متابعة وتجاهل التعديلات",
                cancelButtonText: "إلغاء",
                tone: ArabicConfirmTone.Warning,
                isDestructive: true);
        });

        if (!confirmedDiscardUnsaved)
        {
            throw new OperationCanceledException("تم إلغاء الاستعادة للحفاظ على التعديلات غير المحفوظة.");
        }

        // Capture pre-restore auth fingerprint safely in memory (never logged) before replacing DB
        var preRestoreFingerprint = await CapturePreRestoreAuthFingerprintAsync();

        _isRestoringDatabase = true;
        try
        {
            var result = await backupService.RestoreBackupAsync(
                backupFilePath,
                releaseConnectionsAsync: async () =>
                {
                    // Re-verify right before DB swap so no background import/export started between prompts
                    var activeOpBeforeSwap = await Dispatcher.InvokeAsync(HasActiveImportOrExportWindow);
                    if (activeOpBeforeSwap)
                    {
                        throw new InvalidOperationException(
                            "يرجى انتظار انتهاء عملية الاستيراد أو التصدير الجارية قبل استعادة النسخة الاحتياطية.");
                    }

                    preparedForRestore = true;

                    var openMainWindows = await Dispatcher.InvokeAsync(() =>
                        WpfApplication.Current?.Windows.OfType<MainWindow>().ToList() ?? new List<MainWindow>());

                    foreach (var mainWindow in openMainWindows)
                    {
                        await mainWindow.PrepareForDatabaseRestoreAsync();
                        preparedMainWindows.Add(mainWindow);
                    }

                    // R3: Quiesce & close transient DB-touching operational windows before ClearAllPools()
                    await Dispatcher.InvokeAsync(() =>
                    {
                        var transientWindows = WpfApplication.Current?.Windows.OfType<Window>().ToList() ?? new List<Window>();
                        foreach (var window in transientWindows)
                        {
                            switch (window)
                            {
                                case CaseDetailWindow detailWindow:
                                    detailWindow.PrepareForForceCloseForRestore();
                                    detailWindow.Close();
                                    break;
                                case MyWorkWindow myWorkWindow:
                                    myWorkWindow.PrepareForDatabaseRestoreClose();
                                    break;
                                case ExcelImportWindow excelImportWindow:
                                    excelImportWindow.PrepareForDatabaseRestoreClose();
                                    break;
                                case MonthlyReportDialog monthlyReportDialog:
                                    monthlyReportDialog.PrepareForDatabaseRestoreClose();
                                    break;
                                case ManageLookupsWindow lookupsWindow:
                                    lookupsWindow.Close();
                                    break;
                                case FlexibleReportBuilderWindow flexibleReportWindow:
                                    flexibleReportWindow.PrepareForDatabaseRestoreClose();
                                    break;
                            }
                        }
                    });

                    SqliteConnection.ClearAllPools();
                },
                runPostRestoreMigrationsAsync: async () =>
                {
                    var migrationResult = await migrationService.InitializeDatabaseAsync();
                    SqliteConnection.ClearAllPools();
                    return migrationResult;
                });

            SqliteConnection.ClearAllPools();

            var requiresReauthentication = await RefreshCurrentUserFromRestoredDatabaseAsync(preRestoreFingerprint);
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
        finally
        {
            _isRestoringDatabase = false;
        }
        }
        finally
        {
            _isRestoreFlowActive = false;
        }
    }

    private static byte[]? ComputePasswordHashDigest(string? passwordHash)
    {
        if (string.IsNullOrWhiteSpace(passwordHash))
        {
            return null;
        }

        return SHA256.HashData(Encoding.UTF8.GetBytes(passwordHash));
    }

    private async Task<PreRestoreAuthFingerprint?> CapturePreRestoreAuthFingerprintAsync()
    {
        var currentUser = _currentUserSession.CurrentUser ?? CurrentUser;
        if (currentUser == null || string.IsNullOrWhiteSpace(currentUser.PerformanceNumber))
        {
            return null;
        }

        var trimmedPerf = currentUser.PerformanceNumber.Trim();
        var contextFactory = _serviceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await contextFactory.CreateDbContextAsync();

        var activeEmployees = await context.Employees
            .AsNoTracking()
            .Where(e => e.IsActive)
            .ToListAsync();

        await context.Database.CloseConnectionAsync();

        var matches = activeEmployees
            .Where(e => string.Equals(e.PerformanceNumber?.Trim(), trimmedPerf, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count != 1)
        {
            return null;
        }

        var dbUser = matches[0];
        return new PreRestoreAuthFingerprint(
            trimmedPerf,
            EmployeeRoles.Normalize(dbUser.Role),
            ComputePasswordHashDigest(dbUser.PasswordHash));
    }

    private async Task<bool> RefreshCurrentUserFromRestoredDatabaseAsync(PreRestoreAuthFingerprint? preRestoreFingerprint)
    {
        var authService = _serviceProvider.GetRequiredService<IAuthService>();
        var hasActiveAdmin = await authService.HasActiveAdminAsync();
        if (!hasActiveAdmin)
        {
            return true;
        }

        if (preRestoreFingerprint == null || string.IsNullOrWhiteSpace(preRestoreFingerprint.PerformanceNumber))
        {
            return true;
        }

        var contextFactory = _serviceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        await using var context = await contextFactory.CreateDbContextAsync();

        var activeEmployees = await context.Employees
            .AsNoTracking()
            .Where(e => e.IsActive)
            .ToListAsync();

        await context.Database.CloseConnectionAsync();

        // Match strictly on PerformanceNumber (trimmed, case-insensitive) — never fall back to numeric Id
        var matches = activeEmployees
            .Where(e => string.Equals(
                e.PerformanceNumber?.Trim(),
                preRestoreFingerprint.PerformanceNumber,
                StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count != 1)
        {
            return true;
        }

        var refreshedUser = matches[0];
        if (!refreshedUser.IsActive)
        {
            return true;
        }

        // Force re-authentication if Role changed, MustChangePassword became true, or PasswordHash is null/changed
        var restoredRole = EmployeeRoles.Normalize(refreshedUser.Role);
        if (!string.Equals(restoredRole, preRestoreFingerprint.NormalizedRole, StringComparison.Ordinal))
        {
            return true;
        }

        if (refreshedUser.MustChangePassword)
        {
            return true;
        }

        var restoredDigest = ComputePasswordHashDigest(refreshedUser.PasswordHash);
        if (restoredDigest == null ||
            preRestoreFingerprint.PasswordHashDigest == null ||
            !CryptographicOperations.FixedTimeEquals(restoredDigest, preRestoreFingerprint.PasswordHashDigest))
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
                    case CaseDetailWindow detailWindow:
                        detailWindow.PrepareForForceCloseForRestore();
                        break;
                }

                window.Close();
            }

            ClearCurrentUser();
            await ShowAuthFlowAsync();
        }).Task.Unwrap();
    }

    private static bool HasActiveImportOrExportWindow()
    {
        var openWindows = WpfApplication.Current?.Windows.OfType<Window>().ToList() ?? new List<Window>();
        return openWindows.OfType<ExcelImportWindow>().Any(w => w.HasActiveDatabaseOperation) ||
               openWindows.OfType<MonthlyReportDialog>().Any(w => w.HasActiveDatabaseOperation) ||
               openWindows.OfType<FlexibleReportBuilderWindow>().Any(w => w.HasActiveDatabaseOperation);
    }

    private async Task ReloadOpenWindowsAfterRestoreAsync()
    {
        var openWindows = await Dispatcher.InvokeAsync(() =>
            WpfApplication.Current?.Windows.OfType<Window>().ToList() ?? new List<Window>());

        bool isAdmin = _currentUserSession.IsAdmin;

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
                    if (!isAdmin)
                    {
                        await Dispatcher.InvokeAsync(() => employeesWindow.Close());
                    }
                    else
                    {
                        await employeesWindow.ReloadAfterDatabaseRestoreAsync();
                    }
                    break;
                case ManageCategoriesWindow categoriesWindow:
                    if (!isAdmin)
                    {
                        await Dispatcher.InvokeAsync(() => categoriesWindow.Close());
                    }
                    else
                    {
                        await categoriesWindow.ReloadAfterDatabaseRestoreAsync();
                    }
                    break;
                case ManageLookupsWindow lookupsWindow:
                    if (!isAdmin)
                    {
                        await Dispatcher.InvokeAsync(() => lookupsWindow.Close());
                    }
                    else
                    {
                        await lookupsWindow.ReloadAfterDatabaseRestoreAsync();
                    }
                    break;
                case AuditLogWindow auditLogWindow:
                    if (!isAdmin)
                    {
                        await Dispatcher.InvokeAsync(() => auditLogWindow.Close());
                    }
                    else
                    {
                        await auditLogWindow.ReloadAfterDatabaseRestoreAsync();
                    }
                    break;
                case RecycleBinWindow recycleBinWindow:
                    if (!isAdmin)
                    {
                        await Dispatcher.InvokeAsync(() => recycleBinWindow.Close());
                    }
                    else
                    {
                        await recycleBinWindow.ReloadAfterDatabaseRestoreAsync();
                    }
                    break;
                case SettingsWindow settingsWindow:
                    if (!isAdmin)
                    {
                        await Dispatcher.InvokeAsync(() =>
                        {
                            settingsWindow.PrepareForForceCloseWithoutShutdown();
                            settingsWindow.Close();
                        });
                    }
                    break;
                case DiagnosticWindow diagnosticWindow:
                    if (!isAdmin)
                    {
                        await Dispatcher.InvokeAsync(() => diagnosticWindow.Close());
                    }
                    break;
                case AllCasesWindow allCasesWindow:
                    await allCasesWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case AdvancedSearchWindow searchWindow:
                    await searchWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case PendingCorrespondencesWindow pendingWindow:
                    await pendingWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case CustomersWindow customersWindow:
                    await customersWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case SubscriberProfileWindow profileWindow:
                    await profileWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case FlexibleReportBuilderWindow flexibleReportWindow:
                    await flexibleReportWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case MyWorkWindow myWorkWindow:
                    await myWorkWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case MonthlyReportDialog monthlyReportDialog:
                    await monthlyReportDialog.ReloadAfterDatabaseRestoreAsync();
                    break;
                case ExcelImportWindow excelImportWindow:
                    await Dispatcher.InvokeAsync(() => excelImportWindow.PrepareForDatabaseRestoreClose());
                    break;
                case CaseDetailWindow detailWindow:
                    await Dispatcher.InvokeAsync(() =>
                    {
                        detailWindow.PrepareForForceCloseForRestore();
                        detailWindow.Close();
                    });
                    break;
            }
        }
    }

    public async Task RefreshCategoriesAcrossOpenWindowsAsync()
    {
        var openWindows = await Dispatcher.InvokeAsync(() =>
            WpfApplication.Current?.Windows.OfType<Window>().ToList() ?? new List<Window>());

        foreach (var window in openWindows)
        {
            switch (window)
            {
                case MainWindow mainWindow:
                    await mainWindow.RefreshCategoriesAfterManagementAsync();
                    break;
                case AdvancedSearchWindow searchWindow:
                    await searchWindow.RefreshCategoriesAsync();
                    break;
                case CaseDetailWindow detailWindow:
                    await detailWindow.RefreshCategoriesAsync();
                    break;
                case DashboardWindow dashboardWindow:
                    await dashboardWindow.RefreshAfterCategoryChangesAsync();
                    break;
                case AllCasesWindow allCasesWindow:
                    await allCasesWindow.RefreshCategoriesAsync();
                    break;
                case FlexibleReportBuilderWindow flexWindow:
                    await flexWindow.RefreshCategoriesAsync();
                    break;
            }
        }
    }

    public async Task RefreshLookupsAcrossOpenWindowsAsync()
    {
        var openWindows = await Dispatcher.InvokeAsync(() =>
            WpfApplication.Current?.Windows.OfType<Window>().ToList() ?? new List<Window>());

        foreach (var window in openWindows)
        {
            switch (window)
            {
                case MainWindow mainWindow:
                    await mainWindow.RefreshLookupsAsync();
                    break;
                case CaseDetailWindow detailWindow:
                    await detailWindow.RefreshLookupsAsync();
                    break;
                case FlexibleReportBuilderWindow flexWindow:
                    await flexWindow.RefreshLookupsAsync();
                    break;
            }
        }
    }

    public async Task RefreshEmployeesAcrossOpenWindowsAsync()
    {
        var openWindows = await Dispatcher.InvokeAsync(() =>
            WpfApplication.Current?.Windows.OfType<Window>().ToList() ?? new List<Window>());

        foreach (var window in openWindows)
        {
            switch (window)
            {
                case MainWindow mainWindow:
                    await mainWindow.RefreshEmployeesAsync();
                    break;
                case CaseDetailWindow detailWindow:
                    await detailWindow.RefreshEmployeesAsync();
                    break;
                case AllCasesWindow allCasesWindow:
                    await allCasesWindow.RefreshEmployeesAsync();
                    break;
                case AuditLogWindow auditLogWindow:
                    await auditLogWindow.RefreshEmployeesAsync();
                    break;
                case FlexibleReportBuilderWindow flexWindow:
                    await flexWindow.RefreshEmployeesAsync();
                    break;
            }
        }
    }

    public async Task RefreshOpenWindowsAfterRecycleBinChangesAsync()
    {
        var openWindows = await Dispatcher.InvokeAsync(() =>
            WpfApplication.Current?.Windows.OfType<Window>().ToList() ?? new List<Window>());

        foreach (var window in openWindows)
        {
            switch (window)
            {
                case MainWindow mainWindow:
                    await mainWindow.RefreshAfterRecycleBinChangesAsync();
                    break;
                case DashboardWindow dashboardWindow:
                    await dashboardWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case AllCasesWindow allCasesWindow:
                    await allCasesWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case PendingCorrespondencesWindow pendingWindow:
                    await pendingWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case CustomersWindow customersWindow:
                    await customersWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case SubscriberProfileWindow profileWindow:
                    await profileWindow.ReloadAfterDatabaseRestoreAsync();
                    break;
                case AuditLogWindow auditLogWindow:
                    if (_currentUserSession.IsAdmin)
                    {
                        await auditLogWindow.ReloadAfterDatabaseRestoreAsync();
                    }
                    break;
            }
        }
    }
}
