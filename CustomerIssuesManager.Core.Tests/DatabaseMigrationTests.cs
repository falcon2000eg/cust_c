using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class DatabaseMigrationTests : IDisposable
{
    private readonly string _tempRoot;

    public DatabaseMigrationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"CustomerIssuesTests_{Guid.NewGuid():N}");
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

    [Fact]
    public async Task BrandNewDatabase_MigratesCleanlyFromScratch()
    {
        var dbPath = Path.Combine(_tempRoot, "fresh", "CustomerIssues.db");
        var backupDir = Path.Combine(_tempRoot, "backups");

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        await using var context = CreateContext(dbPath);
        var result = await migrationService.InitializeDatabaseAsync(context, backupDir);

        Assert.True(File.Exists(dbPath));
        Assert.False(result.WasLegacyBootstrapped);
        Assert.False(result.BackupCreated);
        Assert.Equal(23, result.AppliedMigrations.Count);

        var appliedHistory = await GetMigrationHistoryAsync(dbPath);
        Assert.Equal(23, appliedHistory.Count);
        Assert.Contains(DatabaseMigrationService.InitialCreateMigrationId, appliedHistory.Keys);
        Assert.Contains(DatabaseMigrationService.AddEnhancedCategoriesMigrationId, appliedHistory.Keys);
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_SyncExistingSchema", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_PreserveAuditLogsOnCaseDelete", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddCorrespondenceReplyFields", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddCasePriority", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddResponsibleEmployee", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddPerformanceIndexes", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddCaseTitleAndCorrespondenceRef", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddEmployeeAuthAndRoles", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddCaseNumber", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddCategoryIsActive", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_MigrateAttachmentPathsToRelative", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddCaseConcurrencyVersion", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddSoftDeleteAndSequenceCounters", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddCustomersRegistryAndReplyTracking", StringComparison.Ordinal));
        Assert.Contains(appliedHistory.Keys, id => id.EndsWith("_AddPersistentLoginLockout", StringComparison.Ordinal));
        Assert.All(appliedHistory.Values, v => Assert.Equal(DatabaseMigrationService.EfCoreProductVersion, v));

        var admin = await context.Employees.SingleAsync(e => e.Id == 1);
        Assert.Equal("1", admin.PerformanceNumber);
        Assert.Equal("Employee", admin.Role);
        Assert.Null(admin.PasswordHash);
        Assert.False(admin.MustChangePassword);
        Assert.Equal(0, admin.FailedLoginAttempts);
        Assert.Null(admin.LockoutEndUtc);
        Assert.Equal(11, await context.IssueCategories.CountAsync());

        Assert.True(await ColumnExistsAsync(dbPath, "Attachments", "FileSize"));
        Assert.True(await IsColumnNullableAsync(dbPath, "AuditLogs", "CaseId"));
        await AssertCorrespondenceReplyColumnsExistAndNullableAsync(dbPath);
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "Priority"));
        Assert.False(await IsColumnNullableAsync(dbPath, "Cases", "Priority"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "ResponsibleEmployeeId"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "ResponsibleEmployeeId"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "Title"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "Title"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "CaseNumber"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "CaseNumber"));
        Assert.True(await ColumnExistsAsync(dbPath, "Correspondences", "ManualReferenceNumber"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Correspondences", "ManualReferenceNumber"));
        Assert.True(await ColumnExistsAsync(dbPath, "Employees", "PasswordHash"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Employees", "PasswordHash"));
        Assert.True(await ColumnExistsAsync(dbPath, "Employees", "Role"));
        Assert.False(await IsColumnNullableAsync(dbPath, "Employees", "Role"));
        Assert.True(await ColumnExistsAsync(dbPath, "Employees", "MustChangePassword"));
        Assert.False(await IsColumnNullableAsync(dbPath, "Employees", "MustChangePassword"));
        Assert.True(await ColumnExistsAsync(dbPath, "Employees", "FailedLoginAttempts"));
        Assert.False(await IsColumnNullableAsync(dbPath, "Employees", "FailedLoginAttempts"));
        Assert.True(await ColumnExistsAsync(dbPath, "Employees", "LockoutEndUtc"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Employees", "LockoutEndUtc"));
        Assert.True(await ColumnExistsAsync(dbPath, "IssueCategories", "IsActive"));
        Assert.False(await IsColumnNullableAsync(dbPath, "IssueCategories", "IsActive"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "RowVersion"));
        Assert.False(await IsColumnNullableAsync(dbPath, "Cases", "RowVersion"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "IsDeleted"));
        Assert.False(await IsColumnNullableAsync(dbPath, "Cases", "IsDeleted"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "DeletedAt"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "DeletedAt"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "DeletedById"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "DeletedById"));
        Assert.True(await ColumnExistsAsync(dbPath, "Correspondences", "IsDeleted"));
        Assert.False(await IsColumnNullableAsync(dbPath, "Correspondences", "IsDeleted"));
        Assert.True(await ColumnExistsAsync(dbPath, "Correspondences", "DeletedAt"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Correspondences", "DeletedAt"));
        Assert.True(await ColumnExistsAsync(dbPath, "Correspondences", "DeletedById"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Correspondences", "DeletedById"));
        Assert.True(await TableExistsAsync(dbPath, "SequenceCounters"));
        Assert.True(await TableExistsAsync(dbPath, "Customers"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "CustomerId"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "CustomerId"));
        Assert.True(await ColumnExistsAsync(dbPath, "Correspondences", "RequiresReply"));
        Assert.False(await IsColumnNullableAsync(dbPath, "Correspondences", "RequiresReply"));
        Assert.True(await ColumnExistsAsync(dbPath, "Correspondences", "ExpectedReplyDate"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Correspondences", "ExpectedReplyDate"));
        Assert.Equal("SET NULL", await GetForeignKeyOnDeleteAsync(dbPath, "Cases", "CustomerId"));
        Assert.Equal("SET NULL", await GetForeignKeyOnDeleteAsync(dbPath, "Cases", "ResponsibleEmployeeId"));
        Assert.Equal("SET NULL", await GetForeignKeyOnDeleteAsync(dbPath, "Cases", "DeletedById"));
        Assert.Equal("SET NULL", await GetForeignKeyOnDeleteAsync(dbPath, "Correspondences", "DeletedById"));
        Assert.Equal("SET NULL", await GetForeignKeyOnDeleteAsync(dbPath, "AuditLogs", "CaseId"));
        Assert.Empty(await GetForeignKeyViolationsAsync(dbPath));

        // Second run on an up-to-date DB should be a no-op with no extra pre-migration backup
        await using var secondContext = CreateContext(dbPath);
        var secondResult = await migrationService.InitializeDatabaseAsync(secondContext, backupDir);
        Assert.False(secondResult.WasLegacyBootstrapped);
        Assert.False(secondResult.BackupCreated);
        Assert.Empty(secondResult.AppliedMigrations);
    }

    [Fact]
    public async Task LegacyEnsureCreatedDatabase_WithFileSize_BootstrapsBacksUpMigratesAndPreservesData()
    {
        var dbPath = Path.Combine(_tempRoot, "legacy_ensure_created.db");
        var backupDir = Path.Combine(_tempRoot, "backups_ensure_created");

        await CreateLegacyDatabaseAsync(dbPath, includeAttachmentsFileSize: true, employeePerformanceNumber: "EMP-777");

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        await using var context = CreateContext(dbPath);
        var result = await migrationService.InitializeDatabaseAsync(context, backupDir);

        Assert.True(result.WasLegacyBootstrapped);
        Assert.True(result.BackupCreated);
        Assert.NotNull(result.BackupFilePath);
        Assert.True(File.Exists(result.BackupFilePath));
        Assert.True(new FileInfo(result.BackupFilePath!).Length > 0);

        Assert.Equal(20, result.AppliedMigrations.Count);
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_PreserveAuditLogsOnCaseDelete", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCorrespondenceReplyFields", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCasePriority", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddResponsibleEmployee", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddPerformanceIndexes", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseTitleAndCorrespondenceRef", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddEmployeeAuthAndRoles", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseNumber", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCategoryIsActive", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_MigrateAttachmentPathsToRelative", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseConcurrencyVersion", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddSoftDeleteAndSequenceCounters", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCustomersRegistryAndReplyTracking", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddPersistentLoginLockout", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddNormalizedSearchColumnsAndIndexes", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseActionsAndCategorySla", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddV2LookupsAndCaseSubscriberMeterFields", StringComparison.Ordinal));

        var appliedHistory = await GetMigrationHistoryAsync(dbPath);
        Assert.Equal(23, appliedHistory.Count);
        Assert.All(appliedHistory.Values, v => Assert.Equal(DatabaseMigrationService.EfCoreProductVersion, v));

        Assert.True(await ColumnExistsAsync(dbPath, "Attachments", "FileSize"));
        Assert.True(await IsColumnNullableAsync(dbPath, "AuditLogs", "CaseId"));
        await AssertCorrespondenceReplyColumnsExistAndNullableAsync(dbPath);
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "Priority"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "ResponsibleEmployeeId"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "ResponsibleEmployeeId"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "Title"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "Title"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "CaseNumber"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "CaseNumber"));
        Assert.True(await ColumnExistsAsync(dbPath, "Correspondences", "ManualReferenceNumber"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Correspondences", "ManualReferenceNumber"));
        Assert.Equal("SET NULL", await GetForeignKeyOnDeleteAsync(dbPath, "Cases", "ResponsibleEmployeeId"));
        Assert.Empty(await GetForeignKeyViolationsAsync(dbPath));

        await using var verifyContext = CreateContext(dbPath);
        var employee = await verifyContext.Employees.SingleAsync(e => e.Id == 1);
        Assert.Equal("EMP-777", employee.PerformanceNumber);

        var savedCase = await verifyContext.Cases.SingleAsync(c => c.Id == 10);
        Assert.Equal("أحمد محمود", savedCase.CustomerName);
        Assert.NotNull(savedCase.CustomerId);
        var backfilledCustomer = await verifyContext.Customers.SingleAsync(cu => cu.Id == savedCase.CustomerId);
        Assert.Equal("01/09/15/15/01/01/00", backfilledCustomer.NormalizedSubscriberNumber);
        Assert.Null(savedCase.Title);
        Assert.Equal("متوسطة", savedCase.Priority);
        Assert.Null(savedCase.ResponsibleEmployeeId);
        Assert.Equal(1, savedCase.RowVersion);

        var savedAttachment = await verifyContext.Attachments.SingleAsync(a => a.Id == 20);
        Assert.Equal(4096L, savedAttachment.FileSize);

        var savedAudit = await verifyContext.AuditLogs.SingleAsync(l => l.Id == 30);
        Assert.Equal(10, savedAudit.CaseId);
        Assert.Equal("إنشاء", savedAudit.ActionType);

        var savedCorr = await verifyContext.Correspondences.SingleAsync(c => c.Id == 40);
        Assert.Equal("2025-0001", savedCorr.YearlySequenceNumber);
        Assert.False(savedCorr.IsDeleted);
        Assert.False(savedCase.IsDeleted);
        var corrCounter = await verifyContext.SequenceCounters.SingleAsync(sc => sc.SequenceKey == "CORR:2025");
        Assert.Equal(1, corrCounter.LastValue);
        var caseCounter = await verifyContext.SequenceCounters.SingleAsync(sc => sc.SequenceKey == "CASE:2025-07");
        Assert.Equal(1, caseCounter.LastValue);
        Assert.Null(savedCorr.ManualReferenceNumber);
        Assert.Equal("خدمة العملاء", savedCorr.Sender);
        Assert.Equal("مراسلة قديمة قبل التحديث", savedCorr.MessageContent);
        Assert.Null(savedCorr.Receiver);
        Assert.Null(savedCorr.Subject);
        Assert.Null(savedCorr.DateReceived);
        Assert.Null(savedCorr.ResponseContent);
        Assert.Null(savedCorr.ResponseDate);
        Assert.True(savedCorr.RequiresReply);
        Assert.Null(savedCorr.ExpectedReplyDate);
    }

    [Fact]
    public async Task OlderLegacyDatabase_WithoutFileSize_BootstrapsAndAppliesBothNewMigrations()
    {
        var dbPath = Path.Combine(_tempRoot, "legacy_older.db");
        var backupDir = Path.Combine(_tempRoot, "backups_older");

        await CreateLegacyDatabaseAsync(dbPath, includeAttachmentsFileSize: false, employeePerformanceNumber: "42");

        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        await using var context = CreateContext(dbPath);
        var result = await migrationService.InitializeDatabaseAsync(context, backupDir);

        Assert.True(result.WasLegacyBootstrapped);
        Assert.True(result.BackupCreated);
        Assert.NotNull(result.BackupFilePath);
        Assert.True(File.Exists(result.BackupFilePath));

        Assert.Equal(21, result.AppliedMigrations.Count);
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_SyncExistingSchema", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_PreserveAuditLogsOnCaseDelete", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCorrespondenceReplyFields", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCasePriority", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddResponsibleEmployee", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddPerformanceIndexes", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseTitleAndCorrespondenceRef", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddEmployeeAuthAndRoles", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseNumber", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCategoryIsActive", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_MigrateAttachmentPathsToRelative", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseConcurrencyVersion", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddSoftDeleteAndSequenceCounters", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCustomersRegistryAndReplyTracking", StringComparison.Ordinal));
        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddPersistentLoginLockout", StringComparison.Ordinal));

        Assert.True(await ColumnExistsAsync(dbPath, "Attachments", "FileSize"));
        Assert.True(await IsColumnNullableAsync(dbPath, "AuditLogs", "CaseId"));
        await AssertCorrespondenceReplyColumnsExistAndNullableAsync(dbPath);
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "Priority"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "ResponsibleEmployeeId"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "ResponsibleEmployeeId"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "Title"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "Title"));
        Assert.True(await ColumnExistsAsync(dbPath, "Cases", "CaseNumber"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Cases", "CaseNumber"));
        Assert.True(await ColumnExistsAsync(dbPath, "Correspondences", "ManualReferenceNumber"));
        Assert.True(await IsColumnNullableAsync(dbPath, "Correspondences", "ManualReferenceNumber"));
        Assert.Equal("SET NULL", await GetForeignKeyOnDeleteAsync(dbPath, "Cases", "ResponsibleEmployeeId"));
        Assert.Empty(await GetForeignKeyViolationsAsync(dbPath));

        await using var verifyContext = CreateContext(dbPath);
        var employee = await verifyContext.Employees.SingleAsync(e => e.Id == 1);
        Assert.Equal("42", employee.PerformanceNumber);

        var savedCase = await verifyContext.Cases.SingleAsync(c => c.Id == 10);
        Assert.Equal("أحمد محمود", savedCase.CustomerName);
        Assert.NotNull(savedCase.CustomerId);
        var backfilledCustomer = await verifyContext.Customers.SingleAsync(cu => cu.Id == savedCase.CustomerId);
        Assert.Equal("01/09/15/15/01/01/00", backfilledCustomer.NormalizedSubscriberNumber);
        Assert.Null(savedCase.Title);
        Assert.Equal("متوسطة", savedCase.Priority);
        Assert.Null(savedCase.ResponsibleEmployeeId);
        Assert.Equal(1, savedCase.RowVersion);

        var savedAttachment = await verifyContext.Attachments.SingleAsync(a => a.Id == 20);
        Assert.Equal("scan.pdf", savedAttachment.FileName);
        Assert.Null(savedAttachment.FileSize);

        var savedAudit = await verifyContext.AuditLogs.SingleAsync(l => l.Id == 30);
        Assert.Equal(10, savedAudit.CaseId);

        var savedCorr = await verifyContext.Correspondences.SingleAsync(c => c.Id == 40);
        Assert.Equal("2025-0001", savedCorr.YearlySequenceNumber);
        Assert.False(savedCorr.IsDeleted);
        Assert.False(savedCase.IsDeleted);
        var corrCounter = await verifyContext.SequenceCounters.SingleAsync(sc => sc.SequenceKey == "CORR:2025");
        Assert.Equal(1, corrCounter.LastValue);
        var caseCounter = await verifyContext.SequenceCounters.SingleAsync(sc => sc.SequenceKey == "CASE:2025-07");
        Assert.Equal(1, caseCounter.LastValue);
        Assert.Equal("مراسلة قديمة قبل التحديث", savedCorr.MessageContent);
        Assert.Null(savedCorr.Receiver);
        Assert.Null(savedCorr.Subject);
        Assert.Null(savedCorr.DateReceived);
        Assert.Null(savedCorr.ResponseContent);
        Assert.Null(savedCorr.ResponseDate);
        Assert.True(savedCorr.RequiresReply);
        Assert.Null(savedCorr.ExpectedReplyDate);
    }

    [Fact]
    public async Task Migration16_BackfillsMergesCanonicalAndArabicDigitSubscribers_PreservesLegacyAndConstraints()
    {
        var dbPath = Path.Combine(_tempRoot, "migration16_parity.db");
        var backupDir = Path.Combine(_tempRoot, "backups_m16");

        // Step 1: Migrate a fresh DB ONLY up to Migration #15 (before AddCustomersRegistryAndReplyTracking)
        await using (var setupContext = CreateContext(dbPath))
        {
            var migrator = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions
                .GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>(setupContext.Database);
            await migrator.MigrateAsync("20261230181712_AddSoftDeleteAndSequenceCounters");
        }

        // Step 2: Seed pre-Migration-16 cases with canonical, Arabic-digit unslashed, empty/null, legacy, and soft-deleted subscribers
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO "Cases" ("Id", "CaseNumber", "CustomerName", "SubscriberNumber", "Phone", "Address", "CategoryId", "Status", "Priority", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted")
                VALUES
                    (101, '2025-01-0001', 'عميل صيغة قياسية', '01/09/15/15/01/01/00', '01001112222', 'القاهرة', 1, 'جديدة', 'متوسطة', '2025-01-10 09:00:00', 1, 1, 0),
                    (102, '2025-02-0001', 'عميل أرقام عربية', '٠١٠٩١٥١٥٠١٠١٠٠', '01009998888', 'الجيزة', 1, 'قيد التنفيذ', 'متوسطة', '2025-02-10 09:00:00', 1, 1, 0),
                    (103, '2025-03-0001', 'عميل بدون رقم مشترك', NULL, NULL, NULL, 1, 'جديدة', 'متوسطة', '2025-03-10 09:00:00', 1, 1, 0),
                    (104, '2025-04-0001', 'عميل رقم فارغ', '   ', NULL, NULL, 1, 'جديدة', 'متوسطة', '2025-04-10 09:00:00', 1, 1, 0),
                    (105, '2025-05-0001', 'عميل قديم غير قياسي', '  legacy-abc 42  ', '01220001111', 'الإسكندرية', 1, 'جديدة', 'متوسطة', '2025-05-10 09:00:00', 1, 1, 0),
                    (106, '2025-06-0001', 'عميل محذوف مؤقتاً', '99/88/77/66/55/44/33', NULL, NULL, 1, 'جديدة', 'متوسطة', '2025-06-10 09:00:00', 1, 1, 1);

                INSERT INTO "AuditLogs" ("Id", "CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp")
                VALUES (501, 101, 'إنشاء', 'اختبار سجل التدقيق', 1, 'مدير النظام', '2025-01-10 09:00:00');
                """;
            await cmd.ExecuteNonQueryAsync();
        }

        // Step 3: Run Migration #16+ via DatabaseMigrationService
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);
        await using (var migrateContext = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateContext, backupDir);
            Assert.Equal(8, result.AppliedMigrations.Count);
            Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCustomersRegistryAndReplyTracking", StringComparison.Ordinal));
            Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddPersistentLoginLockout", StringComparison.Ordinal));
            Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddNormalizedSearchColumnsAndIndexes", StringComparison.Ordinal));
            Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseActionsAndCategorySla", StringComparison.Ordinal));
            Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddV2LookupsAndCaseSubscriberMeterFields", StringComparison.Ordinal));
            Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseMeterFaultsAndReadingErrors", StringComparison.Ordinal));
            Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCaseTamperingAndSubscriberTransfers", StringComparison.Ordinal));
            Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddCorrespondenceAttachmentLink", StringComparison.Ordinal));
        }

        // Step 4: Verify exact SQL <-> C# normalization parity, single merged Customer, legacy handling, soft-delete exclusion, and preserved constraints
        await using var verifyContext = CreateContext(dbPath);
        var customers = await verifyContext.Customers.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
        Assert.Equal(2, customers.Count); // Only canonical merged subscriber + legacy subscriber (NOT null/empty, NOT soft-deleted)

        var expectedCanonicalNorm = SubscriberNumberFormatter.NormalizeForLookup("٠١٠٩١٥١٥٠١٠١٠٠");
        Assert.Equal("01/09/15/15/01/01/00", expectedCanonicalNorm);
        var mergedCustomer = Assert.Single(customers, c => c.NormalizedSubscriberNumber == expectedCanonicalNorm);
        Assert.Equal("01/09/15/15/01/01/00", mergedCustomer.SubscriberNumber);
        Assert.Equal("عميل أرقام عربية", mergedCustomer.CustomerName); // Latest Id (102) wins

        var expectedLegacyNorm = SubscriberNumberFormatter.NormalizeForLookup("  legacy-abc 42  ");
        Assert.Equal("LEGACY-ABC 42", expectedLegacyNorm);
        var legacyCustomer = Assert.Single(customers, c => c.NormalizedSubscriberNumber == expectedLegacyNorm);
        Assert.Equal("legacy-abc 42", legacyCustomer.SubscriberNumber);

        var case101 = await verifyContext.Cases.SingleAsync(c => c.Id == 101);
        var case102 = await verifyContext.Cases.SingleAsync(c => c.Id == 102);
        var case103 = await verifyContext.Cases.SingleAsync(c => c.Id == 103);
        var case104 = await verifyContext.Cases.SingleAsync(c => c.Id == 104);
        var case105 = await verifyContext.Cases.SingleAsync(c => c.Id == 105);

        Assert.Equal(mergedCustomer.Id, case101.CustomerId);
        Assert.Equal(mergedCustomer.Id, case102.CustomerId);
        Assert.Null(case103.CustomerId);
        Assert.Null(case104.CustomerId);
        Assert.Equal(legacyCustomer.Id, case105.CustomerId);

        // Lookup parity via CaseService.GetCustomerBySubscriberNumberAsync
        var caseService = new CaseService(verifyContext);
        var lookup1 = await caseService.GetCustomerBySubscriberNumberAsync("01091515010100");
        var lookup2 = await caseService.GetCustomerBySubscriberNumberAsync("٠١/٠٩/١٥/١٥/٠١/٠١/٠٠");
        var lookup3 = await caseService.GetCustomerBySubscriberNumberAsync("01-09-15-15-01-01-00");
        var lookupLegacy = await caseService.GetCustomerBySubscriberNumberAsync("legacy-abc 42");
        var lookupDeleted = await caseService.GetCustomerBySubscriberNumberAsync("99/88/77/66/55/44/33");

        Assert.NotNull(lookup1);
        Assert.Equal(mergedCustomer.Id, lookup1!.Id);
        Assert.Equal(mergedCustomer.Id, lookup2!.Id);
        Assert.Equal(mergedCustomer.Id, lookup3!.Id);
        Assert.NotNull(lookupLegacy);
        Assert.Equal(legacyCustomer.Id, lookupLegacy!.Id);
        Assert.Null(lookupDeleted);

        // Verify SQLite Cases table rebuild preserved IX_Cases_CaseNumber, AuditLogs ON DELETE SET NULL, and zero FK violations
        Assert.True(await IndexExistsAsync(dbPath, "IX_Cases_CaseNumber"));
        Assert.Equal("SET NULL", await GetForeignKeyOnDeleteAsync(dbPath, "AuditLogs", "CaseId"));
        Assert.Equal("SET NULL", await GetForeignKeyOnDeleteAsync(dbPath, "Cases", "CustomerId"));
        Assert.Empty(await GetForeignKeyViolationsAsync(dbPath));
    }

    [Fact]
    public async Task PreMigrationBackupFailure_AbortsWithoutModifyingLegacyDatabase()
    {
        var dbPath = Path.Combine(_tempRoot, "legacy_backup_fail.db");
        var invalidBackupPath = Path.Combine(_tempRoot, "file_blocking_backup_dir");
        await File.WriteAllTextAsync(invalidBackupPath, "not a directory");

        await CreateLegacyDatabaseAsync(dbPath, includeAttachmentsFileSize: false, employeePerformanceNumber: "1");

        var backupService = new BackupService(dbPath, invalidBackupPath);
        var migrationService = new DatabaseMigrationService(backupService);

        await using var context = CreateContext(dbPath);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => migrationService.InitializeDatabaseAsync(context, invalidBackupPath));

        Assert.Contains("نسخة احتياطية", ex.Message);
        Assert.False(await TableExistsAsync(dbPath, "__EFMigrationsHistory"));
        Assert.False(await ColumnExistsAsync(dbPath, "Attachments", "FileSize"));
    }

    [Fact]
    public void DatabasePathResolver_ResolvesDefaultRelativeAndAbsolutePathsConsistently()
    {
        var baseDir = Path.Combine(_tempRoot, "app_base");

        var defaultPath = DatabasePathResolver.ResolveDatabasePath(null, baseDir);
        var whitespacePath = DatabasePathResolver.ResolveDatabasePath("   ", baseDir);
        var relativePath = DatabasePathResolver.ResolveDatabasePath("CustomerIssues.db", baseDir);
        var connectionStringPath = DatabasePathResolver.ResolveDatabasePath("Data Source=CustomerIssues.db", baseDir);
        var expectedDefault = Path.GetFullPath(Path.Combine(baseDir, DatabasePathResolver.DefaultDatabaseFileName));

        Assert.Equal(expectedDefault, defaultPath);
        Assert.Equal(expectedDefault, whitespacePath);
        Assert.Equal(expectedDefault, relativePath);
        Assert.Equal(expectedDefault, connectionStringPath);

        var customAbsolute = Path.Combine(_tempRoot, "custom", "MyIssues.db");
        Assert.Equal(Path.GetFullPath(customAbsolute), DatabasePathResolver.ResolveDatabasePath(customAbsolute, baseDir));
    }

    [Fact]
    public async Task EfCore10UpgradeGate_FreshAndExistingEf8Databases_MigrateAndRunCrudSoftDeleteCleanly()
    {
        var dbPath = Path.Combine(_tempRoot, "ef10_upgrade_gate.db");
        var backupDir = Path.Combine(_tempRoot, "backups_ef10_gate");
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);

        // Scenario A: Fresh SQLite DB — all 17 existing migrations apply cleanly under EF Core 10
        // with zero PendingModelChangesWarning exceptions
        await using (var freshContext = CreateContext(dbPath))
        {
            var freshResult = await migrationService.InitializeDatabaseAsync(freshContext, backupDir);
            Assert.False(freshResult.WasLegacyBootstrapped);
            Assert.False(freshResult.BackupCreated);
            Assert.Equal(23, freshResult.AppliedMigrations.Count);
        }

        var freshHistory = await GetMigrationHistoryAsync(dbPath);
        Assert.Equal(23, freshHistory.Count);
        Assert.All(freshHistory.Values, v => Assert.Equal(DatabaseMigrationService.EfCoreProductVersion, v));

        // Core CRUD + Sprint 25 global query filters (soft-delete) on the freshly migrated DB
        int firstCaseId;
        await using (var crudContext = CreateContext(dbPath))
        {
            var caseService = new CaseService(crudContext);
            var createdCase = await caseService.CreateCaseAsync(new Case
            {
                CustomerName = "عميل اختبار ترقية EF10",
                SubscriberNumber = "01/09/15/15/01/01/00",
                Phone = "01001234567",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Default,
                CreatedById = 1,
                CreatedBy = null!
            }, 1);

            firstCaseId = createdCase.Id;
            Assert.False(string.IsNullOrWhiteSpace(createdCase.CaseNumber));
            Assert.NotNull(createdCase.CustomerId);

            var addedCorr = await caseService.AddCorrespondenceAsync(new Correspondence
            {
                CaseId = firstCaseId,
                Sender = "خدمة العملاء",
                MessageContent = "مراسلة اختبار ترقية EF Core 10",
                SentDate = new DateTime(2026, 6, 15),
                CreatedById = 1,
                CreatedBy = null!
            }, 1);
            Assert.False(string.IsNullOrWhiteSpace(addedCorr.YearlySequenceNumber));
            Assert.NotEmpty(await crudContext.SequenceCounters.AsNoTracking().ToListAsync());

            // Soft-delete the case and verify global query filters hide both Case and Correspondence
            await crudContext.Cases.Where(c => c.Id == firstCaseId).LoadAsync();
            var trackedCase = await crudContext.Cases.SingleAsync(c => c.Id == firstCaseId);
            trackedCase.IsDeleted = true;
            trackedCase.DeletedAt = new DateTime(2026, 6, 16);
            trackedCase.DeletedById = 1;
            await crudContext.SaveChangesAsync();
        }

        await using (var filterCheckContext = CreateContext(dbPath))
        {
            Assert.Empty(await filterCheckContext.Cases.AsNoTracking().ToListAsync());
            Assert.Empty(await filterCheckContext.Correspondences.AsNoTracking().ToListAsync());

            var deletedCase = await filterCheckContext.Cases.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == firstCaseId);
            Assert.True(deletedCase.IsDeleted);
            var hiddenCorr = await filterCheckContext.Correspondences.IgnoreQueryFilters().AsNoTracking().SingleAsync(co => co.CaseId == firstCaseId);
            Assert.False(hiddenCorr.IsDeleted);
        }

        // Scenario B: Simulate an existing production DB already migrated under EF Core 8.0.0
        // (all 17 __EFMigrationsHistory rows stamped with ProductVersion = "8.0.0")
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var updateCmd = conn.CreateCommand();
            updateCmd.CommandText = "UPDATE \"__EFMigrationsHistory\" SET \"ProductVersion\" = '8.0.0';";
            var updatedRows = await updateCmd.ExecuteNonQueryAsync();
            Assert.Equal(23, updatedRows);
        }
        SqliteConnection.ClearAllPools();

        await using (var ef8DbContext = CreateContext(dbPath))
        {
            var upgradeResult = await migrationService.InitializeDatabaseAsync(ef8DbContext, backupDir);
            Assert.False(upgradeResult.WasLegacyBootstrapped);
            Assert.False(upgradeResult.BackupCreated);
            Assert.Empty(upgradeResult.AppliedMigrations);
        }

        // Existing EF 8 history rows remain untouched and no migrations were re-applied
        var existingHistory = await GetMigrationHistoryAsync(dbPath);
        Assert.Equal(23, existingHistory.Count);
        Assert.All(existingHistory.Values, v => Assert.Equal("8.0.0", v));

        // Core CRUD + soft-delete queries continue to succeed on the EF 8-origin DB under EF Core 10
        await using (var postUpgradeContext = CreateContext(dbPath))
        {
            var caseService = new CaseService(postUpgradeContext);
            var secondCase = await caseService.CreateCaseAsync(new Case
            {
                CustomerName = "عميل بعد الترقية من EF8",
                SubscriberNumber = "01/09/15/15/01/01/00",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Default,
                CreatedById = 1,
                CreatedBy = null!
            }, 1);

            Assert.NotEqual(firstCaseId, secondCase.Id);
            var activeCases = await postUpgradeContext.Cases.AsNoTracking().ToListAsync();
            Assert.Single(activeCases);
            Assert.Equal(secondCase.Id, activeCases[0].Id);

            var allCasesIncludingDeleted = await postUpgradeContext.Cases.IgnoreQueryFilters().AsNoTracking().ToListAsync();
            Assert.Equal(2, allCasesIncludingDeleted.Count);
        }
    }

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;

        return new AppDbContext(options);
    }

    private static async Task CreateLegacyDatabaseAsync(
        string dbPath,
        bool includeAttachmentsFileSize,
        string employeePerformanceNumber)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();

        var perfType = includeAttachmentsFileSize ? "TEXT" : "INTEGER";
        var createdDateConstraint = includeAttachmentsFileSize ? "NULL" : "NOT NULL";
        var fileSizeColumn = includeAttachmentsFileSize ? "\"FileSize\" INTEGER NULL," : string.Empty;

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            CREATE TABLE "Employees" (
                "Id" INTEGER NOT NULL CONSTRAINT "PK_Employees" PRIMARY KEY AUTOINCREMENT,
                "Name" TEXT NOT NULL,
                "Position" TEXT NULL,
                "PerformanceNumber" {perfType} NOT NULL,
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
                "CreatedDate" TEXT {createdDateConstraint},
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
                {fileSizeColumn}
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
            VALUES (1, 'مدير النظام', 'Admin', $perf, '2024-01-01 00:00:00', 1);

            INSERT INTO "IssueCategories" ("Id", "CategoryName", "Description", "ColorCode")
            VALUES (1, 'عبث بالعداد', 'التلاعب في قراءات العداد أو كسره', '#e74c3c');

            INSERT INTO "Cases" ("Id", "CustomerName", "SubscriberNumber", "CategoryId", "Status", "CreatedDate", "CreatedById")
            VALUES (10, 'أحمد محمود', '01/09/15/15/01/01/00', 1, 'جديدة', '2025-07-20 10:00:00', 1);

            {(includeAttachmentsFileSize
                ? """
                  INSERT INTO "Attachments" ("Id", "CaseId", "FileName", "FilePath", "UploadDate", "FileSize", "UploadedById")
                  VALUES (20, 10, 'scan.pdf', 'Attachments/10/scan.pdf', '2025-07-20 10:05:00', 4096, 1);
                  """
                : """
                  INSERT INTO "Attachments" ("Id", "CaseId", "FileName", "FilePath", "UploadDate", "UploadedById")
                  VALUES (20, 10, 'scan.pdf', 'Attachments/10/scan.pdf', '2025-07-20 10:05:00', 1);
                  """)}

            INSERT INTO "AuditLogs" ("Id", "CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp")
            VALUES (30, 10, 'إنشاء', 'تم إنشاء مشكلة', 1, 'مدير النظام', '2025-07-20 10:00:00');

            INSERT INTO "Correspondences" ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "Sender", "MessageContent", "SentDate", "CreatedById", "CreatedDate")
            VALUES (40, 10, 1, '2025-0001', 'خدمة العملاء', 'مراسلة قديمة قبل التحديث', '2025-07-20 10:10:00', 1, '2025-07-20 10:10:00');
            """;

        if (includeAttachmentsFileSize)
        {
            cmd.Parameters.AddWithValue("$perf", employeePerformanceNumber);
        }
        else
        {
            cmd.Parameters.AddWithValue("$perf", int.Parse(employeePerformanceNumber));
        }

        await cmd.ExecuteNonQueryAsync();
        SqliteConnection.ClearAllPools();
    }

    private static async Task<Dictionary<string, string>> GetMigrationHistoryAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT \"MigrationId\", \"ProductVersion\" FROM \"__EFMigrationsHistory\";";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }

        SqliteConnection.ClearAllPools();
        return result;
    }

    private static async Task<bool> TableExistsAsync(string dbPath, string tableName)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = $name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", tableName);
        var exists = await cmd.ExecuteScalarAsync() != null;
        SqliteConnection.ClearAllPools();
        return exists;
    }

    private static async Task<bool> IndexExistsAsync(string dbPath, string indexName)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type = 'index' AND name = $name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", indexName);
        var exists = await cmd.ExecuteScalarAsync() != null;
        SqliteConnection.ClearAllPools();
        return exists;
    }

    private static async Task<bool> ColumnExistsAsync(string dbPath, string tableName, string columnName)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                SqliteConnection.ClearAllPools();
                return true;
            }
        }

        SqliteConnection.ClearAllPools();
        return false;
    }

    private static async Task<bool> IsColumnNullableAsync(string dbPath, string tableName, string columnName)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                var notNullFlag = reader.GetInt32(3);
                SqliteConnection.ClearAllPools();
                return notNullFlag == 0;
            }
        }

        SqliteConnection.ClearAllPools();
        throw new InvalidOperationException($"Column {tableName}.{columnName} not found.");
    }

    private static async Task AssertCorrespondenceReplyColumnsExistAndNullableAsync(string dbPath)
    {
        foreach (var column in new[] { "Receiver", "Subject", "DateReceived", "ResponseContent", "ResponseDate" })
        {
            Assert.True(await ColumnExistsAsync(dbPath, "Correspondences", column), $"Expected Correspondences.{column} to exist.");
            Assert.True(await IsColumnNullableAsync(dbPath, "Correspondences", column), $"Expected Correspondences.{column} to be nullable.");
        }
    }

    private static async Task<string?> GetForeignKeyOnDeleteAsync(string dbPath, string tableName, string fromColumn)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA foreign_key_list(\"{tableName}\");";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (string.Equals(reader.GetString(3), fromColumn, StringComparison.OrdinalIgnoreCase))
            {
                var onDelete = reader.GetString(6);
                SqliteConnection.ClearAllPools();
                return onDelete;
            }
        }

        SqliteConnection.ClearAllPools();
        return null;
    }

    private static async Task<List<string>> GetForeignKeyViolationsAsync(string dbPath)
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        var violations = new List<string>();
        await using var connection = new SqliteConnection(cs);
        await connection.OpenAsync();
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA foreign_key_check;";
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            violations.Add($"{reader.GetString(0)} row {reader.GetValue(1)} -> {reader.GetString(2)}");
        }

        SqliteConnection.ClearAllPools();
        return violations;
    }
}
