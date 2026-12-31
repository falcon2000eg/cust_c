using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint24AuthConcurrencyAndSafetyTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint24AuthConcurrencyAndSafetyTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CustomerIssuesSprint24Tests_{Guid.NewGuid():N}");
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
                // Ignore best-effort cleanup failure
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
        public Task<AppDbContext> CreateDbContextAsync() => Task.FromResult(CreateDbContext());
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;

        public FakeTimeProvider(DateTimeOffset startUtc)
        {
            _utcNow = startUtc;
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan delta)
        {
            _utcNow = _utcNow.Add(delta);
        }
    }

    private async Task<(TestDbContextFactory Factory, string DbPath)> CreateMigratedDbAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var backupDir = Path.Combine(_tempRoot, $"backups_{name}");
        var factory = new TestDbContextFactory(dbPath);
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService, factory);
        await migrationService.InitializeDatabaseAsync(backupDir);
        return (factory, dbPath);
    }

    private static async Task AssertNoSecretsInAuditLogsAsync(TestDbContextFactory factory, params string[] forbiddenSecrets)
    {
        await using var ctx = await factory.CreateDbContextAsync();
        var logs = await ctx.AuditLogs.AsNoTracking().ToListAsync();
        foreach (var log in logs)
        {
            var combined = $"{log.ActionType}\n{log.ActionDescription}\n{log.OldValues}\n{log.NewValues}";
            Assert.DoesNotContain("PBKDF2-SHA256", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PasswordHash", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PasswordSalt", combined, StringComparison.OrdinalIgnoreCase);

            foreach (var secret in forbiddenSecrets)
            {
                if (!string.IsNullOrEmpty(secret))
                {
                    Assert.DoesNotContain(secret, combined, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public async Task CreateEmployeeWithTemporaryPassword_EnforcesMustChangePassword_AndLeaksZeroSecrets()
    {
        var (factory, _) = await CreateMigratedDbAsync("temp_password_new_emp");
        var session = new CurrentUserSession();
        var hasher = new Pbkdf2PasswordHasher(iterations: 10_000);
        var authService = new AuthService(factory, hasher, session);
        var employeeService = new EmployeeService(factory, session, hasher);

        const string adminPass = "AdminSec#9911";
        const string tempPass = "TempInit#7744";
        const string finalPass = "NewPersonal#8855";

        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, adminPass);
        session.SetCurrentUser(admin);

        // Policy rejects weak temporary password
        await Assert.ThrowsAsync<ArgumentException>(() =>
            employeeService.CreateEmployeeAsync(new Employee
            {
                Name = "موظف تجريبي",
                PerformanceNumber = "EMP-2401",
                IsActive = true,
                Role = EmployeeRoles.Employee
            }, "123"));

        // Valid creation hashes temporary password & sets MustChangePassword = true
        var created = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "أحمد فتحي",
            Position = "خدمة عملاء",
            PerformanceNumber = "EMP-2402",
            IsActive = true,
            Role = EmployeeRoles.Employee
        }, tempPass);

        Assert.True(created.MustChangePassword);
        Assert.False(string.IsNullOrWhiteSpace(created.PasswordHash));
        Assert.True(hasher.VerifyPassword(tempPass, created.PasswordHash));

        // Login with wrong password fails
        session.Clear();
        var wrongLogin = await authService.AuthenticateAsync(created.Id, "WrongPass#000");
        Assert.Equal(AuthStatus.InvalidCredentials, wrongLogin.Status);

        // First login with temporary password requires forced password change
        var firstLogin = await authService.AuthenticateAsync(created.Id, tempPass);
        Assert.Equal(AuthStatus.RequiresPasswordChange, firstLogin.Status);
        Assert.NotNull(firstLogin.Employee);
        Assert.True(firstLogin.Employee!.MustChangePassword);
        Assert.Null(firstLogin.Employee.PasswordHash);

        // Complete forced change
        var changed = await authService.ChangeOwnPasswordAsync(created.Id, tempPass, finalPass);
        Assert.False(changed.MustChangePassword);

        var okLogin = await authService.AuthenticateAsync(created.Id, finalPass);
        Assert.Equal(AuthStatus.Success, okLogin.Status);

        // Verify audit logs contain zero plaintext passwords, hashes, or salts
        await AssertNoSecretsInAuditLogsAsync(
            factory,
            adminPass,
            tempPass,
            finalPass,
            "WrongPass#000",
            created.PasswordHash!);
    }

    [Fact]
    public async Task FailedLoginLockout_EnforcesProgressiveCooldown_ResetsOnSuccess_AndClearsOnAdminReset()
    {
        var (factory, _) = await CreateMigratedDbAsync("login_lockout");
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        var hasher = new Pbkdf2PasswordHasher(iterations: 10_000);
        var authService = new AuthService(factory, hasher, session, fakeTime);
        var employeeService = new EmployeeService(factory, session, hasher);

        const string adminPass = "AdminLock#1234";
        const string empPass = "EmpPass#5566";
        const string wrongPass = "WrongTry#9999";
        const string resetTempPass = "ResetTmp#4433";

        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, adminPass);
        session.SetCurrentUser(admin);

        var emp = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "كريم علي",
            PerformanceNumber = "EMP-LOCK-1",
            IsActive = true,
            Role = EmployeeRoles.Employee
        }, empPass);

        // Complete forced password change so employee has a normal active password
        session.Clear();
        await authService.ChangeOwnPasswordAsync(emp.Id, empPass, empPass);

        // Attempts 1..4 fail with decreasing remaining attempts
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            var res = await authService.AuthenticateAsync(emp.Id, wrongPass);
            Assert.Equal(AuthStatus.InvalidCredentials, res.Status);
            Assert.Equal(5 - attempt, res.RemainingAttempts);
            Assert.False(string.IsNullOrWhiteSpace(res.ErrorMessage));
        }

        // Attempt 5 triggers lockout (30 seconds)
        var locked5 = await authService.AuthenticateAsync(emp.Id, wrongPass);
        Assert.Equal(AuthStatus.LockedOut, locked5.Status);
        Assert.NotNull(locked5.LockoutRemaining);
        Assert.Equal(TimeSpan.FromSeconds(30), locked5.LockoutRemaining);
        Assert.Contains("30 ثانية", locked5.ErrorMessage);

        // Even with the CORRECT password while locked out -> rejected immediately!
        fakeTime.Advance(TimeSpan.FromSeconds(10));
        var blockedDuringLockout = await authService.AuthenticateAsync(emp.Id, empPass);
        Assert.Equal(AuthStatus.LockedOut, blockedDuringLockout.Status);
        Assert.True(blockedDuringLockout.LockoutRemaining > TimeSpan.Zero);

        // Advance past first 30s cooldown; another wrong attempt escalates to 60s (1 minute)
        fakeTime.Advance(TimeSpan.FromSeconds(25));
        var locked6 = await authService.AuthenticateAsync(emp.Id, wrongPass);
        Assert.Equal(AuthStatus.LockedOut, locked6.Status);
        Assert.Equal(TimeSpan.FromMinutes(1), locked6.LockoutRemaining);
        Assert.Contains("دقيقة واحدة", locked6.ErrorMessage);

        // Admin password reset clears active lockout immediately
        session.SetCurrentUser(admin);
        await authService.AdminResetPasswordAsync(emp.Id, resetTempPass);

        session.Clear();
        var afterAdminReset = await authService.AuthenticateAsync(emp.Id, resetTempPass);
        Assert.Equal(AuthStatus.RequiresPasswordChange, afterAdminReset.Status);

        // Also verify successful login resets consecutive failure counter
        await authService.ChangeOwnPasswordAsync(emp.Id, resetTempPass, empPass);
        Assert.Equal(AuthStatus.InvalidCredentials, (await authService.AuthenticateAsync(emp.Id, wrongPass)).Status);
        Assert.Equal(AuthStatus.InvalidCredentials, (await authService.AuthenticateAsync(emp.Id, wrongPass)).Status);
        Assert.Equal(AuthStatus.Success, (await authService.AuthenticateAsync(emp.Id, empPass)).Status);

        // After success, next failure should be attempt 1 of 5 (4 remaining)
        var freshFailure = await authService.AuthenticateAsync(emp.Id, wrongPass);
        Assert.Equal(AuthStatus.InvalidCredentials, freshFailure.Status);
        Assert.Equal(4, freshFailure.RemainingAttempts);

        // Verify login failure & lockout audit logs were recorded with zero secrets
        await using (var ctx = await factory.CreateDbContextAsync())
        {
            Assert.True(await ctx.AuditLogs.AnyAsync(l => l.ActionType == "فشل تسجيل الدخول"));
            Assert.True(await ctx.AuditLogs.AnyAsync(l => l.ActionType == "قفل مؤقت لتسجيل الدخول"));
        }

        await AssertNoSecretsInAuditLogsAsync(factory, adminPass, empPass, wrongPass, resetTempPass);
    }

    [Fact]
    public async Task Pbkdf2UpgradeTo600k_VerifiesLegacy100kHash_AndTransparentlyRehashesOnLogin()
    {
        var (factory, _) = await CreateMigratedDbAsync("pbkdf2_upgrade_600k");
        var legacyHasher = new Pbkdf2PasswordHasher(iterations: 100_000);
        var productionHasher = new Pbkdf2PasswordHasher(); // Default = 600,000

        Assert.Equal(600_000, Pbkdf2PasswordHasher.DefaultIterations);
        Assert.Equal(600_000, productionHasher.Iterations);

        const string secretPassword = "LegacyUpgrade#2026";
        var legacyHash = legacyHasher.HashPassword(secretPassword);
        var legacySalt = legacyHash.Split('$')[3];

        Assert.StartsWith("v1$PBKDF2-SHA256$100000$", legacyHash, StringComparison.Ordinal);
        Assert.True(productionHasher.VerifyPassword(secretPassword, legacyHash));
        Assert.True(productionHasher.NeedsRehash(legacyHash));

        // Seed employee directly with legacy 100k hash
        await using (var setupCtx = await factory.CreateDbContextAsync())
        {
            var admin = await setupCtx.Employees.SingleAsync(e => e.Id == 1);
            admin.Role = EmployeeRoles.Admin;
            admin.PasswordHash = legacyHash;
            admin.MustChangePassword = false;
            await setupCtx.SaveChangesAsync();
        }

        var session = new CurrentUserSession();
        var authService = new AuthService(factory, productionHasher, session);

        // Login with legacy 100k hash succeeds AND upgrades stored hash transparently to 600k
        var loginResult = await authService.AuthenticateAsync(1, secretPassword);
        Assert.Equal(AuthStatus.Success, loginResult.Status);
        Assert.NotNull(loginResult.Employee);
        Assert.Null(loginResult.Employee!.PasswordHash);

        await using (var verifyCtx = await factory.CreateDbContextAsync())
        {
            var reloaded = await verifyCtx.Employees.AsNoTracking().SingleAsync(e => e.Id == 1);
            Assert.NotNull(reloaded.PasswordHash);
            Assert.StartsWith("v1$PBKDF2-SHA256$600000$", reloaded.PasswordHash!, StringComparison.Ordinal);
            Assert.NotEqual(legacyHash, reloaded.PasswordHash);
            Assert.False(productionHasher.NeedsRehash(reloaded.PasswordHash));
            Assert.True(productionHasher.VerifyPassword(secretPassword, reloaded.PasswordHash));
        }

        // Subsequent login still succeeds with upgraded 600k hash
        var secondLogin = await authService.AuthenticateAsync(1, secretPassword);
        Assert.Equal(AuthStatus.Success, secondLogin.Status);

        await AssertNoSecretsInAuditLogsAsync(factory, secretPassword, legacyHash, legacySalt);
    }

    [Fact]
    public async Task CaseService_SessionActorEnforcement_BlocksUnauthenticated_AndBindsAuthenticatedActor()
    {
        var (factory, _) = await CreateMigratedDbAsync("session_actor_guard");
        var session = new CurrentUserSession();
        var caseService = new CaseService(factory, fileManagerService: null, currentUserSession: session);

        // Unauthenticated session is blocked from mutating cases
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            caseService.CreateCaseAsync(new Case
            {
                CustomerName = "عميل غير مصرح",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedById = 1,
                CreatedBy = null!
            }, creatorId: 1));

        // Authenticate as employee 2, pass spoofed creatorId = 1 -> actor is bound to session user (2)
        await using (var ctx = await factory.CreateDbContextAsync())
        {
            ctx.Employees.Add(new Employee
            {
                Id = 2,
                Name = "موظف موثق",
                PerformanceNumber = "EMP-AUTH-2",
                IsActive = true,
                Role = EmployeeRoles.Employee
            });
            await ctx.SaveChangesAsync();
        }

        session.SetCurrentUser(new Employee
        {
            Id = 2,
            Name = "موظف موثق",
            PerformanceNumber = "EMP-AUTH-2",
            IsActive = true,
            Role = EmployeeRoles.Employee
        });

        var created = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل موثق",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = 1, // spoofed
            CreatedBy = null!
        }, creatorId: 1); // spoofed

        Assert.Equal(2, created.CreatedById);
    }

    [Fact]
    public async Task OptimisticConcurrency_IncrementsRowVersion_AndRejectsStaleUpdateWithoutOverwriting()
    {
        var (factory, _) = await CreateMigratedDbAsync("optimistic_concurrency");
        var caseService = new CaseService(factory);

        var created = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل التزامن",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ProblemDescription = "الوصف الأولي",
            ReceivedDate = DateTime.Today,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);

        Assert.Equal(1, created.RowVersion);

        // Two callers load the same case with RowVersion = 1
        var callerA = await caseService.GetCaseByIdAsync(created.Id);
        var callerB = await caseService.GetCaseByIdAsync(created.Id);
        Assert.Equal(1, callerA.RowVersion);
        Assert.Equal(1, callerB.RowVersion);

        // Caller A saves successfully -> RowVersion becomes 2
        callerA.ProblemDescription = "تعديل النافذة الأولى";
        await caseService.UpdateCaseAsync(callerA, modifierId: 1);
        Assert.Equal(2, callerA.RowVersion);

        // Caller A can save a second sequential time using synced RowVersion = 2 -> RowVersion becomes 3
        callerA.ActionsTaken = "إجراء متتابع من نفس النافذة";
        await caseService.UpdateCaseAsync(callerA, modifierId: 1);
        Assert.Equal(3, callerA.RowVersion);

        // Caller B tries to save with stale RowVersion = 1 -> throws CaseConcurrencyConflictException
        callerB.ProblemDescription = "تعديل قديم يجب رفضه";
        var conflictEx = await Assert.ThrowsAsync<CaseConcurrencyConflictException>(() =>
            caseService.UpdateCaseAsync(callerB, modifierId: 1));

        Assert.Equal(created.Id, conflictEx.CaseId);
        Assert.Equal(1, conflictEx.ExpectedRowVersion);
        Assert.Equal(3, conflictEx.ActualRowVersion);
        Assert.Contains("تحديث البيانات", conflictEx.Message);

        // Verify database still holds Caller A's saved changes untouched
        var finalState = await caseService.GetCaseByIdAsync(created.Id);
        Assert.Equal(3, finalState.RowVersion);
        Assert.Equal("تعديل النافذة الأولى", finalState.ProblemDescription);
        Assert.Equal("إجراء متتابع من نفس النافذة", finalState.ActionsTaken);
    }

    [Fact]
    public async Task FutureDateValidation_AllowsPastTodayAndUntouchedLegacy_AndRejectsFutureDates()
    {
        var anchorToday = new DateTime(2026, 12, 30);

        // Pure validator edge cases (including time-of-day boundary on today)
        Assert.True(CaseDateValidator.ValidateNotFutureDate(null, "تاريخ الاستلام", today: anchorToday).IsValid);
        Assert.True(CaseDateValidator.ValidateNotFutureDate(anchorToday.AddDays(-1), "تاريخ الاستلام", today: anchorToday).IsValid);
        Assert.True(CaseDateValidator.ValidateNotFutureDate(anchorToday, "تاريخ الاستلام", today: anchorToday).IsValid);
        Assert.True(CaseDateValidator.ValidateNotFutureDate(anchorToday.AddHours(23).AddMinutes(59).AddSeconds(59), "تاريخ الاستلام", today: anchorToday).IsValid);

        var tomorrowResult = CaseDateValidator.ValidateNotFutureDate(anchorToday.AddDays(1), "تاريخ الاستلام", today: anchorToday);
        Assert.False(tomorrowResult.IsValid);
        Assert.Contains("المستقبل", tomorrowResult.ErrorMessage);

        // Untouched legacy stored future date is preserved; editing to another future date is rejected
        var legacyFuture = anchorToday.AddDays(10);
        Assert.True(CaseDateValidator.ValidateNotFutureDate(legacyFuture, "تاريخ الاستلام", originalStoredValue: legacyFuture, today: anchorToday).IsValid);
        Assert.False(CaseDateValidator.ValidateNotFutureDate(anchorToday.AddDays(11), "تاريخ الاستلام", originalStoredValue: legacyFuture, today: anchorToday).IsValid);

        // End-to-end Core CaseService validation
        var (factory, _) = await CreateMigratedDbAsync("future_date_validation");
        var caseService = new CaseService(factory);

        // Creating a case with future ReceivedDate fails
        var createEx = await Assert.ThrowsAsync<ArgumentException>(() =>
            caseService.CreateCaseAsync(new Case
            {
                CustomerName = "عميل تاريخ مستقبلي",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                ReceivedDate = DateTime.Today.AddDays(1),
                CreatedById = 1,
                CreatedBy = null!
            }, creatorId: 1));
        Assert.Contains("تاريخ الاستلام", createEx.Message);

        // Creating a case with future LastReadingDate fails
        var createReadingEx = await Assert.ThrowsAsync<ArgumentException>(() =>
            caseService.CreateCaseAsync(new Case
            {
                CustomerName = "عميل قراءة مستقبلية",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                ReceivedDate = DateTime.Today,
                LastReadingDate = DateTime.Today.AddDays(2),
                CreatedById = 1,
                CreatedBy = null!
            }, creatorId: 1));
        Assert.Contains("تاريخ آخر قراءة", createReadingEx.Message);

        // Creating with today (even with late time component) succeeds
        var validCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل اليوم",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ReceivedDate = DateTime.Today.AddHours(23).AddMinutes(59),
            LastReadingDate = null,
            CreatedById = 1,
            CreatedBy = null!
        }, creatorId: 1);
        Assert.True(validCase.Id > 0);

        // Updating to a future ReceivedDate fails
        var loaded = await caseService.GetCaseByIdAsync(validCase.Id);
        loaded.ReceivedDate = DateTime.Today.AddDays(3);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            caseService.UpdateCaseAsync(loaded, modifierId: 1));

        // Simulate a legacy DB row that already had a future ReceivedDate stored before Sprint 24
        var storedFuture = DateTime.Today.AddDays(15);
        await using (var rawCtx = await factory.CreateDbContextAsync())
        {
            var entity = await rawCtx.Cases.SingleAsync(c => c.Id == validCase.Id);
            entity.ReceivedDate = storedFuture;
            await rawCtx.SaveChangesAsync();
        }

        // Editing an unrelated field without changing ReceivedDate succeeds (legacy-safe!)
        var legacyCase = await caseService.GetCaseByIdAsync(validCase.Id);
        legacyCase.ActionsTaken = "متابعة بدون تعديل التاريخ القديم";
        await caseService.UpdateCaseAsync(legacyCase, modifierId: 1);
        Assert.Equal(storedFuture, (await caseService.GetCaseByIdAsync(validCase.Id)).ReceivedDate);

        // Changing ReceivedDate to a DIFFERENT future date fails
        legacyCase.ReceivedDate = DateTime.Today.AddDays(20);
        await Assert.ThrowsAsync<ArgumentException>(() =>
            caseService.UpdateCaseAsync(legacyCase, modifierId: 1));
    }
}
