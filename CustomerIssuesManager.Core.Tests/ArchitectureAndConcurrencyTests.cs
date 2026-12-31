using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class ArchitectureAndConcurrencyTests : IDisposable
{
    private readonly string _tempRoot;

    public ArchitectureAndConcurrencyTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CustomerIssuesArchTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Ignore best-effort cleanup failure in temp directory
            }
        }
    }

    private sealed class TestAppDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public TestAppDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
                .Options;
        }

        public AppDbContext CreateDbContext() => new AppDbContext(_options);
    }

    private sealed class InMemorySettingsStub : ISettingsService
    {
        public string DatabasePath { get; set; } = string.Empty;
        public string CustomAttachmentsFolder { get; set; } = string.Empty;
        public int BackupCount { get; set; } = 10;

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged
        {
            add { }
            remove { }
        }

        public string GetAttachmentManagementMode() => "MoveToFolder";
        public void SetAttachmentManagementMode(string mode) { }
        public string GetCustomAttachmentsFolder() => CustomAttachmentsFolder;
        public void SetCustomAttachmentsFolder(string folderPath) => CustomAttachmentsFolder = folderPath;
        public bool GetOrganizeByDate() => true;
        public void SetOrganizeByDate(bool organizeByDate) { }
        public bool GetShowNotifications() => true;
        public void SetShowNotifications(bool showNotifications) { }
        public string GetLanguage() => "ar";
        public void SetLanguage(string language) { }
        public bool GetAutoBackup() => true;
        public void SetAutoBackup(bool autoBackup) { }
        public int GetBackupCount() => BackupCount;
        public void SetBackupCount(int count) => BackupCount = count;
        public int GetBackupRetention() => 30;
        public void SetBackupRetention(int days) { }
        public string GetDatabasePath() => DatabasePath;
        public void SetDatabasePath(string path) => DatabasePath = path;
        public Task<bool> ExportSettingsAsync(string filePath) => Task.FromResult(true);
        public Task<bool> ImportSettingsAsync(string filePath) => Task.FromResult(true);
        public Task<string> GetSettingsAsJsonAsync() => Task.FromResult("{}");
        public Task<bool> LoadSettingsFromJsonAsync(string json) => Task.FromResult(true);
        public bool ValidateSettings() => true;
        public List<string> GetValidationErrors() => new();
        public void ResetToDefaults() { }
    }

    [Fact]
    public async Task ConcurrentReadWriteOperations_ViaDbContextFactory_SucceedWithoutConcurrencyExceptions()
    {
        var dbPath = Path.Combine(_tempRoot, "concurrent_rw.db");
        var backupDir = Path.Combine(_tempRoot, "backups_rw");
        var factory = new TestAppDbContextFactory(dbPath);
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService, factory);

        await migrationService.InitializeDatabaseAsync(backupDir);

        var caseService = new CaseService(factory);
        var employeeService = new EmployeeService(factory);
        var authService = new AuthService(factory);

        // Configure initial admin password so concurrent authentication checks exercise AuthenticateAsync
        var seededAdmin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "AdminConc#123");

        var seededCases = new List<Case>();
        for (int i = 1; i <= 4; i++)
        {
            var created = await caseService.CreateCaseAsync(new Case
            {
                CustomerName = $"عميل مبدئي {i}",
                SubscriberNumber = $"01/02/03/04/05/06/{i:D2}",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Medium,
                ProblemDescription = $"وصف مبدئي {i}",
                CreatedById = 1,
                CreatedBy = null!
            }, creatorId: 1);
            seededCases.Add(created);
        }

        // Launch parallel reads and writes across CaseService, EmployeeService, and AuthService
        var tasks = new List<Task>();

        for (int i = 0; i < 6; i++)
        {
            var index = i;
            tasks.Add(Task.Run(async () =>
            {
                var all = await caseService.GetAllCasesAsync();
                Assert.NotEmpty(all);
            }));

            tasks.Add(Task.Run(async () =>
            {
                var stats = await caseService.GetCaseStatisticsAsync();
                Assert.True(stats.TotalCases >= 4);
            }));

            tasks.Add(Task.Run(async () =>
            {
                var hits = await caseService.SearchCasesAsync("عميل");
                Assert.NotEmpty(hits);
            }));

            tasks.Add(Task.Run(async () =>
            {
                var loaded = await caseService.GetCaseByIdAsync(seededCases[index % seededCases.Count].Id);
                Assert.NotNull(loaded);
                Assert.NotNull(loaded.Category);
                Assert.NotNull(loaded.CreatedBy);
            }));

            tasks.Add(Task.Run(async () =>
            {
                var activeEmployees = await employeeService.GetActiveEmployeesAsync();
                Assert.NotEmpty(activeEmployees);
                var authResult = await authService.AuthenticateAsync(seededAdmin.Id, "AdminConc#123");
                Assert.True(authResult.IsAuthenticated);
                Assert.NotNull(authResult.Employee);
            }));

            tasks.Add(Task.Run(async () =>
            {
                await caseService.CreateCaseAsync(new Case
                {
                    CustomerName = $"عميل متزامن {index + 1}",
                    SubscriberNumber = $"09/08/07/06/05/04/{(index + 1):D2}",
                    CategoryId = 2,
                    Category = null!,
                    Status = CaseStatuses.InProgress,
                    Priority = CasePriorities.Urgent,
                    ProblemDescription = $"مشكلة متزامنة {index + 1}",
                    CreatedById = 1,
                    CreatedBy = null!
                }, creatorId: 1);
            }));
        }

        // Also update an existing case concurrently
        tasks.Add(Task.Run(async () =>
        {
            var target = await caseService.GetCaseByIdAsync(seededCases[0].Id);
            target.Status = CaseStatuses.Solved;
            target.ActionsTaken = "تم الحل أثناء التشغيل المتزامن";
            await caseService.UpdateCaseAsync(target, modifierId: 1);
        }));

        await Task.WhenAll(tasks);

        var finalCases = (await caseService.GetAllCasesAsync()).ToList();
        Assert.Equal(10, finalCases.Count); // 4 seeded + 6 concurrent
        Assert.Contains(finalCases, c => c.Id == seededCases[0].Id && c.Status == CaseStatuses.Solved);
    }

    [Fact]
    public async Task ConcurrentAddCorrespondenceAsync_SameYear_ProducesUniqueSequentialNumbersAndPreservesOnEdit()
    {
        var dbPath = Path.Combine(_tempRoot, "concurrent_corr.db");
        var backupDir = Path.Combine(_tempRoot, "backups_corr");
        var factory = new TestAppDbContextFactory(dbPath);
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir), factory);

        await migrationService.InitializeDatabaseAsync(backupDir);

        // Two distinct CaseService instances hitting the same DB concurrently
        var serviceA = new CaseService(factory);
        var serviceB = new CaseService(factory);

        var createdCase = await serviceA.CreateCaseAsync(new Case
        {
            CustomerName = "عميل المراسلات المتزامنة",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        const int totalConcurrent = 12;
        var addTasks = Enumerable.Range(1, totalConcurrent)
            .Select(i => Task.Run(() =>
            {
                var svc = i % 2 == 0 ? serviceA : serviceB;
                return svc.AddCorrespondenceAsync(new Correspondence
                {
                    CaseId = createdCase.Id,
                    Sender = $"جهة رقم {i}",
                    MessageContent = $"محتوى مراسلة متزامنة {i}",
                    SentDate = new DateTime(2026, 6, 1, 10, i, 0),
                    CreatedById = 1,
                    CreatedDate = new DateTime(2026, 6, 1, 10, i, 0)
                });
            }))
            .ToArray();

        var createdCorrespondences = await Task.WhenAll(addTasks);

        var expectedYearlyNumbers = Enumerable.Range(1, totalConcurrent)
            .Select(n => $"2026-{n:D4}")
            .ToList();
        var actualYearlyNumbers = createdCorrespondences
            .Select(c => c.YearlySequenceNumber)
            .OrderBy(x => x, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expectedYearlyNumbers, actualYearlyNumbers);

        var actualCaseSequences = createdCorrespondences
            .Select(c => c.CaseSequenceNumber)
            .OrderBy(x => x)
            .ToList();
        Assert.Equal(Enumerable.Range(1, totalConcurrent).ToList(), actualCaseSequences);

        // Deleting an earlier correspondence must NEVER cause the next yearly number to collide
        var firstCorr = createdCorrespondences.Single(c => c.YearlySequenceNumber == "2026-0001");
        await serviceA.DeleteCorrespondenceAsync(firstCorr.Id);

        var nextPreview = await serviceB.GetNextYearlySequenceNumberAsync(2026);
        Assert.Equal("2026-0013", nextPreview);

        var afterDelete = await serviceB.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "متابعة بعد الحذف",
            MessageContent = "مراسلة بعد حذف الأولى",
            SentDate = new DateTime(2026, 6, 2, 9, 0, 0),
            CreatedById = 1
        });
        Assert.Equal("2026-0013", afterDelete.YearlySequenceNumber);
        Assert.Equal(13, afterDelete.CaseSequenceNumber);

        // Editing an existing correspondence still NEVER alters its YearlySequenceNumber
        var secondCorr = createdCorrespondences.Single(c => c.YearlySequenceNumber == "2026-0002");
        var updated = await serviceA.UpdateCorrespondenceAsync(new Correspondence
        {
            Id = secondCorr.Id,
            YearlySequenceNumber = "2099-9999",
            Sender = "الجهة المعدلة",
            MessageContent = "محتوى معدل مع الحفاظ على الرقم السنوي"
        }, modifierId: 1);

        Assert.Equal("2026-0002", updated.YearlySequenceNumber);

        var reloadedCase = await serviceB.GetCaseByIdAsync(createdCase.Id);
        var persistedSecond = reloadedCase.Correspondences.Single(c => c.Id == secondCorr.Id);
        Assert.Equal("2026-0002", persistedSecond.YearlySequenceNumber);
    }

    [Fact]
    public async Task AddPerformanceIndexes_AppliesCleanlyOnFreshAndLegacyDatabases_AndCreatesAllExpectedIndexes()
    {
        string[] requiredIndexes =
        {
            "IX_Cases_SubscriberNumber",
            "IX_Cases_Status",
            "IX_Cases_CategoryId",
            "IX_Cases_CreatedDate",
            "IX_Cases_Priority",
            "IX_Cases_ResponsibleEmployeeId",
            "IX_Correspondences_CaseId",
            "IX_Correspondences_YearlySequenceNumber",
            "IX_Attachments_CaseId",
            "IX_AuditLogs_CaseId",
            "IX_AuditLogs_Timestamp"
        };

        // 1. Fresh DB via IDbContextFactory + DatabaseMigrationService
        var freshDbPath = Path.Combine(_tempRoot, "fresh_indexes.db");
        var freshBackupDir = Path.Combine(_tempRoot, "backups_fresh_idx");
        var freshFactory = new TestAppDbContextFactory(freshDbPath);
        var freshMigrationService = new DatabaseMigrationService(new BackupService(freshDbPath, freshBackupDir), freshFactory);

        var freshResult = await freshMigrationService.InitializeDatabaseAsync(freshBackupDir);
        Assert.Contains(freshResult.AppliedMigrations, m => m.EndsWith("_AddPerformanceIndexes", StringComparison.Ordinal));

        var freshIndexes = await GetSqliteIndexNamesAsync(freshDbPath);
        foreach (var indexName in requiredIndexes)
        {
            Assert.Contains(indexName, freshIndexes);
        }

        var freshHistory = await GetMigrationHistoryAsync(freshDbPath);
        var perfMigrationEntry = Assert.Single(freshHistory, kvp => kvp.Key.EndsWith("_AddPerformanceIndexes", StringComparison.Ordinal));
        Assert.Equal(DatabaseMigrationService.EfCoreProductVersion, perfMigrationEntry.Value);

        // 2. Existing legacy DB (without FK indexes AND containing a pre-existing duplicate YearlySequenceNumber)
        var legacyDbPath = Path.Combine(_tempRoot, "legacy_indexes.db");
        var legacyBackupDir = Path.Combine(_tempRoot, "backups_legacy_idx");
        await CreateLegacyDatabaseWithDuplicateYearlyNumberAsync(legacyDbPath);

        var legacyFactory = new TestAppDbContextFactory(legacyDbPath);
        var legacyMigrationService = new DatabaseMigrationService(new BackupService(legacyDbPath, legacyBackupDir), legacyFactory);

        var legacyResult = await legacyMigrationService.InitializeDatabaseAsync(legacyBackupDir);
        Assert.True(legacyResult.WasLegacyBootstrapped);
        Assert.True(legacyResult.BackupCreated);
        Assert.Contains(legacyResult.AppliedMigrations, m => m.EndsWith("_AddPerformanceIndexes", StringComparison.Ordinal));

        var legacyIndexes = await GetSqliteIndexNamesAsync(legacyDbPath);
        foreach (var indexName in requiredIndexes)
        {
            Assert.Contains(indexName, legacyIndexes);
        }

        var legacyHistory = await GetMigrationHistoryAsync(legacyDbPath);
        Assert.All(legacyHistory.Values, v => Assert.Equal(DatabaseMigrationService.EfCoreProductVersion, v));
    }

    [Fact]
    public async Task UpdateCaseAsync_PreservesImmutableCreatedDateAndCreatedById_WhenIncomingEntityIsTampered()
    {
        var dbPath = Path.Combine(_tempRoot, "safe_case_update.db");
        var backupDir = Path.Combine(_tempRoot, "backups_safe_update");
        var factory = new TestAppDbContextFactory(dbPath);
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir), factory);

        await migrationService.InitializeDatabaseAsync(backupDir);

        var employeeService = new EmployeeService(factory);
        var caseService = new CaseService(factory);

        var secondEmployee = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "نادر سمير",
            Position = "مهندس متابعة",
            PerformanceNumber = "3030",
            IsActive = true,
            CreatedDate = new DateTime(2024, 2, 1)
        });

        var originalCreatedDate = new DateTime(2024, 3, 15, 8, 30, 0);
        var created = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "العميل الأصلي",
            SubscriberNumber = "01/09/15/15/01/01/00",
            Phone = "01012345678",
            Address = "الجيزة",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            ProblemDescription = "وصف أصلي",
            CreatedDate = originalCreatedDate,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        var solvedDate = new DateTime(2026, 5, 20, 14, 0, 0);

        // Pass a detached Case with tampered CreatedDate and CreatedById
        var tamperedUpdate = new Case
        {
            Id = created.Id,
            CustomerName = "العميل بعد التعديل",
            SubscriberNumber = "01/09/15/15/01/01/99",
            Phone = "01199998888",
            Address = "الإسكندرية",
            CategoryId = 4,
            Category = null!,
            Status = CaseStatuses.Solved,
            Priority = CasePriorities.Urgent,
            ProblemDescription = "وصف معدل",
            ActionsTaken = "تم فحص وحل المشكلة",
            SolvedDate = solvedDate,
            SolvedById = secondEmployee.Id,
            ResponsibleEmployeeId = secondEmployee.Id,
            CreatedDate = new DateTime(2030, 1, 1, 0, 0, 0), // Tampered!
            CreatedById = secondEmployee.Id,                 // Tampered!
            CreatedBy = null!
        };

        await caseService.UpdateCaseAsync(tamperedUpdate, modifierId: secondEmployee.Id);

        // Caller reference is synced back to true immutable metadata
        Assert.Equal(originalCreatedDate, tamperedUpdate.CreatedDate);
        Assert.Equal(1, tamperedUpdate.CreatedById);
        Assert.Equal(secondEmployee.Id, tamperedUpdate.ModifiedById);
        Assert.NotNull(tamperedUpdate.ModifiedDate);

        // Persisted DB state must strictly preserve CreatedDate & CreatedById while updating editable fields
        var reloaded = await caseService.GetCaseByIdAsync(created.Id);
        Assert.NotNull(reloaded);
        Assert.Equal(originalCreatedDate, reloaded.CreatedDate);
        Assert.Equal(1, reloaded.CreatedById);
        Assert.Equal("العميل بعد التعديل", reloaded.CustomerName);
        Assert.Equal("01/09/15/15/01/01/99", reloaded.SubscriberNumber);
        Assert.Equal(4, reloaded.CategoryId);
        Assert.Equal(CaseStatuses.Solved, reloaded.Status);
        Assert.Equal(CasePriorities.Urgent, reloaded.Priority);
        Assert.Equal("تم فحص وحل المشكلة", reloaded.ActionsTaken);
        Assert.Equal(solvedDate, reloaded.SolvedDate);
        Assert.Equal(secondEmployee.Id, reloaded.SolvedById);
        Assert.Equal(secondEmployee.Id, reloaded.ResponsibleEmployeeId);
        Assert.Equal(secondEmployee.Id, reloaded.ModifiedById);

        // Verify audit logs captured the real before/after diff + priority + responsible employee changes
        var editLog = Assert.Single(reloaded.AuditLogs, l => l.ActionType == "تعديل");
        using var oldDoc = JsonDocument.Parse(editLog.OldValues!);
        using var newDoc = JsonDocument.Parse(editLog.NewValues!);
        Assert.Equal("العميل الأصلي", oldDoc.RootElement.GetProperty("CustomerName").GetString());
        Assert.Equal("العميل بعد التعديل", newDoc.RootElement.GetProperty("CustomerName").GetString());
        Assert.Equal(1, newDoc.RootElement.GetProperty("CreatedById").GetInt32());

        Assert.Single(reloaded.AuditLogs, l => l.ActionType == "تغيير الأولوية");
        Assert.Single(reloaded.AuditLogs, l => l.ActionType == "تغيير الموظف المسؤول");
    }

    [Fact]
    public async Task DependencyInjection_WithSingletonSettingsAndDbContextFactory_ValidatesScopesAndRunsCleanly()
    {
        var dbPath = Path.Combine(_tempRoot, "di_factory.db");
        var settings = new InMemorySettingsStub
        {
            DatabasePath = dbPath,
            CustomAttachmentsFolder = Path.Combine(_tempRoot, "Attachments")
        };

        using var pathScope = DatabasePathResolver.UseTestPathOverrides(
            Path.Combine(_tempRoot, "di_app"),
            Path.Combine(_tempRoot, "di_localappdata"));

        var services = new ServiceCollection();
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ICurrentUserSession, CurrentUserSession>();
        services.AddSingleton<ISettingsService>(settings);
        services.AddSingleton<ILoggingService, LoggingService>();
        services.AddDbContextFactory<AppDbContext>((sp, options) =>
        {
            var resolved = DatabasePathResolver.ResolveDatabasePath(sp.GetRequiredService<ISettingsService>().GetDatabasePath());
            DatabasePathResolver.EnsureDatabaseDirectoryExists(resolved);
            options.UseSqlite(DatabasePathResolver.BuildConnectionString(resolved));
        });
        services.AddSingleton<IFileManagerService>(sp =>
            new FileManagerService(
                sp.GetRequiredService<ISettingsService>(),
                sp.GetRequiredService<ICurrentUserSession>()));
        services.AddSingleton<ICaseService>(sp =>
            new CaseService(
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                sp.GetRequiredService<IFileManagerService>()));
        services.AddSingleton<IEmployeeService>(sp =>
            new EmployeeService(
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                sp.GetRequiredService<ICurrentUserSession>()));
        services.AddSingleton<IAuthService>(sp =>
            new AuthService(
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                sp.GetRequiredService<IPasswordHasher>(),
                sp.GetRequiredService<ICurrentUserSession>()));
        services.AddSingleton<IBackupService>(sp =>
            new BackupService(
                sp.GetRequiredService<ICurrentUserSession>(),
                sp.GetRequiredService<ISettingsService>(),
                sp.GetService<ILoggingService>()));
        services.AddSingleton<IDatabaseMigrationService>(sp =>
            new DatabaseMigrationService(
                sp.GetRequiredService<IBackupService>(),
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                sp.GetService<ILoggingService>()));
        services.AddSingleton<IDatabaseMaintenanceService>(sp =>
            new DatabaseMaintenanceService(
                sp.GetRequiredService<ICurrentUserSession>(),
                sp.GetRequiredService<ISettingsService>(),
                sp.GetRequiredService<IBackupService>(),
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                sp.GetService<ILoggingService>()));
        services.AddSingleton<IPrintService, PrintService>();
        services.AddSingleton<IPdfReportService, PdfReportService>();

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var migrationService = provider.GetRequiredService<IDatabaseMigrationService>();
        await migrationService.InitializeDatabaseAsync(Path.Combine(_tempRoot, "di_backups"));

        // Verify all registered production Core singletons resolve cleanly
        Assert.NotNull(provider.GetRequiredService<IPasswordHasher>());
        Assert.NotNull(provider.GetRequiredService<ICurrentUserSession>());
        Assert.NotNull(provider.GetRequiredService<ISettingsService>());
        Assert.NotNull(provider.GetRequiredService<ILoggingService>());
        Assert.NotNull(provider.GetRequiredService<IFileManagerService>());
        Assert.NotNull(provider.GetRequiredService<ICaseService>());
        Assert.NotNull(provider.GetRequiredService<IEmployeeService>());
        Assert.NotNull(provider.GetRequiredService<IBackupService>());
        Assert.NotNull(provider.GetRequiredService<IDatabaseMaintenanceService>());
        Assert.NotNull(provider.GetRequiredService<IPrintService>());
        Assert.NotNull(provider.GetRequiredService<IPdfReportService>());

        var authService = provider.GetRequiredService<IAuthService>();
        var beforeSetup = await authService.AuthenticateAsync(1, null);
        Assert.Equal(AuthStatus.RequiresInitialPasswordSetup, beforeSetup.Status);

        var setupAdmin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "DiAdmin#123");
        Assert.Equal("مدير النظام", setupAdmin.Name);

        var authResult = await authService.AuthenticateAsync(setupAdmin.Id, "DiAdmin#123");
        Assert.True(authResult.IsAuthenticated);
        Assert.Equal("مدير النظام", authResult.Employee!.Name);
    }

    [Fact]
    public void DatabasePathResolver_UnifiesBackupsAndAttachmentsResolutionConsistently()
    {
        var baseDir = Path.Combine(_tempRoot, "app_root");

        var expectedBackups = Path.GetFullPath(Path.Combine(baseDir, "Backups"));
        Assert.Equal(expectedBackups, DatabasePathResolver.ResolveBackupsDirectory(null, baseDir));
        Assert.Equal(expectedBackups, DatabasePathResolver.ResolveBackupsDirectory("backups", baseDir));
        Assert.Equal(expectedBackups, DatabasePathResolver.ResolveBackupsDirectory("Backups", baseDir));

        var customBackups = Path.Combine(_tempRoot, "MyBackups");
        Assert.Equal(Path.GetFullPath(customBackups), DatabasePathResolver.ResolveBackupsDirectory(customBackups, baseDir));

        var expectedAttachments = Path.GetFullPath(Path.Combine(baseDir, "Attachments"));
        Assert.Equal(expectedAttachments, DatabasePathResolver.ResolveAttachmentsDirectory(null, baseDir));
        Assert.Equal(expectedAttachments, DatabasePathResolver.ResolveAttachmentsDirectory("   ", baseDir));

        var customAttachments = Path.Combine(_tempRoot, "MyAttachments");
        Assert.Equal(Path.GetFullPath(customAttachments), DatabasePathResolver.ResolveAttachmentsDirectory(customAttachments, baseDir));

        var backupService = new BackupService(Path.Combine(baseDir, "CustomerIssues.db"), customBackups);
        Assert.Equal(Path.GetFullPath(customBackups), backupService.GetBackupDirectory());
    }

    private static async Task<HashSet<string>> GetSqliteIndexNamesAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        var indexes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'index';";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (!reader.IsDBNull(0))
            {
                indexes.Add(reader.GetString(0));
            }
        }

        SqliteConnection.ClearAllPools();
        return indexes;
    }

    private static async Task<Dictionary<string, string>> GetMigrationHistoryAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        var history = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT \"MigrationId\", \"ProductVersion\" FROM \"__EFMigrationsHistory\";";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            history[reader.GetString(0)] = reader.GetString(1);
        }

        SqliteConnection.ClearAllPools();
        return history;
    }

    private static async Task CreateLegacyDatabaseWithDuplicateYearlyNumberAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE "Employees" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Employees" PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT NOT NULL,
                "Position" TEXT NULL,
                "PerformanceNumber" TEXT NOT NULL,
                "CreatedDate" TEXT NOT NULL,
                "IsActive" INTEGER NOT NULL
            );
            CREATE UNIQUE INDEX "IX_Employees_PerformanceNumber" ON "Employees" ("PerformanceNumber");

            CREATE TABLE "IssueCategories" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_IssueCategories" PRIMARY KEY AUTOINCREMENT,
                "CategoryName" TEXT NOT NULL,
                "Description" TEXT NULL,
                "ColorCode" TEXT NULL
            );
            CREATE UNIQUE INDEX "IX_IssueCategories_CategoryName" ON "IssueCategories" ("CategoryName");

            CREATE TABLE "Cases" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Cases" PRIMARY KEY AUTOINCREMENT,
                "CustomerName" TEXT NOT NULL,
                "SubscriberNumber" TEXT NULL,
                "Phone" TEXT NULL,
                "Address" TEXT NULL,
                "CategoryId" INTEGER NOT NULL,
                "Status" TEXT NOT NULL,
                "ProblemDescription" TEXT NULL,
                "ActionsTaken" TEXT NULL,
                "LastMeterReading" TEXT NULL,
                "LastReadingDate" TEXT NULL,
                "DebtAmount" TEXT NULL,
                "ReceivedDate" TEXT NULL,
                "CreatedDate" TEXT NULL,
                "CreatedById" INTEGER NOT NULL,
                "ModifiedDate" TEXT NULL,
                "ModifiedById" INTEGER NULL,
                "SolvedDate" TEXT NULL,
                "SolvedById" INTEGER NULL,
                CONSTRAINT "FK_Cases_Employees_CreatedById" FOREIGN KEY ("CreatedById") REFERENCES "Employees" ("Id") ON DELETE RESTRICT,
                CONSTRAINT "FK_Cases_Employees_ModifiedById" FOREIGN KEY ("ModifiedById") REFERENCES "Employees" ("Id") ON DELETE SET NULL,
                CONSTRAINT "FK_Cases_Employees_SolvedById" FOREIGN KEY ("SolvedById") REFERENCES "Employees" ("Id") ON DELETE SET NULL,
                CONSTRAINT "FK_Cases_IssueCategories_CategoryId" FOREIGN KEY ("CategoryId") REFERENCES "IssueCategories" ("Id") ON DELETE CASCADE
            );

            CREATE TABLE "Attachments" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Attachments" PRIMARY KEY AUTOINCREMENT,
                "CaseId" INTEGER NOT NULL,
                "FileName" TEXT NOT NULL,
                "FilePath" TEXT NOT NULL,
                "FileType" TEXT NULL,
                "Description" TEXT NULL,
                "UploadDate" TEXT NOT NULL,
                "FileSize" INTEGER NULL,
                "UploadedById" INTEGER NOT NULL,
                CONSTRAINT "FK_Attachments_Cases_CaseId" FOREIGN KEY ("CaseId") REFERENCES "Cases" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_Attachments_Employees_UploadedById" FOREIGN KEY ("UploadedById") REFERENCES "Employees" ("Id") ON DELETE CASCADE
            );

            CREATE TABLE "AuditLogs" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_AuditLogs" PRIMARY KEY AUTOINCREMENT,
                "CaseId" INTEGER NOT NULL,
                "ActionType" TEXT NOT NULL,
                "ActionDescription" TEXT NULL,
                "PerformedById" INTEGER NOT NULL,
                "PerformedByName" TEXT NULL,
                "Timestamp" TEXT NOT NULL,
                "OldValues" TEXT NULL,
                "NewValues" TEXT NULL,
                CONSTRAINT "FK_AuditLogs_Cases_CaseId" FOREIGN KEY ("CaseId") REFERENCES "Cases" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_AuditLogs_Employees_PerformedById" FOREIGN KEY ("PerformedById") REFERENCES "Employees" ("Id") ON DELETE CASCADE
            );

            CREATE TABLE "Correspondences" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Correspondences" PRIMARY KEY AUTOINCREMENT,
                "CaseId" INTEGER NOT NULL,
                "CaseSequenceNumber" INTEGER NOT NULL,
                "YearlySequenceNumber" TEXT NOT NULL,
                "Sender" TEXT NULL,
                "MessageContent" TEXT NOT NULL,
                "SentDate" TEXT NOT NULL,
                "CreatedById" INTEGER NOT NULL,
                "CreatedDate" TEXT NOT NULL,
                CONSTRAINT "FK_Correspondences_Cases_CaseId" FOREIGN KEY ("CaseId") REFERENCES "Cases" ("Id") ON DELETE CASCADE,
                CONSTRAINT "FK_Correspondences_Employees_CreatedById" FOREIGN KEY ("CreatedById") REFERENCES "Employees" ("Id") ON DELETE CASCADE
            );

            INSERT INTO "Employees" ("Id", "Name", "Position", "PerformanceNumber", "CreatedDate", "IsActive")
            VALUES (1, 'مدير النظام', 'Admin', '1', '2024-01-01 00:00:00', 1);

            INSERT INTO "IssueCategories" ("Id", "CategoryName", "Description", "ColorCode")
            VALUES (1, 'عبث بالعداد', 'التلاعب في قراءات العداد أو كسره', '#e74c3c');

            INSERT INTO "Cases" ("Id", "CustomerName", "SubscriberNumber", "CategoryId", "Status", "CreatedDate", "CreatedById")
            VALUES (10, 'عميل قديم', '01/09/15/15/01/01/00', 1, 'جديدة', '2025-07-20 10:00:00', 1);

            -- Pre-existing duplicate YearlySequenceNumber to prove AddPerformanceIndexes is non-breaking
            INSERT INTO "Correspondences" ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "Sender", "MessageContent", "SentDate", "CreatedById", "CreatedDate")
            VALUES
                (1, 10, 1, '2025-0001', 'خدمة العملاء', 'مراسلة قديمة 1', '2025-07-20 10:10:00', 1, '2025-07-20 10:10:00'),
                (2, 10, 2, '2025-0001', 'خدمة العملاء', 'مراسلة قديمة مكررة', '2025-07-20 10:15:00', 1, '2025-07-20 10:15:00');
            """;

        await cmd.ExecuteNonQueryAsync();
        SqliteConnection.ClearAllPools();
    }
}
