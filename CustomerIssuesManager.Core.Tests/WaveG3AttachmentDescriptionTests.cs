using CustomerIssuesManager.Controls;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class WaveG3AttachmentDescriptionTests : IDisposable
{
    private readonly string _tempRoot;

    public WaveG3AttachmentDescriptionTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_g3_{Guid.NewGuid():N}");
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

    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;
        public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow;
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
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

    private async Task<(
        TestDbContextFactory Factory,
        CurrentUserSession Session,
        CaseService CaseService,
        FileManagerService FileManager,
        Employee Admin,
        Case SavedCase,
        Attachment SavedAttachment)> CreateEnvironmentAsync(string? initialDescription = "وصف أولي")
    {
        var dbPath = Path.Combine(_tempRoot, $"g3_{Guid.NewGuid():N}.db");
        var attDir = Path.Combine(_tempRoot, $"att_{Guid.NewGuid():N}");
        Directory.CreateDirectory(attDir);

        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2027, 1, 2, 16, 0, 0, TimeSpan.Zero));
        var factory = new TestDbContextFactory(dbPath);
        Employee admin;
        IssueCategory category;

        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
            admin = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
            admin.Role = EmployeeRoles.Admin;
            admin.IsActive = true;
            await ctx.SaveChangesAsync();
            category = await ctx.IssueCategories.OrderBy(c => c.Id).FirstAsync();
        }

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var fileManager = new FileManagerService(attDir, session, timeProvider: timeProvider);
        var corrService = new CorrespondenceService(factory, session, loggingService: null, timeProvider: timeProvider);
        var exportService = new CaseExportService(factory, session, timeProvider: timeProvider);
        var statsService = new CaseStatisticsService(factory, timeProvider: timeProvider);
        var recycleBinService = new RecycleBinService(factory, fileManager, session, loggingService: null, timeProvider: timeProvider);
        var caseService = new CaseService(
            factory,
            fileManager,
            session,
            corrService,
            exportService,
            statsService,
            recycleBinService,
            loggingService: null,
            timeProvider: timeProvider);

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل اختبار وصف المرفق",
            SubscriberNumber = "01/09/15/15/01/01/00",
            ProblemDescription = "شكوى اختبارية لتعديل وصف المرفق",
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            CategoryId = category.Id,
            Category = null!,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ReceivedDate = new DateTime(2027, 1, 2)
        }, admin.Id);

        var sampleFilePath = Path.Combine(attDir, $"Case_{createdCase.Id}", "scan_01.pdf");
        Directory.CreateDirectory(Path.GetDirectoryName(sampleFilePath)!);
        await File.WriteAllBytesAsync(sampleFilePath, new byte[] { 0x25, 0x50, 0x44, 0x46 });

        var attachment = await caseService.AddAttachmentAsync(new Attachment
        {
            CaseId = createdCase.Id,
            FileName = "scan_01.pdf",
            FilePath = fileManager.ToStoredManagedPath(sampleFilePath),
            FileType = ".pdf",
            FileSize = 4,
            Description = initialDescription,
            UploadDate = new DateTime(2027, 1, 2, 16, 0, 0),
            UploadedById = admin.Id
        }, admin.Id, isCopiedToCaseFolder: true);

        return (factory, session, caseService, fileManager, admin, createdCase, attachment);
    }

    [Fact]
    public async Task UpdateAttachmentDescriptionAsync_UpdatesTrimmedDescription_SyncsNormalizedSearchText_AndLogsArabicAuditDiff()
    {
        var env = await CreateEnvironmentAsync(initialDescription: "وصف قديم");

        var updated = await env.CaseService.UpdateAttachmentDescriptionAsync(
            env.SavedAttachment.Id,
            "   صورة محضر معاينة رقم 42   ",
            env.Admin.Id);

        Assert.Equal("صورة محضر معاينة رقم 42", updated.Description);

        await using var ctx = env.Factory.CreateDbContext();
        var persisted = await ctx.Attachments.AsNoTracking().SingleAsync(a => a.Id == env.SavedAttachment.Id);
        Assert.Equal("صورة محضر معاينة رقم 42", persisted.Description);
        Assert.NotNull(persisted.NormalizedSearchText);
        Assert.Contains("محضر", persisted.NormalizedSearchText!, StringComparison.Ordinal);
        Assert.Contains("42", persisted.NormalizedSearchText!, StringComparison.Ordinal);

        var auditLogs = await ctx.AuditLogs
            .AsNoTracking()
            .Where(l => l.CaseId == env.SavedCase.Id && l.ActionType == "تعديل وصف مرفق")
            .ToListAsync();

        var audit = Assert.Single(auditLogs);
        Assert.Contains("scan_01.pdf", audit.ActionDescription, StringComparison.Ordinal);
        Assert.Equal(env.Admin.Id, audit.PerformedById);

        var diff = AuditLogDiffHelper.ComputeDiff(audit.OldValues, audit.NewValues, includeUnchanged: false);
        Assert.False(diff.IsLegacyNonJson);
        var descRow = Assert.Single(diff.Rows, r => string.Equals(r.FieldKey, "Description", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("الوصف", descRow.FieldLabel);
        Assert.Equal("وصف قديم", descRow.OldValue);
        Assert.Equal("صورة محضر معاينة رقم 42", descRow.NewValue);
        Assert.Equal(AuditDiffChangeType.Modified, descRow.ChangeType);

        // Defensive Arabic labels check
        Assert.Equal("الوصف السابق", AuditLogDiffHelper.GetArabicFieldLabel("OldDescription"));
        Assert.Equal("الوصف الجديد", AuditLogDiffHelper.GetArabicFieldLabel("NewDescription"));
    }

    [Fact]
    public async Task UpdateAttachmentDescriptionAsync_ClearsWhitespaceDescriptionToNull_AndLogsRemovedAuditDiff()
    {
        var env = await CreateEnvironmentAsync(initialDescription: "وصف سيتم مسحه");

        var updated = await env.CaseService.UpdateAttachmentDescriptionAsync(
            env.SavedAttachment.Id,
            "    \t  ",
            env.Admin.Id);

        Assert.Null(updated.Description);

        await using var ctx = env.Factory.CreateDbContext();
        var persisted = await ctx.Attachments.AsNoTracking().SingleAsync(a => a.Id == env.SavedAttachment.Id);
        Assert.Null(persisted.Description);

        var audit = await ctx.AuditLogs
            .AsNoTracking()
            .SingleAsync(l => l.CaseId == env.SavedCase.Id && l.ActionType == "تعديل وصف مرفق");
        var diff = AuditLogDiffHelper.ComputeDiff(audit.OldValues, audit.NewValues, includeUnchanged: false);
        var descRow = Assert.Single(diff.Rows, r => string.Equals(r.FieldKey, "Description", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("وصف سيتم مسحه", descRow.OldValue);
        Assert.Equal(AuditLogDiffHelper.EmptyValueDisplay, descRow.NewValue);
    }

    [Fact]
    public async Task UpdateAttachmentDescriptionAsync_WhenUnchangedAfterTrimOrNull_SkipsWriteAndAuditLog()
    {
        var env = await CreateEnvironmentAsync(initialDescription: "وصف ثابت");

        await using (var ctxBefore = env.Factory.CreateDbContext())
        {
            var initialAuditCount = await ctxBefore.AuditLogs.CountAsync(l => l.CaseId == env.SavedCase.Id);

            // Same value with surrounding spaces -> no-op
            var sameResult = await env.CaseService.UpdateAttachmentDescriptionAsync(
                env.SavedAttachment.Id,
                "  وصف ثابت  ",
                env.Admin.Id);

            Assert.Equal("وصف ثابت", sameResult.Description);

            var afterAuditCount = await ctxBefore.AuditLogs.CountAsync(l => l.CaseId == env.SavedCase.Id);
            Assert.Equal(initialAuditCount, afterAuditCount);
        }

        // Also verify null -> whitespace no-op
        var envNull = await CreateEnvironmentAsync(initialDescription: null);
        await using (var ctxNull = envNull.Factory.CreateDbContext())
        {
            var beforeCount = await ctxNull.AuditLogs.CountAsync(l => l.CaseId == envNull.SavedCase.Id);
            var sameNull = await envNull.CaseService.UpdateAttachmentDescriptionAsync(
                envNull.SavedAttachment.Id,
                "   ",
                envNull.Admin.Id);
            Assert.Null(sameNull.Description);
            var afterCount = await ctxNull.AuditLogs.CountAsync(l => l.CaseId == envNull.SavedCase.Id);
            Assert.Equal(beforeCount, afterCount);
        }
    }

    [Fact]
    public async Task UpdateAttachmentDescriptionAsync_RejectsOverMaxLength_MissingAttachment_AndSoftDeletedCase()
    {
        var env = await CreateEnvironmentAsync(initialDescription: "وصف أولي");

        // 1. Over MaxAttachmentDescriptionLength (500)
        var tooLong = new string('أ', CaseService.MaxAttachmentDescriptionLength + 1);
        var lengthEx = await Assert.ThrowsAsync<ArgumentException>(() =>
            env.CaseService.UpdateAttachmentDescriptionAsync(env.SavedAttachment.Id, tooLong, env.Admin.Id));
        Assert.Contains("وصف المرفق", lengthEx.Message, StringComparison.Ordinal);
        Assert.Contains(CaseService.MaxAttachmentDescriptionLength.ToString(), lengthEx.Message, StringComparison.Ordinal);

        // 2. Invalid ID (<= 0)
        var invalidIdEx = await Assert.ThrowsAsync<ArgumentException>(() =>
            env.CaseService.UpdateAttachmentDescriptionAsync(0, "وصف", env.Admin.Id));
        Assert.Contains("رقم المرفق", invalidIdEx.Message, StringComparison.Ordinal);

        // 3. Non-existent attachment
        var missingEx = await Assert.ThrowsAsync<ArgumentException>(() =>
            env.CaseService.UpdateAttachmentDescriptionAsync(999999, "وصف", env.Admin.Id));
        Assert.Contains("غير موجود", missingEx.Message, StringComparison.Ordinal);

        // 4. Attachment belonging to a soft-deleted case (IsDeleted = true)
        await env.CaseService.DeleteCaseAsync(env.SavedCase.Id, env.Admin.Id);
        var deletedCaseEx = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            env.CaseService.UpdateAttachmentDescriptionAsync(env.SavedAttachment.Id, "وصف جديد", env.Admin.Id));
        Assert.Contains("سلة المحذوفات", deletedCaseEx.Message, StringComparison.Ordinal);
    }

    private static void RunOnStaThread(Action action)
    {
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                captured = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (captured != null)
        {
            throw new Xunit.Sdk.XunitException($"STA test failed: {captured}");
        }
    }

    [Fact]
    public async Task AttachmentDetailsWindow_StaEditableAndReadOnlyModes_SaveAndDirtyGuards_WorkCleanly()
    {
        var env = await CreateEnvironmentAsync(initialDescription: "وصف أصلي");

        // Strictly one public constructor for DI / call-site safety
        var publicCtors = typeof(AttachmentDetailsWindow).GetConstructors(BindingFlags.Public | BindingFlags.Instance);
        Assert.Single(publicCtors);

        RunOnStaThread(() =>
        {
            Assert.Null(System.Windows.Application.Current);
            var mergedResources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

            // 1. Editable mode (with ICaseService)
            var editWindow = new AttachmentDetailsWindow(
                env.SavedAttachment,
                env.FileManager,
                env.CaseService,
                env.SavedCase.CustomerName,
                mergedResources,
                actorId: env.Admin.Id,
                focusDescriptionOnOpen: true);

            var descBox = Assert.IsType<System.Windows.Controls.TextBox>(editWindow.FindName("DescriptionTextBox"));
            var saveBtn = Assert.IsType<System.Windows.Controls.Button>(editWindow.FindName("SaveDescriptionButton"));

            Assert.False(descBox.IsReadOnly);
            Assert.Equal(Visibility.Visible, saveBtn.Visibility);
            Assert.Equal("وصف أصلي", descBox.Text);
            Assert.False(saveBtn.IsEnabled);
            Assert.False(editWindow.HasChanges);

            // Adding only surrounding spaces must NOT enable save
            descBox.Text = "   وصف أصلي   ";
            Assert.False(saveBtn.IsEnabled);

            // Actual change enables save
            descBox.Text = "  وصف محدّث من النافذة  ";
            Assert.True(saveBtn.IsEnabled);

            // Reverting back disables save
            descBox.Text = "وصف أصلي";
            Assert.False(saveBtn.IsEnabled);

            // Actual save persists via ICaseService and updates window state
            descBox.Text = "  وصف محدّث من النافذة  ";
            Assert.True(saveBtn.IsEnabled);
            var saved = editWindow.SaveDescriptionAsync().GetAwaiter().GetResult();
            Assert.True(saved);
            Assert.True(editWindow.HasChanges);
            Assert.Equal("وصف محدّث من النافذة", editWindow.UpdatedDescription);
            Assert.Equal("وصف محدّث من النافذة", env.SavedAttachment.Description);
            Assert.Equal("وصف محدّث من النافذة", descBox.Text);
            Assert.False(saveBtn.IsEnabled);

            editWindow.Close();

            // 2. Read-only mode (caseService == null)
            var readOnlyWindow = new AttachmentDetailsWindow(
                env.SavedAttachment,
                env.FileManager,
                caseService: null,
                env.SavedCase.CustomerName,
                mergedResources);

            var roDescBox = Assert.IsType<System.Windows.Controls.TextBox>(readOnlyWindow.FindName("DescriptionTextBox"));
            var roSaveBtn = Assert.IsType<System.Windows.Controls.Button>(readOnlyWindow.FindName("SaveDescriptionButton"));

            Assert.True(roDescBox.IsReadOnly);
            Assert.Equal(Visibility.Collapsed, roSaveBtn.Visibility);
            Assert.False(readOnlyWindow.HasChanges);
            readOnlyWindow.Close();

            // 3. ContextMenu in CaseAttachmentsPanel includes «تعديل الوصف»
            var panel = new CaseAttachmentsPanel(mergedResources);
            var grid = Assert.IsType<DataGrid>(panel.FindName("AttachmentsDataGrid"));
            var editDescItem = grid.ContextMenu!.Items
                .OfType<MenuItem>()
                .FirstOrDefault(m => string.Equals(m.Header?.ToString(), "تعديل الوصف", StringComparison.Ordinal));
            Assert.NotNull(editDescItem);
        });

        await using var verifyCtx = env.Factory.CreateDbContext();
        var reloaded = await verifyCtx.Attachments.AsNoTracking().SingleAsync(a => a.Id == env.SavedAttachment.Id);
        Assert.Equal("وصف محدّث من النافذة", reloaded.Description);
    }
}
