using CustomerIssuesManager;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint39V2UpgradeSafetyAndRestoreTests : IDisposable
{
    private const string Migration16V100Id = "20261230183955_AddCustomersRegistryAndReplyTracking";
    private const string Migration17V101Id = "20261231095806_AddPersistentLoginLockout";
    private const string Migration19V130Id = "20261231203156_AddCaseActionsAndCategorySla";
    private const string FutureV21MigrationId = "20270901000000_FutureV21Migration";
    private const int ExpectedV200MigrationsCount = 23;

    private readonly string _tempRoot;

    public Sprint39V2UpgradeSafetyAndRestoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_s39_{Guid.NewGuid():N}");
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

    private sealed class RecordingLoggingService : ILoggingService
    {
        public string LogDirectory => Path.GetTempPath();
        public List<string> InfoMessages { get; } = new();
        public List<string> WarningMessages { get; } = new();
        public List<string> ErrorMessages { get; } = new();

        public void Log(LogLevel level, string message, Exception? exception = null)
        {
            if (level is LogLevel.Error or LogLevel.Critical)
            {
                ErrorMessages.Add($"{message} {exception?.Message}".Trim());
            }
            else if (level == LogLevel.Warning)
            {
                WarningMessages.Add(message);
            }
            else
            {
                InfoMessages.Add(message);
            }
        }

        public void LogInformation(string message) => InfoMessages.Add(message);
        public void LogWarning(string message) => WarningMessages.Add(message);
        public void LogError(string message, Exception? ex = null) => ErrorMessages.Add($"{message} {ex?.Message}".Trim());
        public void LogCritical(string message, Exception? ex = null) => ErrorMessages.Add($"{message} {ex?.Message}".Trim());
        public void LogDebug(string message) { }
        public string GetCurrentLogFilePath() => Path.Combine(LogDirectory, "test.log");
        public int CleanupOldLogs(int retentionDays = 30) => 0;
    }

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;
        return new AppDbContext(options);
    }

    private static ICurrentUserSession CreateAdminSession()
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee
        {
            Id = 1,
            Name = "مدير النظام",
            PerformanceNumber = "ADMIN-001",
            Role = EmployeeRoles.Admin,
            IsActive = true
        });
        return session;
    }

    private static async Task<object?> ExecuteScalarAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    private static async Task<Dictionary<string, long>> ReadRowCountsAsync(SqliteConnection conn, IEnumerable<string> tables)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var table in tables)
        {
            result[table] = Convert.ToInt64(await ExecuteScalarAsync(conn, $"SELECT COUNT(*) FROM \"{table}\";"));
        }
        return result;
    }

    private static async Task AssertSqliteIntegrityOkAsync(string sqlitePath)
    {
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(sqlitePath))
        {
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();

        await using var conn = new SqliteConnection(cs);
        await conn.OpenAsync();
        Assert.Equal("ok", (string?)await ExecuteScalarAsync(conn, "PRAGMA integrity_check;"));
    }

    private static void AssertOpenXmlValid(string docxPath)
    {
        using var document = WordprocessingDocument.Open(docxPath, isEditable: false);
        var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
        var errors = validator.Validate(document).ToList();
        Assert.True(
            errors.Count == 0,
            $"OpenXmlValidator found {errors.Count} error(s) in '{Path.GetFileName(docxPath)}': " +
            string.Join(" | ", errors.Take(5).Select(e => $"{e.Path?.XPath}: {e.Description}")));
    }

    private async Task<(string SourceDbPath, string SourceAttachmentsDir, Dictionary<string, long> RowCounts)>
        CreateSeededOlderSchemaDatabaseAsync(string scenarioDir, string targetMigrationId, int expectedAppliedCount)
    {
        Directory.CreateDirectory(scenarioDir);
        var sourceDbPath = Path.Combine(scenarioDir, "source_older.db");
        var sourceAttachmentsDir = Path.Combine(scenarioDir, "source_attachments");
        Directory.CreateDirectory(Path.Combine(sourceAttachmentsDir, "Case_1"));
        await File.WriteAllTextAsync(
            Path.Combine(sourceAttachmentsDir, "Case_1", "meter_bill.pdf"),
            "%PDF-1.4\nSprint39 legacy attachment content\n%%EOF");

        await using (var setupCtx = CreateContext(sourceDbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(targetMigrationId);
            var applied = (await setupCtx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(expectedAppliedCount, applied.Count);
            Assert.Equal(targetMigrationId, applied[^1]);
        }
        SqliteConnection.ClearAllPools();

        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(sourceDbPath))
        {
            Pooling = false
        }.ToString();

        var coreTables = new[] { "Employees", "IssueCategories", "Customers", "Cases", "Correspondences", "Attachments" };
        Dictionary<string, long> rowCounts;

        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                UPDATE "Employees" SET "Role" = 'Admin', "IsActive" = 1 WHERE "Id" = 1;

                INSERT INTO "Customers"
                    ("Id", "CustomerName", "SubscriberNumber", "NormalizedSubscriberNumber", "Phone", "Address", "CreatedDate")
                VALUES
                    (1, 'إبراهيم أحمد علي', '01/09/15/15/01/01/00', '01/09/15/15/01/01/00', '01012345678', 'شارع النيل', '2026-04-15 09:00:00');

                INSERT INTO "Cases"
                    ("Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber", "CustomerId", "Phone", "Address",
                     "CategoryId", "Status", "Priority", "ProblemDescription", "ActionsTaken",
                     "ReceivedDate", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted")
                VALUES
                    (1, '2026-04-0001', 'إبراهيم أحمد علي', 'مراجعة قراءة العداد', '01/09/15/15/01/01/00', 1, '01012345678', 'شارع النيل',
                     1, 'جديدة', 'عاجلة', 'تباين في القراءة الشهرية للعداد', 'إجراء تاريخي محفوظ حرفياً',
                     '2026-04-15 00:00:00', '2026-04-15 09:00:00', 1, 1, 0),
                    (2, '2026-04-0002', 'آمنة يحيى محمود', 'فحص عداد قديم', 'LEGACY-9988', NULL, '01229998888', 'حي الزهراء',
                     2, 'قيد التنفيذ', 'متوسطة', 'طلب فحص سجل قديم غير قياسي', 'متابعة ميدانية',
                     '2026-04-16 00:00:00', '2026-04-16 10:00:00', 1, 1, 0),
                    (3, '2026-04-0003', 'شكوى محذوفة بسلة المحذوفات', 'موضوع مؤرشف مؤقتاً', '01/09/15/15/01/01/00', 1, NULL, NULL,
                     1, 'مغلقة', 'عادية', 'تفاصيل شكوى محذوفة مؤقتاً', 'أرشيف سلة المحذوفات',
                     '2026-04-17 00:00:00', '2026-04-17 11:00:00', 1, 1, 1);

                INSERT INTO "Correspondences"
                    ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "ManualReferenceNumber",
                     "Sender", "Receiver", "Subject", "MessageContent", "SentDate", "RequiresReply",
                     "CreatedById", "CreatedDate", "IsDeleted")
                VALUES
                    (10, 1, 1, '2026-0001', 'OUT-2026-01', 'خدمة العملاء', 'إدارة الفواتير',
                     'مذكرة فحص المحطة', 'يرجى مراجعة القراءة والرد خلال 48 ساعة', '2026-04-16 10:00:00', 1,
                     1, '2026-04-16 10:00:00', 0);

                INSERT INTO "Attachments"
                    ("Id", "CaseId", "FileName", "FilePath", "FileType", "Description", "UploadDate", "UploadedById")
                VALUES
                    (20, 1, 'meter_bill.pdf', 'Case_1/meter_bill.pdf', '.pdf', 'صورة إيصال الاستهلاك', '2026-04-16 11:00:00', 1);

                INSERT INTO "SequenceCounters" ("SequenceKey", "Year", "LastValue", "UpdatedAt")
                VALUES
                    ('CORR:2026', 2026, 1, '2026-04-16 10:00:00'),
                    ('CASE:2026-04', 2026, 3, '2026-04-17 11:00:00');

                INSERT INTO "AuditLogs" ("Id", "CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp")
                VALUES
                    (30, 1, 'إنشاء شكوى', 'سجل تدقيق قبل النسخ الاحتياطي', 1, 'مدير النظام', '2026-04-15 09:00:00');
                """;
            await cmd.ExecuteNonQueryAsync();

            if (expectedAppliedCount >= 18)
            {
                // Populate NormalizedSearchText as v1.3.0 (#19) already would have on save
                await using var normCmd = conn.CreateCommand();
                normCmd.CommandText =
                    """
                    UPDATE "Cases"
                    SET "NormalizedSearchText" = $n1,
                        "NormalizedSubscriberDigits" = $d1
                    WHERE "Id" = 1;
                    UPDATE "Cases"
                    SET "NormalizedSearchText" = $n2,
                        "NormalizedSubscriberDigits" = $d2
                    WHERE "Id" = 2;
                    UPDATE "Cases"
                    SET "NormalizedSearchText" = $n3,
                        "NormalizedSubscriberDigits" = $d3
                    WHERE "Id" = 3;
                    """;
                normCmd.Parameters.AddWithValue("$n1", SearchNormalizationHelper.BuildCaseNormalizedSearchText(
                    "2026-04-0001", "إبراهيم أحمد علي", "مراجعة قراءة العداد", "01/09/15/15/01/01/00",
                    "01012345678", "شارع النيل", "تباين في القراءة الشهرية للعداد", "إجراء تاريخي محفوظ حرفياً", null));
                normCmd.Parameters.AddWithValue("$d1", SearchNormalizationHelper.BuildNormalizedSubscriberDigits("01/09/15/15/01/01/00"));
                normCmd.Parameters.AddWithValue("$n2", SearchNormalizationHelper.BuildCaseNormalizedSearchText(
                    "2026-04-0002", "آمنة يحيى محمود", "فحص عداد قديم", "LEGACY-9988",
                    "01229998888", "حي الزهراء", "طلب فحص سجل قديم غير قياسي", "متابعة ميدانية", null));
                normCmd.Parameters.AddWithValue("$d2", SearchNormalizationHelper.BuildNormalizedSubscriberDigits("LEGACY-9988"));
                normCmd.Parameters.AddWithValue("$n3", SearchNormalizationHelper.BuildCaseNormalizedSearchText(
                    "2026-04-0003", "شكوى محذوفة بسلة المحذوفات", "موضوع مؤرشف مؤقتاً", "01/09/15/15/01/01/00",
                    null, null, "تفاصيل شكوى محذوفة مؤقتاً", "أرشيف سلة المحذوفات", null));
                normCmd.Parameters.AddWithValue("$d3", SearchNormalizationHelper.BuildNormalizedSubscriberDigits("01/09/15/15/01/01/00"));
                await normCmd.ExecuteNonQueryAsync();
            }

            if (expectedAppliedCount >= 19)
            {
                await using var slaCmd = conn.CreateCommand();
                slaCmd.CommandText =
                    """
                    UPDATE "IssueCategories" SET "SlaTargetDays" = 7 WHERE "Id" = 1;
                    INSERT INTO "CaseActions" ("Id", "CaseId", "ActionDate", "ActionType", "Notes", "PerformedByEmployeeId", "CreatedDate", "IsDeleted")
                    VALUES (50, 1, '2026-04-16 00:00:00', 'متابعة', 'إجراء متابعة v1.3.0 محفوظ', 1, '2026-04-16 12:00:00', 0);
                    """;
                await slaCmd.ExecuteNonQueryAsync();
            }

            rowCounts = await ReadRowCountsAsync(conn, coreTables);
        }
        SqliteConnection.ClearAllPools();

        return (sourceDbPath, sourceAttachmentsDir, rowCounts);
    }

    [Theory]
    [InlineData(Migration16V100Id, 16, 7, false)]
    [InlineData(Migration16V100Id, 16, 7, true)]
    [InlineData(Migration17V101Id, 17, 6, false)]
    [InlineData(Migration17V101Id, 17, 6, true)]
    [InlineData(Migration19V130Id, 19, 4, false)]
    [InlineData(Migration19V130Id, 19, 4, true)]
    public async Task R2_R6_R7_RestoreOlderSchemaIntoV200_PreViewsUpgrade_PreservesAllRows_AndBackfillsSearch(
        string sourceMigrationId,
        int expectedAppliedMigrations,
        int expectedPendingMigrations,
        bool useFullZipBackup)
    {
        var scenarioDir = Path.Combine(_tempRoot, $"restore_{expectedAppliedMigrations}_{(useFullZipBackup ? "zip" : "db")}");
        var (sourceDbPath, sourceAttachmentsDir, expectedRowCounts) =
            await CreateSeededOlderSchemaDatabaseAsync(scenarioDir, sourceMigrationId, expectedAppliedMigrations);

        var sourceBackupDir = Path.Combine(scenarioDir, "source_backups");
        Directory.CreateDirectory(sourceBackupDir);

        string backupArtifactPath;
        if (useFullZipBackup)
        {
            var sourceBackupService = new BackupService(
                sourceDbPath,
                sourceBackupDir,
                currentUserSession: CreateAdminSession(),
                attachmentsDirectory: sourceAttachmentsDir);
            var zipPath = Path.Combine(sourceBackupDir, $"older_m{expectedAppliedMigrations}.zip");
            var fullBackup = await sourceBackupService.CreateFullBackupAsync(zipPath);
            Assert.True(File.Exists(fullBackup.ZipFilePath));
            Assert.Equal(1, fullBackup.AttachmentCount);
            backupArtifactPath = fullBackup.ZipFilePath;
        }
        else
        {
            backupArtifactPath = Path.Combine(sourceBackupDir, $"older_m{expectedAppliedMigrations}.db");
            File.Copy(sourceDbPath, backupArtifactPath, overwrite: true);
        }

        // Provision a live v2.0.0 (#22) target database with different data
        var targetDir = Path.Combine(scenarioDir, "target_live");
        var targetDbPath = Path.Combine(targetDir, "CustomerIssues.db");
        var targetBackupDir = Path.Combine(targetDir, "Backups");
        var targetAttachmentsDir = Path.Combine(targetDir, "Attachments");
        Directory.CreateDirectory(targetBackupDir);
        Directory.CreateDirectory(targetAttachmentsDir);

        var targetContextFactory = new TestDbContextFactory(targetDbPath);
        await using (var initCtx = targetContextFactory.CreateDbContext())
        {
            await initCtx.Database.MigrateAsync();
            Assert.Equal(ExpectedV200MigrationsCount, (await initCtx.Database.GetAppliedMigrationsAsync()).Count());
        }
        SqliteConnection.ClearAllPools();

        var logger = new RecordingLoggingService();
        var adminSession = CreateAdminSession();
        var targetBackupService = new BackupService(
            targetDbPath,
            targetBackupDir,
            loggingService: logger,
            currentUserSession: adminSession,
            contextFactory: targetContextFactory,
            attachmentsDirectory: targetAttachmentsDir);
        var migrationService = new DatabaseMigrationService(targetBackupService, targetContextFactory, logger);

        // 1. R2: InspectRestoreImpactAsync reports exact migration counts & formal Arabic notice
        var preview = await targetBackupService.InspectRestoreImpactAsync(backupArtifactPath);
        Assert.True(preview.Validation.IsValid, preview.Validation.ErrorMessage);
        Assert.Equal(useFullZipBackup, preview.IsFullZipBackup);
        Assert.Equal(expectedAppliedMigrations, preview.BackupAppliedMigrationsCount);
        Assert.Equal(expectedPendingMigrations, preview.PendingMigrationsAfterRestoreCount);
        Assert.True(preview.RequiresSchemaUpgrade);
        Assert.Contains("تنبيه ترقية المخطط", preview.FormattedArabicWarning, StringComparison.Ordinal);
        Assert.DoesNotContain("قضية", preview.FormattedArabicWarning, StringComparison.Ordinal);
        Assert.DoesNotContain("مشكلة", preview.FormattedArabicWarning, StringComparison.Ordinal);

        // 2. Restore + post-restore auto-migration to v2.0.0 (#22)
        var restoreResult = await targetBackupService.RestoreBackupAsync(
            backupArtifactPath,
            releaseConnectionsAsync: () =>
            {
                SqliteConnection.ClearAllPools();
                return Task.CompletedTask;
            },
            runPostRestoreMigrationsAsync: async () =>
            {
                var migrationResult = await migrationService.InitializeDatabaseAsync(targetBackupDir);
                SqliteConnection.ClearAllPools();
                return migrationResult;
            });

        // 3. Assert safety backups (pre_restore_* and pre_migration_*) created
        Assert.False(string.IsNullOrWhiteSpace(restoreResult.SafetyBackupPath));
        Assert.True(File.Exists(restoreResult.SafetyBackupPath));
        Assert.StartsWith("pre_restore_", Path.GetFileName(restoreResult.SafetyBackupPath!), StringComparison.OrdinalIgnoreCase);

        Assert.NotNull(restoreResult.MigrationResult);
        Assert.True(restoreResult.MigrationResult!.BackupCreated);
        Assert.False(string.IsNullOrWhiteSpace(restoreResult.MigrationResult.BackupFilePath));
        Assert.True(File.Exists(restoreResult.MigrationResult.BackupFilePath));
        Assert.StartsWith("pre_migration_", Path.GetFileName(restoreResult.MigrationResult.BackupFilePath!), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(expectedPendingMigrations, restoreResult.MigrationResult.AppliedMigrations.Count);
        await AssertSqliteIntegrityOkAsync(restoreResult.MigrationResult.BackupFilePath!);

        if (useFullZipBackup)
        {
            Assert.Equal(1, restoreResult.RestoredAttachmentsCount);
            Assert.True(File.Exists(Path.Combine(targetAttachmentsDir, "Case_1", "meter_bill.pdf")));
        }

        // 4. Assert integrity, 22 migrations, zero pending model changes, and 100% row-count preservation
        await AssertSqliteIntegrityOkAsync(targetDbPath);

        var liveCs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(targetDbPath))
        {
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        await using (var conn = new SqliteConnection(liveCs))
        {
            await conn.OpenAsync();
            var countsAfter = await ReadRowCountsAsync(conn, expectedRowCounts.Keys);
            foreach (var kvp in expectedRowCounts)
            {
                Assert.Equal(kvp.Value, countsAfter[kvp.Key]);
            }
        }

        await using (var verifyCtx = targetContextFactory.CreateDbContext())
        {
            Assert.Equal(ExpectedV200MigrationsCount, (await verifyCtx.Database.GetAppliedMigrationsAsync()).Count());
            Assert.False(verifyCtx.Database.HasPendingModelChanges());

            var restoredCases = await verifyCtx.Cases
                .IgnoreQueryFilters()
                .OrderBy(c => c.Id)
                .ToListAsync();
            Assert.Equal(3, restoredCases.Count);

            foreach (var c in restoredCases)
            {
                // Legacy rows default cleanly to null ("غير محدد") for new v2.0 columns
                Assert.Null(c.SubscriberType);
                Assert.Null(c.BusinessActivityId);
                Assert.Null(c.MeterNumber);
                Assert.Null(c.MeterCodeId);

                // NormalizedSearchText backfill parity (including R6 for #16/#17 -> #22)
                var expectedSearch = SearchNormalizationHelper.BuildCaseNormalizedSearchText(
                    c.CaseNumber, c.CustomerName, c.Title, c.SubscriberNumber,
                    c.Phone, c.Address, c.ProblemDescription, c.ActionsTaken, c.MeterNumber);
                Assert.Equal(expectedSearch, c.NormalizedSearchText);
                Assert.Equal(
                    SearchNormalizationHelper.BuildNormalizedSubscriberDigits(c.SubscriberNumber),
                    c.NormalizedSubscriberDigits);
            }

            // Post-restore AuditLog entry was written
            var restoreAudits = await verifyCtx.AuditLogs
                .Where(a => (a.ActionDescription != null && a.ActionDescription.Contains("استعادة")) ||
                            (a.ActionType != null && a.ActionType.Contains("استعادة")))
                .ToListAsync();
            Assert.NotEmpty(restoreAudits);
        }
    }

    [Fact]
    public async Task R1_R2_LegacyDatabaseWithoutEfMigrationsHistory_InspectsWithoutThrowingAndReportsUpgradeNeeded()
    {
        var scenarioDir = Path.Combine(_tempRoot, "legacy_no_history");
        Directory.CreateDirectory(scenarioDir);
        var legacyDbPath = Path.Combine(scenarioDir, "legacy_pre_ef.db");
        var liveDbPath = Path.Combine(scenarioDir, "live.db");
        var backupDir = Path.Combine(scenarioDir, "Backups");
        Directory.CreateDirectory(backupDir);

        var legacyCs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(legacyDbPath))
        {
            Pooling = false
        }.ToString();
        await using (var conn = new SqliteConnection(legacyCs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                CREATE TABLE "Employees" ("Id" INTEGER PRIMARY KEY, "Name" TEXT NOT NULL);
                CREATE TABLE "IssueCategories" ("Id" INTEGER PRIMARY KEY, "Name" TEXT NOT NULL);
                CREATE TABLE "Cases" ("Id" INTEGER PRIMARY KEY, "CaseNumber" TEXT NULL);
                INSERT INTO "Employees" VALUES (1, 'مدير');
                INSERT INTO "IssueCategories" VALUES (1, 'عام');
                INSERT INTO "Cases" VALUES (1, '2025-01-0001');
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        await using (var liveCtx = CreateContext(liveDbPath))
        {
            await liveCtx.Database.MigrateAsync();
        }
        SqliteConnection.ClearAllPools();

        var backupService = new BackupService(liveDbPath, backupDir, currentUserSession: CreateAdminSession());

        var validation = await backupService.ValidateBackupFileAsync(legacyDbPath);
        Assert.True(validation.IsValid, validation.ErrorMessage);

        var preview = await backupService.InspectRestoreImpactAsync(legacyDbPath);
        Assert.True(preview.Validation.IsValid, preview.Validation.ErrorMessage);
        Assert.Equal(0, preview.BackupAppliedMigrationsCount);
        Assert.True(preview.RequiresSchemaUpgrade);
        Assert.True(preview.PendingMigrationsAfterRestoreCount > 0);
        Assert.Contains("تنبيه ترقية المخطط", preview.FormattedArabicWarning, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task R1_ForwardSchemaDowngradeGuard_RejectsFutureV21BackupWithoutTouchingLiveDatabase(bool useFullZipBackup)
    {
        var scenarioDir = Path.Combine(_tempRoot, $"future_guard_{(useFullZipBackup ? "zip" : "db")}");
        Directory.CreateDirectory(scenarioDir);

        var futureDbPath = Path.Combine(scenarioDir, "future_v21.db");
        var futureAttachmentsDir = Path.Combine(scenarioDir, "future_attachments");
        var futureBackupDir = Path.Combine(scenarioDir, "future_backups");
        Directory.CreateDirectory(futureAttachmentsDir);
        Directory.CreateDirectory(futureBackupDir);

        await using (var futureCtx = CreateContext(futureDbPath))
        {
            await futureCtx.Database.MigrateAsync();
            await futureCtx.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
                VALUES ({0}, '10.0.16');
                """,
                FutureV21MigrationId);
        }
        SqliteConnection.ClearAllPools();

        string futureBackupPath;
        if (useFullZipBackup)
        {
            var futureBackupService = new BackupService(
                futureDbPath,
                futureBackupDir,
                currentUserSession: CreateAdminSession(),
                attachmentsDirectory: futureAttachmentsDir);
            var zipResult = await futureBackupService.CreateFullBackupAsync(
                Path.Combine(futureBackupDir, "future_v21.zip"));
            futureBackupPath = zipResult.ZipFilePath;
        }
        else
        {
            futureBackupPath = futureDbPath;
        }

        // Seed live v2.0.0 DB with a recognizable sentinel case
        var liveDbPath = Path.Combine(scenarioDir, "live_v200.db");
        var liveBackupDir = Path.Combine(scenarioDir, "live_backups");
        Directory.CreateDirectory(liveBackupDir);

        await using (var liveCtx = CreateContext(liveDbPath))
        {
            await liveCtx.Database.MigrateAsync();
            liveCtx.Cases.Add(new Case
            {
                CaseNumber = "2027-01-9999",
                CustomerName = "مشترك حي يجب عدم المساس به",
                Title = "شكوى حية محمية",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = "عادية",
                ProblemDescription = "بيانات حية",
                CreatedById = 1,
                CreatedBy = null!,
                CreatedDate = new DateTime(2027, 1, 1, 10, 0, 0),
                ReceivedDate = new DateTime(2027, 1, 1)
            });
            await liveCtx.SaveChangesAsync();
        }
        SqliteConnection.ClearAllPools();

        var backupService = new BackupService(liveDbPath, liveBackupDir, currentUserSession: CreateAdminSession());

        // 1. ValidateBackupFileAsync rejects
        var validation = await backupService.ValidateBackupFileAsync(futureBackupPath);
        Assert.False(validation.IsValid);
        Assert.False(string.IsNullOrWhiteSpace(validation.ErrorMessage));
        Assert.Contains("إصدار أحدث", validation.ErrorMessage!, StringComparison.Ordinal);
        Assert.Contains("ترقية البرنامج", validation.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("قضية", validation.ErrorMessage!, StringComparison.Ordinal);
        Assert.DoesNotContain("مشكلة", validation.ErrorMessage!, StringComparison.Ordinal);

        // 2. InspectRestoreImpactAsync rejects cleanly
        var preview = await backupService.InspectRestoreImpactAsync(futureBackupPath);
        Assert.False(preview.Validation.IsValid);
        Assert.Contains("إصدار أحدث", preview.FormattedArabicWarning, StringComparison.Ordinal);

        // 3. RestoreBackupAsync throws InvalidOperationException and does NOT touch live DB
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => backupService.RestoreBackupAsync(futureBackupPath));
        Assert.Contains("إصدار أحدث", ex.Message, StringComparison.Ordinal);

        await using (var verifyLiveCtx = CreateContext(liveDbPath))
        {
            var sentinel = await verifyLiveCtx.Cases.SingleOrDefaultAsync(c => c.CaseNumber == "2027-01-9999");
            Assert.NotNull(sentinel);
            Assert.Equal("مشترك حي يجب عدم المساس به", sentinel!.CustomerName);
        }
    }

    [Theory]
    [InlineData("WAL")]
    [InlineData("DELETE")]
    public async Task R4_PostMigrationWalCheckpoint_LeavesCleanReadableDatabaseInBothJournalModes(string journalMode)
    {
        var scenarioDir = Path.Combine(_tempRoot, $"wal_checkpoint_{journalMode}");
        Directory.CreateDirectory(scenarioDir);
        var dbPath = Path.Combine(scenarioDir, "upgrade_checkpoint.db");
        var backupDir = Path.Combine(scenarioDir, "Backups");
        Directory.CreateDirectory(backupDir);

        // Create a #19 database and explicitly set its journal mode
        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration19V130Id);
            var modePragma = string.Equals(journalMode, "WAL", StringComparison.OrdinalIgnoreCase)
                ? "PRAGMA journal_mode=WAL;"
                : "PRAGMA journal_mode=DELETE;";
            await setupCtx.Database.ExecuteSqlRawAsync(modePragma);
            await setupCtx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();

        var logger = new RecordingLoggingService();
        var backupService = new BackupService(dbPath, backupDir, loggingService: logger, currentUserSession: CreateAdminSession());
        var migrationService = new DatabaseMigrationService(backupService, logger);

        await using (var migrateCtx = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateCtx, backupDir);
            Assert.Equal(4, result.AppliedMigrations.Count);
        }

        // Immediately open strictly ReadOnly (exact pattern used by BackupService.ReadAllCaseIdsFromDatabase)
        var readOnlyCs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        await using var roConn = new SqliteConnection(readOnlyCs);
        await roConn.OpenAsync();
        Assert.Equal("ok", (string?)await ExecuteScalarAsync(roConn, "PRAGMA integrity_check;"));
        var appliedCount = Convert.ToInt32(await ExecuteScalarAsync(roConn, """SELECT COUNT(*) FROM "__EFMigrationsHistory";"""));
        Assert.Equal(ExpectedV200MigrationsCount, appliedCount);

        // In WAL mode, TRUNCATE checkpoint must leave zero uncheckpointed WAL bytes
        var walPath = dbPath + "-wal";
        if (File.Exists(walPath))
        {
            Assert.Equal(0L, new FileInfo(walPath).Length);
        }
    }

    [Fact]
    public async Task R5_AtomicSafetyRollback_RestoresAtomicallyAndLeavesZeroRollbackTempFiles()
    {
        var scenarioDir = Path.Combine(_tempRoot, "atomic_rollback");
        var backupDir = Path.Combine(scenarioDir, "Backups");
        Directory.CreateDirectory(backupDir);

        var targetDbPath = Path.Combine(scenarioDir, "CustomerIssues.db");
        var safetyBackupPath = Path.Combine(backupDir, "pre_restore_safety.db");

        // 1. Seed good safety backup with sentinel case
        await using (var ctx = CreateContext(targetDbPath))
        {
            await ctx.Database.MigrateAsync();
            ctx.Cases.Add(new Case
            {
                CaseNumber = "2027-01-0101",
                CustomerName = "بيانات سليمة قبل الفشل",
                Title = "شكوى أصلية",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = "عادية",
                ProblemDescription = "وصف أصلي",
                CreatedById = 1,
                CreatedBy = null!,
                CreatedDate = new DateTime(2027, 1, 1, 9, 0, 0),
                ReceivedDate = new DateTime(2027, 1, 1)
            });
            await ctx.SaveChangesAsync();
            await ctx.Database.CloseConnectionAsync();
        }
        SqliteConnection.ClearAllPools();
        File.Copy(targetDbPath, safetyBackupPath, overwrite: true);

        // 2. Corrupt/overwrite target DB to simulate failed mid-restore state
        await File.WriteAllTextAsync(targetDbPath, "CORRUPTED_PARTIAL_RESTORE_BYTES");

        var logger = new RecordingLoggingService();
        var backupService = new BackupService(targetDbPath, backupDir, loggingService: logger, currentUserSession: CreateAdminSession());

        // 3. Atomic rollback succeeds & leaves zero .rollback.*.tmp files
        var rolledBack = await backupService.TryRollbackFromSafetyBackupAsync(safetyBackupPath, targetDbPath);
        Assert.True(rolledBack);
        Assert.Empty(Directory.GetFiles(scenarioDir, "*.rollback.*.tmp"));
        await AssertSqliteIntegrityOkAsync(targetDbPath);

        await using (var verifyCtx = CreateContext(targetDbPath))
        {
            var restored = await verifyCtx.Cases.SingleOrDefaultAsync(c => c.CaseNumber == "2027-01-0101");
            Assert.NotNull(restored);
            Assert.Equal("بيانات سليمة قبل الفشل", restored!.CustomerName);
        }

        // 4. Missing safety backup returns false, logs explicitly, and leaves zero stray temp files
        var missingPath = Path.Combine(backupDir, "does_not_exist.db");
        var missingRollback = await backupService.TryRollbackFromSafetyBackupAsync(missingPath, targetDbPath);
        Assert.False(missingRollback);
        Assert.NotEmpty(logger.ErrorMessages);
        Assert.Empty(Directory.GetFiles(scenarioDir, "*.rollback.*.tmp"));
    }

    [Fact]
    public async Task V200_WordExportAndCaseDossier_RemainOpenXmlValidOnFullyPopulatedV20Complaint()
    {
        var scenarioDir = Path.Combine(_tempRoot, "word_dossier_smoke");
        var dbPath = Path.Combine(scenarioDir, "v200_smoke.db");
        var attachmentsDir = Path.Combine(scenarioDir, "Attachments");
        var outputDir = Path.Combine(scenarioDir, "Exports");
        Directory.CreateDirectory(attachmentsDir);
        Directory.CreateDirectory(outputDir);

        var factory = new TestDbContextFactory(dbPath);
        await using (var initCtx = factory.CreateDbContext())
        {
            await initCtx.Database.MigrateAsync();
        }

        var adminSession = CreateAdminSession();
        var fileManager = new FileManagerService(attachmentsDir);
        var caseService = new CaseService(factory, fileManagerService: fileManager, currentUserSession: adminSession);
        var lookupService = new LookupManagementService(factory, adminSession);
        var faultService = new CaseMeterFaultService(factory, adminSession);
        var techService = new CaseTechnicalDetailsService(factory, adminSession);

        var activity = await lookupService.CreateAsync(LookupEntityKind.BusinessActivity, "مخبز آلي");
        var meterCode = await lookupService.CreateAsync(LookupEntityKind.MeterCode, "G6-2027");
        var faultType = await lookupService.CreateAsync(LookupEntityKind.MeterFaultType, "توقف الشاشة");
        var tamperingType = await lookupService.CreateAsync(LookupEntityKind.TamperingType, "فض الختم الرصاصي");

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "شركة النيل التجارية",
            SubscriberNumber = "01/09/15/15/01/01/00",
            SubscriberType = SubscriberTypes.Commercial,
            BusinessActivityId = activity.Id,
            MeterNumber = "MTR-2027-778899",
            MeterCodeId = meterCode.Id,
            Phone = "01012345678",
            Address = "شارع التحرير - الدور الأرضي",
            Title = "شكوى فنية شاملة لعداد تجاري",
            ProblemDescription = "توقف الشاشة ووجود فرق قراءة وطلب نقل رقم المشترك.",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            Priority = "عاجلة",
            CreatedById = 1,
            CreatedBy = null!,
            ReceivedDate = new DateTime(2026, 12, 10)
        }, creatorId: 1);

        await faultService.AddFaultAsync(createdCase.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = faultType.Id,
            FaultStartDate = new DateTime(2026, 12, 1),
            MeterReturnDate = new DateTime(2026, 12, 15),
            BillingPeriodFrom = new DateTime(2026, 12, 1),
            BillingPeriodTo = new DateTime(2026, 12, 31),
            Notes = "عطل مغلق"
        });

        await faultService.AddFaultAsync(createdCase.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = faultType.Id,
            FaultStartDate = new DateTime(2026, 12, 20),
            MeterReturnDate = null,
            Notes = "عطل مستمر"
        });

        await techService.SaveReadingErrorAsync(createdCase.Id, new SaveMeterReadingErrorRequest
        {
            WrongReading = 1500.50m,
            CorrectReading = 1200.25m,
            CausedBy = "قارئ العداد",
            ErrorStartDate = new DateTime(2026, 10, 1),
            CorrectReadingDate = new DateTime(2026, 12, 15),
            ConsumptionDifferenceHandling = "تسوية الفرق على الفواتير التالية وفق اللائحة"
        });

        await techService.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
        {
            CaseId = createdCase.Id,
            TamperingTypeId = tamperingType.Id,
            DetectedDate = new DateTime(2026, 12, 18),
            Details = "تم تحرير محضر معاينة فنية"
        });

        await techService.SaveTransferAsync(new SaveCaseSubscriberTransferRequest
        {
            CaseId = createdCase.Id,
            SubscriberNumber = "01/09/15/15/01/01/00",
            PreviousCustomerName = "المشترك السابق",
            PreviousContractDate = new DateTime(2020, 5, 1),
            NewCustomerName = "شركة النيل التجارية",
            NewContractDate = new DateTime(2026, 11, 1),
            TransferDate = new DateTime(2026, 11, 15),
            ActualGasConsumptionStartDate = new DateTime(2026, 11, 20),
            Notes = "نقل سليم"
        });

        var sampleAttachment = Path.Combine(scenarioDir, "inspection.txt");
        await File.WriteAllTextAsync(sampleAttachment, "محضر فحص فني");
        var copiedRelativePath = await fileManager.CopyFileToCaseFolderAsync(sampleAttachment, createdCase.Id);
        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = "inspection.txt",
            FilePath = copiedRelativePath,
            FileType = ".txt",
            Description = "محضر معاينة",
            UploadedById = 1
        });

        var loadedCase = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.NotNull(loadedCase);

        var wordService = new WordExportService();
        var cardPath = Path.Combine(outputDir, "complaint_card_v200.docx");
        var summaryPath = Path.Combine(outputDir, "management_summary_v200.docx");
        var dossierPath = Path.Combine(outputDir, "complaint_dossier_v200.zip");

        await wordService.ExportCaseCardToWordAsync(loadedCase!, cardPath);
        await wordService.ExportManagementSummaryToWordAsync(new[] { loadedCase! }, summaryPath);

        var dossierService = new CaseDossierExportService(caseService, wordService, fileManager, adminSession);
        var dossierResult = await dossierService.ExportCaseDossierToZipAsync(createdCase.Id, dossierPath);

        Assert.True(File.Exists(cardPath));
        Assert.True(File.Exists(summaryPath));
        Assert.True(File.Exists(dossierResult.ZipFilePath));

        AssertOpenXmlValid(cardPath);
        AssertOpenXmlValid(summaryPath);

        // Extract and validate the Word card packaged inside the Dossier ZIP
        var extractedDir = Path.Combine(outputDir, "dossier_extracted");
        ZipFile.ExtractToDirectory(dossierResult.ZipFilePath, extractedDir);
        var dossierDocx = Directory.GetFiles(extractedDir, "*.docx", SearchOption.AllDirectories).Single();
        AssertOpenXmlValid(dossierDocx);
    }

    [Fact]
    public void V200_MigrationInventory_RemainsStrictly22WithZeroPendingModelChanges()
    {
        var dbPath = Path.Combine(_tempRoot, "migration_check.db");
        using var ctx = CreateContext(dbPath);
        var migrations = ctx.Database.GetMigrations().ToList();
        Assert.Equal(ExpectedV200MigrationsCount, migrations.Count);
        Assert.False(ctx.Database.HasPendingModelChanges());
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CustomerIssuesManager.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root containing CustomerIssuesManager.sln.");
    }

    [Fact]
    public void V200_UserGuideAndDocs_AreTextOnlyAdr01CompliantAndOpenXmlValid()
    {
        var root = FindRepoRoot();
        var userGuideMdPath = Path.Combine(root, "docs", "user-guide.md");
        var readmePath = Path.Combine(root, "README.md");
        var architecturePath = Path.Combine(root, "docs", "architecture.md");
        var userGuideDocxPath = Path.Combine(root, "docs", "CustomerIssuesManager-UserGuide-v2.0.0.docx");
        var userGuidePdfPath = Path.Combine(root, "docs", "CustomerIssuesManager-UserGuide-v2.0.0.pdf");

        Assert.True(File.Exists(userGuideMdPath));
        Assert.True(File.Exists(readmePath));
        Assert.True(File.Exists(architecturePath));
        Assert.True(File.Exists(userGuideDocxPath), "docs/CustomerIssuesManager-UserGuide-v2.0.0.docx must exist.");
        Assert.True(File.Exists(userGuidePdfPath), "docs/CustomerIssuesManager-UserGuide-v2.0.0.pdf must exist.");
        Assert.True(new FileInfo(userGuidePdfPath).Length > 50_000, "v2.0.0 User Guide PDF appears unexpectedly small.");

        // Enforce ADR-01 (zero forbidden legacy terms) across refreshed docs
        var forbiddenTerms = new[] { "قضية", "قضايا", "مشكلة", "مشاكل" };
        foreach (var path in new[] { userGuideMdPath, readmePath, architecturePath })
        {
            var text = File.ReadAllText(path);
            foreach (var term in forbiddenTerms)
            {
                Assert.DoesNotContain(term, text, StringComparison.Ordinal);
            }
        }

        // Verify v2.0.0 User Guide markdown has zero embedded screenshots/images
        var guideMd = File.ReadAllText(userGuideMdPath);
        Assert.DoesNotContain("![", guideMd, StringComparison.Ordinal);
        Assert.DoesNotContain("<img", guideMd, StringComparison.OrdinalIgnoreCase);

        // Verify generated DOCX is text-only (0 image parts) and passes OpenXmlValidator with 0 errors
        using (var doc = WordprocessingDocument.Open(userGuideDocxPath, isEditable: false))
        {
            Assert.Empty(doc.MainDocumentPart!.ImageParts);
            var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
            var errors = validator.Validate(doc).ToList();
            Assert.True(
                errors.Count == 0,
                $"OpenXmlValidator found {errors.Count} error(s) in User Guide DOCX: " +
                string.Join(" | ", errors.Take(5).Select(e => $"{e.Path?.XPath}: {e.Description}")));
        }
    }
}

