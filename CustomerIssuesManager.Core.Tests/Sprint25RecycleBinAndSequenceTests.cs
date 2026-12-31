using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.IO.Compression;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint25RecycleBinAndSequenceTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint25RecycleBinAndSequenceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"Sprint25Tests_{Guid.NewGuid():N}");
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

    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly string _connectionString;

        public TestDbContextFactory(string dbPath)
        {
            _connectionString = DatabasePathResolver.BuildConnectionString(dbPath);
        }

        public AppDbContext CreateDbContext()
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(_connectionString)
                .Options;
            return new AppDbContext(options);
        }
    }

    private async Task<(TestDbContextFactory Factory, string DbPath, string AttachmentsDir, string BackupDir, CurrentUserSession AdminSession, Employee Admin, CurrentUserSession EmployeeSession, Employee RegularEmployee)>
        CreateTestEnvironmentAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var attachmentsDir = Path.Combine(_tempRoot, $"attachments_{name}");
        var backupDir = Path.Combine(_tempRoot, $"backups_{name}");
        Directory.CreateDirectory(attachmentsDir);
        Directory.CreateDirectory(backupDir);

        var factory = new TestDbContextFactory(dbPath);
        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
        }

        var adminSession = new CurrentUserSession();
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(), adminSession);
        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "AdminPass!2026");
        adminSession.SetCurrentUser(admin);

        var employeeService = new EmployeeService(factory, adminSession);
        var regularEmployee = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "موظف خدمة عملاء",
            Position = "موظف",
            PerformanceNumber = "EMP-25",
            Role = EmployeeRoles.Employee,
            IsActive = true
        }, "TempPass!2026");

        var employeeSession = new CurrentUserSession();
        employeeSession.SetCurrentUser(regularEmployee);

        return (factory, dbPath, attachmentsDir, backupDir, adminSession, admin, employeeSession, regularEmployee);
    }

    [Fact]
    public async Task Migration15_FreshAndLegacyWithDuplicateYearlyNumbers_MigratesCleanlySeedsCountersAndEnforcesUniqueIndex()
    {
        var legacyDbPath = Path.Combine(_tempRoot, "legacy_dup_corr.db");
        var backupDir = Path.Combine(_tempRoot, "legacy_dup_backups");

        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = legacyDbPath,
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
                VALUES (1, 'عبث بالعداد', 'وصف', '#e74c3c');

                INSERT INTO "Cases" ("Id", "CustomerName", "SubscriberNumber", "CategoryId", "Status", "CreatedDate", "CreatedById")
                VALUES (10, 'عميل قديم', '01/02/03/04/05/06/07', 1, 'جديدة', '2025-07-20 10:00:00', 1);

                INSERT INTO "Correspondences" ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "Sender", "MessageContent", "SentDate", "CreatedById", "CreatedDate")
                VALUES
                    (1, 10, 1, '2025-0005', 'خدمة العملاء', 'مراسلة أولى', '2025-07-20 10:10:00', 1, '2025-07-20 10:10:00'),
                    (2, 10, 2, '2025-0005', 'خدمة العملاء', 'مراسلة مكررة قديمة', '2025-07-20 10:15:00', 1, '2025-07-20 10:15:00');
                """;
            await cmd.ExecuteNonQueryAsync();
        }
        SqliteConnection.ClearAllPools();

        var factory = new TestDbContextFactory(legacyDbPath);
        var migrationService = new DatabaseMigrationService(new BackupService(legacyDbPath, backupDir), factory);
        var result = await migrationService.InitializeDatabaseAsync(backupDir);

        Assert.Contains(result.AppliedMigrations, m => m.EndsWith("_AddSoftDeleteAndSequenceCounters", StringComparison.Ordinal));

        await using var ctx = factory.CreateDbContext();
        var migratedCase = await ctx.Cases.SingleAsync(c => c.Id == 10);
        Assert.False(migratedCase.IsDeleted);
        Assert.Equal("2025-07-0001", migratedCase.CaseNumber);

        var corrs = await ctx.Correspondences.OrderBy(c => c.Id).ToListAsync();
        Assert.Equal(2, corrs.Count);
        Assert.Equal("2025-0005", corrs[0].YearlySequenceNumber);
        Assert.Equal("2025-0005-DUP-2", corrs[1].YearlySequenceNumber);
        Assert.All(corrs, c => Assert.False(c.IsDeleted));

        var caseCounter = await ctx.SequenceCounters.SingleAsync(sc => sc.SequenceKey == "CASE:2025-07");
        Assert.Equal(1, caseCounter.LastValue);
        var corrCounter = await ctx.SequenceCounters.SingleAsync(sc => sc.SequenceKey == "CORR:2025");
        Assert.Equal(5, corrCounter.LastValue);
        var caseCorrCounter = await ctx.SequenceCounters.SingleAsync(sc => sc.SequenceKey == "CASE_CORR:10");
        Assert.Equal(2, caseCorrCounter.LastValue);

        // Verify filtered UNIQUE index rejects inserting a duplicate YearlySequenceNumber
        ctx.Correspondences.Add(new Correspondence
        {
            CaseId = 10,
            CaseSequenceNumber = 3,
            YearlySequenceNumber = "2025-0005",
            Sender = "اختبار تكرار",
            MessageContent = "يجب أن يرفضه الفهرس الفريد",
            SentDate = new DateTime(2025, 8, 1),
            CreatedById = 1
        });
        await Assert.ThrowsAsync<DbUpdateException>(() => ctx.SaveChangesAsync());
    }

    [Fact]
    public async Task SoftDelete_CaseAndCorrespondence_HidesFromAllActiveViewsPreservesFilesAndBlocksCategoryDelete()
    {
        var (factory, _, attachmentsDir, _, adminSession, admin, employeeSession, regularEmployee) =
            await CreateTestEnvironmentAsync("soft_delete_filters");

        var fileManager = new FileManagerService(attachmentsDir);
        var adminCaseService = new CaseService(factory, fileManager, adminSession);
        var empCaseService = new CaseService(factory, fileManager, employeeSession);

        var customCategory = await adminCaseService.CreateCategoryAsync("تصنيف خاص سلة", null, "#1D4ED8", admin.Id);

        var createdCase = await empCaseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل محذوف مؤقتاً",
            SubscriberNumber = "01/02/03/04/05/06/77",
            CategoryId = customCategory.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = regularEmployee.Id,
            CreatedBy = null!
        }, regularEmployee.Id);

        // Add managed attachment + pending correspondence
        var sourceFile = Path.Combine(_tempRoot, "doc.pdf");
        await File.WriteAllTextAsync(sourceFile, "PDF-CONTENT");
        var copiedPath = fileManager.CopyFileToCaseFolder(sourceFile, createdCase.Id);
        Assert.True(File.Exists(copiedPath));

        await empCaseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = Path.GetFileName(copiedPath),
            FilePath = copiedPath,
            FileType = ".pdf",
            FileSize = 11,
            UploadDate = DateTime.Now,
            UploadedById = regularEmployee.Id
        }, regularEmployee.Id, isCopiedToCaseFolder: true);

        var corr = await empCaseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "خدمة العملاء",
            Subject = "طلب رد",
            MessageContent = "محتوى مراسلة",
            SentDate = DateTime.Today,
            CreatedById = regularEmployee.Id
        }, regularEmployee.Id);

        // Standard Employee is allowed to soft-delete (Locked Policy #3)
        await empCaseService.DeleteCaseAsync(createdCase.Id, regularEmployee.Id);

        // Managed file MUST remain intact on disk after soft-delete
        Assert.True(File.Exists(copiedPath));

        // Hidden from all normal queries, searches, stats, exports, correspondences & pending replies
        Assert.Empty(await adminCaseService.GetAllCasesAsync());
        Assert.Empty(await adminCaseService.GetActiveCasesAsync());
        Assert.Null(await adminCaseService.GetCaseByIdAsync(createdCase.Id));
        Assert.Empty(await adminCaseService.SearchCasesAsync("محذوف"));
        Assert.Empty(await adminCaseService.GetCasesForExportAsync());
        Assert.Empty(await adminCaseService.GetAllCorrespondencesAsync());
        Assert.Empty(await adminCaseService.GetPendingReplyCorrespondencesAsync());
        Assert.Empty(await adminCaseService.FindCasesBySubscriberNumberAsync("01/02/03/04/05/06/77"));

        var stats = await adminCaseService.GetCaseStatisticsAsync();
        Assert.Equal(0, stats.TotalCases);
        Assert.Equal(0, stats.TotalAttachments);
        Assert.Equal(0, stats.TotalCorrespondences);

        // Deleting a category referenced ONLY by a soft-deleted case MUST be blocked
        var catEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adminCaseService.DeleteCategoryAsync(customCategory.Id, admin.Id));
        Assert.Contains("سلة المحذوفات", catEx.Message);

        // AuditLogs remain 100% readable even when the linked Case is soft-deleted
        var auditResult = await adminCaseService.GetAuditLogsAsync(new AuditLogQuery { CaseId = createdCase.Id });
        Assert.Contains(auditResult.Logs, l => l.ActionType == "إنشاء");
        Assert.Contains(auditResult.Logs, l => l.ActionType == "نقل إلى سلة المحذوفات");

        Assert.True(corr.Id > 0);
    }

    [Fact]
    public async Task RecycleBin_RbacRestoreAndPermanentDelete_EnforcesAdminOnlyRestoresIntactAndDeletesManagedFilesOnlyOnPermanentDelete()
    {
        var (factory, _, attachmentsDir, _, adminSession, admin, employeeSession, regularEmployee) =
            await CreateTestEnvironmentAsync("recycle_rbac_restore_perm");

        var fileManager = new FileManagerService(attachmentsDir);
        var adminCaseService = new CaseService(factory, fileManager, adminSession);
        var empCaseService = new CaseService(factory, fileManager, employeeSession);

        var createdCase = await empCaseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل استرجاع وحذف نهائي",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = regularEmployee.Id,
            CreatedBy = null!
        }, regularEmployee.Id);

        // Managed copy + external linked file
        var srcManaged = Path.Combine(_tempRoot, "managed_file.pdf");
        await File.WriteAllTextAsync(srcManaged, "MANAGED");
        var copiedManagedPath = fileManager.CopyFileToCaseFolder(srcManaged, createdCase.Id);

        var externalLinkedPath = Path.Combine(_tempRoot, "external_untouched.txt");
        await File.WriteAllTextAsync(externalLinkedPath, "EXTERNAL");

        await empCaseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = Path.GetFileName(copiedManagedPath),
            FilePath = copiedManagedPath,
            FileType = ".pdf",
            FileSize = 7,
            UploadDate = DateTime.Now,
            UploadedById = regularEmployee.Id
        }, regularEmployee.Id, isCopiedToCaseFolder: true);

        await empCaseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = "external_untouched.txt",
            FilePath = externalLinkedPath,
            FileType = ".txt",
            FileSize = 8,
            UploadDate = DateTime.Now,
            UploadedById = regularEmployee.Id
        }, regularEmployee.Id, isCopiedToCaseFolder: false);

        // Soft-delete by regular employee
        await empCaseService.DeleteCaseAsync(createdCase.Id, regularEmployee.Id);

        // Non-Admin MUST be blocked from ALL Recycle Bin operations
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => empCaseService.GetDeletedCasesAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => empCaseService.GetDeletedCorrespondencesAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => empCaseService.RestoreCaseAsync(createdCase.Id, regularEmployee.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => empCaseService.PermanentDeleteCaseAsync(createdCase.Id, regularEmployee.Id));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => empCaseService.EmptyRecycleBinAsync(regularEmployee.Id));

        // Admin lists & restores Case cleanly with attachments intact
        var deletedCases = await adminCaseService.GetDeletedCasesAsync();
        var deletedItem = Assert.Single(deletedCases);
        Assert.Equal(createdCase.Id, deletedItem.CaseId);
        Assert.Equal(2, deletedItem.AttachmentsCount);

        await adminCaseService.RestoreCaseAsync(createdCase.Id, admin.Id);
        Assert.Empty(await adminCaseService.GetDeletedCasesAsync());

        var restored = await adminCaseService.GetCaseByIdAsync(createdCase.Id);
        Assert.NotNull(restored);
        Assert.Equal(2, restored.Attachments.Count);
        Assert.True(File.Exists(copiedManagedPath));
        Assert.True(File.Exists(externalLinkedPath));

        // Cannot permanently delete an active (non-soft-deleted) case
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            adminCaseService.PermanentDeleteCaseAsync(createdCase.Id, admin.Id));

        // Soft-delete again, then Permanent Delete by Admin
        await adminCaseService.DeleteCaseAsync(createdCase.Id, admin.Id);
        var permResult = await adminCaseService.PermanentDeleteCaseAsync(createdCase.Id, admin.Id);

        Assert.Equal(1, permResult.DeletedCasesCount);
        Assert.Equal(2, permResult.DeletedAttachmentsCount);
        Assert.Equal(1, permResult.DeletedPhysicalFilesCount);
        Assert.Empty(permResult.FileCleanupWarnings);

        // Managed file & Case_{id} folder MUST be deleted; external linked file MUST remain untouched
        Assert.False(File.Exists(copiedManagedPath));
        Assert.False(Directory.Exists(fileManager.GetCaseFolderPath(createdCase.Id)));
        Assert.True(File.Exists(externalLinkedPath));

        // DB row gone even with IgnoreQueryFilters, while AuditLogs preserved with CaseId == null
        await using var verifyCtx = factory.CreateDbContext();
        Assert.Null(await verifyCtx.Cases.IgnoreQueryFilters().FirstOrDefaultAsync(c => c.Id == createdCase.Id));
        var logs = await verifyCtx.AuditLogs.AsNoTracking().ToListAsync();
        Assert.Contains(logs, l => l.ActionType == "استرجاع من سلة المحذوفات" && l.CaseId == null);
        Assert.Contains(logs, l => l.ActionType == "حذف نهائي" && l.CaseId == null);
    }

    [Fact]
    public async Task RecycleBin_RestoreCorrespondenceWithDeletedParentCase_BlockedUntilParentRestored()
    {
        var (factory, _, attachmentsDir, _, adminSession, admin, _, _) =
            await CreateTestEnvironmentAsync("recycle_parent_guard");

        var caseService = new CaseService(factory, new FileManagerService(attachmentsDir), adminSession);
        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل مراسلات",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var activeCorr = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "جهة 1",
            MessageContent = "مراسلة نشطة",
            SentDate = DateTime.Today,
            CreatedById = admin.Id
        }, admin.Id);

        var deletedCorr = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "جهة 2",
            MessageContent = "مراسلة محذوفة منفرداً",
            SentDate = DateTime.Today,
            CreatedById = admin.Id
        }, admin.Id);

        // Soft-delete second correspondence first, then soft-delete the parent Case
        await caseService.DeleteCorrespondenceAsync(deletedCorr.Id, admin.Id);
        await caseService.DeleteCaseAsync(createdCase.Id, admin.Id);

        // Restoring deletedCorr while parent Case is still deleted MUST be blocked with clear Arabic message
        var deletedCorrsList = await caseService.GetDeletedCorrespondencesAsync();
        var item = Assert.Single(deletedCorrsList);
        Assert.True(item.IsParentCaseDeleted);

        var guardEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caseService.RestoreCorrespondenceAsync(deletedCorr.Id, admin.Id));
        Assert.Contains("سلة المحذوفات", guardEx.Message);

        // Restore parent Case -> activeCorr comes back automatically, deletedCorr remains in Recycle Bin
        await caseService.RestoreCaseAsync(createdCase.Id, admin.Id);
        var reloadedCase = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.NotNull(reloadedCase);
        Assert.Single(reloadedCase.Correspondences);
        Assert.Equal(activeCorr.Id, reloadedCase.Correspondences.Single().Id);

        // Now deletedCorr CAN be restored cleanly
        await caseService.RestoreCorrespondenceAsync(deletedCorr.Id, admin.Id);
        reloadedCase = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.Equal(2, reloadedCase.Correspondences.Count);
    }

    [Fact]
    public async Task SequenceCounters_MonotonicAfterSoftAndPermanentDelete_NeverReusesCaseOrCorrespondenceNumbers()
    {
        var (factory, _, attachmentsDir, _, adminSession, admin, _, _) =
            await CreateTestEnvironmentAsync("sequence_monotonicity");

        var caseService = new CaseService(factory, new FileManagerService(attachmentsDir), adminSession);
        var targetDate = new DateTime(2026, 8, 15, 10, 0, 0);

        // 1. Create Case 1 and Case 2 in 2026-08
        var case1 = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل 1",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = targetDate,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);
        var case2 = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل 2",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = targetDate,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        Assert.Equal("2026-08-0001", case1.CaseNumber);
        Assert.Equal("2026-08-0002", case2.CaseNumber);

        // Soft-delete AND permanently delete the LATEST case (2026-08-0002)
        await caseService.DeleteCaseAsync(case2.Id, admin.Id);
        await caseService.PermanentDeleteCaseAsync(case2.Id, admin.Id);

        // Next created case MUST be 2026-08-0003 (NEVER reusing 0002)
        var case3 = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل 3",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = targetDate,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);
        Assert.Equal("2026-08-0003", case3.CaseNumber);

        // 2. Correspondences: create 2026-0001 & 2026-0002, soft-delete + permanently delete latest (2026-0002)
        var corr1 = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = case1.Id,
            Sender = "جهة",
            MessageContent = "أول خطاب",
            SentDate = new DateTime(2026, 8, 16),
            CreatedById = admin.Id
        }, admin.Id);
        var corr2 = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = case1.Id,
            Sender = "جهة",
            MessageContent = "ثاني خطاب",
            SentDate = new DateTime(2026, 8, 17),
            CreatedById = admin.Id
        }, admin.Id);

        Assert.Equal("2026-0001", corr1.YearlySequenceNumber);
        Assert.Equal("2026-0002", corr2.YearlySequenceNumber);
        Assert.Equal(2, corr2.CaseSequenceNumber);

        await caseService.DeleteCorrespondenceAsync(corr2.Id, admin.Id);
        await caseService.PermanentDeleteCorrespondenceAsync(corr2.Id, admin.Id);

        // Preview MUST reflect monotonic SequenceCounter (2026-0003)
        Assert.Equal("2026-0003", await caseService.GetNextYearlySequenceNumberAsync(2026));

        var corr3 = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = case1.Id,
            Sender = "جهة",
            MessageContent = "ثالث خطاب بعد حذف الثاني نهائياً",
            SentDate = new DateTime(2026, 8, 18),
            CreatedById = admin.Id
        }, admin.Id);

        Assert.Equal("2026-0003", corr3.YearlySequenceNumber);
        Assert.Equal(3, corr3.CaseSequenceNumber);
    }

    [Fact]
    public async Task EmptyRecycleBin_DeletesAllSoftDeletedItemsAndManagedFilesAtomically()
    {
        var (factory, _, attachmentsDir, _, adminSession, admin, _, _) =
            await CreateTestEnvironmentAsync("empty_recycle_bin");

        var fileManager = new FileManagerService(attachmentsDir);
        var caseService = new CaseService(factory, fileManager, adminSession);

        var activeCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل نشط",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var deletedCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل محذوف",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var src = Path.Combine(_tempRoot, "bin_file.pdf");
        await File.WriteAllTextAsync(src, "DATA");
        var copiedPath = fileManager.CopyFileToCaseFolder(src, deletedCase.Id);
        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = deletedCase.Id,
            FileName = Path.GetFileName(copiedPath),
            FilePath = copiedPath,
            FileType = ".pdf",
            FileSize = 4,
            UploadDate = DateTime.Now,
            UploadedById = admin.Id
        }, admin.Id, isCopiedToCaseFolder: true);

        var standaloneDeletedCorr = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = activeCase.Id,
            Sender = "جهة",
            MessageContent = "مراسلة محذوفة على شكوى نشطة",
            SentDate = DateTime.Today,
            CreatedById = admin.Id
        }, admin.Id);

        await caseService.DeleteCorrespondenceAsync(standaloneDeletedCorr.Id, admin.Id);
        await caseService.DeleteCaseAsync(deletedCase.Id, admin.Id);

        var emptyResult = await caseService.EmptyRecycleBinAsync(admin.Id);
        Assert.Equal(1, emptyResult.DeletedCasesCount);
        Assert.Equal(1, emptyResult.DeletedCorrespondencesCount);
        Assert.Equal(1, emptyResult.DeletedAttachmentsCount);
        Assert.Equal(1, emptyResult.DeletedPhysicalFilesCount);
        Assert.False(File.Exists(copiedPath));
        Assert.False(Directory.Exists(fileManager.GetCaseFolderPath(deletedCase.Id)));

        Assert.Empty(await caseService.GetDeletedCasesAsync());
        Assert.Empty(await caseService.GetDeletedCorrespondencesAsync());
        Assert.NotNull(await caseService.GetCaseByIdAsync(activeCase.Id));
    }

    [Fact]
    public async Task BackupRestore_InspectImpactAndArchiveUnmatchedFolders_PreservesRecycleBinFoldersAndArchivesUnmatchedOnDbAndZipRestore()
    {
        var (factory, dbPath, attachmentsDir, backupDir, adminSession, admin, _, _) =
            await CreateTestEnvironmentAsync("restore_safeguards");

        var fileManager = new FileManagerService(attachmentsDir);
        var caseService = new CaseService(factory, fileManager, adminSession);
        var backupService = new BackupService(
            dbPath,
            backupDir,
            currentUserSession: adminSession,
            contextFactory: factory,
            fileManagerService: fileManager,
            attachmentsDirectory: attachmentsDir);

        // Case 1 (active) + Case 2 (soft-deleted into Recycle Bin BEFORE backup!)
        var case1 = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل النسخة 1",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2026, 5, 1),
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var case2SoftDeleted = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل في سلة المحذوفات قبل النسخة",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2026, 5, 2),
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var f1 = Path.Combine(_tempRoot, "c1.pdf");
        var f2 = Path.Combine(_tempRoot, "c2.pdf");
        await File.WriteAllTextAsync(f1, "CASE1");
        await File.WriteAllTextAsync(f2, "CASE2");
        var c1Path = fileManager.CopyFileToCaseFolder(f1, case1.Id);
        var c2Path = fileManager.CopyFileToCaseFolder(f2, case2SoftDeleted.Id);

        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = case1.Id,
            FileName = Path.GetFileName(c1Path),
            FilePath = c1Path,
            UploadDate = DateTime.Now,
            UploadedById = admin.Id
        }, admin.Id, true);

        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = case2SoftDeleted.Id,
            FileName = Path.GetFileName(c2Path),
            FilePath = c2Path,
            UploadDate = DateTime.Now,
            UploadedById = admin.Id
        }, admin.Id, true);

        await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = case1.Id,
            Sender = "جهة",
            MessageContent = "خطاب قبل النسخة",
            SentDate = new DateTime(2026, 5, 3),
            CreatedById = admin.Id
        }, admin.Id);

        // Soft-delete Case 2 BEFORE taking backup -> its Case_{id} folder MUST NOT be archived on restore!
        await caseService.DeleteCaseAsync(case2SoftDeleted.Id, admin.Id);

        // Take both a .db backup AND a full .zip backup
        await backupService.CreateBackupAsync();
        var dbBackupPath = backupService.GetAvailableBackups().First(b => !b.IsFullZipBackup).FullPath;
        var zipBackupResult = await backupService.CreateFullBackupAsync();

        // Now create Case 3 + Correspondence 2 AFTER the backup (so Case_3 folder is unmatched in the older backup!)
        var case3AfterBackup = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل جديد بعد النسخة",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedDate = new DateTime(2026, 5, 10),
            CreatedById = admin.Id,
            CreatedBy = null!
        }, admin.Id);

        var f3 = Path.Combine(_tempRoot, "c3.pdf");
        await File.WriteAllTextAsync(f3, "CASE3-POST-BACKUP");
        var c3Path = fileManager.CopyFileToCaseFolder(f3, case3AfterBackup.Id);
        await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = case3AfterBackup.Id,
            FileName = Path.GetFileName(c3Path),
            FilePath = c3Path,
            UploadDate = DateTime.Now,
            UploadedById = admin.Id
        }, admin.Id, true);

        await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = case3AfterBackup.Id,
            Sender = "جهة",
            MessageContent = "خطاب بعد النسخة",
            SentDate = new DateTime(2026, 5, 11),
            CreatedById = admin.Id
        }, admin.Id);

        // 1. InspectRestoreImpactAsync reports latest Case/Correspondence numbers & unmatched Case_3 (and NOT soft-deleted Case_2!)
        var preview = await backupService.InspectRestoreImpactAsync(dbBackupPath);
        Assert.True(preview.Validation.IsValid);
        Assert.True(preview.BackupAppearsOlder);
        Assert.Equal("2026-05-0003", preview.CurrentLatestCaseNumber);
        Assert.Equal("2026-05-0002", preview.BackupLatestCaseNumber);
        Assert.Equal("2026-0002", preview.CurrentLatestCorrespondenceNumber);
        Assert.Equal("2026-0001", preview.BackupLatestCorrespondenceNumber);
        Assert.Equal(1, preview.UnmatchedAttachmentFoldersCount);
        Assert.Contains($"Case_{case3AfterBackup.Id}", preview.UnmatchedAttachmentFolderNames);
        Assert.DoesNotContain($"Case_{case2SoftDeleted.Id}", preview.UnmatchedAttachmentFolderNames);
        Assert.Contains("2026-05-0003", preview.FormattedArabicWarning);
        Assert.Contains("2026-0002", preview.FormattedArabicWarning);

        // 2. Restore .db backup -> Case_3 archived (NOT deleted), Case_1 and soft-deleted Case_2 stay in place
        var dbRestoreResult = await backupService.RestoreBackupAsync(dbBackupPath);
        Assert.Equal(1, dbRestoreResult.ArchivedUnmatchedFoldersCount);
        Assert.NotNull(dbRestoreResult.ArchivedUnmatchedFoldersDirectory);
        Assert.True(Directory.Exists(dbRestoreResult.ArchivedUnmatchedFoldersDirectory));
        Assert.False(Directory.Exists(fileManager.GetCaseFolderPath(case3AfterBackup.Id)));
        Assert.True(File.Exists(Path.Combine(dbRestoreResult.ArchivedUnmatchedFoldersDirectory!, $"Case_{case3AfterBackup.Id}", Path.GetFileName(c3Path))));
        Assert.True(File.Exists(c1Path));
        Assert.True(File.Exists(c2Path)); // Soft-deleted Case 2 folder preserved!

        // 3. Subsequent full ZIP backup MUST exclude Archived_Restore_* directories
        var postRestoreZip = await backupService.CreateFullBackupAsync();
        using (var archive = ZipFile.OpenRead(postRestoreZip.ZipFilePath))
        {
            Assert.DoesNotContain(archive.Entries, e => e.FullName.Contains(BackupService.ArchivedRestoreFolderPrefix, StringComparison.OrdinalIgnoreCase));
        }

        // 4. Now test Full ZIP restore archiving an unmatched live folder (create Case 999 folder on disk before restoring zipBackupResult)
        var extraLiveFolder = Path.Combine(attachmentsDir, "Case_999");
        Directory.CreateDirectory(extraLiveFolder);
        await File.WriteAllTextAsync(Path.Combine(extraLiveFolder, "extra.txt"), "KEEP-ME");

        var zipRestoreResult = await backupService.RestoreBackupAsync(zipBackupResult.ZipFilePath);
        Assert.Equal(1, zipRestoreResult.ArchivedUnmatchedFoldersCount);
        Assert.NotNull(zipRestoreResult.ArchivedUnmatchedFoldersDirectory);
        Assert.True(File.Exists(Path.Combine(zipRestoreResult.ArchivedUnmatchedFoldersDirectory!, "Case_999", "extra.txt")));
        Assert.True(File.Exists(c1Path));
        Assert.True(File.Exists(c2Path));
    }
}
