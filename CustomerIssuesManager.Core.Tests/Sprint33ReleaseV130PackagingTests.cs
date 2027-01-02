using CustomerIssuesManager;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Xml.Linq;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint33ReleaseV130PackagingTests : IDisposable
{
    private const string ExpectedVersion = "2.0.0";
    private const string ExpectedFourPartVersion = "2.0.0.0";
    private const string Migration16V100Id = "20261230183955_AddCustomersRegistryAndReplyTracking";
    private const string Migration17V101Id = "20261231095806_AddPersistentLoginLockout";
    private const string Migration18Id = "20261231194832_AddNormalizedSearchColumnsAndIndexes";
    private const string Migration19Id = "20261231203156_AddCaseActionsAndCategorySla";
    private const string Migration20Id = "20270101105304_AddV2LookupsAndCaseSubscriberMeterFields";
    private const string Migration21Id = "20270101113930_AddCaseMeterFaultsAndReadingErrors";
    private const string Migration22Id = "20270101120342_AddCaseTamperingAndSubscriberTransfers";
    private const string Migration23Id = "20270102153347_AddCorrespondenceAttachmentLink";

    private readonly string _tempRoot;

    public Sprint33ReleaseV130PackagingTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_v130_pkg_{Guid.NewGuid():N}");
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

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;
        return new AppDbContext(options);
    }

    private static void AssertProjectVersionMetadata(string csprojPath)
    {
        var doc = XDocument.Load(csprojPath);
        var propertyGroup = doc.Descendants("PropertyGroup").First();

        Assert.Equal(ExpectedVersion, propertyGroup.Element("Version")?.Value.Trim());
        Assert.Equal(ExpectedFourPartVersion, propertyGroup.Element("AssemblyVersion")?.Value.Trim());
        Assert.Equal(ExpectedFourPartVersion, propertyGroup.Element("FileVersion")?.Value.Trim());
        Assert.Equal(ExpectedVersion, propertyGroup.Element("InformationalVersion")?.Value.Trim());
    }

    private static void AssertAssemblyVersionMetadata(Assembly assembly)
    {
        Assert.Equal(new Version(2, 0, 0, 0), assembly.GetName().Version);

        var fileVersionAttr = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>();
        Assert.NotNull(fileVersionAttr);
        Assert.Equal(ExpectedFourPartVersion, fileVersionAttr!.Version);

        var infoVersionAttr = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        Assert.NotNull(infoVersionAttr);
        Assert.Equal(ExpectedVersion, infoVersionAttr!.InformationalVersion);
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
            var count = Convert.ToInt64(await ExecuteScalarAsync(conn, $"SELECT COUNT(*) FROM \"{table}\";"));
            result[table] = count;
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

    private static Dictionary<string, DateTime> SnapshotDirectory(string directoryPath)
    {
        var snapshot = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directoryPath))
        {
            return snapshot;
        }

        foreach (var file in Directory.GetFiles(directoryPath, "*", SearchOption.AllDirectories))
        {
            snapshot[file] = File.GetLastWriteTimeUtc(file);
        }

        return snapshot;
    }

    [Fact]
    public void T31_VersionMetadataLegalNoticeAndDocs_ShouldMatchV130AcrossProjectsAssembliesAndPackagingPipeline()
    {
        var root = FindRepoRoot();

        // 1. Project metadata (.csproj) + Core remains 100% WPF-free
        var appCsprojPath = Path.Combine(root, "CustomerIssuesManager", "CustomerIssuesManager.csproj");
        var coreCsprojPath = Path.Combine(root, "CustomerIssuesManager.Core", "CustomerIssuesManager.Core.csproj");
        AssertProjectVersionMetadata(appCsprojPath);
        AssertProjectVersionMetadata(coreCsprojPath);
        Assert.DoesNotContain("UseWPF", File.ReadAllText(coreCsprojPath), StringComparison.OrdinalIgnoreCase);

        // 2. Compiled assembly metadata & dynamic runtime version resolution
        AssertAssemblyVersionMetadata(typeof(DatabasePathResolver).Assembly);
        AssertAssemblyVersionMetadata(typeof(App).Assembly);
        Assert.Equal(ExpectedVersion, BackupService.GetCurrentAppVersion());
        Assert.Equal(ExpectedVersion, new BackupManifest().AppVersion);
        Assert.Equal(ExpectedVersion, AppVersionHelper.GetDisplayVersion());

        // 3. app.manifest assemblyIdentity version
        var manifestContent = File.ReadAllText(Path.Combine(root, "CustomerIssuesManager", "app.manifest"));
        Assert.Contains($"version=\"{ExpectedFourPartVersion}\"", manifestContent, StringComparison.Ordinal);

        // 4. Apache-2.0 LICENSE and NOTICE (including DocumentFormat.OpenXml 3.1.1 & ClosedXML)
        var licenseText = File.ReadAllText(Path.Combine(root, "LICENSE"));
        Assert.Contains("Apache License", licenseText, StringComparison.Ordinal);
        Assert.Contains("Version 2.0", licenseText, StringComparison.Ordinal);

        var noticeText = File.ReadAllText(Path.Combine(root, "NOTICE"));
        Assert.Contains("Apache License, Version 2.0", noticeText, StringComparison.Ordinal);
        Assert.Contains("DocumentFormat.OpenXml", noticeText, StringComparison.Ordinal);
        Assert.Contains("3.1.1", noticeText, StringComparison.Ordinal);
        Assert.Contains("ClosedXML", noticeText, StringComparison.Ordinal);
        Assert.Contains("QuestPDF", noticeText, StringComparison.Ordinal);

        // 5. Official v2.0.0 User Guide PDF exists for GitHub Release attachment + checksum pipeline
        var userGuidePdfPath = Path.Combine(root, "docs", "CustomerIssuesManager-UserGuide-v2.0.0.pdf");
        Assert.True(File.Exists(userGuidePdfPath), "docs/CustomerIssuesManager-UserGuide-v2.0.0.pdf must exist.");
        Assert.True(new FileInfo(userGuidePdfPath).Length > 50_000, "User Guide PDF appears unexpectedly small.");

        // 6. packaging/build-release.ps1 default version, legal bundling, User Guide PDF copy & SHA256SUMS.txt
        var buildScript = File.ReadAllText(Path.Combine(root, "packaging", "build-release.ps1"));
        Assert.Matches(
            new Regex(@"\[string\]\$Version\s*=\s*""2\.0\.0""", RegexOptions.CultureInvariant),
            buildScript);
        Assert.Contains("LICENSE", buildScript, StringComparison.Ordinal);
        Assert.Contains("NOTICE", buildScript, StringComparison.Ordinal);
        Assert.Contains("CustomerIssuesManager-UserGuide-v$Version.pdf", buildScript, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", buildScript, StringComparison.Ordinal);

        // 7. CHANGELOG.md has [2.0.0] while preserving historical [1.3.0], [1.0.1], and [1.0.0]
        var changelog = File.ReadAllText(Path.Combine(root, "CHANGELOG.md"));
        Assert.Contains("## [2.0.0]", changelog, StringComparison.Ordinal);
        Assert.Contains("## [1.3.0] - 2027-01-01", changelog, StringComparison.Ordinal);
        Assert.Contains("## [1.0.1]", changelog, StringComparison.Ordinal);
        Assert.Contains("## [1.0.0]", changelog, StringComparison.Ordinal);
        Assert.Contains("AddNormalizedSearchColumnsAndIndexes", changelog, StringComparison.Ordinal);
        Assert.Contains("AddCaseActionsAndCategorySla", changelog, StringComparison.Ordinal);

        // 8. RELEASE_GUIDE.md covers v2.0.0, in-place upgrade over v1.0.0/v1.0.1/v1.3.0, User Guide PDF, and T31
        var releaseGuide = File.ReadAllText(Path.Combine(root, "RELEASE_GUIDE.md"));
        Assert.Contains("v2.0.0", releaseGuide, StringComparison.Ordinal);
        Assert.Contains("v1.3.0", releaseGuide, StringComparison.Ordinal);
        Assert.Contains("v1.0.0", releaseGuide, StringComparison.Ordinal);
        Assert.Contains("v1.0.1", releaseGuide, StringComparison.Ordinal);
        Assert.Contains("CustomerIssuesManager-UserGuide-v2.0.0.pdf", releaseGuide, StringComparison.Ordinal);
        Assert.Contains("`T31`", releaseGuide, StringComparison.Ordinal);
    }

    [Fact]
    public void T31_InstallerScript_ShouldHaveExactUtf8BomStrictCrlfV130AndUpgradeInvariants()
    {
        var root = FindRepoRoot();
        var issPath = Path.Combine(root, "packaging", "installer.iss");
        var rawBytes = File.ReadAllBytes(issPath);

        // Exact UTF-8 BOM (EF BB BF) required by Inno Setup 6 for Arabic RTL rendering
        Assert.True(
            rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF,
            "packaging/installer.iss MUST start with exact UTF-8 BOM bytes (0xEF, 0xBB, 0xBF).");

        // Strict CRLF line endings (zero bare LF and zero bare CR)
        var text = Encoding.UTF8.GetString(rawBytes, 3, rawBytes.Length - 3);
        Assert.True(Regex.Matches(text, "\r\n").Count > 0, "packaging/installer.iss must contain CRLF line endings.");
        Assert.Empty(Regex.Matches(text, "(?<!\r)\n"));
        Assert.Empty(Regex.Matches(text, "\r(?!\n)"));

        // Version 2.0.0 declared
        Assert.Matches(
            new Regex(@"#define\s+AppVersion\s+""2\.0\.0""", RegexOptions.CultureInvariant),
            text);

        var activeLines = text
            .Split("\r\n", StringSplitOptions.None)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith(';'))
            .ToList();

        // Permanent upgrade identity invariants from v1.0.0/v1.0.1
        Assert.Contains(activeLines, l => l.Equals("AppId={{A7F3C91E-4B28-4D6A-9E12-8C5F1B3D7A04}", StringComparison.Ordinal));
        Assert.Contains(activeLines, l => l.Equals(@"DefaultDirName={autopf}\CustomerIssuesManager", StringComparison.Ordinal));
        Assert.Contains(activeLines, l => l.Equals(@"#define AppNameArabic ""نظام إدارة شكاوى العملاء""", StringComparison.Ordinal));

        // Legal bundling + portable/data safety exclusions
        Assert.Contains(activeLines, l =>
            l.Contains(@"..\LICENSE", StringComparison.OrdinalIgnoreCase) &&
            l.Contains(@"DestDir: ""{app}""", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(activeLines, l =>
            l.Contains(@"..\NOTICE", StringComparison.OrdinalIgnoreCase) &&
            l.Contains(@"DestDir: ""{app}""", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(activeLines, l => l.Contains("{localappdata}", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(activeLines, l => l.Equals("[UninstallDelete]", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void T19_MigrationInventory_ShouldRemainImmutableAt19MigrationsWithZeroPendingModelChanges()
    {
        var dbPath = Path.Combine(_tempRoot, "migration_inventory.db");
        using var ctx = CreateContext(dbPath);

        var migrations = ctx.Database.GetMigrations().ToList();
        Assert.Equal(23, migrations.Count);
        Assert.Equal(DatabaseMigrationService.InitialCreateMigrationId, migrations[0]);
        Assert.Equal(Migration16V100Id, migrations[15]);
        Assert.Equal(Migration17V101Id, migrations[16]);
        Assert.Equal(Migration18Id, migrations[17]);
        Assert.Equal(Migration19Id, migrations[18]);
        Assert.Equal(Migration20Id, migrations[19]);
        Assert.Equal(Migration21Id, migrations[20]);
        Assert.Equal(Migration22Id, migrations[21]);
        Assert.Equal(Migration23Id, migrations[22]);
        Assert.False(ctx.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task T19_InPlaceUpgrade_FromV100Migration16ToV130Migration19_PreservesAllDataAndBackfillsSearch()
    {
        var realLocalAppDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DatabasePathResolver.AppDataFolderName);
        var localAppDataBefore = SnapshotDirectory(realLocalAppDataRoot);

        var dbPath = Path.Combine(_tempRoot, "upgrade_v100_16_to_v130_19.db");
        var backupDir = Path.Combine(_tempRoot, "backups_v100");
        Directory.CreateDirectory(backupDir);

        // Step 1: Build an isolated database stopped strictly at v1.0.0 (Migration #16)
        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration16V100Id);
            var appliedBefore = (await setupCtx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(16, appliedBefore.Count);
            Assert.Equal(Migration16V100Id, appliedBefore[^1]);
        }
        SqliteConnection.ClearAllPools();

        const string activeLegacyActions = "إجراء تاريخي v1.0.0: تمت معاينة العداد بتاريخ 2026/04/15 وتوثيق القراءة.";
        const string deletedLegacyActions = "إجراء قديم لشكوى في سلة المحذوفات يجب حفظه حرفياً.";
        var preExistingTables = new[]
        {
            "Employees", "IssueCategories", "Customers", "Cases",
            "Correspondences", "Attachments", "AuditLogs", "SequenceCounters"
        };

        // Step 2: Seed realistic v1.0.0 records across all 8 tables
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();

        Dictionary<string, long> countsBefore;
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
                     1, 'جديدة', 'عاجلة', 'تباين في القراءة الشهرية للعداد', $activeActions,
                     '2026-04-15 00:00:00', '2026-04-15 09:00:00', 1, 1, 0),
                    (2, '2026-04-0002', 'آمنة يحيى محمود', 'نقل عداد قديم', 'LEGACY-9988', NULL, '01229998888', 'حي الزهراء',
                     2, 'قيد التنفيذ', 'متوسطة', 'طلب فحص سجل قديم غير قياسي', 'متابعة ميدانية',
                     '2026-04-16 00:00:00', '2026-04-16 10:00:00', 1, 1, 0),
                    (3, '2026-04-0003', 'شكوى محذوفة بسلة المحذوفات', 'موضوع مؤرشف مؤقتاً', '01/09/15/15/01/01/00', 1, NULL, NULL,
                     1, 'مغلقة', 'عادية', 'تفاصيل شكوى محذوفة مؤقتاً', $deletedActions,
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
                    (30, 1, 'إنشاء شكوى', 'سجل تدقيق مرتبط بالشكوى قبل الترقية', 1, 'مدير النظام', '2026-04-15 09:00:00'),
                    (31, NULL, 'نظام', 'سجل تدقيق عام بدون شكوى', 1, 'مدير النظام', '2026-04-15 09:05:00');
                """;
            cmd.Parameters.AddWithValue("$activeActions", activeLegacyActions);
            cmd.Parameters.AddWithValue("$deletedActions", deletedLegacyActions);
            await cmd.ExecuteNonQueryAsync();
            countsBefore = await ReadRowCountsAsync(conn, preExistingTables);
        }
        SqliteConnection.ClearAllPools();

        // Step 3: Run full in-place upgrade via DatabaseMigrationService (#16 -> #19)
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);
        string? preMigrationBackupPath;

        await using (var migrateCtx = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateCtx, backupDir);
            Assert.False(result.WasLegacyBootstrapped);
            Assert.True(result.BackupCreated);
            Assert.False(string.IsNullOrWhiteSpace(result.BackupFilePath));
            Assert.True(File.Exists(result.BackupFilePath));
            Assert.StartsWith("pre_migration_", Path.GetFileName(result.BackupFilePath!), StringComparison.OrdinalIgnoreCase);
            preMigrationBackupPath = result.BackupFilePath;

            Assert.Equal(
                new[] { Migration17V101Id, Migration18Id, Migration19Id, Migration20Id, Migration21Id, Migration22Id, Migration23Id },
                result.AppliedMigrations);
            Assert.Equal(23, (await migrateCtx.Database.GetAppliedMigrationsAsync()).Count());
            Assert.False(migrateCtx.Database.HasPendingModelChanges());
        }
        SqliteConnection.ClearAllPools();

        // Step 4: Verify pre_migration_*.db backup itself passes PRAGMA integrity_check
        await AssertSqliteIntegrityOkAsync(preMigrationBackupPath!);

        // Step 5: Verify exact row counts, #17/#18/#19 schema & backfill, verbatim ActionsTaken, SequenceCounters, AuditLogs, integrity
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();

            var countsAfter = await ReadRowCountsAsync(conn, preExistingTables);
            foreach (var table in preExistingTables)
            {
                Assert.Equal(countsBefore[table], countsAfter[table]);
            }

            Assert.Equal("ok", (string?)await ExecuteScalarAsync(conn, "PRAGMA integrity_check;"));
            Assert.Null(await ExecuteScalarAsync(conn, "PRAGMA foreign_key_check;"));

            // Migration #17 columns default safely
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT \"FailedLoginAttempts\" FROM \"Employees\" WHERE \"Id\" = 1;")));
            Assert.Equal(DBNull.Value, await ExecuteScalarAsync(conn, "SELECT \"LockoutEndUtc\" FROM \"Employees\" WHERE \"Id\" = 1;"));

            // Migration #18 backfill 100% populated across Cases, Correspondences, and Attachments
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Cases\" WHERE \"NormalizedSearchText\" IS NULL OR \"NormalizedSubscriberDigits\" IS NULL;")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Correspondences\" WHERE \"NormalizedSearchText\" IS NULL;")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Attachments\" WHERE \"NormalizedSearchText\" IS NULL;")));

            var case1NormDigits = (string?)await ExecuteScalarAsync(conn, "SELECT \"NormalizedSubscriberDigits\" FROM \"Cases\" WHERE \"Id\" = 1;");
            Assert.Equal("01091515010100", case1NormDigits);

            var case1NormText = (string?)await ExecuteScalarAsync(conn, "SELECT \"NormalizedSearchText\" FROM \"Cases\" WHERE \"Id\" = 1;");
            Assert.NotNull(case1NormText);
            Assert.Contains("ابراهيم احمد علي", case1NormText!, StringComparison.Ordinal);

            // Migration #19 ready: CaseActions table exists (0 rows initially) & nullable SlaTargetDays = NULL for all existing categories
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"CaseActions\";")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"IssueCategories\" WHERE \"SlaTargetDays\" IS NOT NULL;")));

            // Verbatim preservation of Case.ActionsTaken on active and soft-deleted complaints
            Assert.Equal(activeLegacyActions, (string?)await ExecuteScalarAsync(conn, "SELECT \"ActionsTaken\" FROM \"Cases\" WHERE \"Id\" = 1;"));
            Assert.Equal(deletedLegacyActions, (string?)await ExecuteScalarAsync(conn, "SELECT \"ActionsTaken\" FROM \"Cases\" WHERE \"Id\" = 3;"));

            // Intact SequenceCounters & AuditLogs (including CaseId IS NULL)
            Assert.Equal(1L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT \"LastValue\" FROM \"SequenceCounters\" WHERE \"SequenceKey\" = 'CORR:2026';")));
            Assert.Equal(3L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT \"LastValue\" FROM \"SequenceCounters\" WHERE \"SequenceKey\" = 'CASE:2026-04';")));
            Assert.Equal(1L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"AuditLogs\" WHERE \"Id\" = 31 AND \"CaseId\" IS NULL;")));
        }

        // Step 6: Verify CaseActionService works immediately on the upgraded database
        var factory = new TestDbContextFactory(dbPath);
        var session = new CurrentUserSession();
        await using (var ctx = factory.CreateDbContext())
        {
            session.SetCurrentUser(await ctx.Employees.SingleAsync(e => e.Id == 1));
        }

        var actionService = new CaseActionService(factory, session);
        var addedAction = await actionService.AddActionAsync(1, new DateTime(2027, 1, 1), CaseActionTypes.FollowUp, "متابعة بعد الترقية إلى v1.3.0");
        Assert.True(addedAction.Id > 0);
        Assert.Single(await actionService.GetActionsByCaseIdAsync(1));

        var localAppDataAfter = SnapshotDirectory(realLocalAppDataRoot);
        Assert.Equal(localAppDataBefore.Count, localAppDataAfter.Count);
    }

    [Fact]
    public async Task T19_InPlaceUpgrade_FromV101Migration17ToV130Migration19_PreservesLockoutAllDataAndBackfillsSearch()
    {
        var realLocalAppDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DatabasePathResolver.AppDataFolderName);
        var localAppDataBefore = SnapshotDirectory(realLocalAppDataRoot);

        var dbPath = Path.Combine(_tempRoot, "upgrade_v101_17_to_v130_19.db");
        var backupDir = Path.Combine(_tempRoot, "backups_v101");
        Directory.CreateDirectory(backupDir);

        // Step 1: Build an isolated database stopped strictly at v1.0.1 (Migration #17)
        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration17V101Id);
            var appliedBefore = (await setupCtx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(17, appliedBefore.Count);
            Assert.Equal(Migration17V101Id, appliedBefore[^1]);
        }
        SqliteConnection.ClearAllPools();

        const string legacyActionsV101 = "إجراء تاريخي v1.0.1: تم إخطار الفروع الفنية ومراجعة رقم المشترك.";
        const string lockoutTimestamp = "2026-12-31 12:30:00";
        var preExistingTables = new[]
        {
            "Employees", "IssueCategories", "Customers", "Cases",
            "Correspondences", "Attachments", "AuditLogs", "SequenceCounters"
        };

        // Step 2: Seed realistic v1.0.1 records (including Migration #17 lockout state) across all 8 tables
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();

        Dictionary<string, long> countsBefore;
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                UPDATE "Employees"
                SET "Role" = 'Admin',
                    "IsActive" = 1,
                    "FailedLoginAttempts" = 4,
                    "LockoutEndUtc" = $lockoutUtc
                WHERE "Id" = 1;

                INSERT INTO "Customers"
                    ("Id", "CustomerName", "SubscriberNumber", "NormalizedSubscriberNumber", "Phone", "Address", "CreatedDate")
                VALUES
                    (1, 'سارة مصطفى حسن', '02/04/11/12/03/05/01', '02/04/11/12/03/05/01', '01115556666', 'مدينة نصر', '2026-08-10 08:30:00');

                INSERT INTO "Cases"
                    ("Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber", "CustomerId", "Phone", "Address",
                     "CategoryId", "Status", "Priority", "ProblemDescription", "ActionsTaken",
                     "ReceivedDate", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted")
                VALUES
                    (1, '2026-08-0001', 'سارة مصطفى حسن', 'شكوى فحص تسريب غاز', '02/04/11/12/03/05/01', 1, '01115556666', 'مدينة نصر',
                     1, 'قيد التنفيذ', 'عاجلة', 'بلاغ فحص وصلة خارجية', $legacyActions,
                     '2026-08-10 00:00:00', '2026-08-10 08:30:00', 1, 2, 0);

                INSERT INTO "Correspondences"
                    ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "ManualReferenceNumber",
                     "Sender", "Receiver", "Subject", "MessageContent", "SentDate", "RequiresReply",
                     "CreatedById", "CreatedDate", "IsDeleted")
                VALUES
                    (10, 1, 1, '2026-0005', 'REF-V101-05', 'خدمة العملاء', 'الطوارئ الفنية',
                     'إحالة فحص عاجل', 'يرجى فحص الوصلة وإرسال التقرير', '2026-08-10 09:00:00', 1,
                     1, '2026-08-10 09:00:00', 0);

                INSERT INTO "Attachments"
                    ("Id", "CaseId", "FileName", "FilePath", "FileType", "Description", "UploadDate", "UploadedById")
                VALUES
                    (20, 1, 'inspection_report.png', 'Case_1/inspection_report.png', '.png', 'صورة المعاينة الأولية', '2026-08-10 09:15:00', 1);

                INSERT INTO "SequenceCounters" ("SequenceKey", "Year", "LastValue", "UpdatedAt")
                VALUES
                    ('CORR:2026', 2026, 5, '2026-08-10 09:00:00'),
                    ('CASE:2026-08', 2026, 1, '2026-08-10 08:30:00');

                INSERT INTO "AuditLogs" ("Id", "CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp")
                VALUES
                    (40, 1, 'تحديث شكوى', 'سجل تدقيق v1.0.1 قبل الترقية', 1, 'مدير النظام', '2026-08-10 09:20:00'),
                    (41, NULL, 'قفل دخول', 'سجل محاولة دخول v1.0.1', 1, 'مدير النظام', '2026-08-10 09:25:00');
                """;
            cmd.Parameters.AddWithValue("$lockoutUtc", lockoutTimestamp);
            cmd.Parameters.AddWithValue("$legacyActions", legacyActionsV101);
            await cmd.ExecuteNonQueryAsync();
            countsBefore = await ReadRowCountsAsync(conn, preExistingTables);
        }
        SqliteConnection.ClearAllPools();

        // Step 3: Run full in-place upgrade via DatabaseMigrationService (#17 -> #19)
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);
        string? preMigrationBackupPath;

        await using (var migrateCtx = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateCtx, backupDir);
            Assert.False(result.WasLegacyBootstrapped);
            Assert.True(result.BackupCreated);
            Assert.False(string.IsNullOrWhiteSpace(result.BackupFilePath));
            Assert.True(File.Exists(result.BackupFilePath));
            Assert.StartsWith("pre_migration_", Path.GetFileName(result.BackupFilePath!), StringComparison.OrdinalIgnoreCase);
            preMigrationBackupPath = result.BackupFilePath;

            Assert.Equal(new[] { Migration18Id, Migration19Id, Migration20Id, Migration21Id, Migration22Id, Migration23Id }, result.AppliedMigrations);
            Assert.Equal(23, (await migrateCtx.Database.GetAppliedMigrationsAsync()).Count());
            Assert.False(migrateCtx.Database.HasPendingModelChanges());
        }
        SqliteConnection.ClearAllPools();

        // Step 4: Verify pre_migration_*.db backup passes PRAGMA integrity_check
        await AssertSqliteIntegrityOkAsync(preMigrationBackupPath!);

        // Step 5: Verify exact row counts, preserved #17 lockout state, #18 backfill, #19 schema, verbatim ActionsTaken, integrity
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();

            var countsAfter = await ReadRowCountsAsync(conn, preExistingTables);
            foreach (var table in preExistingTables)
            {
                Assert.Equal(countsBefore[table], countsAfter[table]);
            }

            Assert.Equal("ok", (string?)await ExecuteScalarAsync(conn, "PRAGMA integrity_check;"));
            Assert.Null(await ExecuteScalarAsync(conn, "PRAGMA foreign_key_check;"));

            // Preserved Migration #17 lockout state
            Assert.Equal(4L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT \"FailedLoginAttempts\" FROM \"Employees\" WHERE \"Id\" = 1;")));
            Assert.Equal(lockoutTimestamp, (string?)await ExecuteScalarAsync(conn, "SELECT \"LockoutEndUtc\" FROM \"Employees\" WHERE \"Id\" = 1;"));

            // Migration #18 backfill 100% populated
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Cases\" WHERE \"NormalizedSearchText\" IS NULL OR \"NormalizedSubscriberDigits\" IS NULL;")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Correspondences\" WHERE \"NormalizedSearchText\" IS NULL;")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Attachments\" WHERE \"NormalizedSearchText\" IS NULL;")));
            Assert.Equal("02041112030501", (string?)await ExecuteScalarAsync(conn, "SELECT \"NormalizedSubscriberDigits\" FROM \"Cases\" WHERE \"Id\" = 1;"));

            // Migration #19 ready
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"CaseActions\";")));
            Assert.Equal(0L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"IssueCategories\" WHERE \"SlaTargetDays\" IS NOT NULL;")));

            // Verbatim Case.ActionsTaken, SequenceCounters & AuditLogs
            Assert.Equal(legacyActionsV101, (string?)await ExecuteScalarAsync(conn, "SELECT \"ActionsTaken\" FROM \"Cases\" WHERE \"Id\" = 1;"));
            Assert.Equal(5L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT \"LastValue\" FROM \"SequenceCounters\" WHERE \"SequenceKey\" = 'CORR:2026';")));
            Assert.Equal(1L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"AuditLogs\" WHERE \"Id\" = 41 AND \"CaseId\" IS NULL;")));
        }

        var localAppDataAfter = SnapshotDirectory(realLocalAppDataRoot);
        Assert.Equal(localAppDataBefore.Count, localAppDataAfter.Count);
    }
}

