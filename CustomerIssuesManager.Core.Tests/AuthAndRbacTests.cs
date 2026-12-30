using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class AuthAndRbacTests : IDisposable
{
    private readonly string _tempRoot;

    public AuthAndRbacTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CustomerIssuesAuthRbacTests_{Guid.NewGuid():N}");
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
                // Ignore best-effort temp cleanup failure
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

    private async Task<(TestDbContextFactory Factory, string DbPath, string BackupDir)> CreateMigratedDatabaseAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var backupDir = Path.Combine(_tempRoot, $"backups_{name}");
        var factory = new TestDbContextFactory(dbPath);
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        return (factory, dbPath, backupDir);
    }

    [Fact]
    public void Pbkdf2PasswordHasher_HashesVerifiesRejectsWrongPasswordAndUsesUniqueSalts()
    {
        var hasher = new Pbkdf2PasswordHasher();

        var hash1 = hasher.HashPassword("Secret#123");
        var hash2 = hasher.HashPassword("Secret#123");

        Assert.NotEqual(hash1, hash2); // Unique random salts
        Assert.StartsWith("v1$PBKDF2-SHA256$600000$", hash1, StringComparison.Ordinal);
        Assert.Equal(5, hash1.Split('$').Length);

        Assert.True(hasher.VerifyPassword("Secret#123", hash1));
        Assert.True(hasher.VerifyPassword("Secret#123", hash2));
        Assert.False(hasher.VerifyPassword("WrongPass99", hash1));
        Assert.False(hasher.VerifyPassword("Secret#123 ", hash1)); // Must NOT trim/mutate password
        Assert.False(hasher.VerifyPassword(" Secret#123", hash1));
        Assert.False(hasher.VerifyPassword(null, hash1));
        Assert.False(hasher.VerifyPassword("Secret#123", null));
        Assert.False(hasher.VerifyPassword("Secret#123", "not-a-valid-hash"));
        Assert.False(hasher.VerifyPassword("Secret#123", "v2$PBKDF2-SHA256$100000$AAAA$BBBB"));
    }

    [Fact]
    public void Pbkdf2PasswordHasher_PasswordPolicy_EnforcesSixNonWhitespaceCharsWithoutMutating()
    {
        var hasher = new Pbkdf2PasswordHasher();

        Assert.False(hasher.ValidatePasswordPolicy(null).IsValid);
        Assert.False(hasher.ValidatePasswordPolicy("").IsValid);
        Assert.False(hasher.ValidatePasswordPolicy("       ").IsValid);
        Assert.False(hasher.ValidatePasswordPolicy("12345").IsValid);
        Assert.False(hasher.ValidatePasswordPolicy("  12345  ").IsValid);

        Assert.True(hasher.ValidatePasswordPolicy("123456").IsValid);
        Assert.True(hasher.ValidatePasswordPolicy("  123456  ").IsValid);

        var ex = Assert.Throws<ArgumentException>(() => hasher.HashPassword("abc"));
        Assert.DoesNotContain("abc", ex.Message, StringComparison.Ordinal);

        // Verify password with spaces is preserved verbatim (not trimmed)
        var paddedHash = hasher.HashPassword("  123456  ");
        Assert.True(hasher.VerifyPassword("  123456  ", paddedHash));
        Assert.False(hasher.VerifyPassword("123456", paddedHash));
    }

    [Fact]
    public async Task Migration_AddEmployeeAuthAndRoles_LegacyEmployeesDefaultSafely()
    {
        var dbPath = Path.Combine(_tempRoot, "legacy_auth_migration.db");
        var backupDir = Path.Combine(_tempRoot, "backups_legacy_auth");

        // Create legacy pre-migration database with 2 existing employees
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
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
                    "SolvedById" INTEGER NULL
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
                    "UploadedById" INTEGER NOT NULL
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
                    "NewValues" TEXT NULL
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
                    "CreatedDate" TEXT NOT NULL
                );
                INSERT INTO "Employees" ("Id", "Name", "Position", "PerformanceNumber", "CreatedDate", "IsActive")
                VALUES
                    (1, 'مدير النظام', 'Admin', '1', '2024-01-01 00:00:00', 1),
                    (2, 'محمد علي', 'موظف استقبال', '202', '2024-02-01 00:00:00', 1);
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var factory = new TestDbContextFactory(dbPath);
        var session = new CurrentUserSession(); // Unauthenticated!
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session);
        var migrationService = new DatabaseMigrationService(backupService, factory);

        // Startup migration + pre-migration backup MUST succeed with unauthenticated session
        var migrationResult = await migrationService.InitializeDatabaseAsync(backupDir);
        Assert.True(migrationResult.BackupCreated);
        Assert.Contains(migrationResult.AppliedMigrations, m => m.EndsWith("_AddEmployeeAuthAndRoles", StringComparison.Ordinal));

        await using var verifyContext = factory.CreateDbContext();
        var employees = await verifyContext.Employees.AsNoTracking().OrderBy(e => e.Id).ToListAsync();
        Assert.Equal(2, employees.Count);
        Assert.All(employees, emp =>
        {
            Assert.Equal(EmployeeRoles.Employee, emp.Role);
            Assert.Null(emp.PasswordHash);
            Assert.False(emp.MustChangePassword);
        });
    }

    [Fact]
    public async Task InitialAdminBootstrap_PromotesExistingOrCreatesNew_AndBlocksSecondBootstrap()
    {
        var (factory, _, _) = await CreateMigratedDatabaseAsync("bootstrap_promote");
        var session = new CurrentUserSession();
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(iterations: 10_000), session);

        Assert.False(await authService.HasActiveAdminAsync());

        var admin = await authService.CompleteInitialAdminSetupAsync(
            existingEmployeeId: 1,
            newAdminName: null,
            newAdminPerformanceNumber: null,
            newAdminPosition: null,
            password: "AdminPass#2026");

        Assert.Equal(1, admin.Id);
        Assert.Equal(EmployeeRoles.Admin, admin.Role);
        Assert.Null(admin.PasswordHash); // Sanitized return
        Assert.False(admin.MustChangePassword);
        Assert.True(await authService.HasActiveAdminAsync());

        // Second bootstrap attempt MUST be blocked
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authService.CompleteInitialAdminSetupAsync(1, null, null, null, "AnotherPass123"));

        // Also test creating a brand-new Admin when no active employees exist
        var (emptyFactory, _, _) = await CreateMigratedDatabaseAsync("bootstrap_create_new");
        await using (var ctx = emptyFactory.CreateDbContext())
        {
            var seeded = await ctx.Employees.SingleAsync(e => e.Id == 1);
            seeded.IsActive = false;
            await ctx.SaveChangesAsync();
        }

        var emptyAuthService = new AuthService(emptyFactory, new Pbkdf2PasswordHasher(iterations: 10_000), new CurrentUserSession());
        Assert.False(await emptyAuthService.HasActiveAdminAsync());

        var createdAdmin = await emptyAuthService.CompleteInitialAdminSetupAsync(
            existingEmployeeId: null,
            newAdminName: "أحمد المدير",
            newAdminPerformanceNumber: "900",
            newAdminPosition: "مدير النظام",
            password: "FirstAdmin#99");

        Assert.Equal("أحمد المدير", createdAdmin.Name);
        Assert.Equal(EmployeeRoles.Admin, createdAdmin.Role);
        Assert.True(await emptyAuthService.HasActiveAdminAsync());
    }

    [Fact]
    public async Task AuthLifecycle_FirstLoginSetup_NormalLogin_WrongPassword_Inactive_AdminResetAndForcedChange()
    {
        var (factory, _, _) = await CreateMigratedDatabaseAsync("auth_lifecycle");
        var session = new CurrentUserSession();
        var hasher = new Pbkdf2PasswordHasher(iterations: 10_000);
        var authService = new AuthService(factory, hasher, session);
        var employeeService = new EmployeeService(factory, session);

        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "Admin#1234");
        session.SetCurrentUser(admin);

        var regularEmp = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "سارة حسن",
            Position = "خدمة عملاء",
            PerformanceNumber = "105",
            IsActive = true,
            Role = EmployeeRoles.Employee
        });

        var inactiveEmp = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "حساب موقوف",
            Position = "فني",
            PerformanceNumber = "106",
            IsActive = false,
            Role = EmployeeRoles.Employee
        });

        // 1. Inactive employee rejected
        var inactiveResult = await authService.AuthenticateAsync(inactiveEmp.Id, "anything123");
        Assert.Equal(AuthStatus.InactiveEmployee, inactiveResult.Status);

        // 2. First login with null PasswordHash -> RequiresInitialPasswordSetup
        var firstLoginResult = await authService.AuthenticateAsync(regularEmp.Id, null);
        Assert.Equal(AuthStatus.RequiresInitialPasswordSetup, firstLoginResult.Status);

        // 3. Set initial password
        var afterInitialSetup = await authService.SetInitialPasswordAsync(regularEmp.Id, "Initial#123");
        Assert.Null(afterInitialSetup.PasswordHash);

        // Setting initial password twice is blocked
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authService.SetInitialPasswordAsync(regularEmp.Id, "Second#123"));

        // 4. Wrong password rejected, right password succeeds
        var wrongResult = await authService.AuthenticateAsync(regularEmp.Id, "Wrong#999");
        Assert.Equal(AuthStatus.InvalidCredentials, wrongResult.Status);

        var okResult = await authService.AuthenticateAsync(regularEmp.Id, "Initial#123");
        Assert.Equal(AuthStatus.Success, okResult.Status);
        Assert.NotNull(okResult.Employee);
        Assert.Null(okResult.Employee!.PasswordHash);

        // 5. Admin resets password -> sets MustChangePassword = true
        session.SetCurrentUser(admin);
        await authService.AdminResetPasswordAsync(regularEmp.Id, "TempPass#77");

        session.Clear(); // Pre-session login attempt
        var forcedResult = await authService.AuthenticateAsync(regularEmp.Id, "TempPass#77");
        Assert.Equal(AuthStatus.RequiresPasswordChange, forcedResult.Status);

        // Forced change MUST verify currentPassword (temporary password)
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authService.ChangeOwnPasswordAsync(regularEmp.Id, "WrongTemp#00", "FinalPass#88"));

        var afterForcedChange = await authService.ChangeOwnPasswordAsync(regularEmp.Id, "TempPass#77", "FinalPass#88");
        Assert.False(afterForcedChange.MustChangePassword);

        // Now login succeeds with the new password and old temp password fails
        Assert.Equal(AuthStatus.InvalidCredentials, (await authService.AuthenticateAsync(regularEmp.Id, "TempPass#77")).Status);
        Assert.Equal(AuthStatus.Success, (await authService.AuthenticateAsync(regularEmp.Id, "FinalPass#88")).Status);
    }

    [Fact]
    public async Task LastAdminGuard_PreventsDemotingDeactivatingOrDeletingSoleActiveAdmin_AndAllowsWhenTwoExist()
    {
        var (factory, _, _) = await CreateMigratedDatabaseAsync("last_admin_guard");
        var session = new CurrentUserSession();
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(iterations: 10_000), session);
        var employeeService = new EmployeeService(factory, session);

        var admin1 = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "Admin1#Pass");
        session.SetCurrentUser(admin1);

        // All 4 ways of removing the sole active Admin MUST fail
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authService.UpdateEmployeeRoleAsync(admin1.Id, EmployeeRoles.Employee));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            employeeService.UpdateEmployeeAsync(new Employee
            {
                Id = admin1.Id,
                Name = admin1.Name,
                Position = admin1.Position,
                PerformanceNumber = admin1.PerformanceNumber,
                IsActive = true,
                Role = EmployeeRoles.Employee
            }));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            employeeService.UpdateEmployeeAsync(new Employee
            {
                Id = admin1.Id,
                Name = admin1.Name,
                Position = admin1.Position,
                PerformanceNumber = admin1.PerformanceNumber,
                IsActive = false,
                Role = EmployeeRoles.Admin
            }));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            employeeService.DeleteEmployeeAsync(admin1.Id));

        // Add a second active Admin
        var admin2 = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "مدير ثاني",
            Position = "مدير",
            PerformanceNumber = "200",
            IsActive = true,
            Role = EmployeeRoles.Admin
        });

        // Now demoting admin1 succeeds because admin2 remains active Admin
        var demoted = await authService.UpdateEmployeeRoleAsync(admin1.Id, EmployeeRoles.Employee);
        Assert.Equal(EmployeeRoles.Employee, demoted.Role);

        // Switch session to admin2 (the now-sole active Admin)
        session.SetCurrentUser(admin2);

        // Deleting admin2 is now blocked again by Last-Admin Guard
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            employeeService.DeleteEmployeeAsync(admin2.Id));
    }

    [Fact]
    public async Task CoreRbac_EnforcesExactPermissionMatrix_AcrossEmployeeAdminAndStartup()
    {
        var (factory, dbPath, backupDir) = await CreateMigratedDatabaseAsync("rbac_matrix");
        var session = new CurrentUserSession();
        var hasher = new Pbkdf2PasswordHasher(iterations: 10_000);
        var authService = new AuthService(factory, hasher, session);
        var employeeService = new EmployeeService(factory, session);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session);
        var fileManager = new FileManagerService(Path.Combine(_tempRoot, "Attachments_rbac"));
        var caseService = new CaseService(factory, fileManager);

        // 1. Unauthenticated startup operations MUST succeed
        var preMigrationBackup = await backupService.CreatePreMigrationBackupAsync(dbPath, backupDir);
        Assert.True(File.Exists(preMigrationBackup));
        await backupService.CreateAutomaticBackupAsync();
        backupService.CleanupOldBackupsOnStartup();

        // Unauthenticated manual backup / restore / employee write MUST fail
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => backupService.CreateBackupAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => backupService.RestoreBackupAsync(preMigrationBackup));
        Assert.Throws<UnauthorizedAccessException>(() => backupService.CleanupOldBackups());

        // Bootstrap Admin and create an Employee
        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "AdminRbac#1");
        session.SetCurrentUser(admin);

        var regularEmp = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "موظف عادي",
            Position = "خدمة عملاء",
            PerformanceNumber = "301",
            IsActive = true,
            Role = EmployeeRoles.Employee
        });
        await authService.SetInitialPasswordAsync(regularEmp.Id, "EmpPass#301");

        // Admin creates a valid backup file for restore testing
        await backupService.CreateBackupAsync();
        var validBackup = Directory.GetFiles(backupDir, "backup_*.db").First();

        // 2. Switch to Employee session -> verify Admin-only operations are BLOCKED
        session.SetCurrentUser(regularEmp);

        var createEmpEx = await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            employeeService.CreateEmployeeAsync(new Employee
            {
                Name = "محاولة غير مصرح بها",
                PerformanceNumber = "999",
                IsActive = true
            }));
        Assert.Equal(CurrentUserSession.AdminOnlyErrorMessage, createEmpEx.Message);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            employeeService.UpdateEmployeeAsync(new Employee
            {
                Id = regularEmp.Id,
                Name = "تعديل غير مصرح",
                PerformanceNumber = "301",
                IsActive = true
            }));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            employeeService.DeleteEmployeeAsync(regularEmp.Id));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            authService.UpdateEmployeeRoleAsync(regularEmp.Id, EmployeeRoles.Admin));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            authService.AdminResetPasswordAsync(admin.Id, "Hacked#123"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            authService.ChangeOwnPasswordAsync(admin.Id, "AdminRbac#1", "Hacked#456"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => backupService.CreateBackupAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => backupService.RestoreBackupAsync(validBackup));
        Assert.Throws<UnauthorizedAccessException>(() => backupService.CleanupOldBackups());

        // SettingsService writes blocked for Employee (reads still allowed)
        var settingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");
        string? originalSettingsJson = File.Exists(settingsPath) ? File.ReadAllText(settingsPath) : null;
        try
        {
            var settingsService = new SettingsService(session);
            _ = settingsService.GetDatabasePath();
            _ = settingsService.GetAutoBackup();

            Assert.Throws<UnauthorizedAccessException>(() => settingsService.SetShowNotifications(false));
            Assert.Throws<UnauthorizedAccessException>(() => settingsService.SetAutoBackup(false));
            Assert.Throws<UnauthorizedAccessException>(() => settingsService.SetBackupCount(5));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => settingsService.LoadSettingsFromJsonAsync("{}"));
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => settingsService.ImportSettingsAsync("missing.json"));
        }
        finally
        {
            if (originalSettingsJson != null)
                File.WriteAllText(settingsPath, originalSettingsJson);
            else if (File.Exists(settingsPath))
                File.Delete(settingsPath);
        }

        // 3. Employee SUCCEEDS on all allowed operations (cases, delete case, correspondences, attachments, lookups, audit logs, own password)
        var categories = (await caseService.GetAllCategoriesAsync()).ToList();
        Assert.NotEmpty(categories);
        Assert.NotEmpty(await employeeService.GetActiveEmployeesAsync());

        var case1 = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل الموظف 1",
            SubscriberNumber = "01/02/03/04/05/06/07",
            CategoryId = categories[0].Id,
            Category = null!,
            Status = "جديدة",
            CreatedById = regularEmp.Id,
            CreatedBy = null!
        }, creatorId: regularEmp.Id);

        var case2 = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل الموظف 2",
            SubscriberNumber = "01/02/03/04/05/06/08",
            CategoryId = categories[0].Id,
            Category = null!,
            Status = "جديدة",
            CreatedById = regularEmp.Id,
            CreatedBy = null!
        }, creatorId: regularEmp.Id);

        case1.Status = "قيد التنفيذ";
        await caseService.UpdateCaseAsync(case1, modifierId: regularEmp.Id);

        var corr = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = case1.Id,
            Sender = "الشركة",
            MessageContent = "مراسلة موظف",
            SentDate = DateTime.Now,
            CreatedById = regularEmp.Id
        }, modifierId: regularEmp.Id);

        corr.MessageContent = "مراسلة معدلة";
        await caseService.UpdateCorrespondenceAsync(corr, modifierId: regularEmp.Id);
        await caseService.DeleteCorrespondenceAsync(corr.Id);

        var sampleFile = Path.Combine(_tempRoot, "sample_emp.txt");
        await File.WriteAllTextAsync(sampleFile, "test attachment");
        var att = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = case1.Id,
            FileName = "sample_emp.txt",
            FilePath = sampleFile,
            UploadedById = regularEmp.Id,
            UploadDate = DateTime.Now
        });
        await caseService.MoveAttachmentToCaseAsync(att.Id, case2.Id, modifierId: regularEmp.Id);
        await caseService.DeleteAttachmentAsync(att.Id);

        // Employee can read AuditLogs and delete cases
        var loadedCase1 = await caseService.GetCaseByIdAsync(case1.Id);
        Assert.NotEmpty(loadedCase1.AuditLogs);
        await caseService.DeleteCaseAsync(case1.Id, deleterId: regularEmp.Id);

        // Employee can change their own password
        await authService.ChangeOwnPasswordAsync(regularEmp.Id, "EmpPass#301", "EmpNewPass#302");

        // 4. Admin succeeds on all Admin operations
        session.SetCurrentUser(admin);
        await backupService.CreateBackupAsync();
        await authService.UpdateEmployeeRoleAsync(regularEmp.Id, EmployeeRoles.Admin);
        await authService.AdminResetPasswordAsync(regularEmp.Id, "AdminReset#555");
    }

    [Fact]
    public async Task AuditLogs_AuthAndRoleEvents_AreCompactFlatJsonWithZeroSecretLeakage_AndPasswordHashIsJsonIgnored()
    {
        var (factory, _, _) = await CreateMigratedDatabaseAsync("audit_no_secrets");
        var session = new CurrentUserSession();
        var hasher = new Pbkdf2PasswordHasher(iterations: 10_000);
        var authService = new AuthService(factory, hasher, session);
        var employeeService = new EmployeeService(factory, session);

        const string adminPass = "SuperSecretAdmin!2026";
        const string initialEmpPass = "InitEmpSecret!2026";
        const string changedEmpPass = "NewEmpSecret!2026";
        const string tempResetPass = "TempResetSecret!2026";

        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, adminPass);
        session.SetCurrentUser(admin);

        var emp = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "خالد فوزي",
            Position = "موظف",
            PerformanceNumber = "401",
            IsActive = true,
            Role = EmployeeRoles.Employee
        });

        await authService.SetInitialPasswordAsync(emp.Id, initialEmpPass);
        session.SetCurrentUser(emp);
        await authService.ChangeOwnPasswordAsync(emp.Id, initialEmpPass, changedEmpPass);

        session.SetCurrentUser(admin);
        await authService.AdminResetPasswordAsync(emp.Id, tempResetPass);
        await authService.UpdateEmployeeRoleAsync(emp.Id, EmployeeRoles.Admin);

        await using var verifyContext = factory.CreateDbContext();
        var logs = await verifyContext.AuditLogs.AsNoTracking().ToListAsync();
        var dbEmployees = await verifyContext.Employees.AsNoTracking().ToListAsync();

        Assert.Contains(logs, l => l.ActionType == "InitialAdminSetup");
        Assert.Contains(logs, l => l.ActionType == "PasswordChanged");
        Assert.Contains(logs, l => l.ActionType == "PasswordResetByAdmin");
        Assert.Contains(logs, l => l.ActionType == "EmployeeRoleChanged");

        var secretsToForbid = new List<string>
        {
            adminPass,
            initialEmpPass,
            changedEmpPass,
            tempResetPass,
            "v1$PBKDF2-SHA256"
        };

        foreach (var dbEmp in dbEmployees.Where(e => !string.IsNullOrWhiteSpace(e.PasswordHash)))
        {
            secretsToForbid.Add(dbEmp.PasswordHash!);
            var parts = dbEmp.PasswordHash!.Split('$');
            if (parts.Length == 5)
            {
                secretsToForbid.Add(parts[3]); // salt
                secretsToForbid.Add(parts[4]); // derived key
            }

            // Defense-in-depth: Employee.PasswordHash must carry [JsonIgnore]
            var serializedEmployee = JsonSerializer.Serialize(dbEmp);
            Assert.DoesNotContain("PasswordHash", serializedEmployee, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(dbEmp.PasswordHash!, serializedEmployee, StringComparison.Ordinal);
        }

        foreach (var log in logs)
        {
            var combined = $"{log.ActionDescription} | {log.OldValues} | {log.NewValues}";
            foreach (var secret in secretsToForbid)
            {
                Assert.DoesNotContain(secret, combined, StringComparison.Ordinal);
            }

            // Confirm JSON payloads are compact flat objects (no nested objects/arrays)
            if (!string.IsNullOrWhiteSpace(log.NewValues))
            {
                using var doc = JsonDocument.Parse(log.NewValues);
                Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    Assert.NotEqual(JsonValueKind.Object, prop.Value.ValueKind);
                    Assert.NotEqual(JsonValueKind.Array, prop.Value.ValueKind);
                }
            }
        }
    }

    [Fact]
    public async Task DependencyInjection_AllNewAuthAndRbacServices_ValidateScopesAndOnBuild()
    {
        var dbPath = Path.Combine(_tempRoot, "di_auth_rbac.db");
        var services = new ServiceCollection();

        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ICurrentUserSession, CurrentUserSession>();
        services.AddSingleton<ILoggingService, LoggingService>();
        services.AddSingleton<ISettingsService>(sp =>
            new SettingsService(sp.GetRequiredService<ICurrentUserSession>()));
        services.AddDbContextFactory<AppDbContext>((_, options) =>
            options.UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath)));
        services.AddSingleton<IFileManagerService>(sp =>
            new FileManagerService(
                sp.GetRequiredService<ISettingsService>(),
                sp.GetRequiredService<ICurrentUserSession>()));
        services.AddSingleton<ICaseService>(sp =>
            new CaseService(
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                sp.GetRequiredService<IFileManagerService>()));
        services.AddSingleton<IAuthService>(sp =>
            new AuthService(
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
                sp.GetRequiredService<IPasswordHasher>(),
                sp.GetRequiredService<ICurrentUserSession>()));
        services.AddSingleton<IEmployeeService>(sp =>
            new EmployeeService(
                sp.GetRequiredService<IDbContextFactory<AppDbContext>>(),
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

        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        var migrationService = provider.GetRequiredService<IDatabaseMigrationService>();
        await migrationService.InitializeDatabaseAsync(Path.Combine(_tempRoot, "di_auth_backups"));

        var authService = provider.GetRequiredService<IAuthService>();
        Assert.False(await authService.HasActiveAdminAsync());
    }

    [Fact]
    public async Task LastAdminGuard_CaseInsensitiveRole_RecognizesLowercaseAndUppercaseAdminRows()
    {
        var (factory, _, _) = await CreateMigratedDatabaseAsync("last_admin_case_insensitive");
        var session = new CurrentUserSession();
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(iterations: 10_000), session);
        var employeeService = new EmployeeService(factory, session);

        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "CaseAdmin#123");
        session.SetCurrentUser(admin);

        // Simulate legacy or manually-edited lowercase/padded role in SQLite
        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.ExecuteSqlRawAsync("UPDATE \"Employees\" SET \"Role\" = '  admin  ' WHERE \"Id\" = 1;");
        }

        Assert.True(await authService.HasActiveAdminAsync());

        // Last-Admin Guard must still block demotion, deactivation, and deletion across both services
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            authService.UpdateEmployeeRoleAsync(1, EmployeeRoles.Employee));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            employeeService.UpdateEmployeeAsync(new Employee
            {
                Id = 1,
                Name = admin.Name,
                Position = admin.Position,
                PerformanceNumber = admin.PerformanceNumber,
                IsActive = false,
                Role = EmployeeRoles.Admin
            }));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            employeeService.DeleteEmployeeAsync(1));
    }

    [Fact]
    public async Task LastAdminGuard_ConcurrentDemotionAndDeactivationAcrossServices_AlwaysPreservesAtLeastOneActiveAdmin()
    {
        var (factory, _, _) = await CreateMigratedDatabaseAsync("last_admin_concurrent");
        var admin1Session = new CurrentUserSession();
        var admin2Session = new CurrentUserSession();
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(iterations: 10_000), admin1Session);
        var setupEmployeeService = new EmployeeService(factory, admin1Session);
        var employeeService = new EmployeeService(factory, admin2Session);

        var admin1 = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "AdminOne#123");
        admin1Session.SetCurrentUser(admin1);

        var admin2 = await setupEmployeeService.CreateEmployeeAsync(new Employee
        {
            Name = "مدير متزامن 2",
            Position = "مدير",
            PerformanceNumber = "CONC-ADMIN-2",
            IsActive = true,
            Role = EmployeeRoles.Admin
        });
        admin2Session.SetCurrentUser(admin2);

        // Race AuthService.UpdateEmployeeRoleAsync (admin1 session demoting admin1) vs
        // EmployeeService.DeleteEmployeeAsync (admin2 session deactivating admin2) using independent
        // sessions so both callers always pass EnsureAdmin() and contend deterministically on AdminGuardLock.
        var startGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var task1 = Task.Run(async () =>
        {
            await startGate.Task;
            await authService.UpdateEmployeeRoleAsync(admin1.Id, EmployeeRoles.Employee);
        });

        var task2 = Task.Run(async () =>
        {
            await startGate.Task;
            await employeeService.DeleteEmployeeAsync(admin2.Id);
        });

        startGate.SetResult(true);

        var outcomes = new List<Exception?>();
        foreach (var task in new[] { task1, task2 })
        {
            try
            {
                await task;
                outcomes.Add(null);
            }
            catch (Exception ex)
            {
                outcomes.Add(ex);
            }
        }

        // Exactly one must succeed and the other must fail deterministically with LastAdminGuardMessage
        Assert.Equal(1, outcomes.Count(ex => ex == null));
        var failure = Assert.Single(outcomes, ex => ex != null);
        var invalidOp = Assert.IsType<InvalidOperationException>(failure);
        Assert.Equal(AuthService.LastAdminGuardMessage, invalidOp.Message);

        // Database must still have exactly 1 active Admin
        Assert.True(await authService.HasActiveAdminAsync());
        await using (var verifyCtx = factory.CreateDbContext())
        {
            var remainingActiveAdmins = await verifyCtx.Employees
                .AsNoTracking()
                .CountAsync(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == "ADMIN");
            Assert.Equal(1, remainingActiveAdmins);
        }

        SqliteConnection.ClearAllPools();
    }

    [Fact]
    public async Task LastAdminGuard_SharedSessionSelfDemotionRace_PreservesLastAdminAndEnforcesExceptionContract()
    {
        var (factory, _, _) = await CreateMigratedDatabaseAsync("last_admin_shared_session_race");
        var sharedSession = new CurrentUserSession();
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(iterations: 10_000), sharedSession);
        var employeeService = new EmployeeService(factory, sharedSession);

        var admin1 = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "AdminOne#123");
        sharedSession.SetCurrentUser(admin1);

        var admin2 = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "مدير متزامن مشترك 2",
            Position = "مدير",
            PerformanceNumber = "CONC-SHARED-2",
            IsActive = true,
            Role = EmployeeRoles.Admin
        });

        // Both calls share admin1's session: if task1 self-demotes admin1 before task2 reaches EnsureAdmin(),
        // task2 must fail with UnauthorizedAccessException; otherwise both reach AdminGuardLock and the
        // loser must fail with InvalidOperationException(LastAdminGuardMessage).
        var startGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var task1 = Task.Run(async () =>
        {
            await startGate.Task;
            await authService.UpdateEmployeeRoleAsync(admin1.Id, EmployeeRoles.Employee);
        });

        var task2 = Task.Run(async () =>
        {
            await startGate.Task;
            await employeeService.DeleteEmployeeAsync(admin2.Id);
        });

        startGate.SetResult(true);

        var outcomes = new List<Exception?>();
        foreach (var task in new[] { task1, task2 })
        {
            try
            {
                await task;
                outcomes.Add(null);
            }
            catch (Exception ex)
            {
                outcomes.Add(ex);
            }
        }

        Assert.Equal(1, outcomes.Count(ex => ex == null));
        var failure = Assert.Single(outcomes, ex => ex != null);

        if (failure is InvalidOperationException invalidOp)
        {
            Assert.Equal(AuthService.LastAdminGuardMessage, invalidOp.Message);
        }
        else if (failure is UnauthorizedAccessException unauthorized)
        {
            Assert.Equal(CurrentUserSession.AdminOnlyErrorMessage, unauthorized.Message);
        }
        else
        {
            Assert.Fail($"Unexpected exception type {failure?.GetType().FullName}: {failure?.Message}");
        }

        Assert.True(await authService.HasActiveAdminAsync());
        await using (var verifyCtx = factory.CreateDbContext())
        {
            var remainingActiveAdmins = await verifyCtx.Employees
                .AsNoTracking()
                .CountAsync(e => e.IsActive && e.Role != null && e.Role.Trim().ToUpper() == "ADMIN");
            Assert.Equal(1, remainingActiveAdmins);
        }

        SqliteConnection.ClearAllPools();
    }
}
