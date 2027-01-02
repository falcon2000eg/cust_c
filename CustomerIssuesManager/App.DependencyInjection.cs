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
    internal static void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        // Register Core Security, Time & Session Singletons first
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ICurrentUserSession, CurrentUserSession>();

        // Register Core Singleton Logging and Settings Services BEFORE DbContextFactory
        // (avoids captive-dependency issues when resolving ISettingsService inside AddDbContextFactory)
        services.AddSingleton<ILoggingService, LoggingService>();
        services.AddSingleton<ISettingsService>(provider =>
            new SettingsService(
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));

        // Register IDbContextFactory<AppDbContext> using the unified DatabasePathResolver path
        // so every operation runs inside a short-lived DbContext instead of a shared session-wide instance
        services.AddDbContextFactory<AppDbContext>((serviceProvider, options) =>
        {
            var settingsService = serviceProvider.GetRequiredService<ISettingsService>();
            var databasePath = DatabasePathResolver.ResolveDatabasePath(settingsService.GetDatabasePath());
            DatabasePathResolver.EnsureDatabaseDirectoryExists(databasePath);
            options.UseSqlite(DatabasePathResolver.BuildConnectionString(databasePath));
        });

        // Register File Manager as Singleton before Case/RecycleBin services so they receive it via DI
        services.AddSingleton<IFileManagerService>(provider =>
            new FileManagerService(
                provider.GetRequiredService<ISettingsService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                timeProvider: provider.GetRequiredService<TimeProvider>()));

        // Register Stateless Factory-Backed Services as Singletons (all 5 cohesive Case domain services registered explicitly)
        services.AddSingleton<ICorrespondenceService>(provider =>
            new CorrespondenceService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICaseExportService>(provider =>
            new CaseExportService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICaseStatisticsService>(provider =>
            new CaseStatisticsService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IRecycleBinService>(provider =>
            new RecycleBinService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICaseService>(provider =>
            new CaseService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<ICorrespondenceService>(),
                provider.GetRequiredService<ICaseExportService>(),
                provider.GetRequiredService<ICaseStatisticsService>(),
                provider.GetRequiredService<IRecycleBinService>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IAuthService>(provider =>
            new AuthService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<IPasswordHasher>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetService<ILoggingService>()));
        services.AddSingleton<IEmployeeService>(provider =>
            new EmployeeService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<IPasswordHasher>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IBackupService>(provider =>
            new BackupService(
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<TimeProvider>()));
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
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IAttachmentsHealthService>(provider =>
            new AttachmentsHealthService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ISupportBundleService>(provider =>
            new SupportBundleService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<IAttachmentsHealthService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPrintService>(provider =>
            new PrintService(
                provider.GetRequiredService<ICaseService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IPdfReportService>(provider =>
            new PdfReportService(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IWordExportService>(provider =>
            new WordExportService(provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IWordTemplateService>(provider =>
            new WordTemplateService(
                provider.GetRequiredService<ICaseService>(),
                provider.GetRequiredService<ICorrespondenceService>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICaseDossierExportService>(provider =>
            new CaseDossierExportService(
                provider.GetRequiredService<ICaseService>(),
                provider.GetRequiredService<IWordExportService>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICaseActionService>(provider =>
            new CaseActionService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IMyWorkQueueService>(provider =>
            new MyWorkQueueService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IBulkCaseOperationsService>(provider =>
            new BulkCaseOperationsService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IExcelCaseImportService>(provider =>
            new ExcelCaseImportService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<IBackupService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<IMonthlyManagementReportService>(provider =>
            new MonthlyManagementReportService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICaseStatisticsService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ILookupManagementService>(provider =>
            new LookupManagementService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetService<ILoggingService>(),
                provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<ICaseMeterFaultService>(provider =>
            new CaseMeterFaultService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetService<ILoggingService>()));
        services.AddSingleton<ICaseTechnicalDetailsService>(provider =>
            new CaseTechnicalDetailsService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetService<ILoggingService>()));
        services.AddSingleton<IFlexibleExcelReportService>(provider =>
            new FlexibleExcelReportService(
                provider.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<TimeProvider>(),
                provider.GetService<ILoggingService>()));

        // Register MainWindow ViewModels & Coordinators (single unambiguous public constructors)
        services.AddTransient<CaseListFilterViewModel>();
        services.AddTransient<CaseEditorViewModel>();
        services.AddTransient<CaseAttachmentsViewModel>();
        services.AddTransient<CaseCorrespondencesViewModel>();
        services.AddTransient<CaseExportPrintCoordinator>();

        // Register Windows with DI / factories to resolve dependencies
        services.AddTransient<MainWindow>();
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
        services.AddTransient<ManageCategoriesWindow>();
        services.AddTransient<ManageLookupsWindow>();
        services.AddTransient<AuditLogWindow>();
        services.AddTransient<RecycleBinWindow>(provider =>
            new RecycleBinWindow(
                provider.GetRequiredService<IRecycleBinService>(),
                provider.GetRequiredService<ICurrentUserSession>()));
        services.AddTransient<CustomersWindow>(provider =>
            new CustomersWindow(
                provider.GetRequiredService<ICaseService>(),
                provider.GetRequiredService<IEmployeeService>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetRequiredService<ICaseTechnicalDetailsService>()));
        services.AddTransient<SubscriberProfileWindow>(provider =>
            new SubscriberProfileWindow(
                provider.GetRequiredService<ICaseService>(),
                provider.GetRequiredService<IEmployeeService>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetRequiredService<ICurrentUserSession>(),
                provider.GetRequiredService<ICaseTechnicalDetailsService>()));
        services.AddTransient<SettingsWindow>(provider =>
            new SettingsWindow(
                provider.GetRequiredService<IBackupService>(),
                provider.GetRequiredService<IFileManagerService>(),
                provider.GetRequiredService<ISettingsService>(),
                provider.GetRequiredService<IDatabaseMaintenanceService>(),
                provider,
                provider.GetRequiredService<IAttachmentsHealthService>(),
                provider.GetRequiredService<ISupportBundleService>()
            ));
        services.AddTransient<AdvancedSearchWindow>();
        services.AddTransient<PendingCorrespondencesWindow>();
        services.AddTransient<MyWorkWindow>();
        services.AddTransient<ExcelImportWindow>();
        services.AddTransient<MonthlyReportDialog>();
        services.AddTransient<FlexibleReportBuilderWindow>();
        services.AddTransient<CorrespondenceDialog>();
        services.AddTransient<GenerateWordLetterDialog>();
        services.AddTransient<SplashScreen>();
        services.AddTransient<DiagnosticWindow>();
    }

}
