using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class PreReleaseV1PolishTests : IDisposable
{
    private readonly string _tempRoot;

    public PreReleaseV1PolishTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CustomerIssuesV1PolishTests_{Guid.NewGuid():N}");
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
                // Best-effort temp cleanup
            }
        }
    }

    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;

        public TestDbContextFactory(string dbPath)
        {
            _options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
                .Options;
        }

        public AppDbContext CreateDbContext() => new AppDbContext(_options);
    }

    private sealed class StubSettingsService : ISettingsService
    {
        private int _backupCount;
        private int _backupRetention;

        public StubSettingsService(int backupCount, int backupRetention)
        {
            _backupCount = backupCount;
            _backupRetention = backupRetention;
        }

        public event EventHandler<SettingsChangedEventArgs>? SettingsChanged
        {
            add { }
            remove { }
        }

        public string GetAttachmentManagementMode() => "KeepOriginal";
        public void SetAttachmentManagementMode(string mode) { }
        public string GetCustomAttachmentsFolder() => string.Empty;
        public void SetCustomAttachmentsFolder(string folderPath) { }
        public bool GetOrganizeByDate() => false;
        public void SetOrganizeByDate(bool organizeByDate) { }
        public bool GetShowNotifications() => true;
        public void SetShowNotifications(bool showNotifications) { }
        public string GetLanguage() => "ar";
        public void SetLanguage(string language) { }
        public bool GetAutoBackup() => true;
        public void SetAutoBackup(bool autoBackup) { }
        public int GetBackupCount() => _backupCount;
        public void SetBackupCount(int count) => _backupCount = count;
        public int GetBackupRetention() => _backupRetention;
        public void SetBackupRetention(int days) => _backupRetention = days;
        public string GetDatabasePath() => string.Empty;
        public void SetDatabasePath(string path) { }
        public Task<bool> ExportSettingsAsync(string filePath) => Task.FromResult(true);
        public Task<bool> ImportSettingsAsync(string filePath) => Task.FromResult(true);
        public Task<string> GetSettingsAsJsonAsync() => Task.FromResult("{}");
        public Task<bool> LoadSettingsFromJsonAsync(string json) => Task.FromResult(true);
        public bool ValidateSettings() => true;
        public List<string> GetValidationErrors() => new();
        public void ResetToDefaults() { }
    }

    private async Task<(TestDbContextFactory Factory, string DbPath, string BackupDir)> CreateMigratedDbAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var backupDir = Path.Combine(_tempRoot, $"Backups_{name}");
        var factory = new TestDbContextFactory(dbPath);
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        return (factory, dbPath, backupDir);
    }

    private static Employee CreateAdminUser(int id = 1) => new()
    {
        Id = id,
        Name = "مدير النظام",
        Position = "مدير",
        PerformanceNumber = $"ADM-{id}",
        CreatedDate = new DateTime(2025, 1, 1),
        IsActive = true,
        Role = EmployeeRoles.Admin
    };

    #region B-01: SolvedDate & SolvedById State Transitions

    [Fact]
    public async Task B01_CreateAndUpdateCase_ManagesSolvedDateAndSolvedByIdAcrossAllTransitions()
    {
        var (factory, _, _) = await CreateMigratedDbAsync("b01_solved_transitions");

        int secondEmployeeId;
        await using (var ctx = factory.CreateDbContext())
        {
            var secondEmployee = new Employee
            {
                Name = "محمود حسن",
                Position = "فني متابعة",
                PerformanceNumber = "EMP-200",
                CreatedDate = new DateTime(2025, 1, 1),
                IsActive = true,
                Role = EmployeeRoles.Employee
            };
            ctx.Employees.Add(secondEmployee);
            await ctx.SaveChangesAsync();
            secondEmployeeId = secondEmployee.Id;
        }

        var caseService = new CaseService(factory);

        // 1. Create directly as CaseStatuses.Solved -> auto-stamps SolvedDate & SolvedById
        var createdSolved = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل محلول عند الإنشاء",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.Solved,
            ProblemDescription = "مشكلة محلولة فوراً",
            CreatedBy = null!
        }, creatorId: 1);

        Assert.NotNull(createdSolved.SolvedDate);
        Assert.Equal(1, createdSolved.SolvedById);

        // 2. Create as CaseStatuses.New -> SolvedDate & SolvedById stay null
        var createdNew = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل جديد",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ProblemDescription = "مشكلة جديدة",
            CreatedBy = null!
        }, creatorId: 1);

        Assert.Null(createdNew.SolvedDate);
        Assert.Null(createdNew.SolvedById);

        // 3. Transition CaseStatuses.New -> CaseStatuses.Solved by employee 2 -> stamps SolvedDate & SolvedById = 2
        createdNew.Status = CaseStatuses.Solved;
        await caseService.UpdateCaseAsync(createdNew, modifierId: secondEmployeeId);

        var afterSolve = await caseService.GetCaseByIdAsync(createdNew.Id);
        Assert.NotNull(afterSolve.SolvedDate);
        Assert.Equal(secondEmployeeId, afterSolve.SolvedById);
        var stampedSolvedDate = afterSolve.SolvedDate!.Value;

        // 4. Edit while staying CaseStatuses.Solved by employee 1 -> preserves original SolvedDate & SolvedById = 2
        afterSolve.ActionsTaken = "تحديث ملاحظات بعد الحل";
        await caseService.UpdateCaseAsync(afterSolve, modifierId: 1);

        var afterStaySolved = await caseService.GetCaseByIdAsync(createdNew.Id);
        Assert.Equal(stampedSolvedDate, afterStaySolved.SolvedDate);
        Assert.Equal(secondEmployeeId, afterStaySolved.SolvedById);

        // 5. Transition CaseStatuses.Solved -> CaseStatuses.Closed -> MUST PRESERVE SolvedDate & SolvedById (Guardrail 1)
        afterStaySolved.Status = CaseStatuses.Closed;
        await caseService.UpdateCaseAsync(afterStaySolved, modifierId: 1);

        var afterClose = await caseService.GetCaseByIdAsync(createdNew.Id);
        Assert.Equal(CaseStatuses.Closed, afterClose.Status);
        Assert.Equal(stampedSolvedDate, afterClose.SolvedDate);
        Assert.Equal(secondEmployeeId, afterClose.SolvedById);

        // 6. Edit while staying CaseStatuses.Closed -> STILL preserves SolvedDate & SolvedById
        afterClose.ActionsTaken = "أرشفة نهائية";
        await caseService.UpdateCaseAsync(afterClose, modifierId: 1);

        var afterStayClosed = await caseService.GetCaseByIdAsync(createdNew.Id);
        Assert.Equal(stampedSolvedDate, afterStayClosed.SolvedDate);
        Assert.Equal(secondEmployeeId, afterStayClosed.SolvedById);

        // 7. Reopen CaseStatuses.Closed -> CaseStatuses.InProgress -> clears SolvedDate & SolvedById
        afterStayClosed.Status = CaseStatuses.InProgress;
        await caseService.UpdateCaseAsync(afterStayClosed, modifierId: 1);

        var afterReopen = await caseService.GetCaseByIdAsync(createdNew.Id);
        Assert.Equal(CaseStatuses.InProgress, afterReopen.Status);
        Assert.Null(afterReopen.SolvedDate);
        Assert.Null(afterReopen.SolvedById);
    }

    #endregion

    #region B-05: Arabic-Indic & Persian Decimal Parsing

    [Theory]
    [InlineData("0", 0)]
    [InlineData("125.75", 125.75)]
    [InlineData("١٢٥٫٧٥", 125.75)]
    [InlineData("١٢٣٤٥", 12345)]
    [InlineData("۱۲۵٫۵", 125.5)]
    [InlineData(" ٠٫٥ ", 0.5)]
    public void B05_TryParseNonNegativeDecimal_AcceptsAsciiArabicIndicAndPersianDigits(string input, decimal expected)
    {
        var ok = ArabicTextNormalizer.TryParseNonNegativeDecimal(input, out var value);
        Assert.True(ok);
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("-1")]
    [InlineData("-١٥٫٥")]
    [InlineData("abc")]
    [InlineData("12.34.56")]
    public void B05_TryParseNonNegativeDecimal_RejectsNegativeAndInvalidInputs(string input)
    {
        var ok = ArabicTextNormalizer.TryParseNonNegativeDecimal(input, out var value);
        Assert.False(ok);
        Assert.Equal(0m, value);
    }

    #endregion

    #region B-09: BackupRetention + BackupCount + Last-Valid-Backup Safety Guard

    [Fact]
    public void B09_CleanupOldBackups_EnforcesRetentionAndCount_PreservesNewestAndSafetyBackups()
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var dbPath = Path.Combine(_tempRoot, "b09_retention.db");
        var backupDir = Path.Combine(_tempRoot, "Backups_b09");
        Directory.CreateDirectory(backupDir);

        var nowUtc = DateTime.UtcNow;

        // 2 recent regular backups (within 7-day retention)
        var recent1 = Path.Combine(backupDir, "backup_2026-12-26_10-00-00.db");
        var recent2 = Path.Combine(backupDir, "backup_2026-12-25_10-00-00.db");
        File.WriteAllText(recent1, "recent-1");
        File.WriteAllText(recent2, "recent-2");
        File.SetCreationTimeUtc(recent1, nowUtc.AddDays(-1));
        File.SetCreationTimeUtc(recent2, nowUtc.AddDays(-2));

        // 2 expired regular backups (older than 7-day retention) with companions
        var expired1 = Path.Combine(backupDir, "backup_2026-11-01_10-00-00.db");
        var expired2 = Path.Combine(backupDir, "backup_2026-10-01_10-00-00.db");
        File.WriteAllText(expired1, "expired-1");
        File.WriteAllText(expired1 + "-wal", "wal-1");
        File.WriteAllText(expired2, "expired-2");
        File.SetCreationTimeUtc(expired1, nowUtc.AddDays(-20));
        File.SetCreationTimeUtc(expired2, nowUtc.AddDays(-40));

        // 3 old safety backups (much older than retention — MUST ALWAYS survive)
        var preMigration = Path.Combine(backupDir, "pre_migration_2024-01-01_00-00-00_aaa.db");
        var preRestore = Path.Combine(backupDir, "pre_restore_2024-01-01_00-00-00_bbb.db");
        var preMaintenance = Path.Combine(backupDir, "pre_maintenance_2024-01-01_00-00-00_ccc.db");
        File.WriteAllText(preMigration, "safety-mig");
        File.WriteAllText(preRestore, "safety-res");
        File.WriteAllText(preMaintenance, "safety-mnt");
        File.SetCreationTimeUtc(preMigration, nowUtc.AddDays(-200));
        File.SetCreationTimeUtc(preRestore, nowUtc.AddDays(-200));
        File.SetCreationTimeUtc(preMaintenance, nowUtc.AddDays(-200));

        // BackupCount = 10, BackupRetention = 7 days -> should keep 2 recent regular backups + delete 2 expired ones
        var settings = new StubSettingsService(backupCount: 10, backupRetention: 7);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session, settingsService: settings);
        backupService.CleanupOldBackups();

        Assert.True(File.Exists(recent1));
        Assert.True(File.Exists(recent2));
        Assert.False(File.Exists(expired1));
        Assert.False(File.Exists(expired1 + "-wal"));
        Assert.False(File.Exists(expired2));
        Assert.True(File.Exists(preMigration));
        Assert.True(File.Exists(preRestore));
        Assert.True(File.Exists(preMaintenance));

        // Now age ALL remaining regular backups past 7 days -> Guardrail 3: MUST still keep the single newest valid regular backup!
        File.SetCreationTimeUtc(recent1, nowUtc.AddDays(-15));
        File.SetCreationTimeUtc(recent2, nowUtc.AddDays(-25));

        backupService.CleanupOldBackups();

        Assert.True(File.Exists(recent1));  // Newest regular backup preserved even though older than 7 days
        Assert.False(File.Exists(recent2)); // Older expired regular backup removed
        Assert.True(File.Exists(preMigration));
        Assert.True(File.Exists(preRestore));
        Assert.True(File.Exists(preMaintenance));
    }

    #endregion

    #region B-13: Case-Insensitive PerformanceNumber Uniqueness

    [Fact]
    public async Task B13_PerformanceNumberUniqueness_IsCaseInsensitiveAcrossEmployeeAndAuthServices()
    {
        var (factory, _, _) = await CreateMigratedDbAsync("b13_perf_ci");
        var session = new CurrentUserSession();
        session.SetCurrentUser(CreateAdminUser());

        var employeeService = new EmployeeService(factory, session);

        var created = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "طارق عادل",
            Position = "مهندس",
            PerformanceNumber = "emp01",
            IsActive = true,
            Role = EmployeeRoles.Employee
        });

        Assert.True(await employeeService.PerformanceNumberExistsAsync("EMP01"));
        Assert.True(await employeeService.PerformanceNumberExistsAsync("Emp01"));

        // Creating with different casing MUST throw InvalidOperationException
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            employeeService.CreateEmployeeAsync(new Employee
            {
                Name = "موظف مكرر",
                Position = "فني",
                PerformanceNumber = "EMP01",
                IsActive = true,
                Role = EmployeeRoles.Employee
            }));

        // Updating another employee to collide case-insensitively MUST throw
        var other = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "كريم نبيل",
            Position = "فني",
            PerformanceNumber = "emp02",
            IsActive = true,
            Role = EmployeeRoles.Employee
        });

        other.PerformanceNumber = "EMP01";
        await Assert.ThrowsAsync<InvalidOperationException>(() => employeeService.UpdateEmployeeAsync(other));

        // Updating same employee with different casing of its own PerformanceNumber succeeds
        created.PerformanceNumber = "EMP01";
        await employeeService.UpdateEmployeeAsync(created);
        Assert.Equal("EMP01", (await employeeService.GetEmployeeByIdAsync(created.Id)).PerformanceNumber);

        // AuthService.CompleteInitialAdminSetupAsync also rejects case-insensitive PerformanceNumber duplicate
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(), session);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authService.CompleteInitialAdminSetupAsync(
                existingEmployeeId: null,
                newAdminName: "مدير جديد",
                newAdminPerformanceNumber: "emp01",
                newAdminPosition: "مدير",
                password: "StrongPassword#2026"));
    }

    #endregion

    #region B-1: Arabic Smart Search Normalization

    [Theory]
    [InlineData("أحمد إبراهيم", "احمد ابراهيم", true)]
    [InlineData("إبراهيم العمارة", "عماره", true)]
    [InlineData("مصطفى على", "مصطفي علي", true)]
    [InlineData("مُحَمَّدٌ عَــلِي", "محمد علي", true)]
    [InlineData("عميل 0109555", "٠١٠٩", true)]
    [InlineData("عميل ٠١٠٩٥٥٥", "0109", true)]
    [InlineData("آمنة السيدة", "امنه السيده", true)]
    [InlineData("أحمد", "خالد", false)]
    public void B1_ArabicTextNormalizer_MatchesVariantsDiacriticsAndDigits(string source, string query, bool expected)
    {
        Assert.Equal(expected, ArabicTextNormalizer.ContainsNormalized(source, query));
    }

    [Fact]
    public async Task B1_CaseServiceSearchAndFilterHelper_NormalizeArabicWithoutMutatingStoredText()
    {
        var (factory, _, _) = await CreateMigratedDbAsync("b1_arabic_search");
        var caseService = new CaseService(factory);

        const string verbatimCustomerName = "أحمد إِبْرَاهِيم مصطفى عمارة";
        const string verbatimTitle = "شكوى مُحَمَّد على الفاتورة 0109";
        const string verbatimAddress = "شارع الجيزة - عمارة ٥";

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = verbatimCustomerName,
            Title = verbatimTitle,
            SubscriberNumber = "01/09/15/15/01/01/00",
            Address = verbatimAddress,
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ProblemDescription = "تأخر إصلاح العداد فى العمارة",
            CreatedBy = null!
        }, creatorId: 1);

        await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "الشركة",
            Receiver = "إدارة الصيانة",
            Subject = "متابعة إِصلاح عمارة ٥",
            MessageContent = "برجاء فحص عداد أحمد على الفور",
            SentDate = DateTime.Now,
            CreatedById = 1
        }, modifierId: 1);

        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = "صورة_العمارة_0109.pdf",
            FilePath = Path.Combine(_tempRoot, "صورة_العمارة_0109.pdf"),
            Description = "إيصال أحمد مصطفى",
            UploadDate = DateTime.Now,
            UploadedById = 1
        });

        // 1. SearchCasesAsync matches Alef, Ta Marbuta, Alef Maksura, tashkeel, and Arabic-Indic digits
        Assert.Single(await caseService.SearchCasesAsync("احمد"));
        Assert.Single(await caseService.SearchCasesAsync("ابراهيم"));
        Assert.Single(await caseService.SearchCasesAsync("عماره"));
        Assert.Single(await caseService.SearchCasesAsync("مصطفي"));
        Assert.Single(await caseService.SearchCasesAsync("محمد علي"));
        Assert.Single(await caseService.SearchCasesAsync("٠١٠٩"));

        // 2. AdvancedSearchCasesAsync matches normalized customer, address, correspondence & attachment without hydrating child graphs
        var advByCorr = (await caseService.AdvancedSearchCasesAsync(
            customerName: "مصطفي عماره",
            subscriberNumber: "٠١٠٩١٥١٥",
            address: "عماره 5",
            status: null,
            year: null,
            dateField: null,
            category: null,
            correspondenceText: "اصلاح عماره 5",
            attachmentText: "ايصال احمد مصطفي",
            title: "محمد علي")).ToList();

        Assert.Single(advByCorr);
        Assert.Equal(createdCase.Id, advByCorr[0].Id);
        Assert.Empty(advByCorr[0].Correspondences); // B-10: no child graph hydration
        Assert.Empty(advByCorr[0].Attachments);     // B-10: no child graph hydration

        // 3. SearchCasesComprehensiveAsync (Comprehensive + specific fields)
        var compByCorr = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            SearchField = SearchFieldTypes.Comprehensive,
            SearchValue = "ايصال احمد"
        })).ToList();
        Assert.Single(compByCorr);
        Assert.Empty(compByCorr[0].Attachments);

        // 4. CaseFilterHelper in-memory parity
        var allCases = (await caseService.GetAllCasesAsync()).ToList();
        Assert.Single(CaseFilterHelper.FilterCases(allCases, "احمد ابراهيم", "اسم العميل", "الكل", "الكل", "الكل"));
        Assert.Single(CaseFilterHelper.FilterCases(allCases, "مصطفي عماره", "اسم العميل", "الكل", "الكل", "الكل"));
        Assert.Single(CaseFilterHelper.FilterCases(allCases, "محمد علي", "عنوان القضية", "الكل", "الكل", "الكل"));

        // 5. Stored verbatim text in SQLite was NEVER mutated
        var reloaded = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.Equal(verbatimCustomerName, reloaded.CustomerName);
        Assert.Equal(verbatimTitle, reloaded.Title);
        Assert.Equal(verbatimAddress, reloaded.Address);
    }

    #endregion

    #region B-10: SQL-Side Statistics & Active Cases Parity

    [Fact]
    public async Task B10_GetCaseStatisticsAsyncAndGetActiveCasesAsync_MatchExpectedAggregatesAndResolutionTime()
    {
        var (factory, _, _) = await CreateMigratedDbAsync("b10_stats_active");
        var caseService = new CaseService(factory);
        var now = DateTime.Now;

        // 1. Active CaseStatuses.New case (created this month)
        var newCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل جديد",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = now.AddHours(-2),
            CreatedBy = null!
        }, creatorId: 1);

        // 2. Active CaseStatuses.InProgress case (created this year)
        var inProgressCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل قيد التنفيذ",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            CreatedDate = now.AddHours(-1),
            CreatedBy = null!
        }, creatorId: 1);

        // 3. Solved case with 4-day resolution time
        var solvedCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل محلول",
            CategoryId = 2,
            Category = null!,
            Status = CaseStatuses.Solved,
            CreatedDate = now.AddDays(-4),
            SolvedDate = now,
            CreatedBy = null!
        }, creatorId: 1);

        // 4. Solved then closed (CaseStatuses.Closed) case with 6-day resolution time (B-01 preserves SolvedDate on close!)
        var solvedThenClosed = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل محلول ومغلق",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.Solved,
            CreatedDate = now.AddDays(-6),
            SolvedDate = now,
            CreatedBy = null!
        }, creatorId: 1);
        solvedThenClosed.Status = CaseStatuses.Closed;
        await caseService.UpdateCaseAsync(solvedThenClosed, modifierId: 1);

        // Add 1 attachment and 1 correspondence
        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = newCase.Id,
            FileName = "doc.pdf",
            FilePath = Path.Combine(_tempRoot, "doc.pdf"),
            UploadDate = now,
            UploadedById = 1
        });
        await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = inProgressCase.Id,
            MessageContent = "مراسلة متابعة",
            SentDate = now,
            CreatedById = 1
        }, modifierId: 1);

        // Verify GetActiveCasesAsync returns ONLY the 2 active cases
        var activeCases = (await caseService.GetActiveCasesAsync()).ToList();
        Assert.Equal(2, activeCases.Count);
        Assert.Contains(activeCases, c => c.Id == newCase.Id);
        Assert.Contains(activeCases, c => c.Id == inProgressCase.Id);
        Assert.DoesNotContain(activeCases, c => c.Id == solvedCase.Id || c.Id == solvedThenClosed.Id);

        // Verify GetCaseStatisticsAsync SQL aggregates
        var stats = await caseService.GetCaseStatisticsAsync();
        Assert.Equal(4, stats.TotalCases);
        Assert.Equal(1, stats.NewCases);
        Assert.Equal(1, stats.InProgressCases);
        Assert.Equal(1, stats.SolvedCases);
        Assert.Equal(1, stats.ClosedCases);
        Assert.Equal(2, stats.ActiveCases);
        Assert.Equal(1, stats.TotalAttachments);
        Assert.Equal(1, stats.TotalCorrespondences);
        Assert.False(string.IsNullOrWhiteSpace(stats.MostCommonCategory));
        Assert.False(string.IsNullOrWhiteSpace(stats.MostActiveEmployee));
        Assert.True(stats.CasesByCategory.Values.Sum() == 4);
        Assert.True(stats.CasesByYear.Values.Sum() == 4);

        // Average resolution time across solved (4 days) + closed-after-solved (6 days) = 5.0 days
        Assert.InRange(stats.AverageResolutionTime, 4.95, 5.05);
    }

    #endregion
}
