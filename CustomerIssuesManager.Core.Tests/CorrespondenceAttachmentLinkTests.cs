using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class CorrespondenceAttachmentLinkTests : IDisposable
{
    private const string Migration22Id = "20270101120342_AddCaseTamperingAndSubscriberTransfers";
    private const string Migration23Id = "20270102153347_AddCorrespondenceAttachmentLink";

    private readonly string _tempRoot;

    public CorrespondenceAttachmentLinkTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_corr_att_{Guid.NewGuid():N}");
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

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;
        return new AppDbContext(options);
    }

    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly string _dbPath;
        public TestDbContextFactory(string dbPath) => _dbPath = dbPath;
        public AppDbContext CreateDbContext() => CreateContext(_dbPath);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(CreateContext(_dbPath));
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;
        public FixedTimeProvider(DateTimeOffset now) => _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private async Task<(TestDbContextFactory Factory, string DbPath, string AttachmentsDir, Employee Admin, IssueCategory Category)>
        CreateMigratedEnvironmentAsync(string folderName)
    {
        var dir = Path.Combine(_tempRoot, folderName);
        var attachmentsDir = Path.Combine(dir, "Attachments");
        Directory.CreateDirectory(dir);
        Directory.CreateDirectory(attachmentsDir);

        var dbPath = Path.Combine(dir, "test.db");
        var factory = new TestDbContextFactory(dbPath);

        await using var ctx = factory.CreateDbContext();
        await ctx.Database.MigrateAsync();

        var admin = await ctx.Employees.SingleAsync(e => e.Id == 1);
        admin.Role = EmployeeRoles.Admin;
        admin.IsActive = true;
        await ctx.SaveChangesAsync();

        var category = await ctx.IssueCategories.OrderBy(c => c.Id).FirstAsync();
        return (factory, dbPath, attachmentsDir, admin, category);
    }

    private static async Task<object?> ExecuteScalarAsync(SqliteConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return await cmd.ExecuteScalarAsync();
    }

    [Fact]
    public async Task Migration23_UpgradeFromMigration22_PreservesLegacyAttachmentsAndAddsSetNullIndex()
    {
        var dir = Path.Combine(_tempRoot, "upgrade_22_to_23");
        var backupDir = Path.Combine(dir, "backups");
        Directory.CreateDirectory(backupDir);
        var dbPath = Path.Combine(dir, "legacy_22.db");

        // 1. Migrate strictly to Migration #22
        await using (var setupCtx = CreateContext(dbPath))
        {
            var migrator = setupCtx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration22Id);
            var appliedBefore = (await setupCtx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(22, appliedBefore.Count);
            Assert.Equal(Migration22Id, appliedBefore[^1]);
        }
        SqliteConnection.ClearAllPools();

        // 2. Seed legacy case, correspondence, and 2 pre-Migration-23 attachments
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();

        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                """
                UPDATE "Employees" SET "Role" = 'Admin', "IsActive" = 1 WHERE "Id" = 1;

                INSERT INTO "Cases"
                    ("Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber", "CategoryId", "Status", "Priority",
                     "ProblemDescription", "CreatedDate", "CreatedById", "RowVersion", "IsDeleted")
                VALUES
                    (1, '2026-12-0001', 'مواطن ترقية 22 إلى 23', 'شكوى تراثية', '01/09/15/15/01/01/00', 1, 'جديدة', 'متوسطة',
                     'وصف شكوى قبل الترقية', '2026-12-15 10:00:00', 1, 1, 0);

                INSERT INTO "Correspondences"
                    ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "Sender", "Receiver", "Subject",
                     "MessageContent", "SentDate", "RequiresReply", "CreatedById", "CreatedDate", "IsDeleted")
                VALUES
                    (10, 1, 1, '2026-0001', 'خدمة العملاء', 'الشؤون الفنية', 'مذكرة فحص',
                     'نص المراسلة قبل الترقية', '2026-12-16 09:00:00', 1, 1, '2026-12-16 09:00:00', 0);

                INSERT INTO "Attachments"
                    ("Id", "CaseId", "FileName", "FilePath", "FileType", "Description", "UploadDate", "FileSize", "UploadedById")
                VALUES
                    (20, 1, 'legacy_bill.pdf', 'Case_1/legacy_bill.pdf', 'PDF', 'مرفق قديم 1', '2026-12-16 10:00:00', 2048, 1),
                    (21, 1, 'legacy_photo.jpg', 'Case_1/legacy_photo.jpg', 'صورة', 'مرفق قديم 2', '2026-12-16 10:05:00', 4096, 1);
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        // 3. Upgrade via DatabaseMigrationService (#22 -> #23)
        var backupService = new BackupService(dbPath, backupDir);
        var migrationService = new DatabaseMigrationService(backupService);
        await using (var migrateCtx = CreateContext(dbPath))
        {
            var result = await migrationService.InitializeDatabaseAsync(migrateCtx, backupDir);
            Assert.False(result.WasLegacyBootstrapped);
            Assert.True(result.BackupCreated);
            Assert.True(File.Exists(result.BackupFilePath));
            var applied = Assert.Single(result.AppliedMigrations);
            Assert.Equal(Migration23Id, applied);
            Assert.Equal(23, (await migrateCtx.Database.GetAppliedMigrationsAsync()).Count());
            Assert.False(migrateCtx.Database.HasPendingModelChanges());
        }
        SqliteConnection.ClearAllPools();

        // 4. Verify schema, index, ON DELETE SET NULL, ProductVersion, integrity, and legacy rows
        await using (var conn = new SqliteConnection(cs))
        {
            await conn.OpenAsync();
            Assert.Equal("ok", (string?)await ExecuteScalarAsync(conn, "PRAGMA integrity_check;"));
            Assert.Null(await ExecuteScalarAsync(conn, "PRAGMA foreign_key_check;"));
            Assert.Equal(
                DatabaseMigrationService.EfCoreProductVersion,
                (string?)await ExecuteScalarAsync(conn, $"SELECT \"ProductVersion\" FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = '{Migration23Id}';"));

            // Index IX_Attachments_CorrespondenceId exists
            var indexExists = await ExecuteScalarAsync(
                conn,
                "SELECT 1 FROM sqlite_master WHERE type = 'index' AND name = 'IX_Attachments_CorrespondenceId';");
            Assert.NotNull(indexExists);

            // Column CorrespondenceId exists and is nullable
            bool foundCol = false;
            bool isNullable = false;
            await using (var colCmd = conn.CreateCommand())
            {
                colCmd.CommandText = "PRAGMA table_info(\"Attachments\");";
                await using var reader = await colCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    if (string.Equals(reader.GetString(1), "CorrespondenceId", StringComparison.OrdinalIgnoreCase))
                    {
                        foundCol = true;
                        isNullable = reader.GetInt32(3) == 0;
                    }
                }
            }
            Assert.True(foundCol);
            Assert.True(isNullable);

            // FK ON DELETE SET NULL
            string? onDelete = null;
            await using (var fkCmd = conn.CreateCommand())
            {
                fkCmd.CommandText = "PRAGMA foreign_key_list(\"Attachments\");";
                await using var reader = await fkCmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    if (string.Equals(reader.GetString(3), "CorrespondenceId", StringComparison.OrdinalIgnoreCase))
                    {
                        onDelete = reader.GetString(6);
                    }
                }
            }
            Assert.Equal("SET NULL", onDelete);

            // Both legacy attachments survived with CorrespondenceId IS NULL
            Assert.Equal(2L, Convert.ToInt64(await ExecuteScalarAsync(conn, "SELECT COUNT(*) FROM \"Attachments\" WHERE \"CorrespondenceId\" IS NULL;")));
        }

        // 5. Verify readable through CaseService
        var factory = new TestDbContextFactory(dbPath);
        var caseService = new CaseService(factory);
        var loaded = await caseService.GetCaseByIdAsync(1);
        Assert.NotNull(loaded);
        Assert.Equal(2, loaded.Attachments.Count);
        Assert.All(loaded.Attachments, a =>
        {
            Assert.Null(a.CorrespondenceId);
            Assert.False(a.IsLinkedToCorrespondence);
            Assert.Equal("—", a.LinkedCorrespondenceDisplay);
        });
    }

    [Fact]
    public async Task MultipleImagesPdfAndClipboardBytes_AttachToSingleCorrespondenceAndLoadAcrossServices()
    {
        var (factory, _, attachmentsDir, admin, category) = await CreateMigratedEnvironmentAsync("multi_attachments");
        var timeProvider = new FixedTimeProvider(new DateTimeOffset(2027, 1, 2, 10, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsDir, session, timeProvider);
        var corrService = new CorrespondenceService(factory, session, timeProvider: timeProvider);
        var caseService = new CaseService(factory, fileManager, session, corrService, timeProvider: timeProvider);

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "أحمد محمد السيد",
            Title = "شكوى مرفقات مراسلات متعددة",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var corr = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            ManualReferenceNumber = "REF-2027-01",
            Sender = "خدمة العملاء",
            Receiver = "الإدارة الهندسية",
            Subject = "إحالة مرفقات المسح الضوئي",
            MessageContent = "مرفق صور وملف PDF للمراسلة.",
            SentDate = new DateTime(2027, 1, 2),
            RequiresReply = true,
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        // Verify TIFF classification & scan extensions
        Assert.Equal("صورة", fileManager.GetFileType("scan_page1.tif"));
        Assert.Equal("صورة", fileManager.GetFileType("scan_page2.TIFF"));
        Assert.Equal("PDF", fileManager.GetFileType("official_letter.pdf"));
        Assert.True(FileManagerService.IsSupportedCorrespondenceScanExtension("doc.jpg"));
        Assert.True(FileManagerService.IsSupportedCorrespondenceScanExtension("doc.tiff"));
        Assert.True(FileManagerService.IsSupportedCorrespondenceScanExtension("doc.pdf"));
        Assert.False(FileManagerService.IsSupportedCorrespondenceScanExtension("script.exe"));

        // Attach .jpg, .tiff, .pdf via file copy + AddAttachmentAsync
        var sourceDir = Path.Combine(_tempRoot, "scan_sources");
        Directory.CreateDirectory(sourceDir);
        var sampleFiles = new[]
        {
            ("page1.jpg", new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 }),
            ("page2.tiff", new byte[] { 0x49, 0x49, 0x2A, 0x00, 4, 5, 6 }),
            ("letter.pdf", Encoding.ASCII.GetBytes("%PDF-1.4\n%test\n"))
        };

        foreach (var (name, bytes) in sampleFiles)
        {
            var srcPath = Path.Combine(sourceDir, name);
            await File.WriteAllBytesAsync(srcPath, bytes);
            var copiedPath = await fileManager.CopyFileToCaseFolderAsync(srcPath, createdCase.Id);
            var added = await caseService.AddAttachmentAsync(new Attachment
            {
                CaseId = createdCase.Id,
                CorrespondenceId = corr.Id,
                FileName = Path.GetFileName(copiedPath),
                FilePath = fileManager.ToStoredManagedPath(copiedPath),
                FileType = fileManager.GetFileType(copiedPath),
                FileSize = bytes.Length,
                Description = $"مرفق {name}",
                UploadDate = timeProvider.GetLocalNow().DateTime,
                UploadedById = admin.Id
            }, admin.Id, isCopiedToCaseFolder: true);

            Assert.Equal(corr.Id, added.CorrespondenceId);
        }

        // Attach 2 clipboard images with the same suggested filename to verify collision-safe atomic saving
        var pngBytes1 = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 10, 20 };
        var pngBytes2 = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 30, 40 };

        var clip1 = await caseService.AddCorrespondenceAttachmentFromBytesAsync(
            createdCase.Id, corr.Id, pngBytes1, "clipboard_scan.png", "صورة من الحافظة 1", admin.Id);
        var clip2 = await caseService.AddCorrespondenceAttachmentFromBytesAsync(
            createdCase.Id, corr.Id, pngBytes2, "clipboard_scan.png", "صورة من الحافظة 2", admin.Id);

        Assert.NotEqual(clip1.FileName, clip2.FileName);
        Assert.Equal("صورة", clip1.FileType);
        Assert.Equal(corr.Id, clip1.CorrespondenceId);
        Assert.Equal(corr.Id, clip2.CorrespondenceId);

        // Zero .tmp files left behind in Case_<id>
        var caseFolder = fileManager.GetCaseFolderPath(createdCase.Id);
        Assert.Empty(Directory.GetFiles(caseFolder, "*.tmp"));

        // Verify GetCaseByIdAsync (identity resolution + both sides populated)
        var loadedCase = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.Equal(5, loadedCase.Attachments.Count);
        var loadedCorr = Assert.Single(loadedCase.Correspondences);
        Assert.Equal(5, loadedCorr.AttachmentsCount);
        Assert.True(loadedCorr.HasAttachments);
        Assert.All(loadedCase.Attachments, a =>
        {
            Assert.Equal(corr.Id, a.CorrespondenceId);
            Assert.NotNull(a.Correspondence);
            Assert.True(a.IsLinkedToCorrespondence);
            Assert.Contains(corr.YearlySequenceNumber, a.LinkedCorrespondenceDisplay, StringComparison.Ordinal);
            Assert.Contains("REF-2027-01", a.LinkedCorrespondenceDisplay, StringComparison.Ordinal);
        });

        // Verify CorrespondenceService queries & PendingCorrespondenceItem.AttachmentsCount
        var allCorrs = (await corrService.GetAllCorrespondencesAsync()).ToList();
        Assert.Equal(5, Assert.Single(allCorrs).AttachmentsCount);

        var searched = (await corrService.SearchCorrespondencesByYearlyNumberAsync(corr.YearlySequenceNumber)).ToList();
        Assert.Equal(5, Assert.Single(searched).AttachmentsCount);

        var byId = await corrService.GetCorrespondenceByIdAsync(corr.Id);
        Assert.NotNull(byId);
        Assert.Equal(5, byId!.AttachmentsCount);

        var corrAttachments = await corrService.GetCorrespondenceAttachmentsAsync(corr.Id);
        Assert.Equal(5, corrAttachments.Count);

        var pending = await corrService.GetPendingReplyCorrespondencesAsync();
        var pendingItem = Assert.Single(pending);
        Assert.Equal(5, pendingItem.AttachmentsCount);
        Assert.True(pendingItem.HasAttachments);
    }

    [Fact]
    public async Task SaveBytesToCaseFolderAsync_HardeningAndOrphanCleanupOnFailure()
    {
        var (factory, _, attachmentsDir, admin, category) = await CreateMigratedEnvironmentAsync("bytes_hardening");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsDir, session);
        var corrService = new CorrespondenceService(factory, session);
        var caseService = new CaseService(factory, fileManager, session, corrService);

        var caseA = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل أمان البايتات",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var caseB = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل آخر",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var corrB = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = caseB.Id,
            MessageContent = "مراسلة شكوى ب",
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        var validBytes = new byte[] { 1, 2, 3, 4 };

        // Reject null/empty content
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fileManager.SaveBytesToCaseFolderAsync(caseA.Id, Array.Empty<byte>(), "scan.png"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fileManager.SaveBytesToCaseFolderAsync(caseA.Id, null!, "scan.png"));

        // Reject path traversal & unsupported extensions
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fileManager.SaveBytesToCaseFolderAsync(caseA.Id, validBytes, "../escape.png"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fileManager.SaveBytesToCaseFolderAsync(caseA.Id, validBytes, @"sub\escape.png"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fileManager.SaveBytesToCaseFolderAsync(caseA.Id, validBytes, "C:evil.png"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fileManager.SaveBytesToCaseFolderAsync(caseA.Id, validBytes, "malware.exe"));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            fileManager.SaveBytesToCaseFolderAsync(caseA.Id, validBytes, "notes.txt"));

        // Cross-case pre-validation rejects BEFORE creating any physical file in Case_A folder
        var crossEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caseService.AddCorrespondenceAttachmentFromBytesAsync(caseA.Id, corrB.Id, validBytes, "scan.png", actorId: admin.Id));
        Assert.Contains("شكوى", crossEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("قضية", crossEx.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(fileManager.GetCaseFolderPath(caseA.Id)));

        // Verify orphan file cleanup if DB save fails (non-existent UploadedById violates FK)
        var corrA = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = caseA.Id,
            MessageContent = "مراسلة شكوى أ",
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        var sessionInvalidActor = new CurrentUserSession();
        var caseServiceNoSession = new CaseService(factory, fileManager, sessionInvalidActor, corrService);
        await Assert.ThrowsAnyAsync<Exception>(() =>
            caseServiceNoSession.AddCorrespondenceAttachmentFromBytesAsync(
                caseA.Id, corrA.Id, validBytes, "should_cleanup.png", actorId: 999999));

        var caseAFolder = fileManager.GetCaseFolderPath(caseA.Id);
        if (Directory.Exists(caseAFolder))
        {
            Assert.Empty(Directory.GetFiles(caseAFolder));
        }
    }

    [Fact]
    public async Task LinkAndUnlinkExistingAttachment_UpdatesDatabaseAndLogsArabicAuditDiff()
    {
        var (factory, _, attachmentsDir, admin, category) = await CreateMigratedEnvironmentAsync("link_unlink_audit");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsDir, session);
        var corrService = new CorrespondenceService(factory, session);
        var caseService = new CaseService(factory, fileManager, session, corrService);

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل ربط وفك ربط",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var corr1 = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            MessageContent = "مراسلة أولى",
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        var corr2 = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            MessageContent = "مراسلة ثانية",
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        var savedPath = await fileManager.SaveBytesToCaseFolderAsync(
            createdCase.Id, new byte[] { 10, 20, 30 }, "existing_doc.pdf");

        var attachment = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = Path.GetFileName(savedPath),
            FilePath = fileManager.ToStoredManagedPath(savedPath),
            FileType = "PDF",
            FileSize = 3,
            UploadedById = admin.Id
        }, admin.Id, isCopiedToCaseFolder: true);
        Assert.Null(attachment.CorrespondenceId);

        // Link to corr1
        var linked1 = await caseService.LinkAttachmentToCorrespondenceAsync(attachment.Id, corr1.Id, admin.Id);
        Assert.Equal(corr1.Id, linked1.CorrespondenceId);

        // Re-link to corr2
        var linked2 = await caseService.LinkAttachmentToCorrespondenceAsync(attachment.Id, corr2.Id, admin.Id);
        Assert.Equal(corr2.Id, linked2.CorrespondenceId);

        // Unlink (attachment stays on case & file stays on disk)
        var unlinked = await caseService.UnlinkAttachmentFromCorrespondenceAsync(attachment.Id, admin.Id);
        Assert.Null(unlinked.CorrespondenceId);
        Assert.True(File.Exists(savedPath));

        var reloadedCase = await caseService.GetCaseByIdAsync(createdCase.Id);
        var survivingAtt = Assert.Single(reloadedCase.Attachments);
        Assert.Null(survivingAtt.CorrespondenceId);

        // Verify AuditLogs & AuditLogDiffHelper Arabic labels
        await using var verifyCtx = factory.CreateDbContext();
        var linkLogs = await verifyCtx.AuditLogs
            .AsNoTracking()
            .Where(l => l.CaseId == createdCase.Id && l.ActionType == "ربط مرفق بمراسلة")
            .OrderBy(l => l.Id)
            .ToListAsync();
        Assert.Equal(2, linkLogs.Count);

        var unlinkLog = await verifyCtx.AuditLogs
            .AsNoTracking()
            .SingleAsync(l => l.CaseId == createdCase.Id && l.ActionType == "فك ارتباط مرفق عن مراسلة");

        var linkDiff = AuditLogDiffHelper.ComputeDiff(linkLogs[0].OldValues, linkLogs[0].NewValues);
        Assert.Contains(linkDiff.Rows, r => r.FieldKey == "CorrespondenceId" && r.FieldLabel == "معرّف المراسلة المرتبطة");
        Assert.Contains(linkDiff.Rows, r => r.FieldKey == "CorrespondenceYearlyNumber" && r.FieldLabel == "الرقم السنوي للمراسلة المرتبطة");

        var unlinkDiff = AuditLogDiffHelper.ComputeDiff(unlinkLog.OldValues, unlinkLog.NewValues);
        Assert.Contains(unlinkDiff.Rows, r => r.FieldKey == "CorrespondenceId" && r.NewValue == AuditLogDiffHelper.EmptyValueDisplay);
    }

    [Fact]
    public async Task CrossCaseSoftDeletedAndMoveGuards_EnforceSameCaseIntegrityWithAdr01Messages()
    {
        var (factory, _, attachmentsDir, admin, category) = await CreateMigratedEnvironmentAsync("cross_case_guards");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsDir, session);
        var corrService = new CorrespondenceService(factory, session);
        var caseService = new CaseService(factory, fileManager, session, corrService);

        var caseA = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل الشكوى أ",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var caseB = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل الشكوى ب",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var corrA = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = caseA.Id,
            MessageContent = "مراسلة الشكوى أ",
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        var corrB = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = caseB.Id,
            MessageContent = "مراسلة الشكوى ب",
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        var attA = await caseService.AddCorrespondenceAttachmentFromBytesAsync(
            caseA.Id, corrA.Id, new byte[] { 1, 2, 3 }, "att_a.png", actorId: admin.Id);

        // 1. Reject direct AddAttachmentAsync with cross-case CorrespondenceId
        var addCrossEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caseService.AddAttachmentAsync(new Attachment
            {
                CaseId = caseA.Id,
                CorrespondenceId = corrB.Id,
                FileName = "bad.pdf",
                FilePath = "Case_1/bad.pdf",
                UploadedById = admin.Id
            }, admin.Id));
        Assert.Contains("شكوى", addCrossEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("قضية", addCrossEx.Message, StringComparison.Ordinal);

        // 2. Reject LinkAttachmentToCorrespondenceAsync across cases
        var linkCrossEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caseService.LinkAttachmentToCorrespondenceAsync(attA.Id, corrB.Id, admin.Id));
        Assert.Contains("شكوى", linkCrossEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("قضية", linkCrossEx.Message, StringComparison.Ordinal);

        // 3. Reject linking to soft-deleted correspondence
        var corrADeleted = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = caseA.Id,
            MessageContent = "مراسلة ستحذف مؤقتاً",
            CreatedById = admin.Id
        }, admin.Id, admin.Id);
        await corrService.DeleteCorrespondenceAsync(corrADeleted.Id, admin.Id);

        var deletedCorrEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caseService.LinkAttachmentToCorrespondenceAsync(attA.Id, corrADeleted.Id, admin.Id));
        Assert.Contains("سلة المحذوفات", deletedCorrEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("قضية", deletedCorrEx.Message, StringComparison.Ordinal);

        // 4. Moving attachment from Case A to Case B automatically clears CorrespondenceId
        var moved = await caseService.MoveAttachmentToCaseAsync(attA.Id, caseB.Id, admin.Id);
        Assert.Equal(caseB.Id, moved.CaseId);
        Assert.Null(moved.CorrespondenceId);

        var reloadedCaseB = await caseService.GetCaseByIdAsync(caseB.Id);
        var movedInDb = Assert.Single(reloadedCaseB.Attachments);
        Assert.Null(movedInDb.CorrespondenceId);
    }

    [Fact]
    public async Task RecycleBinAndPermanentDelete_PreserveAttachmentOnSetNullAndRestoreLink()
    {
        var (factory, _, attachmentsDir, admin, category) = await CreateMigratedEnvironmentAsync("recycle_bin_setnull");
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsDir, session);
        var corrService = new CorrespondenceService(factory, session);
        var recycleBin = new RecycleBinService(factory, fileManager, session);
        var caseService = new CaseService(factory, fileManager, session, corrService, recycleBinService: recycleBin);

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل سلة المحذوفات",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var corr1 = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            MessageContent = "مراسلة للحذف والاستعادة",
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        var corr2 = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            MessageContent = "مراسلة لتفريغ السلة",
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        var att1 = await caseService.AddCorrespondenceAttachmentFromBytesAsync(
            createdCase.Id, corr1.Id, new byte[] { 5, 6, 7 }, "doc1.pdf", actorId: admin.Id);
        var att2 = await caseService.AddCorrespondenceAttachmentFromBytesAsync(
            createdCase.Id, corr2.Id, new byte[] { 8, 9, 10 }, "doc2.pdf", actorId: admin.Id);

        var att1PhysicalPath = fileManager.ResolveAttachmentPath(att1.FilePath);
        var att2PhysicalPath = fileManager.ResolveAttachmentPath(att2.FilePath);
        Assert.True(File.Exists(att1PhysicalPath));
        Assert.True(File.Exists(att2PhysicalPath));

        // 1. Soft-delete corr1 -> att1 stays on case, Correspondence nav is null, corr1 attachments query returns empty
        await corrService.DeleteCorrespondenceAsync(corr1.Id, admin.Id);
        var duringSoftDelete = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.Equal(2, duringSoftDelete.Attachments.Count);
        var att1Soft = duringSoftDelete.Attachments.Single(a => a.Id == att1.Id);
        Assert.Null(att1Soft.Correspondence);
        Assert.Empty(await corrService.GetCorrespondenceAttachmentsAsync(corr1.Id));

        // 2. Restore corr1 from Recycle Bin -> link returns automatically!
        await recycleBin.RestoreCorrespondenceAsync(corr1.Id, admin.Id);
        var afterRestore = await caseService.GetCaseByIdAsync(createdCase.Id);
        var att1Restored = afterRestore.Attachments.Single(a => a.Id == att1.Id);
        Assert.Equal(corr1.Id, att1Restored.CorrespondenceId);
        Assert.NotNull(att1Restored.Correspondence);
        Assert.Single(await corrService.GetCorrespondenceAttachmentsAsync(corr1.Id));

        // 3. Soft-delete entire case -> both hidden; restore case -> both return linked
        await caseService.DeleteCaseAsync(createdCase.Id, admin.Id);
        Assert.Null(await caseService.GetCaseByIdAsync(createdCase.Id));
        Assert.Empty(await corrService.GetCorrespondenceAttachmentsAsync(corr1.Id));

        await recycleBin.RestoreCaseAsync(createdCase.Id, admin.Id);
        Assert.Single(await corrService.GetCorrespondenceAttachmentsAsync(corr1.Id));

        // 4. Permanently delete corr1 -> SQLite ON DELETE SET NULL keeps att1 and its physical file intact
        await corrService.DeleteCorrespondenceAsync(corr1.Id, admin.Id);
        await recycleBin.PermanentDeleteCorrespondenceAsync(corr1.Id, admin.Id);

        var afterPermDeleteCorr1 = await caseService.GetCaseByIdAsync(createdCase.Id);
        var att1AfterPerm = afterPermDeleteCorr1.Attachments.Single(a => a.Id == att1.Id);
        Assert.Null(att1AfterPerm.CorrespondenceId);
        Assert.Null(att1AfterPerm.Correspondence);
        Assert.True(File.Exists(att1PhysicalPath));

        // 5. EmptyRecycleBinAsync on standalone soft-deleted corr2 -> att2 survives with CorrespondenceId == null
        await corrService.DeleteCorrespondenceAsync(corr2.Id, admin.Id);
        await recycleBin.EmptyRecycleBinAsync(admin.Id);

        var afterEmptyBin = await caseService.GetCaseByIdAsync(createdCase.Id);
        var att2AfterEmpty = afterEmptyBin.Attachments.Single(a => a.Id == att2.Id);
        Assert.Null(att2AfterEmpty.CorrespondenceId);
        Assert.True(File.Exists(att2PhysicalPath));

        // 6. Hard-delete att1 -> case & remaining attachment remain intact
        await caseService.DeleteAttachmentAsync(att1.Id, admin.Id);
        var afterDeleteAtt1 = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.Single(afterDeleteAtt1.Attachments);
    }

    [Fact]
    public async Task WordTemplate_CaseDossierExport_And_BackupMigration22Preview_Integration()
    {
        var (factory, _, attachmentsDir, admin, category) = await CreateMigratedEnvironmentAsync("integrations");
        var timeProvider = new FixedTimeProvider(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero));
        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attachmentsDir, session, timeProvider);
        var corrService = new CorrespondenceService(factory, session, timeProvider: timeProvider);
        var caseService = new CaseService(factory, fileManager, session, corrService, timeProvider: timeProvider);

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل التكامل الشامل",
            Title = "شكوى تكامل القوالب والحزمة",
            CategoryId = category.Id,
            Category = null!,
            Status = CaseStatuses.InProgress,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        // 1. WordTemplateService auto-links generated attachment to logged correspondence
        var templatesDir = Path.Combine(_tempRoot, "templates");
        var wordOutPath = Path.Combine(_tempRoot, "generated_letter.docx");
        var wordTemplateService = new WordTemplateService(caseService, corrService, fileManager, session, timeProvider, templatesDir);
        var template = wordTemplateService.GetAvailableTemplates().First();

        var loadedForTemplate = await caseService.GetCaseByIdAsync(createdCase.Id);
        var letterResult = await wordTemplateService.GenerateLetterFromTemplateAsync(
            template.FullPath,
            loadedForTemplate,
            wordOutPath,
            new WordLetterGenerationOptions
            {
                LogAsOutgoingCorrespondence = true,
                AttachToComplaint = true,
                ActorEmployeeId = admin.Id,
                AuthorEmployeeId = admin.Id
            });

        Assert.NotNull(letterResult.LoggedCorrespondence);
        Assert.NotNull(letterResult.AddedAttachment);
        Assert.Equal(letterResult.LoggedCorrespondence!.Id, letterResult.AddedAttachment!.CorrespondenceId);
        Assert.Empty(letterResult.Warnings);

        var linkedFromDb = await corrService.GetCorrespondenceAttachmentsAsync(letterResult.LoggedCorrespondence.Id);
        Assert.Single(linkedFromDb);

        // Also add a second correspondence whose first attachment starts with '=' to prove OWASP 6-trigger IncludeQuotePrefix on Column 15
        var formulaCorr = await corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            MessageContent = "مراسلة فحص حقن المعادلات",
            SentDate = new DateTime(2027, 1, 2, 12, 5, 0),
            CreatedById = admin.Id
        }, admin.Id, admin.Id);

        await caseService.AddCorrespondenceAttachmentFromBytesAsync(
            createdCase.Id,
            formulaCorr.Id,
            new byte[] { 1, 2, 3 },
            "=calc_scan.png",
            actorId: admin.Id);

        // 2. CaseDossierExportService includes Column 15 (O) with AutoFilter & OWASP protection
        var fullCase = await caseService.GetCaseByIdAsync(createdCase.Id);
        var wordExportService = new WordExportService(timeProvider);
        var dossierService = new CaseDossierExportService(caseService, wordExportService, fileManager, session, timeProvider);
        var dossierZipPath = Path.Combine(_tempRoot, "dossier_corr_links.zip");
        var dossierResult = await dossierService.ExportCaseDossierToZipAsync(fullCase, dossierZipPath);

        Assert.True(File.Exists(dossierResult.ZipFilePath));
        Assert.Equal(2, dossierResult.ExportedAttachmentsCount);

        using (var zip = ZipFile.OpenRead(dossierResult.ZipFilePath))
        {
            var manifestEntry = zip.Entries.Single(e => e.FullName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
            using (var reader = new StreamReader(manifestEntry.Open(), Encoding.UTF8))
            {
                var manifestText = await reader.ReadToEndAsync();
                Assert.Contains("المرفقات المرتبطة بمراسلات: 2", manifestText, StringComparison.Ordinal);
            }

            var excelEntry = zip.Entries.Single(e => e.FullName.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase));
            var extractedExcel = Path.Combine(_tempRoot, "dossier_corr_links.xlsx");
            excelEntry.ExtractToFile(extractedExcel, overwrite: true);

            using var wb = new XLWorkbook(extractedExcel);
            var ws = wb.Worksheets.First();
            Assert.True(ws.RightToLeft);
            Assert.Equal("المرفقات المرتبطة", ws.Cell(1, 15).GetString());
            Assert.Equal("A1:O3", ws.AutoFilter.Range.RangeAddress.ToStringRelative());

            var formulaCol15Cell = ws.Cell(3, 15);
            Assert.False(formulaCol15Cell.HasFormula);
            Assert.True(formulaCol15Cell.Style.IncludeQuotePrefix);
            Assert.Equal("=calc_scan.png", formulaCol15Cell.GetString());
        }

        // 3. BackupService preview recognizes Migration #22 backup as needing 1 upgrade to #23
        var backupScenarioDir = Path.Combine(_tempRoot, "backup_m22_preview");
        var backupFolder = Path.Combine(backupScenarioDir, "backups");
        Directory.CreateDirectory(backupFolder);
        var m22DbPath = Path.Combine(backupScenarioDir, "older_m22.db");
        var liveM23DbPath = Path.Combine(backupScenarioDir, "live_m23.db");

        await using (var m22Ctx = CreateContext(m22DbPath))
        {
            var migrator = m22Ctx.Database.GetService<IMigrator>();
            await migrator.MigrateAsync(Migration22Id);
        }
        await using (var m23Ctx = CreateContext(liveM23DbPath))
        {
            await m23Ctx.Database.MigrateAsync();
        }
        SqliteConnection.ClearAllPools();

        var backupService = new BackupService(liveM23DbPath, backupFolder, currentUserSession: session);
        var preview = await backupService.InspectRestoreImpactAsync(m22DbPath);
        Assert.True(preview.Validation.IsValid);
        Assert.Equal(22, preview.BackupAppliedMigrationsCount);
        Assert.Equal(1, preview.PendingMigrationsAfterRestoreCount);
    }
}
