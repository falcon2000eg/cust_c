using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text;
using System.Text.Json;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint22CategoriesAuditLoggingTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint22CategoriesAuditLoggingTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"Sprint22Tests_{Guid.NewGuid():N}");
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

    private async Task<(TestDbContextFactory Factory, string DbPath, string BackupDir, CurrentUserSession Session, Employee Admin)>
        CreateMigratedDatabaseWithAdminAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var backupDir = Path.Combine(_tempRoot, $"backups_{name}");
        var factory = new TestDbContextFactory(dbPath);

        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
        }

        var session = new CurrentUserSession();
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(), session);
        var admin = await authService.CompleteInitialAdminSetupAsync(1, null, null, null, "AdminPass!2026");
        session.SetCurrentUser(admin);

        return (factory, dbPath, backupDir, session, admin);
    }

    private static void AssertCompactFlatJsonWithoutNavigationProperties(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return;
        }

        using var doc = JsonDocument.Parse(json);
        Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);

        string[] forbiddenKeys =
        {
            "$id", "$ref", "$values",
            "Cases", "Case", "Category", "CreatedBy", "ModifiedBy",
            "SolvedBy", "ResponsibleEmployee", "PerformedBy", "UploadedBy",
            "AuditLogs", "Correspondences", "Attachments"
        };

        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            Assert.DoesNotContain(prop.Name, forbiddenKeys, StringComparer.OrdinalIgnoreCase);
            Assert.NotEqual(JsonValueKind.Object, prop.Value.ValueKind);
            Assert.NotEqual(JsonValueKind.Array, prop.Value.ValueKind);
        }
    }

    [Fact]
    public async Task AddCategoryIsActive_MigrationViaMigrateAsync_SetsAllExistingCategoriesActive()
    {
        var dbPath = Path.Combine(_tempRoot, "cat_migration.db");
        var factory = new TestDbContextFactory(dbPath);

        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();

            var applied = (await ctx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Contains(applied, m => m.EndsWith("_AddCategoryIsActive", StringComparison.Ordinal));

            var categories = await ctx.IssueCategories.AsNoTracking().ToListAsync();
            Assert.NotEmpty(categories);
            Assert.All(categories, c => Assert.True(c.IsActive));
        }
    }

    [Fact]
    public async Task Categories_CrudDuplicateGuardRbacAndAuditLogs_WorkEndToEnd()
    {
        var (factory, _, _, session, admin) = await CreateMigratedDatabaseWithAdminAsync("cat_crud");
        var caseService = new CaseService(factory, currentUserSession: session);

        // Non-Admin must be blocked from mutating categories
        var employeeSession = new CurrentUserSession();
        employeeSession.SetCurrentUser(new Employee
        {
            Id = 99,
            Name = "موظف عادي",
            PerformanceNumber = "EMP99",
            Role = EmployeeRoles.Employee,
            IsActive = true
        });
        var employeeCaseService = new CaseService(factory, currentUserSession: employeeSession);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            employeeCaseService.CreateCategoryAsync("تصنيف غير مصرح"));

        // Create category with extra whitespace -> trimmed & active
        var created = await caseService.CreateCategoryAsync("  تسريب غاز طارئ  ", "بلاغات التسريب", "#b91c1c", admin.Id);
        Assert.Equal("تسريب غاز طارئ", created.CategoryName);
        Assert.Equal("#B91C1C", created.ColorCode);
        Assert.True(created.IsActive);

        // Duplicate name guard (trimmed / case-insensitive)
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caseService.CreateCategoryAsync("تسريب غاز طارئ", "مكرر", "#1D4ED8", admin.Id));

        // Rename & edit
        var updated = await caseService.UpdateCategoryAsync(
            created.Id,
            "تسريب غاز عاجل",
            "وصف محدث",
            "#15803D",
            isActive: true,
            actorId: admin.Id);
        Assert.Equal("تسريب غاز عاجل", updated.CategoryName);
        Assert.Equal("#15803D", updated.ColorCode);

        // Toggle inactive -> excluded from GetActiveCategoriesAsync, kept in GetAllCategoriesAsync
        await caseService.ToggleCategoryActiveAsync(created.Id, isActive: false, actorId: admin.Id);
        var activeOnly = await caseService.GetActiveCategoriesAsync();
        var allCats = (await caseService.GetAllCategoriesAsync()).ToList();
        Assert.DoesNotContain(activeOnly, c => c.Id == created.Id);
        Assert.Contains(allCats, c => c.Id == created.Id && !c.IsActive);

        // Reactivate
        await caseService.ToggleCategoryActiveAsync(created.Id, isActive: true, actorId: admin.Id);
        Assert.Contains(await caseService.GetActiveCategoriesAsync(), c => c.Id == created.Id);

        // Safe delete (0 linked cases)
        await caseService.DeleteCategoryAsync(created.Id, admin.Id);
        Assert.DoesNotContain(await caseService.GetAllCategoriesAsync(), c => c.Id == created.Id);

        // Verify audit logs for add/edit/deactivate/reactivate/delete with flat JSON
        await using var verifyCtx = factory.CreateDbContext();
        var catLogs = await verifyCtx.AuditLogs
            .AsNoTracking()
            .Where(l => l.ActionType == "إضافة تصنيف"
                     || l.ActionType == "تعديل تصنيف"
                     || l.ActionType == "تعطيل تصنيف"
                     || l.ActionType == "تفعيل تصنيف"
                     || l.ActionType == "حذف تصنيف")
            .ToListAsync();

        Assert.Contains(catLogs, l => l.ActionType == "إضافة تصنيف");
        Assert.Contains(catLogs, l => l.ActionType == "تعديل تصنيف");
        Assert.Contains(catLogs, l => l.ActionType == "تعطيل تصنيف");
        Assert.Contains(catLogs, l => l.ActionType == "تفعيل تصنيف");
        Assert.Contains(catLogs, l => l.ActionType == "حذف تصنيف");

        foreach (var log in catLogs)
        {
            AssertCompactFlatJsonWithoutNavigationProperties(log.OldValues);
            AssertCompactFlatJsonWithoutNavigationProperties(log.NewValues);
        }
    }

    [Fact]
    public async Task Categories_DeleteBlockedWhenLinkedToCases_DeactivationPreservesCases_AndLastActiveGuardEnforced()
    {
        var (factory, _, _, session, admin) = await CreateMigratedDatabaseWithAdminAsync("cat_delete_guard");
        var caseService = new CaseService(factory, currentUserSession: session);

        var customCat = await caseService.CreateCategoryAsync("تصنيف مرتبط", null, "#1D4ED8", admin.Id);
        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "أحمد منصور",
            CategoryId = customCat.Id,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ProblemDescription = "مشكلة تجريبية"
        }, admin.Id);

        // Deleting a category with linked cases must be blocked with a clear Arabic message recommending deactivation
        var deleteEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caseService.DeleteCategoryAsync(customCat.Id, admin.Id));
        Assert.Contains("مرتبط", deleteEx.Message);
        Assert.Contains("تعطيل", deleteEx.Message);

        // Case and category must still exist intact
        var summaries = await caseService.GetCategorySummariesAsync();
        Assert.Equal(1, summaries.Single(s => s.Id == customCat.Id).CaseCount);

        // Deactivating preserves existing case and allows updating that case with its inactive category
        await caseService.ToggleCategoryActiveAsync(customCat.Id, isActive: false, actorId: admin.Id);
        var loadedCase = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.NotNull(loadedCase);
        Assert.Equal(customCat.Id, loadedCase.CategoryId);
        Assert.False(loadedCase.Category.IsActive);

        loadedCase.Status = CaseStatuses.InProgress;
        await caseService.UpdateCaseAsync(loadedCase, admin.Id);
        var reloadedAfterUpdate = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.Equal(customCat.Id, reloadedAfterUpdate.CategoryId);

        // Last-Active-Category Guard: deactivate all active categories except one, then try to deactivate the last one
        var remainingActive = await caseService.GetActiveCategoriesAsync();
        foreach (var cat in remainingActive.Skip(1))
        {
            await caseService.ToggleCategoryActiveAsync(cat.Id, isActive: false, actorId: admin.Id);
        }

        var soleActive = remainingActive.First();
        var guardEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            caseService.ToggleCategoryActiveAsync(soleActive.Id, isActive: false, actorId: admin.Id));
        Assert.Equal(CaseService.LastActiveCategoryGuardMessage, guardEx.Message);
    }

    [Fact]
    public async Task AuditCoverage_CorrespondenceDelete_AndAttachmentAddDelete_RecordFlatJson()
    {
        var (factory, _, _, session, admin) = await CreateMigratedDatabaseWithAdminAsync("audit_corr_att");
        var managedDir = Path.Combine(_tempRoot, "managed_attachments");
        var fileManager = new FileManagerService(managedDir);
        var caseService = new CaseService(factory, fileManager, session);

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "هشام كامل",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ProblemDescription = "مشكلة مرفقات ومراسلات"
        }, admin.Id);

        // Add & delete correspondence
        var corr = await caseService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = createdCase.Id,
            Sender = "خدمة العملاء",
            Receiver = "الشبكات",
            Subject = "استعلام فني",
            MessageContent = "يرجى المعاينة",
            SentDate = DateTime.Today,
            CreatedById = admin.Id
        }, admin.Id);

        await caseService.DeleteCorrespondenceAsync(corr.Id, admin.Id);

        // Add attachment (copy mode) & attachment (link mode) + delete one
        var copiedPath = Path.Combine(managedDir, $"Case_{createdCase.Id}", "copied.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(copiedPath)!);
        await File.WriteAllTextAsync(copiedPath, "PDF-DATA");

        var linkedPath = Path.Combine(_tempRoot, "external_link.txt");
        await File.WriteAllTextAsync(linkedPath, "LINK-DATA");

        var attCopied = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = "copied.pdf",
            FilePath = copiedPath,
            FileType = ".pdf",
            FileSize = 1024,
            Description = "ملف منسوخ",
            UploadDate = DateTime.Now,
            UploadedById = admin.Id
        }, admin.Id, isCopiedToCaseFolder: true);

        var attLinked = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = "external_link.txt",
            FilePath = linkedPath,
            FileType = ".txt",
            FileSize = 512,
            Description = "ملف مربوط",
            UploadDate = DateTime.Now,
            UploadedById = admin.Id
        }, admin.Id, isCopiedToCaseFolder: false);

        await caseService.DeleteAttachmentAsync(attCopied.Id, admin.Id);

        await using var verifyCtx = factory.CreateDbContext();
        var logs = await verifyCtx.AuditLogs
            .AsNoTracking()
            .Where(l => l.CaseId == createdCase.Id)
            .OrderBy(l => l.Id)
            .ToListAsync();

        var corrDeleteLog = Assert.Single(logs, l => l.ActionType == "نقل مراسلة إلى سلة المحذوفات");
        Assert.Contains(corr.YearlySequenceNumber, corrDeleteLog.OldValues);
        Assert.Contains("استعلام فني", corrDeleteLog.OldValues);

        var addAttLogs = logs.Where(l => l.ActionType == "إضافة مرفق").ToList();
        Assert.Equal(2, addAttLogs.Count);
        Assert.Contains(addAttLogs, l => l.NewValues!.Contains("copied.pdf") && l.NewValues.Contains("\"StorageMode\":\"نسخ\"") && l.NewValues.Contains("1024"));
        Assert.Contains(addAttLogs, l => l.NewValues!.Contains("external_link.txt") && l.NewValues.Contains("\"StorageMode\":\"ربط\"") && l.NewValues.Contains("512"));

        var delAttLog = Assert.Single(logs, l => l.ActionType == "حذف مرفق");
        Assert.Contains("copied.pdf", delAttLog.OldValues);
        Assert.Contains(createdCase.Id.ToString(), delAttLog.OldValues);

        foreach (var log in logs)
        {
            AssertCompactFlatJsonWithoutNavigationProperties(log.OldValues);
            AssertCompactFlatJsonWithoutNavigationProperties(log.NewValues);
        }

        Assert.True(attLinked.Id > 0);
    }

    [Fact]
    public async Task AuditCoverage_EmployeeCrudAndPasswordReset_LogsAllOperationsWithZeroSecretLeakage()
    {
        var (factory, _, _, session, _) = await CreateMigratedDatabaseWithAdminAsync("audit_emp_crud");
        var employeeService = new EmployeeService(factory, session);
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(), session);

        const string tempResetPass = "UltraSecretTemp#2026";

        // Create
        var emp = await employeeService.CreateEmployeeAsync(new Employee
        {
            Name = "محمود سمير",
            Position = "فني خدمة",
            PerformanceNumber = "EMP550",
            IsActive = true,
            Role = EmployeeRoles.Employee
        });

        // Edit profile
        emp.Position = "مشرف فني";
        await employeeService.UpdateEmployeeAsync(emp);

        // Deactivate via Update
        emp.IsActive = false;
        await employeeService.UpdateEmployeeAsync(emp);

        // Reactivate via Update
        emp.IsActive = true;
        await employeeService.UpdateEmployeeAsync(emp);

        // Admin Password Reset
        await authService.AdminResetPasswordAsync(emp.Id, tempResetPass);

        // Soft delete
        await employeeService.DeleteEmployeeAsync(emp.Id);

        await using var verifyCtx = factory.CreateDbContext();
        var logs = await verifyCtx.AuditLogs.AsNoTracking().ToListAsync();
        var dbEmp = await verifyCtx.Employees.AsNoTracking().SingleAsync(e => e.Id == emp.Id);

        Assert.Contains(logs, l => l.ActionType == "إضافة موظف" && l.NewValues!.Contains("محمود سمير"));
        Assert.Contains(logs, l => l.ActionType == "تعديل موظف" && l.NewValues!.Contains("مشرف فني"));
        Assert.Contains(logs, l => l.ActionType == "تعطيل موظف");
        Assert.Contains(logs, l => l.ActionType == "تفعيل موظف");
        Assert.Contains(logs, l => l.ActionType == "حذف موظف");

        var resetLog = Assert.Single(logs, l => l.ActionType == "PasswordResetByAdmin");
        Assert.Contains("\"passwordChanged\":true", resetLog.NewValues);

        // Zero secret / hash / salt leakage across ALL AuditLogs
        var hashParts = dbEmp.PasswordHash!.Split('$');
        foreach (var log in logs)
        {
            var combined = $"{log.ActionDescription} {log.OldValues} {log.NewValues}";
            Assert.DoesNotContain(tempResetPass, combined, StringComparison.Ordinal);
            Assert.DoesNotContain(dbEmp.PasswordHash!, combined, StringComparison.Ordinal);
            Assert.DoesNotContain("PasswordHash", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PasswordSalt", combined, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("PBKDF2-SHA256", combined, StringComparison.OrdinalIgnoreCase);
            if (hashParts.Length == 5)
            {
                Assert.DoesNotContain(hashParts[3], combined, StringComparison.Ordinal);
                Assert.DoesNotContain(hashParts[4], combined, StringComparison.Ordinal);
            }

            AssertCompactFlatJsonWithoutNavigationProperties(log.OldValues);
            AssertCompactFlatJsonWithoutNavigationProperties(log.NewValues);
        }
    }

    [Fact]
    public async Task AuditCoverage_ExportCsvExcel_AndBackupRestore_WritesRestoreAuditIntoRestoredDb()
    {
        var (factory, dbPath, backupDir, session, admin) = await CreateMigratedDatabaseWithAdminAsync("audit_export_backup");
        var caseService = new CaseService(factory, currentUserSession: session);
        var backupService = new BackupService(dbPath, backupDir, currentUserSession: session);

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "نادية يوسف",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ProblemDescription = "مشكلة للتصدير والنسخ"
        }, admin.Id);

        // Export CSV & Excel
        var csvPath = Path.Combine(_tempRoot, "cases_export.csv");
        var xlsxPath = Path.Combine(_tempRoot, "cases_export.xlsx");
        var casesToExport = new[] { await caseService.GetCaseByIdAsync(createdCase.Id) };
        await caseService.ExportCasesToCsvAsync(casesToExport, csvPath);
        await caseService.ExportCasesToExcelAsync(casesToExport, xlsxPath);

        // Manual Backup
        await backupService.CreateBackupAsync();
        var backups = backupService.GetAvailableBackups();
        Assert.NotEmpty(backups);
        var backupToRestore = backups[0].FullPath;

        // Verify export & backup audit logs exist before restore
        await using (var preCtx = factory.CreateDbContext())
        {
            var preLogs = await preCtx.AuditLogs.AsNoTracking().ToListAsync();
            Assert.Contains(preLogs, l => l.ActionType == "تصدير بيانات" && l.NewValues!.Contains("\"ExportType\":\"CSV\""));
            Assert.Contains(preLogs, l => l.ActionType == "تصدير بيانات" && l.NewValues!.Contains("\"ExportType\":\"Excel\""));
            Assert.Contains(preLogs, l => l.ActionType == "نسخ احتياطي");
        }

        // Restore from backup -> must write "استعادة نسخة احتياطية" into the newly restored active DB
        var restoreResult = await backupService.RestoreBackupAsync(backupToRestore);
        Assert.Equal(Path.GetFullPath(backupToRestore), restoreResult.RestoredFromPath);

        await using (var postCtx = factory.CreateDbContext())
        {
            var restoreLog = await postCtx.AuditLogs
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.ActionType == "استعادة نسخة احتياطية");

            Assert.NotNull(restoreLog);
            Assert.Contains(Path.GetFileName(backupToRestore), restoreLog!.NewValues);
            AssertCompactFlatJsonWithoutNavigationProperties(restoreLog.NewValues);
        }
    }

    [Fact]
    public async Task GetAuditLogsAsync_FiltersByActionUserDateTextAndRespectsRowCap()
    {
        var (factory, _, _, session, admin) = await CreateMigratedDatabaseWithAdminAsync("audit_query_filter");
        var caseService = new CaseService(factory, currentUserSession: session);

        for (int i = 1; i <= 5; i++)
        {
            await caseService.LogSystemAuditAsync(
                "تصدير بيانات",
                $"تصدير تجريبي رقم {i}",
                newValues: new { ExportType = "CSV", RowCount = i },
                actorId: admin.Id);
        }

        var capped = await caseService.GetAuditLogsAsync(new AuditLogQuery
        {
            ActionType = "تصدير بيانات",
            PerformedById = admin.Id,
            FromDate = DateTime.Today,
            ToDate = DateTime.Today,
            MaxRows = 3
        });

        Assert.Equal(3, capped.Logs.Count);
        Assert.Equal(5, capped.TotalMatchingCount);
        Assert.True(capped.IsTruncated);

        var textFiltered = await caseService.GetAuditLogsAsync(new AuditLogQuery
        {
            SearchText = "تجريبي رقم 4",
            MaxRows = 50
        });
        Assert.Single(textFiltered.Logs);
        Assert.False(textFiltered.IsTruncated);
    }

    [Fact]
    public void AuditLogDiffHelper_ComputesArabicDiffFormatsValuesAndMasksSensitiveKeys()
    {
        var oldJson = JsonSerializer.Serialize(new
        {
            CustomerName = "أحمد علي",
            Status = CaseStatuses.New,
            IsActive = true,
            ReceivedDate = "2026-12-20T00:00:00",
            Role = "Employee",
            PasswordHash = "v1$PBKDF2-SHA256$100000$old$secret"
        });

        var newJson = JsonSerializer.Serialize(new
        {
            CustomerName = "أحمد علي",
            Status = CaseStatuses.Solved,
            IsActive = false,
            ReceivedDate = "2026-12-25T14:30:00",
            Role = "Admin",
            PasswordChanged = true,
            PasswordHash = "v1$PBKDF2-SHA256$100000$new$secret"
        });

        var diff = AuditLogDiffHelper.ComputeDiff(oldJson, newJson, includeUnchanged: false);

        Assert.False(diff.IsLegacyNonJson);
        // Unchanged CustomerName should be excluded when includeUnchanged = false
        Assert.DoesNotContain(diff.Rows, r => r.FieldKey == "CustomerName");

        var statusRow = Assert.Single(diff.Rows, r => r.FieldKey == "Status");
        Assert.Equal("حالة الشكوى", statusRow.FieldLabel);
        Assert.Equal(CaseStatuses.New, statusRow.OldValue);
        Assert.Equal(CaseStatuses.Solved, statusRow.NewValue);
        Assert.Equal(AuditDiffChangeType.Modified, statusRow.ChangeType);

        var activeRow = Assert.Single(diff.Rows, r => r.FieldKey == "IsActive");
        Assert.Equal("نشط", activeRow.FieldLabel);
        Assert.Equal("نعم", activeRow.OldValue);
        Assert.Equal("لا", activeRow.NewValue);

        var dateRow = Assert.Single(diff.Rows, r => r.FieldKey == "ReceivedDate");
        Assert.Equal("2026/12/20", dateRow.OldValue);
        Assert.Equal("2026/12/25 14:30", dateRow.NewValue);

        var roleRow = Assert.Single(diff.Rows, r => r.FieldKey == "Role");
        Assert.Equal("موظف", roleRow.OldValue);
        Assert.Equal("مدير النظام", roleRow.NewValue);

        var pwChangedRow = Assert.Single(diff.Rows, r => r.FieldKey == "PasswordChanged");
        Assert.Equal("تم تغيير كلمة المرور", pwChangedRow.FieldLabel);
        Assert.Equal("نعم", pwChangedRow.NewValue);

        // Sensitive PasswordHash must be masked identically on both sides and never leak secrets
        var diffAll = AuditLogDiffHelper.ComputeDiff(oldJson, newJson, includeUnchanged: true);
        var hashRow = Assert.Single(diffAll.Rows, r => r.FieldKey == "PasswordHash");
        Assert.Equal(AuditLogDiffHelper.MaskedSensitiveValue, hashRow.OldValue);
        Assert.Equal(AuditLogDiffHelper.MaskedSensitiveValue, hashRow.NewValue);
    }

    [Fact]
    public void AuditLogDiffHelper_LegacyAndMalformedPayloads_FallbackGracefullyWithoutThrowing()
    {
        var nullResult = AuditLogDiffHelper.ComputeDiff(null, "");
        Assert.False(nullResult.IsLegacyNonJson);
        Assert.Empty(nullResult.Rows);

        var legacyResult = AuditLogDiffHelper.ComputeDiff("Old plain text value", "New plain text value");
        Assert.True(legacyResult.IsLegacyNonJson);
        Assert.Equal("Old plain text value", legacyResult.RawOldValues);
        Assert.Equal("New plain text value", legacyResult.RawNewValues);

        var malformedResult = AuditLogDiffHelper.ComputeDiff("{broken json", "{\"Status\":\"جديدة\"}");
        Assert.True(malformedResult.IsLegacyNonJson);
        Assert.Equal("{broken json", malformedResult.RawOldValues);
    }

    [Fact]
    public async Task AuditLogDiffHelper_ExportCsv_WritesUtf8BomArabicHeadersAndNeutralizesFormulas()
    {
        var csvPath = Path.Combine(_tempRoot, "audit_export_formula.csv");
        var logs = new[]
        {
            new AuditLog
            {
                Id = 1,
                CaseId = 12,
                ActionType = "تعديل",
                ActionDescription = "=CMD|' /C calc'!A0",
                PerformedById = 1,
                PerformedBy = null!,
                PerformedByName = "+AdminUser",
                Timestamp = new DateTime(2026, 12, 30, 10, 15, 0),
                OldValues = "{\"CustomerName\":\"-Danger\"}",
                NewValues = "{\"CustomerName\":\"@SUM(A1:A2)\"}"
            }
        };

        await AuditLogDiffHelper.ExportAuditLogsToCsvAsync(logs, csvPath);

        var rawBytes = await File.ReadAllBytesAsync(csvPath);
        // UTF-8 BOM check: EF BB BF
        Assert.True(rawBytes.Length >= 3);
        Assert.Equal(0xEF, rawBytes[0]);
        Assert.Equal(0xBB, rawBytes[1]);
        Assert.Equal(0xBF, rawBytes[2]);

        var content = Encoding.UTF8.GetString(rawBytes, 3, rawBytes.Length - 3);
        Assert.Contains("التاريخ,نوع الإجراء,رقم الشكوى,نفذ بواسطة,الوصف,ملخص التغييرات", content);
        Assert.Contains("'=CMD|' /C calc'!A0", content);
        Assert.Contains("'+AdminUser", content);
        Assert.Equal("'-123", AuditLogDiffHelper.FormatCsvField("-123"));
        Assert.Equal("'@user", AuditLogDiffHelper.FormatCsvField("@user"));
        Assert.Equal("'\tformula", AuditLogDiffHelper.FormatCsvField("\tformula"));
    }

    [Fact]
    public void LoggingService_CreatesLogsDirectoryWritesFullInnerExceptionAndRotatesOldLogs()
    {
        var logsDir = Path.Combine(_tempRoot, "Logs");
        Directory.CreateDirectory(logsDir);

        var simulatedNow = new DateTime(2026, 12, 30, 15, 0, 0);

        // Create expired (> 30 days), recent (<= 30 days), and unrelated files
        var expiredByNamePath = Path.Combine(logsDir, "app-2026-11-01.log");
        var expiredByMtimePath = Path.Combine(logsDir, "app-custom-old.log");
        var recentLogPath = Path.Combine(logsDir, "app-2026-12-20.log");
        var unrelatedFilePath = Path.Combine(logsDir, "notes.txt");

        File.WriteAllText(expiredByNamePath, "old log");
        File.WriteAllText(expiredByMtimePath, "old mtime log");
        File.SetLastWriteTimeUtc(expiredByMtimePath, simulatedNow.ToUniversalTime().AddDays(-45));
        File.WriteAllText(recentLogPath, "recent log");
        File.WriteAllText(unrelatedFilePath, "keep me");

        // Constructor runs automatic 30-day startup cleanup
        var logger = new LoggingService(logsDir, retentionDays: 30, nowProvider: () => simulatedNow);

        Assert.True(Directory.Exists(logger.LogDirectory));
        Assert.False(File.Exists(expiredByNamePath));
        Assert.False(File.Exists(expiredByMtimePath));
        Assert.True(File.Exists(recentLogPath));
        Assert.True(File.Exists(unrelatedFilePath));

        // Log nested exception and verify full exception.ToString() with InnerException + stack trace
        Exception capturedException;
        try
        {
            try
            {
                throw new InvalidOperationException("INNER-ROOT-CAUSE-42");
            }
            catch (Exception inner)
            {
                throw new ApplicationException("OUTER-WRAPPER-99", inner);
            }
        }
        catch (Exception ex)
        {
            capturedException = ex;
        }

        logger.LogError("Database operation failed", capturedException);

        var expectedDailyFile = Path.Combine(logsDir, "app-2026-12-30.log");
        Assert.Equal(expectedDailyFile, logger.GetCurrentLogFilePath());
        Assert.True(File.Exists(expectedDailyFile));

        var logContent = File.ReadAllText(expectedDailyFile, Encoding.UTF8);
        Assert.Contains("Database operation failed", logContent);
        Assert.Contains("System.ApplicationException: OUTER-WRAPPER-99", logContent);
        Assert.Contains("System.InvalidOperationException: INNER-ROOT-CAUSE-42", logContent);
        Assert.Contains(nameof(LoggingService_CreatesLogsDirectoryWritesFullInnerExceptionAndRotatesOldLogs), logContent);
    }
}