/// <summary>
/// Shares RealAppDiValidationCollection so DatabasePathResolver.UseTestPathOverrides never races.
/// </summary>
[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint33ReleaseV130RealAppDiTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint33ReleaseV130RealAppDiTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_v130_di_{Guid.NewGuid():N}");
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

    private static Dictionary<string, DateTime> SnapshotDirectory(string directoryPath)
    {
        var snapshot = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(directoryPath))
        {
            return snapshot;
        }

        foreach (var file in Directory.GetFiles(directoryPath, "*", SearchOption.AllDirectories))
        {
            snapshot[file] = File.GetLastWriteTimeUtc(file);
        }

        return snapshot;
    }

    [Fact]
    public void T20_RealAppConfigureServices_PassesStrictValidationAndResolvesReleaseServices_WithoutTouchingLocalAppData()
    {
        var realLocalAppDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DatabasePathResolver.AppDataFolderName);
        var existedBefore = Directory.Exists(realLocalAppDataRoot);
        var snapshotBefore = SnapshotDirectory(realLocalAppDataRoot);

        var isolatedAppBase = Path.Combine(_tempRoot, "app_base");
        var isolatedLocalAppData = Path.Combine(_tempRoot, "local_appdata");
        Directory.CreateDirectory(isolatedAppBase);
        Directory.CreateDirectory(isolatedLocalAppData);

        using (DatabasePathResolver.UseTestPathOverrides(isolatedAppBase, isolatedLocalAppData))
        {
            var services = new ServiceCollection();
            App.ConfigureServices(services);

            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            // Verify every major Core service across Phases 1-5 resolves cleanly from real App.ConfigureServices
            Assert.NotNull(provider.GetRequiredService<IDatabaseMigrationService>());
            Assert.NotNull(provider.GetRequiredService<IBackupService>());
            Assert.NotNull(provider.GetRequiredService<ICaseService>());
            Assert.NotNull(provider.GetRequiredService<ICorrespondenceService>());
            Assert.NotNull(provider.GetRequiredService<ICaseExportService>());
            Assert.NotNull(provider.GetRequiredService<ICaseStatisticsService>());
            Assert.NotNull(provider.GetRequiredService<IRecycleBinService>());
            Assert.NotNull(provider.GetRequiredService<IWordExportService>());
            Assert.NotNull(provider.GetRequiredService<IWordTemplateService>());
            Assert.NotNull(provider.GetRequiredService<ICaseDossierExportService>());
            Assert.NotNull(provider.GetRequiredService<IAttachmentsHealthService>());
            Assert.NotNull(provider.GetRequiredService<ISupportBundleService>());
            Assert.NotNull(provider.GetRequiredService<ICaseActionService>());
            Assert.NotNull(provider.GetRequiredService<IMyWorkQueueService>());
            Assert.NotNull(provider.GetRequiredService<IBulkCaseOperationsService>());
            Assert.NotNull(provider.GetRequiredService<IExcelCaseImportService>());
            Assert.NotNull(provider.GetRequiredService<IMonthlyManagementReportService>());

            Assert.Equal("2.0.0", BackupService.GetCurrentAppVersion());
            Assert.Equal("2.0.0", AppVersionHelper.GetDisplayVersion());
        }

        Assert.Equal(existedBefore, Directory.Exists(realLocalAppDataRoot));
        var snapshotAfter = SnapshotDirectory(realLocalAppDataRoot);
        Assert.Equal(snapshotBefore.Count, snapshotAfter.Count);
        foreach (var kvp in snapshotBefore)
        {
            Assert.True(snapshotAfter.TryGetValue(kvp.Key, out var afterTime));
            Assert.Equal(kvp.Value, afterTime);
        }
    }
}
