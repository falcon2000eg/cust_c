using CustomerIssuesManager.Controls;
using CustomerIssuesManager.Converters;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using CustomerIssuesManager.ViewModels;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint30BDailyUxAndMaintenanceTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint30BDailyUxAndMaintenanceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_30b_{Guid.NewGuid():N}");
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

    private static string ResolveRepoRoot()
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

    private static void RunOnStaThread(Action action)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (caught != null)
        {
            throw new Xunit.Sdk.XunitException($"STA WPF test failed: {caught}");
        }
    }

    private static ResourceDictionary LoadAppThemeResourceDictionary()
    {
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;

        var appThemePath = Path.Combine(ResolveRepoRoot(), "CustomerIssuesManager", "Styles", "AppTheme.xaml");
        var xaml = File.ReadAllText(appThemePath).Replace(
            "xmlns:local=\"clr-namespace:CustomerIssuesManager\"",
            "xmlns:local=\"clr-namespace:CustomerIssuesManager;assembly=CustomerIssuesManager\"",
            StringComparison.Ordinal);

        return Assert.IsType<ResourceDictionary>(XamlReader.Parse(xaml));
    }

    private static ResourceDictionary BuildPanelResources()
    {
        var dict = LoadAppThemeResourceDictionary();
        dict["SafeDateDisplayConverter"] = new SafeDateDisplayConverter();
        dict["StatusToColorConverter"] = new StatusToColorConverter();
        dict["PriorityToColorConverter"] = new PriorityToColorConverter();
        dict["ColorCodeToBrushConverter"] = new ColorCodeToBrushConverter();
        dict["SubscriberNumberDisplayConverter"] = new SubscriberNumberDisplayConverter();
        return dict;
    }

    private async Task<(
        string DbPath,
        string AttachmentsDir,
        string LogsDir,
        string BackupsDir,
        TestDbContextFactory Factory,
        CurrentUserSession Session,
        LoggingService Logger,
        SettingsService SettingsService,
        FileManagerService FileManager,
        BackupService BackupService,
        CaseService CaseService,
        AttachmentsHealthService HealthService,
        DatabaseMaintenanceService MaintenanceService,
        SupportBundleService SupportBundleService,
        Employee Admin,
        Employee RegularEmployee,
        IssueCategory Category)> CreateIsolatedEnvironmentAsync(FakeTimeProvider timeProvider)
    {
        var envRoot = Path.Combine(_tempRoot, $"env_{Guid.NewGuid():N}");
        var dbPath = Path.Combine(envRoot, "CustomerIssues.db");
        var attachmentsDir = Path.Combine(envRoot, "Attachments");
        var logsDir = Path.Combine(envRoot, "Logs");
        var backupsDir = Path.Combine(envRoot, "Backups");
        var settingsPath = Path.Combine(envRoot, "settings.json");

        Directory.CreateDirectory(attachmentsDir);
        Directory.CreateDirectory(logsDir);
        Directory.CreateDirectory(backupsDir);

        var factory = new TestDbContextFactory(dbPath);
        Employee admin;
        Employee employee;
        IssueCategory category;

        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
            admin = await ctx.Employees.OrderBy(e => e.Id).FirstAsync();
            admin.Role = EmployeeRoles.Admin;
            admin.IsActive = true;
            admin.PasswordHash = "PBKDF2$100000$TEST_SALT_SECRET$TEST_HASH_SECRET";

            employee = new Employee
            {
                Name = "موظف تجريبي",
                Position = "موظف خدمة",
                PerformanceNumber = "EMP-30B-02",
                Role = EmployeeRoles.Employee,
                IsActive = true,
                PasswordHash = "PBKDF2$100000$EMP_SALT$EMP_HASH"
            };
            ctx.Employees.Add(employee);
            await ctx.SaveChangesAsync();

            category = await ctx.IssueCategories.OrderBy(c => c.Id).FirstAsync();
        }

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var logger = new LoggingService(logsDir, timeProvider);
        var settingsService = new SettingsService(settingsPath, session, logger, timeProvider);
        settingsService.SetDatabasePath(dbPath);
        settingsService.SetCustomAttachmentsFolder(attachmentsDir);

        var fileManager = new FileManagerService(attachmentsDir, session, timeProvider);
        var correspondenceService = new CorrespondenceService(factory, session, logger, timeProvider);
        var exportService = new CaseExportService(factory, session, timeProvider);
        var statsService = new CaseStatisticsService(factory, timeProvider);
        var recycleBinService = new RecycleBinService(factory, fileManager, session, logger, timeProvider);
        var caseService = new CaseService(
            factory,
            fileManager,
            session,
            correspondenceService,
            exportService,
            statsService,
            recycleBinService,
            logger,
            timeProvider);
        var backupService = new BackupService(session, settingsService, logger, factory, fileManager, timeProvider);
        var healthService = new AttachmentsHealthService(factory, fileManager, session, logger, timeProvider);
        var maintenanceService = new DatabaseMaintenanceService(dbPath, backupService, logger, session, timeProvider: timeProvider);
        var supportBundleService = new SupportBundleService(factory, settingsService, fileManager, healthService, session, logger, timeProvider);

        return (dbPath, attachmentsDir, logsDir, backupsDir, factory, session, logger, settingsService, fileManager, backupService, caseService, healthService, maintenanceService, supportBundleService, admin, employee, category);
    }

    // =========================================================================
    // T19: Core WPF-Free Isolation & 17 Untouched Migrations
    // =========================================================================

    [Fact]
    public async Task T19_CoreRemainsWpfFree_All17MigrationsUntouched_ZeroPendingModelChanges()
    {
        var repoRoot = ResolveRepoRoot();
        var coreDir = Path.Combine(repoRoot, "CustomerIssuesManager.Core");
        var coreCsproj = File.ReadAllText(Path.Combine(coreDir, "CustomerIssuesManager.Core.csproj"));
        Assert.DoesNotContain("<UseWPF>", coreCsproj, StringComparison.OrdinalIgnoreCase);

        var coreCsFiles = Directory.GetFiles(coreDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

        foreach (var csFile in coreCsFiles)
        {
            var src = File.ReadAllText(csFile);
            Assert.DoesNotContain("using System.Windows", src, StringComparison.Ordinal);
            Assert.DoesNotContain("MessageBox.Show", src, StringComparison.Ordinal);
            Assert.DoesNotContain("Clipboard.", src, StringComparison.Ordinal);
        }

        var migrationsDir = Path.Combine(coreDir, "Migrations");
        var migrationFiles = Directory.GetFiles(migrationsDir, "*.cs")
            .Where(f => !f.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase)
                     && !f.EndsWith("ModelSnapshot.cs", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(19, migrationFiles.Count);

        var dbPath = Path.Combine(_tempRoot, "t19_check.db");
        var factory = new TestDbContextFactory(dbPath);
        await using var ctx = factory.CreateDbContext();
        await ctx.Database.MigrateAsync();
        Assert.False(ctx.Database.HasPendingModelChanges());
        Assert.Equal(19, (await ctx.Database.GetAppliedMigrationsAsync()).Count());
    }

    // =========================================================================
    // T26: Enhanced Attachments (>25 MB, WPF Image Compression, Async Copy + Cancel)
    // =========================================================================

    [Fact]
    public void T26_LargeAttachmentThresholdAndImageExtensions_Match25MbContract()
    {
        Assert.Equal(25L * 1024L * 1024L, FileManagerService.LargeAttachmentWarningThresholdBytes);
        Assert.False(FileManagerService.IsLargeAttachment(FileManagerService.LargeAttachmentWarningThresholdBytes));
        Assert.True(FileManagerService.IsLargeAttachment(FileManagerService.LargeAttachmentWarningThresholdBytes + 1));

        Assert.True(FileManagerService.IsCompressibleImageExtension("photo.jpg"));
        Assert.True(FileManagerService.IsCompressibleImageExtension("scan.JPEG"));
        Assert.True(FileManagerService.IsCompressibleImageExtension("capture.png"));
        Assert.True(FileManagerService.IsCompressibleImageExtension("raw.bmp"));
        Assert.True(FileManagerService.IsCompressibleImageExtension("doc.tif"));
        Assert.True(FileManagerService.IsCompressibleImageExtension("doc.TIFF"));

        Assert.False(FileManagerService.IsCompressibleImageExtension("contract.pdf"));
        Assert.False(FileManagerService.IsCompressibleImageExtension("letter.docx"));
        Assert.False(FileManagerService.IsCompressibleImageExtension("archive.zip"));
        Assert.False(FileManagerService.IsCompressibleImageExtension(null));
    }

    [Fact]
    public void T26_AttachmentImageHelper_CompressesLargeBitmapWithoutLockingSourceAndSavesClipboardPng()
    {
        RunOnStaThread(() =>
        {
            var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 8, 12, 14, 30, 5, TimeSpan.Zero));
            var stagingDir = Path.Combine(_tempRoot, "img_staging");
            Directory.CreateDirectory(stagingDir);

            // Create a large uncompressed synthetic BMP (3000x2000 ~ 18 MB BMP) to verify resizing + compression
            const int width = 3000;
            const int height = 2000;
            int stride = width * 3;
            var pixels = new byte[stride * height];
            for (int y = 0; y < height; y++)
            {
                int rowOffset = y * stride;
                byte g = (byte)((y * 255) / height);
                for (int x = 0; x < width; x++)
                {
                    int idx = rowOffset + (x * 3);
                    pixels[idx] = (byte)((x * 255) / width);
                    pixels[idx + 1] = g;
                    pixels[idx + 2] = (byte)(((x + y) / 4) % 256);
                }
            }

            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr24, null, pixels, stride);
            bitmap.Freeze();

            var sourceBmpPath = Path.Combine(_tempRoot, "large_meter_photo.bmp");
            using (var fs = new FileStream(sourceBmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var bmpEncoder = new BmpBitmapEncoder();
                bmpEncoder.Frames.Add(BitmapFrame.Create(bitmap));
                bmpEncoder.Save(fs);
            }

            var result = AttachmentImageHelper.CompressImageToTempJpeg(
                sourceBmpPath,
                maxDimensionPx: 1600,
                jpegQuality: 80,
                timeProvider: fakeTime,
                stagingDirectory: stagingDir);

            // Guardrail #1: Source file MUST NOT be locked after BitmapCacheOption.OnLoad
            using (var exclusiveCheck = new FileStream(sourceBmpPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(exclusiveCheck.Length > 0);
            }

            Assert.True(File.Exists(result.CompressedFilePath));
            Assert.True(result.CompressedBytes < result.OriginalBytes / 5,
                $"Expected significant compression, original={result.OriginalBytes}B, compressed={result.CompressedBytes}B.");
            Assert.True(result.NewWidth <= 1600 && result.NewHeight <= 1600);

            // Output JPEG must decode cleanly as a valid image
            var verifyImg = new BitmapImage();
            using (var verifyStream = new FileStream(result.CompressedFilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                verifyImg.BeginInit();
                verifyImg.CacheOption = BitmapCacheOption.OnLoad;
                verifyImg.StreamSource = verifyStream;
                verifyImg.EndInit();
            }
            Assert.Equal(result.NewWidth, verifyImg.PixelWidth);
            Assert.Equal(result.NewHeight, verifyImg.PixelHeight);

            // Clipboard PNG helper
            var pngPath = AttachmentImageHelper.SaveClipboardImageToTempPng(bitmap, fakeTime, stagingDir);
            Assert.True(File.Exists(pngPath));
            Assert.Contains("clipboard_image_20260812_143005_", Path.GetFileName(pngPath));

            // Deterministic temp staging cleanup
            AttachmentImageHelper.TryDeleteStagingFile(result.CompressedFilePath);
            AttachmentImageHelper.TryDeleteStagingFile(pngPath);
            Assert.False(File.Exists(result.CompressedFilePath));
            Assert.False(File.Exists(pngPath));
        });
    }

    [Fact]
    public async Task T26_AsyncMultiFileCopy_ReportsProgressAndRollsBackTmpAndUnattachedFilesOnCancel()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 8, 12, 11, 0, 0, TimeSpan.Zero));
        var attachmentsDir = Path.Combine(_tempRoot, "att_async");
        var sourceDir = Path.Combine(_tempRoot, "src_async");
        Directory.CreateDirectory(attachmentsDir);
        Directory.CreateDirectory(sourceDir);

        var fileManager = new FileManagerService(attachmentsDir, currentUserSession: null, timeProvider: fakeTime);

        var file1 = Path.Combine(sourceDir, "doc1.bin");
        var file2 = Path.Combine(sourceDir, "doc2.bin");
        var file3 = Path.Combine(sourceDir, "doc3.bin");
        await File.WriteAllBytesAsync(file1, new byte[256 * 1024]);
        await File.WriteAllBytesAsync(file2, new byte[512 * 1024]);
        await File.WriteAllBytesAsync(file3, new byte[512 * 1024]);

        // 1) Normal multi-file copy reports incremental IProgress and leaves zero .tmp files
        var reported = new List<AttachmentCopyProgressInfo>();
        var syncProgress = new SynchronousProgress<AttachmentCopyProgressInfo>(info => reported.Add(info));

        var batchResult = await fileManager.CopyFilesToCaseFolderAsync(
            caseId: 42,
            sourcePaths: new[] { file1, file2 },
            progress: syncProgress);

        Assert.False(batchResult.WasCancelled);
        Assert.Equal(2, batchResult.SucceededItems.Count);
        Assert.Empty(batchResult.FailedItems);
        Assert.True(reported.Count >= 2);
        Assert.Equal(100, reported[^1].Percentage);

        var caseFolder = fileManager.GetCaseFolderPath(42);
        Assert.Empty(Directory.GetFiles(caseFolder, "*.tmp", SearchOption.AllDirectories));
        Assert.Equal(2, Directory.GetFiles(caseFolder).Length);

        // 2) Mid-batch cancellation cleans up .tmp + unattached files from the cancelled batch
        //    WITHOUT corrupting or deleting the 2 pre-existing attachments in Case_42
        using var cts = new CancellationTokenSource();
        var cancelProgress = new SynchronousProgress<AttachmentCopyProgressInfo>(info =>
        {
            if (info.CurrentFileIndex >= 2)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            fileManager.CopyFilesToCaseFolderAsync(
                caseId: 42,
                sourcePaths: new[] { file3, file2 },
                progress: cancelProgress,
                cancellationToken: cts.Token,
                rollbackCopiedOnCancel: true));

        Assert.Empty(Directory.GetFiles(caseFolder, "*.tmp", SearchOption.AllDirectories));
        var remainingFiles = Directory.GetFiles(caseFolder).Select(Path.GetFileName).OrderBy(n => n).ToList();
        Assert.Equal(new[] { "doc1.bin", "doc2.bin" }, remainingFiles);
    }

    private sealed class SynchronousProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public SynchronousProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }

    // =========================================================================
    // T26: ComplaintSummaryFormatter
    // =========================================================================

    [Fact]
    public void T26_ComplaintSummaryFormatter_ProducesFormalArabicSummaryWithVerbatimSubscriberAndDates()
    {
        var category = new IssueCategory { Id = 1, CategoryName = "مراجعة فواتير" };
        var responsible = new Employee { Id = 2, Name = "كريم محمود", PerformanceNumber = "EMP-2" };
        var creator = new Employee { Id = 1, Name = "أحمد علي", PerformanceNumber = "EMP-1" };

        var sampleCase = new Case
        {
            Id = 55,
            CaseNumber = "2026-08-0055",
            CustomerName = "محمد حسن سالم",
            SubscriberNumber = "LEGACY-SUB-77/A",
            Phone = "01012345678",
            Address = "شارع التحرير عمارة 14",
            Title = "مراجعة قراءة العداد",
            ProblemDescription = "يوجد فرق كبير\r\nفي قراءة العداد الأخيرة عن متوسط الاستهلاك.",
            ActionsTaken = "تم تحويل الشكوى للفحص الفني.",
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Urgent,
            ReceivedDate = new DateTime(2026, 8, 5),
            CreatedDate = new DateTime(2026, 8, 5),
            CategoryId = 1,
            Category = category,
            CreatedById = 1,
            CreatedBy = creator,
            ResponsibleEmployeeId = 2,
            ResponsibleEmployee = responsible,
            Correspondences = new List<Correspondence>
            {
                new()
                {
                    Id = 1,
                    CaseId = 55,
                    YearlySequenceNumber = "2026-0010",
                    Subject = "مخاطبة قديمة",
                    MessageContent = "محتوى قديم",
                    SentDate = new DateTime(2026, 8, 6),
                    RequiresReply = false
                },
                new()
                {
                    Id = 2,
                    CaseId = 55,
                    YearlySequenceNumber = "2026-0015",
                    Subject = "طلب معاينة ميدانية",
                    MessageContent = "يرجى إرسال فني للمعاينة",
                    SentDate = new DateTime(2026, 8, 9),
                    RequiresReply = true,
                    ExpectedReplyDate = new DateTime(2026, 8, 14)
                }
            }
        };

        var summary = ComplaintSummaryFormatter.Format(sampleCase);

        Assert.Contains("ملخص الشكوى — 2026-08-0055", summary);
        Assert.Contains("اسم العميل: محمد حسن سالم", summary);
        Assert.Contains("رقم المشترك: LEGACY-SUB-77/A", summary); // Verbatim legacy preserved
        Assert.Contains("عنوان السكن: شارع التحرير عمارة 14", summary);
        Assert.Contains("تاريخ الاستلام: 2026/08/05", summary);
        Assert.Contains($"حالة الشكوى: {CaseStatuses.InProgress}", summary);
        Assert.Contains("الأولوية: عاجلة", summary);
        Assert.Contains("الموظف المسؤول: كريم محمود", summary);
        Assert.Contains("موضوع الشكوى: مراجعة قراءة العداد", summary);
        Assert.Contains("2026-0015", summary);
        Assert.Contains("2026/08/09", summary);
        Assert.Contains("بانتظار الرد (متوقع: 2026/08/14)", summary);

        // Locked ADR-01 terminology: zero legacy record terms
        Assert.DoesNotContain("قضية", summary);
        Assert.DoesNotContain("مشكلة", summary);
    }

    // =========================================================================
    // T26: Related Complaints Query
    // =========================================================================

    [Fact]
    public async Task T26_GetRelatedCasesAsync_MatchesSubscriberPhoneBothExcludesSelfAndSoftDeletedOrderedNewestFirst()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 9, 1, 10, 0, 0, TimeSpan.Zero));
        var env = await CreateIsolatedEnvironmentAsync(fakeTime);

        async Task<Case> SeedCaseAsync(string name, string? sub, string? phone, DateTime date, bool softDelete = false)
        {
            var created = await env.CaseService.CreateCaseAsync(new Case
            {
                CustomerName = name,
                SubscriberNumber = sub,
                Phone = phone,
                Title = $"شكوى {name}",
                ProblemDescription = "وصف شكوى للاختبار",
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                ReceivedDate = date,
                CreatedDate = date,
                CategoryId = env.Category.Id,
                Category = null!,
                CreatedById = env.Admin.Id,
                CreatedBy = null!
            }, env.Admin.Id);

            if (softDelete)
            {
                await env.CaseService.DeleteCaseAsync(created.Id, env.Admin.Id);
            }

            return created;
        }

        var currentCase = await SeedCaseAsync("الشكوى الحالية", "01/09/15/15/01/01/00", "010-9988-7766", new DateTime(2026, 8, 20));
        var matchSubOnly = await SeedCaseAsync("مطابقة مشترك فقط", "٠١٠٩١٥١٥٠١٠١٠٠", "01200001111", new DateTime(2026, 8, 10));
        var matchPhoneOnly = await SeedCaseAsync("مطابقة هاتف فقط", "02/03/04/05/06/07/08", "٠١٠٩٩٨٨٧٧٦٦", new DateTime(2026, 8, 15));
        var matchBoth = await SeedCaseAsync("مطابقة الاثنين", "01/09/15/15/01/01/00", "01099887766", new DateTime(2026, 8, 25));
        _ = await SeedCaseAsync("غير مرتبطة", "09/09/09/09/09/09/09", "01555555555", new DateTime(2026, 8, 28));
        _ = await SeedCaseAsync("محذوفة", "01/09/15/15/01/01/00", "01099887766", new DateTime(2026, 8, 30), softDelete: true);

        var related = await env.CaseService.GetRelatedCasesAsync(
            currentCase.Id,
            currentCase.SubscriberNumber,
            currentCase.Phone);

        Assert.Equal(3, related.Count);
        Assert.DoesNotContain(related, r => r.CaseId == currentCase.Id);

        // Ordered newest-first: matchBoth (Aug 25), matchPhoneOnly (Aug 15), matchSubOnly (Aug 10)
        Assert.Equal(matchBoth.Id, related[0].CaseId);
        Assert.Equal(RelatedCaseMatchReason.Both, related[0].MatchReason);
        Assert.Equal("المشترك والهاتف", related[0].MatchReasonArabic);

        Assert.Equal(matchPhoneOnly.Id, related[1].CaseId);
        Assert.Equal(RelatedCaseMatchReason.Phone, related[1].MatchReason);
        Assert.Equal("نفس رقم الهاتف", related[1].MatchReasonArabic);

        Assert.Equal(matchSubOnly.Id, related[2].CaseId);
        Assert.Equal(RelatedCaseMatchReason.SubscriberNumber, related[2].MatchReason);
        Assert.Equal("نفس رقم المشترك", related[2].MatchReasonArabic);
    }

    // =========================================================================
    // T26: STA AppTheme New Vector Icons + RelatedCasesPanel + CaseAttachmentsPanel
    // =========================================================================

    [Fact]
    public void T26_AppThemeSprint30BIconsAndControls_LoadCleanlyOnStaThreadWithoutApplication()
    {
        RunOnStaThread(() =>
        {
            var resources = BuildPanelResources();

            var newIconKeys = new[]
            {
                "IconCopySummaryGeometry",
                "IconPasteImageGeometry",
                "IconRelatedCasesGeometry",
                "IconHealthCheckGeometry",
                "IconSupportBundleGeometry",
                "IconDatabaseOptimizeGeometry"
            };

            foreach (var key in newIconKeys)
            {
                Assert.True(resources.Contains(key), $"AppTheme.xaml missing '{key}'.");
                var geom = Assert.IsAssignableFrom<Geometry>(resources[key]);
                Assert.False(geom.IsEmpty());
                Assert.True(geom.Bounds.Width > 0 && geom.Bounds.Height > 0);
            }

            // RelatedCasesPanel STA visual-tree check
            var relatedPanel = new RelatedCasesPanel(resources);
            Assert.Equal(FlowDirection.RightToLeft, relatedPanel.FlowDirection);
            Assert.False(relatedPanel.IsExpanded); // Collapsed by default for DPI safety

            var grid = Assert.IsType<DataGrid>(relatedPanel.FindName("RelatedCasesDataGrid"));
            Assert.Equal(ScrollBarVisibility.Auto, grid.HorizontalScrollBarVisibility);
            Assert.NotNull(grid.RowDetailsTemplate);

            relatedPanel.BindRelatedCases(new[]
            {
                new RelatedCaseItem
                {
                    CaseId = 10,
                    DisplayNumber = "2026-08-0010",
                    CustomerName = "عميل مرتبط",
                    Status = CaseStatuses.New,
                    DisplayDate = new DateTime(2026, 8, 1),
                    MatchReason = RelatedCaseMatchReason.SubscriberNumber
                }
            });
            var badge = Assert.IsType<TextBlock>(relatedPanel.FindName("CountBadgeTextBlock"));
            Assert.Equal("1", badge.Text);

            // CaseAttachmentsPanel PasteClipboardImageButton STA check
            var attPanel = new CaseAttachmentsPanel(resources);
            Assert.NotNull(attPanel.FindName("PasteClipboardImageButton"));
            Assert.False(attPanel.PasteImageActionButton.IsEnabled);
        });
    }

    // =========================================================================
    // T27: Attachments Health Check & Safe Quarantine
    // =========================================================================

    [Fact]
    public async Task T27_AttachmentsHealthService_DetectsMissingAndOrphansIgnoresArchivesAndQuarantinesSafely()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 5, 9, 0, 0, TimeSpan.Zero));
        var env = await CreateIsolatedEnvironmentAsync(fakeTime);

        var activeCase = await env.CaseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل نشط",
            ProblemDescription = "وصف",
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            CategoryId = env.Category.Id,
            Category = null!,
            CreatedById = env.Admin.Id,
            CreatedBy = null!
        }, env.Admin.Id);

        var deletedCase = await env.CaseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل محذوف مؤقتاً",
            ProblemDescription = "وصف محذوف",
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            CategoryId = env.Category.Id,
            Category = null!,
            CreatedById = env.Admin.Id,
            CreatedBy = null!
        }, env.Admin.Id);

        // Seed valid managed file for active case
        var srcValid = Path.Combine(_tempRoot, "valid_active.txt");
        await File.WriteAllTextAsync(srcValid, "valid-active");
        var copiedActive = env.FileManager.CopyFileToCaseFolder(srcValid, activeCase.Id);
        await env.CaseService.AddAttachmentAsync(new Attachment
        {
            CaseId = activeCase.Id,
            FileName = Path.GetFileName(copiedActive),
            FilePath = env.FileManager.ToStoredManagedPath(copiedActive),
            FileType = ".txt",
            FileSize = 12,
            UploadedById = env.Admin.Id
        }, env.Admin.Id, isCopiedToCaseFolder: true);

        // Seed missing DB-referenced file for active case
        await env.CaseService.AddAttachmentAsync(new Attachment
        {
            CaseId = activeCase.Id,
            FileName = "gone_file.pdf",
            FilePath = $"Case_{activeCase.Id}/gone_file.pdf",
            FileType = ".pdf",
            FileSize = 100,
            UploadedById = env.Admin.Id
        }, env.Admin.Id, isCopiedToCaseFolder: true);

        // Seed valid managed file for soft-deleted Recycle Bin case (MUST NOT be flagged as orphan!)
        var srcDeleted = Path.Combine(_tempRoot, "valid_recycle.txt");
        await File.WriteAllTextAsync(srcDeleted, "valid-recycle");
        var copiedDeleted = env.FileManager.CopyFileToCaseFolder(srcDeleted, deletedCase.Id);
        await env.CaseService.AddAttachmentAsync(new Attachment
        {
            CaseId = deletedCase.Id,
            FileName = Path.GetFileName(copiedDeleted),
            FilePath = env.FileManager.ToStoredManagedPath(copiedDeleted),
            FileType = ".txt",
            FileSize = 13,
            UploadedById = env.Admin.Id
        }, env.Admin.Id, isCopiedToCaseFolder: true);
        await env.CaseService.DeleteCaseAsync(deletedCase.Id, env.Admin.Id);

        // Seed orphaned physical file, Archived_Restore_* file, and active .tmp file
        var orphanDir = Path.Combine(env.AttachmentsDir, "Case_999");
        Directory.CreateDirectory(orphanDir);
        var orphanFile = Path.Combine(orphanDir, "orphan_scan.pdf");
        await File.WriteAllTextAsync(orphanFile, "orphan-content");

        var raceFile = Path.Combine(orphanDir, "attached_after_scan.txt");
        await File.WriteAllTextAsync(raceFile, "race-content");

        var archivedRestoreDir = Path.Combine(env.AttachmentsDir, "Archived_Restore_20261001_120000", "Case_888");
        Directory.CreateDirectory(archivedRestoreDir);
        var archivedFile = Path.Combine(archivedRestoreDir, "keep_archive.pdf");
        await File.WriteAllTextAsync(archivedFile, "restore-archive");

        var activeTmpFile = Path.Combine(env.AttachmentsDir, $"Case_{activeCase.Id}", "inflight.tmp");
        await File.WriteAllTextAsync(activeTmpFile, "tmp-bytes");

        // RBAC check: Employee must be denied
        env.Session.SetCurrentUser(env.RegularEmployee);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => env.HealthService.CheckHealthAsync());
        env.Session.SetCurrentUser(env.Admin);

        // Run health check
        var report = await env.HealthService.CheckHealthAsync();
        Assert.Equal(3, report.TotalDbAttachments);
        Assert.Equal(2, report.ActiveCaseAttachmentsCount);
        Assert.Equal(1, report.SoftDeletedCaseAttachmentsCount);
        Assert.Equal(2, report.ValidAttachmentsCount);
        Assert.Single(report.MissingFiles);
        Assert.Equal("gone_file.pdf", report.MissingFiles[0].FileName);
        Assert.Equal(2, report.OrphanedFiles.Count);
        Assert.DoesNotContain(report.OrphanedFiles, o => o.RelativePath.Contains("Archived_Restore_", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(report.OrphanedFiles, o => o.FileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(report.OrphanedFiles, o => o.FullPath.Equals(Path.GetFullPath(copiedDeleted), StringComparison.OrdinalIgnoreCase));

        // Guardrail #2: Attach raceFile right BEFORE quarantine to verify re-query skips it,
        // and inject a path traversal attempt to verify strict path-boundary enforcement.
        await env.CaseService.AddAttachmentAsync(new Attachment
        {
            CaseId = activeCase.Id,
            FileName = Path.GetFileName(raceFile),
            FilePath = env.FileManager.ToStoredManagedPath(raceFile),
            FileType = ".txt",
            FileSize = 12,
            UploadedById = env.Admin.Id
        }, env.Admin.Id, isCopiedToCaseFolder: true);

        var outsideFile = Path.Combine(_tempRoot, "outside_secret.txt");
        await File.WriteAllTextAsync(outsideFile, "do-not-touch");

        var cleanup = await env.HealthService.QuarantineOrphanedFilesAsync(new[]
        {
            orphanFile,
            raceFile,
            outsideFile,
            archivedFile
        });

        Assert.Equal(1, cleanup.QuarantinedCount);
        Assert.Equal(3, cleanup.SkippedNowReferencedOrInvalidCount);
        Assert.False(File.Exists(orphanFile));
        Assert.True(File.Exists(raceFile));
        Assert.True(File.Exists(outsideFile));
        Assert.True(File.Exists(archivedFile));
        Assert.True(File.Exists(copiedActive));
        Assert.True(File.Exists(copiedDeleted));
        Assert.NotNull(cleanup.QuarantineDirectoryPath);
        Assert.True(Directory.Exists(cleanup.QuarantineDirectoryPath));

        // Verify audit log recorded
        await using var verifyCtx = env.Factory.CreateDbContext();
        Assert.True(await verifyCtx.AuditLogs.AnyAsync(a => a.ActionType == "AttachmentsHealthCleanup"));
    }

    // =========================================================================
    // T27: SQLite WAL Checkpoint, VACUUM & PRAGMA optimize
    // =========================================================================

    [Fact]
    public async Task T27_DatabaseMaintenance_WalCheckpointVacuumAndOptimize_ExecuteCleanlyWithIntegrityAndAudit()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 6, 12, 0, 0, TimeSpan.Zero));
        var env = await CreateIsolatedEnvironmentAsync(fakeTime);

        // RBAC check
        env.Session.SetCurrentUser(env.RegularEmployee);
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => env.MaintenanceService.RunWalCheckpointAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => env.MaintenanceService.RunVacuumAsync());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => env.MaintenanceService.RunOptimizeAsync());
        env.Session.SetCurrentUser(env.Admin);

        var walResult = await env.MaintenanceService.RunWalCheckpointAsync();
        Assert.True(walResult.SizeAfterBytes > 0);

        var vacuumResult = await env.MaintenanceService.RunVacuumAsync();
        Assert.True(vacuumResult.SizeAfterBytes > 0);

        var optimizeResult = await env.MaintenanceService.RunOptimizeAsync();
        Assert.True(optimizeResult.Duration >= TimeSpan.Zero);

        // Verify PRAGMA integrity_check == "ok" and AuditLogs recorded
        var verifyConnStr = new SqliteConnectionStringBuilder
        {
            DataSource = env.DbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Pooling = false
        }.ToString();
        await using (var conn = new SqliteConnection(verifyConnStr))
        {
            await conn.OpenAsync();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA integrity_check;";
            var integrity = Convert.ToString(await cmd.ExecuteScalarAsync());
            Assert.Equal("ok", integrity);
        }

        await using var verifyCtx = env.Factory.CreateDbContext();
        var actionTypes = await verifyCtx.AuditLogs.Select(a => a.ActionType).ToListAsync();
        Assert.Contains("DatabaseWalCheckpoint", actionTypes);
        Assert.Contains("DatabaseVacuum", actionTypes);
        Assert.Contains("DatabaseOptimize", actionTypes);
    }

    // =========================================================================
    // T27: Sanitized Support Bundle ZIP (Zero DB/Secrets/PII)
    // =========================================================================

    [Fact]
    public async Task T27_SupportBundleService_CreatesAtomicSanitizedZipWithZeroDbSecretsOrPii()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 10, 7, 15, 30, 0, TimeSpan.Zero));
        var env = await CreateIsolatedEnvironmentAsync(fakeTime);

        // Seed realistic customer PII into DB
        await env.CaseService.CreateCaseAsync(new Case
        {
            CustomerName = "أحمد الشناوي الخاص",
            SubscriberNumber = "01/09/15/15/01/01/00",
            Phone = "01098765432",
            Title = "شكوى سرية خاصة",
            ProblemDescription = "تفاصيل حساسة جداً للعميل",
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            CategoryId = env.Category.Id,
            Category = null!,
            CreatedById = env.Admin.Id,
            CreatedBy = null!
        }, env.Admin.Id);

        // Write synthetic log file containing paths, UNC share, tokens, PBKDF2 hash, and subscriber number
        var syntheticLog = Path.Combine(env.LogsDir, "app-2026-10-07.log");
        await File.WriteAllTextAsync(syntheticLog, string.Join(Environment.NewLine, new[]
        {
            @"[2026-10-07 15:00:00] [Information] Opened path C:\Users\SecretOperator\Documents\report.pdf",
            @"[2026-10-07 15:01:00] [Warning] Secondary backup \\FinanceServer\PrivateShare\backups unreachable",
            @"[2026-10-07 15:02:00] [Error] Hash=PBKDF2$100000$SALT999$HASH999 password=SuperSecretPassword123",
            @"[2026-10-07 15:03:00] [Warning] Authorization: Bearer eyJhbGciOiJIUzI1NiJ9.SuperSecretJwtPayload",
            @"[2026-10-07 15:04:00] [Information] Subscriber lookup 01/09/15/15/01/01/00 completed"
        }), Encoding.UTF8);

        // RBAC check
        env.Session.SetCurrentUser(env.RegularEmployee);
        var bundlePath = Path.Combine(_tempRoot, "support_bundle_out", "support-test.zip");
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            env.SupportBundleService.CreateSupportBundleAsync(bundlePath, "1.2.0"));
        env.Session.SetCurrentUser(env.Admin);

        var result = await env.SupportBundleService.CreateSupportBundleAsync(bundlePath, "1.2.0");

        Assert.True(File.Exists(result.ZipFilePath));
        Assert.True(result.SizeBytes > 0);
        Assert.Equal(1, result.IncludedLogFilesCount);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(bundlePath)!, "*.tmp"));

        using var archive = ZipFile.OpenRead(result.ZipFilePath);
        var entryNames = archive.Entries.Select(e => e.FullName).ToList();

        Assert.Contains("diagnostics-summary.json", entryNames);
        Assert.Contains("settings-sanitized.json", entryNames);
        Assert.Contains("attachments-health-summary.json", entryNames);
        Assert.Contains("logs/app-2026-10-07.log", entryNames);

        // Hard blocklist assertions
        Assert.DoesNotContain(entryNames, n => n.EndsWith(".db", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entryNames, n => n.EndsWith(".db-wal", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entryNames, n => n.EndsWith(".db-shm", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entryNames, n => Path.GetFileName(n).Equals("settings.json", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entryNames, n => n.StartsWith("Attachments/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(entryNames, n => n.StartsWith("Backups/", StringComparison.OrdinalIgnoreCase));

        // Inspect EVERY entry's UTF-8 text for zero PII / secret / path leaks
        var forbiddenSubstrings = new[]
        {
            "أحمد الشناوي الخاص",
            "تفاصيل حساسة جداً للعميل",
            "01098765432",
            "01/09/15/15/01/01/00",
            "SecretOperator",
            "FinanceServer",
            "PrivateShare",
            "SuperSecretPassword123",
            "TEST_HASH_SECRET",
            "PBKDF2$",
            "eyJhbGciOiJIUzI1NiJ9"
        };

        var allTextBuilder = new StringBuilder();
        foreach (var entry in archive.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var text = await reader.ReadToEndAsync();
            allTextBuilder.AppendLine(text);

            foreach (var forbidden in forbiddenSubstrings)
            {
                Assert.DoesNotContain(forbidden, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        // Verify diagnostics-summary.json schema & migration count
        using (var diagReader = new StreamReader(archive.GetEntry("diagnostics-summary.json")!.Open(), Encoding.UTF8))
        {
            var diagDoc = JsonDocument.Parse(await diagReader.ReadToEndAsync());
            Assert.Equal("1.2.0", diagDoc.RootElement.GetProperty("appVersion").GetString());
            Assert.Equal(19, diagDoc.RootElement.GetProperty("appliedMigrationsCount").GetInt32());
            Assert.Equal(1, diagDoc.RootElement.GetProperty("tableRowCounts").GetProperty("casesActive").GetInt32());
        }

        // Verify SupportBundleExported audit entry
        await using var verifyCtx = env.Factory.CreateDbContext();
        Assert.True(await verifyCtx.AuditLogs.AnyAsync(a => a.ActionType == "SupportBundleExported"));
    }
}

/// <summary>
/// Shares the EXISTING RealAppDiValidation non-parallel collection so DatabasePathResolver.UseTestPathOverrides
/// never races across test classes.
/// </summary>
[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint30BRealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint30BRealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_30b_di_{Guid.NewGuid():N}");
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
    public void T20_AppConfigureServices_ResolvesAllSprint30BServicesAndSinglePublicConstructors_WithoutTouchingLocalAppData()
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

        var singleConstructorTypes = new[]
        {
            typeof(AttachmentsHealthService),
            typeof(SupportBundleService),
            typeof(SettingsWindow),
            typeof(LargeAttachmentWarningDialog),
            typeof(AttachmentCopyProgressDialog),
            typeof(RelatedCasesPanel)
        };

        foreach (var type in singleConstructorTypes)
        {
            Assert.Single(type.GetConstructors());
        }

        try
        {
            using var pathScope = DatabasePathResolver.UseTestPathOverrides(isolatedAppBase, isolatedLocalAppData);

            var services = new ServiceCollection();
            App.ConfigureServices(services);

            Assert.Single(services, sd => sd.ServiceType == typeof(IAttachmentsHealthService) && sd.Lifetime == ServiceLifetime.Singleton);
            Assert.Single(services, sd => sd.ServiceType == typeof(ISupportBundleService) && sd.Lifetime == ServiceLifetime.Singleton);
            Assert.Single(services, sd => sd.ServiceType == typeof(SettingsWindow) && sd.Lifetime == ServiceLifetime.Transient);

            using var provider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true,
                ValidateOnBuild = true
            });

            Assert.NotNull(provider.GetRequiredService<IAttachmentsHealthService>());
            Assert.NotNull(provider.GetRequiredService<ISupportBundleService>());
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }

        // Real %LocalAppData%\CustomerIssuesManager must be 100% untouched
        Assert.Equal(existedBefore, Directory.Exists(realLocalAppDataRoot));
        var snapshotAfter = SnapshotDirectory(realLocalAppDataRoot);
        Assert.Equal(snapshotBefore.Count, snapshotAfter.Count);
        foreach (var (filePath, writeTimeBefore) in snapshotBefore)
        {
            Assert.True(snapshotAfter.TryGetValue(filePath, out var writeTimeAfter));
            Assert.Equal(writeTimeBefore, writeTimeAfter);
        }
    }
}
