using CustomerIssuesManager.Core.Data;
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
        Assert.Equal(15, result.AppliedMigrations.Count);

        var appliedHistory = await GetMigrationHistoryAsync(dbPath);
        Assert.Equal(15, appliedHistory.Count);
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
        Assert.All(appliedHistory.Values, v => Assert.Equal("8.0.0", v));

        var admin = await context.Employees.SingleAsync(e => e.Id == 1);
        Assert.Equal("1", admin.PerformanceNumber);
        Assert.Equal("Employee", admin.Role);
        Assert.Null(admin.PasswordHash);
        Assert.False(admin.MustChangePassword);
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

        Assert.Equal(12, result.AppliedMigrations.Count);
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

        var appliedHistory = await GetMigrationHistoryAsync(dbPath);
        Assert.Equal(15, appliedHistory.Count);
        Assert.All(appliedHistory.Values, v => Assert.Equal("8.0.0", v));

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

        Assert.Equal(13, result.AppliedMigrations.Count);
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