[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint39RealAppDiRegressionTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint39RealAppDiRegressionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_s39_di_{Guid.NewGuid():N}");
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

    [Fact]
    public void RealAppConfigureServices_ValidateScopesAndOnBuild_PassesWithAllV200ServicesAndWindows()
    {
        var isolatedAppBase = Path.Combine(_tempRoot, "app_base");
        var isolatedLocalAppData = Path.Combine(_tempRoot, "local_appdata");
        Directory.CreateDirectory(isolatedAppBase);
        Directory.CreateDirectory(isolatedLocalAppData);

        using var _ = DatabasePathResolver.UseTestPathOverrides(isolatedAppBase, isolatedLocalAppData);

        var services = new ServiceCollection();
        App.ConfigureServices(services);

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        Assert.NotNull(provider.GetRequiredService<IBackupService>());
        Assert.NotNull(provider.GetRequiredService<IDatabaseMigrationService>());
        Assert.NotNull(provider.GetRequiredService<ILookupManagementService>());
        Assert.NotNull(provider.GetRequiredService<ICaseMeterFaultService>());
        Assert.NotNull(provider.GetRequiredService<ICaseTechnicalDetailsService>());
        Assert.NotNull(provider.GetRequiredService<IFlexibleExcelReportService>());
        Assert.NotNull(provider.GetRequiredService<IWordExportService>());
        Assert.NotNull(provider.GetRequiredService<ICaseDossierExportService>());
    }
}
