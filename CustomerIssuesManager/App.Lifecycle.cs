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

public partial class App
{
    private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        TryLogCrashException("Unobserved task exception occurred", e.Exception);
        e.SetObserved();
    }

    private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        var ex = e.ExceptionObject as Exception
            ?? new Exception($"Unhandled non-Exception error: {e.ExceptionObject}");
        TryLogCrashException($"AppDomain unhandled exception (IsTerminating={e.IsTerminating})", ex);
    }

    private void TryLogCrashException(string contextMessage, Exception exception)
    {
        try
        {
            var loggingService = _serviceProvider?.GetService<ILoggingService>();
            if (loggingService != null)
            {
                loggingService.LogCritical(contextMessage, exception);
                return;
            }

            // Fallback strictly to DatabasePathResolver.LogsPath (never AppContext.BaseDirectory in Standard Mode)
            var fallbackLogger = new LoggingService(DatabasePathResolver.LogsPath);
            fallbackLogger.LogCritical(contextMessage, exception);
        }
        catch
        {
            System.Diagnostics.Debug.WriteLine($"{contextMessage}: {exception}");
        }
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

            TryLogCrashException("Unhandled dispatcher exception occurred", e.Exception);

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


    private static void TryActivateExistingInstanceWindow()
    {
        try
        {
            using var current = Process.GetCurrentProcess();
            var otherProcesses = Process.GetProcessesByName(current.ProcessName);
            foreach (var proc in otherProcesses)
            {
                try
                {
                    if (proc.Id == current.Id)
                    {
                        continue;
                    }

                    var handle = proc.MainWindowHandle;
                    if (handle != IntPtr.Zero)
                    {
                        if (IsIconic(handle))
                        {
                            ShowWindow(handle, SwRestore);
                        }

                        SetForegroundWindow(handle);
                        break;
                    }
                }
                catch
                {
                    // Best-effort window activation only
                }
                finally
                {
                    proc.Dispose();
                }
            }
        }
        catch
        {
            // Ignore process enumeration failures
        }
    }

    public bool ShouldRunGracefulExitBackupOnWindowClose(Window closingWindow)
    {
        if (_serviceProvider == null ||
            !_databaseInitialized ||
            !_hasAuthenticatedSession ||
            _isSwitchingUser ||
            _isRestoringDatabase ||
            _isHandlingForcedLogout ||
            Volatile.Read(ref _exitBackupHandled) != 0)
        {
            return false;
        }

        // Only trigger exit backup when closing the last primary session window
        var otherSessionWindowOpen = Windows.OfType<Window>()
            .Any(w => !ReferenceEquals(w, closingWindow) && (w is CustomerIssuesManager.MainWindow || w is DashboardWindow));
        if (otherSessionWindowOpen)
        {
            return false;
        }

        try
        {
            var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
            if (!settingsService.GetAutoBackup())
            {
                return false;
            }

            var backupService = _serviceProvider.GetRequiredService<IBackupService>();
            return backupService.HasDatabaseChangedSinceLastBackup();
        }
        catch
        {
            return false;
        }
    }

    public Task RunGracefulExitBackupAsync(Window? ownerWindow = null)
    {
        if (_serviceProvider == null || !_databaseInitialized || !_hasAuthenticatedSession)
        {
            return Task.CompletedTask;
        }

        if (Interlocked.CompareExchange(ref _exitBackupHandled, 1, 0) != 0)
        {
            return Task.CompletedTask;
        }

        try
        {
            var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
            var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
            var backupService = _serviceProvider.GetRequiredService<IBackupService>();

            if (!settingsService.GetAutoBackup())
            {
                return Task.CompletedTask;
            }

            if (!backupService.HasDatabaseChangedSinceLastBackup())
            {
                loggingService.LogInformation("Graceful exit: skipped exit backup (no database changes since last verified backup).");
                return Task.CompletedTask;
            }

            var statusWindow = new ExitBackupStatusWindow(
                progress => backupService.CreateExitBackupIfChangedAsync(progress));

            if (ownerWindow != null && ownerWindow.IsVisible)
            {
                statusWindow.Owner = ownerWindow;
            }
            else
            {
                statusWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }

            statusWindow.ShowDialog();

            if (statusWindow.BackupException != null)
            {
                loggingService.LogError("Graceful exit backup failed; temporary files cleaned up and prior backups preserved.", statusWindow.BackupException);
            }
            else if (statusWindow.Result?.Created == true)
            {
                loggingService.LogInformation($"Graceful exit backup completed at '{statusWindow.Result.BackupFilePath}'.");
            }
        }
        catch (Exception ex)
        {
            try
            {
                _serviceProvider.GetService<ILoggingService>()?.LogError("Error during graceful exit backup.", ex);
            }
            catch
            {
                System.Diagnostics.Debug.WriteLine($"Error during graceful exit backup: {ex.Message}");
            }
        }

        return Task.CompletedTask;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            if (_serviceProvider != null && _databaseInitialized && _hasAuthenticatedSession)
            {
                var loggingService = _serviceProvider.GetRequiredService<ILoggingService>();
                var settingsService = _serviceProvider.GetRequiredService<ISettingsService>();
                var backupService = _serviceProvider.GetRequiredService<IBackupService>();

                loggingService.LogInformation("Application shutting down...");

                // Fallback only if shutdown bypassed window-close graceful exit coordination.
                // Run off the WPF UI SynchronizationContext to prevent any UI-thread deadlock, with NO 15-second hard truncation.
                if (Interlocked.CompareExchange(ref _exitBackupHandled, 1, 0) == 0 &&
                    settingsService.GetAutoBackup())
                {
                    var result = Task.Run(() => backupService.CreateExitBackupIfChangedAsync())
                        .GetAwaiter()
                        .GetResult();

                    if (result.Created)
                    {
                        loggingService.LogInformation($"OnExit fallback backup completed and verified at '{result.BackupFilePath}'.");
                    }
                    else
                    {
                        loggingService.LogInformation($"OnExit fallback backup skipped: {result.SkipReason}");
                    }
                }

                loggingService.LogInformation("Application shutdown completed");
            }
        }
        catch (Exception ex)
        {
            try
            {
                _serviceProvider?.GetService<ILoggingService>()?.LogError("Error during application shutdown backup.", ex);
            }
            catch
            {
                System.Diagnostics.Debug.WriteLine($"Error during shutdown: {ex.Message}");
            }
        }
        finally
        {
            try
            {
                _singleInstanceGuard?.Dispose();
                _singleInstanceGuard = null;
            }
            catch
            {
                // Best-effort mutex cleanup
            }
        }

        base.OnExit(e);
    }

}
