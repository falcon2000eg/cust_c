using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

[Collection(RealAppDiValidationCollection.Name)]
public class PreV2WaveB2CoreTests : IDisposable
{
    private readonly string _tempRoot;

    public PreV2WaveB2CoreTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"PreV2WaveB2CoreTests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort cleanup
            }
        }
    }

    [Fact]
    public void AUD003_GetDefaultDatabasePath_DriveRoot_PreservesDriveRootSeparator()
    {
        var originalCwd = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = _tempRoot;

            var driveRoot = Path.GetPathRoot(_tempRoot)!;
            var expected = Path.Combine(driveRoot, DatabasePathResolver.DefaultDatabaseFileName);

            var resolved = DatabasePathResolver.GetDefaultDatabasePath(driveRoot);

            Assert.Equal(expected, resolved, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain(_tempRoot, resolved, StringComparison.OrdinalIgnoreCase);

            var relative = DatabasePathResolver.ToPortableRelativePathIfUnderBase(
                Path.Combine(driveRoot, "Attachments", "Case_1", "file.pdf"),
                driveRoot);
            Assert.Equal("Attachments/Case_1/file.pdf", relative);
        }
        finally
        {
            Environment.CurrentDirectory = originalCwd;
        }
    }

    [Fact]
    public void AUD004_ResolveDatabasePath_EnforcesFullyQualifiedAndPreservesUncAndMemoryAndOptions()
    {
        var baseDir = Path.Combine(_tempRoot, "PortableApp");
        Directory.CreateDirectory(baseDir);

        // Rooted-relative path must stay contained inside baseDir (not escape to C:\CustomerIssues.db)
        var rootedRelative = DatabasePathResolver.ResolveDatabasePath(@"\CustomerIssues.db", baseDir);
        Assert.Equal(Path.Combine(baseDir, "CustomerIssues.db"), rootedRelative, StringComparer.OrdinalIgnoreCase);

        // Drive-relative path (e.g. C:custom.db) must stay contained inside baseDir
        var driveLetter = Path.GetPathRoot(baseDir)![0];
        var driveRelative = DatabasePathResolver.ResolveDatabasePath($"{driveLetter}:custom.db", baseDir);
        Assert.Equal(Path.Combine(baseDir, "custom.db"), driveRelative, StringComparer.OrdinalIgnoreCase);

        // UNC network paths must be preserved verbatim
        var uncPath = @"\\fileserver\share\CustomerIssues.db";
        var resolvedUnc = DatabasePathResolver.ResolveDatabasePath(uncPath, baseDir);
        Assert.Equal(uncPath, resolvedUnc, StringComparer.OrdinalIgnoreCase);

        // Malformed path with invalid characters must fall back safely instead of throwing
        var malformed = DatabasePathResolver.ResolveDatabasePath("bad\0path.db", baseDir);
        Assert.Equal(Path.Combine(baseDir, DatabasePathResolver.DefaultDatabaseFileName), malformed, StringComparer.OrdinalIgnoreCase);

        // :memory: and extra connection string options must be preserved
        Assert.Equal(":memory:", DatabasePathResolver.ResolveDatabasePath(":memory:", baseDir));
        var memConn = DatabasePathResolver.BuildConnectionString("DataSource=:memory:;Cache=Shared");
        Assert.Contains(":memory:", memConn, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Cache=Shared", memConn, StringComparison.OrdinalIgnoreCase);
    }

    private DbContextOptions<AppDbContext> CreateIsolatedSqliteOptions(string dbFileName, out string dbPath)
    {
        dbPath = Path.Combine(_tempRoot, dbFileName);
        var connStr = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
        return new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connStr)
            .Options;
    }

    [Fact]
    public async Task AUD007_LegacyNonNumericAndArabicDigitLastMeterReading_MaterializesSafelyWithZeroPendingModelChanges()
    {
        var options = CreateIsolatedSqliteOptions("aud007.db", out var dbPath);
        await using (var initCtx = new AppDbContext(options))
        {
            await initCtx.Database.MigrateAsync();
            Assert.False(initCtx.Database.HasPendingModelChanges());

            var emp = new Employee { Name = "موظف اختبار", PerformanceNumber = "EMP-007", Role = EmployeeRoles.Admin, IsActive = true };
            var cat = new IssueCategory { CategoryName = "تصنيف اختبار", IsActive = true };
            initCtx.Employees.Add(emp);
            initCtx.IssueCategories.Add(cat);
            await initCtx.SaveChangesAsync();

            var c1 = new Case
            {
                CustomerName = "عميل قديم نصي",
                CategoryId = cat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedById = emp.Id,
                CreatedBy = null!,
                LastMeterReading = 123.45m
            };
            var c2 = new Case
            {
                CustomerName = "عميل أرقام عربية",
                CategoryId = cat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedById = emp.Id,
                CreatedBy = null!,
                LastMeterReading = 50m
            };
            initCtx.Cases.AddRange(c1, c2);
            await initCtx.SaveChangesAsync();

            // Inject legacy non-numeric text and Eastern Arabic digits directly into SQLite TEXT column
            await initCtx.Database.ExecuteSqlRawAsync(
                "UPDATE Cases SET LastMeterReading = 'غير متاح' WHERE Id = {0}", c1.Id);
            await initCtx.Database.ExecuteSqlRawAsync(
                "UPDATE Cases SET LastMeterReading = '١٢٥.٥٠' WHERE Id = {0}", c2.Id);
        }

        await using (var readCtx = new AppDbContext(options))
        {
            var cases = await readCtx.Cases.AsNoTracking().OrderBy(c => c.Id).ToListAsync();
            Assert.Equal(2, cases.Count);
            Assert.Null(cases[0].LastMeterReading);
            Assert.Equal(125.50m, cases[1].LastMeterReading);
        }
    }

    [Fact]
    public void AUD008_EmployeeLockoutAndCorrespondenceOverdue_HandleLocalKindAndInjectableReferenceTime()
    {
        // A Local DateTime 1 minute in the past must NOT report locked out even on UTC+N machines
        var pastLocal = DateTime.SpecifyKind(DateTime.Now.AddMinutes(-1), DateTimeKind.Local);
        var employee = new Employee
        {
            Name = "موظف",
            PerformanceNumber = "EMP-008",
            LockoutEndUtc = pastLocal
        };
        Assert.False(employee.IsCurrentlyLockedOut);

        var fixedUtc = new DateTime(2027, 1, 2, 10, 0, 0, DateTimeKind.Utc);
        employee.LockoutEndUtc = new DateTime(2027, 1, 2, 10, 5, 0, DateTimeKind.Utc);
        Assert.True(employee.IsLockedOutAt(fixedUtc));
        Assert.False(employee.IsLockedOutAt(fixedUtc.AddMinutes(6)));

        var corr = new Correspondence
        {
            CaseId = 1,
            Sender = "جهة",
            MessageContent = "محتوى",
            RequiresReply = true,
            ExpectedReplyDate = new DateTime(2027, 1, 10)
        };
        Assert.False(corr.IsExpectedReplyOverdueOn(new DateTime(2027, 1, 10)));
        Assert.True(corr.IsExpectedReplyOverdueOn(new DateTime(2027, 1, 11)));
    }

    private sealed class SimpleDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;
        public SimpleDbContextFactory(DbContextOptions<AppDbContext> options) => _options = options;
        public AppDbContext CreateDbContext() => new AppDbContext(_options);
    }

    [Fact]
    public async Task AUD014_SupportBundle_RedactsAppPbkdf2HashAndIncludesAllV2TableCounts()
    {
        var rawLog = "Error hashing user credential: v1$PBKDF2-SHA256$600000$c2FsdA==$aGFzaA== end";
        var sanitized = SupportBundleSanitizer.SanitizeLogText(rawLog);
        Assert.DoesNotContain("PBKDF2-SHA256", sanitized, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("c2FsdA==", sanitized, StringComparison.Ordinal);
        Assert.Contains("[REDACTED_HASH]", sanitized, StringComparison.Ordinal);

        var options = CreateIsolatedSqliteOptions("aud014.db", out var dbPath);
        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync();
        }

        var factory = new SimpleDbContextFactory(options);
        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee { Id = 1, Name = "مدير النظام", PerformanceNumber = "1", Role = EmployeeRoles.Admin, IsActive = true });

        var isolatedApp = Path.Combine(_tempRoot, "aud014_app");
        var isolatedLocal = Path.Combine(_tempRoot, "aud014_local");
        Directory.CreateDirectory(isolatedApp);
        Directory.CreateDirectory(isolatedLocal);
        using var scope = DatabasePathResolver.UseTestPathOverrides(isolatedApp, isolatedLocal);

        var settingsPath = Path.Combine(isolatedLocal, "CustomerIssuesManager", "settings.json");
        var settings = new SettingsService(settingsPath, session);
        settings.SetDatabasePath(dbPath);
        var fileManager = new FileManagerService(settings, session);
        var health = new AttachmentsHealthService(factory, fileManager, session);
        var bundleService = new SupportBundleService(factory, settings, fileManager, health, session);

        var zipPath = Path.Combine(_tempRoot, "support_aud014.zip");
        var result = await bundleService.CreateSupportBundleAsync(zipPath, appVersion: "");
        Assert.True(File.Exists(result.ZipFilePath));

        using var archive = ZipFile.OpenRead(result.ZipFilePath);
        var diagEntry = archive.GetEntry("diagnostics-summary.json");
        Assert.NotNull(diagEntry);
        using var reader = new StreamReader(diagEntry!.Open());
        using var doc = JsonDocument.Parse(await reader.ReadToEndAsync());
        Assert.Equal("2.0.0", doc.RootElement.GetProperty("appVersion").GetString());
        var counts = doc.RootElement.GetProperty("tableRowCounts");
        Assert.True(counts.TryGetProperty("caseActions", out _));
        Assert.True(counts.TryGetProperty("businessActivities", out _));
        Assert.True(counts.TryGetProperty("meterCodes", out _));
        Assert.True(counts.TryGetProperty("meterFaultTypes", out _));
        Assert.True(counts.TryGetProperty("tamperingTypes", out _));
        Assert.True(counts.TryGetProperty("caseMeterFaults", out _));
        Assert.True(counts.TryGetProperty("caseMeterReadingErrors", out _));
        Assert.True(counts.TryGetProperty("caseMeterTamperings", out _));
        Assert.True(counts.TryGetProperty("caseSubscriberTransfers", out _));
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;
        public FixedTimeProvider(DateTime localNow)
        {
            _utcNow = new DateTimeOffset(DateTime.SpecifyKind(localNow, DateTimeKind.Local)).ToUniversalTime();
        }
        public override DateTimeOffset GetUtcNow() => _utcNow;
    }

    [Fact]
    public async Task AUD015_QuickFilterCurrentMonthCountAndMonthGroupKey_UseEffectiveReceivedDate()
    {
        var fixedNow = new DateTime(2027, 1, 15, 10, 0, 0);
        var timeProvider = new FixedTimeProvider(fixedNow);
        var options = CreateIsolatedSqliteOptions("aud015.db", out _);

        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync();
            var emp = new Employee { Name = "موظف", PerformanceNumber = "EMP-015", Role = EmployeeRoles.Admin, IsActive = true };
            var cat = new IssueCategory { CategoryName = "تصنيف", IsActive = true };
            ctx.Employees.Add(emp);
            ctx.IssueCategories.Add(cat);
            await ctx.SaveChangesAsync();

            // Backdated ReceivedDate (Nov 2026) with CreatedDate in Jan 2027 -> must NOT count as current month
            ctx.Cases.Add(new Case
            {
                CustomerName = "شكوى قديمة مستوردة",
                CategoryId = cat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedById = emp.Id,
                CreatedBy = null!,
                ReceivedDate = new DateTime(2026, 11, 15),
                CreatedDate = fixedNow
            });
            // Sentinel ReceivedDate (0001-01-01) with CreatedDate in Jan 2027 -> falls back to CreatedDate -> counts as current month
            ctx.Cases.Add(new Case
            {
                CustomerName = "شكوى تاريخ استلام صفري",
                CategoryId = cat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedById = emp.Id,
                CreatedBy = null!,
                ReceivedDate = DateTime.MinValue,
                CreatedDate = fixedNow
            });
            await ctx.SaveChangesAsync();
        }

        var statsService = new CaseStatisticsService(new SimpleDbContextFactory(options), timeProvider);
        var chipCounts = await statsService.GetQuickFilterChipCountsAsync();
        Assert.Equal(2, chipCounts.TotalCount);
        Assert.Equal(1, chipCounts.CurrentMonthCount);

        Assert.Equal("2026-11", CaseNumberHelper.GetMonthGroupKey(new DateTime(2026, 11, 15), fixedNow));
        Assert.Equal("2027-01", CaseNumberHelper.GetMonthGroupKey(DateTime.MinValue, fixedNow));
    }

    [Fact]
    public async Task AUD016_CaseActionUnassignPerformerAndClockSkewOriginalDateTolerance()
    {
        var options = CreateIsolatedSqliteOptions("aud016.db", out _);
        int caseId;
        int empId;
        int faultTypeId;
        int tamperingTypeId;

        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync();
            var emp = new Employee { Name = "موظف", PerformanceNumber = "EMP-016", Role = EmployeeRoles.Admin, IsActive = true };
            var cat = new IssueCategory { CategoryName = "تصنيف", IsActive = true };
            var ft = new MeterFaultType { Name = "عطل تجريبي", IsActive = true };
            var tt = new TamperingType { Name = "عبث تجريبي", IsActive = true };
            ctx.Employees.Add(emp);
            ctx.IssueCategories.Add(cat);
            ctx.MeterFaultTypes.Add(ft);
            ctx.TamperingTypes.Add(tt);
            await ctx.SaveChangesAsync();

            var c = new Case
            {
                CustomerName = "عميل اختبار",
                CategoryId = cat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedById = emp.Id,
                CreatedBy = null!
            };
            ctx.Cases.Add(c);
            await ctx.SaveChangesAsync();

            caseId = c.Id;
            empId = emp.Id;
            faultTypeId = ft.Id;
            tamperingTypeId = tt.Id;
        }

        var factory = new SimpleDbContextFactory(options);
        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee { Id = empId, Name = "موظف", PerformanceNumber = "EMP-016", Role = EmployeeRoles.Admin, IsActive = true });

        // Create action on 2027-01-10
        var day10 = new FixedTimeProvider(new DateTime(2027, 1, 10, 12, 0, 0));
        var actionSvcDay10 = new CaseActionService(factory, session, timeProvider: day10);
        var createdAction = await actionSvcDay10.AddActionAsync(
            caseId,
            new DateTime(2027, 1, 10),
            CaseActionTypes.Default,
            "ملاحظة أولى",
            performedByEmployeeId: empId);
        Assert.Equal(empId, createdAction.PerformedByEmployeeId);

        // Simulate workstation clock skew backward to 2027-01-09:
        // Unassigning performer (null) AND updating notes while keeping stored ActionDate must succeed!
        var day09 = new FixedTimeProvider(new DateTime(2027, 1, 9, 12, 0, 0));
        var actionSvcDay09 = new CaseActionService(factory, session, timeProvider: day09);
        var updatedAction = await actionSvcDay09.UpdateActionAsync(
            createdAction.Id,
            new DateTime(2027, 1, 10),
            CaseActionTypes.Default,
            "ملاحظة معدلة",
            performedByEmployeeId: null);
        Assert.Null(updatedAction.PerformedByEmployeeId);
        Assert.Equal("ملاحظة معدلة", updatedAction.Notes);

        // Verify Sprint 36-37 technical services also tolerate unchanged stored dates under clock skew
        var faultSvcDay10 = new CaseMeterFaultService(factory, session, timeProvider: day10);
        var fault = await faultSvcDay10.AddFaultAsync(caseId, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = faultTypeId,
            FaultStartDate = new DateTime(2027, 1, 10),
            Notes = "أولي"
        });
        var faultSvcDay09 = new CaseMeterFaultService(factory, session, timeProvider: day09);
        var updatedFault = await faultSvcDay09.UpdateFaultAsync(fault.Id, new SaveCaseMeterFaultRequest
        {
            FaultTypeId = faultTypeId,
            FaultStartDate = new DateTime(2027, 1, 10),
            Notes = "معدل مع انحراف الساعة"
        });
        Assert.Equal("معدل مع انحراف الساعة", updatedFault.Notes);

        var techSvcDay10 = new CaseTechnicalDetailsService(factory, session, timeProvider: day10);
        await techSvcDay10.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
        {
            CaseId = caseId,
            TamperingTypeId = tamperingTypeId,
            DetectedDate = new DateTime(2027, 1, 10),
            Details = "تفاصيل أولية"
        });
        var techSvcDay09 = new CaseTechnicalDetailsService(factory, session, timeProvider: day09);
        var updatedTampering = await techSvcDay09.SaveTamperingAsync(new SaveCaseMeterTamperingRequest
        {
            CaseId = caseId,
            TamperingTypeId = tamperingTypeId,
            DetectedDate = new DateTime(2027, 1, 10),
            Details = "تفاصيل معدلة"
        });
        Assert.Equal("تفاصيل معدلة", updatedTampering.Details);
    }

    [Fact]
    public async Task AUD017_FlexibleReport_SupportsDebtAmountSentinelReceivedDateAndTransferSearch()
    {
        Assert.Contains(
            FlexibleReportFieldCatalog.GetAllFields(),
            f => f.Key == FlexibleReportFieldCatalog.Keys.DebtAmount && f.ArabicHeader == "مبلغ المديونية");

        var options = CreateIsolatedSqliteOptions("aud017.db", out _);
        int empId;
        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync();
            var emp = new Employee { Name = "موظف", PerformanceNumber = "EMP-017", Role = EmployeeRoles.Admin, IsActive = true };
            var cat = new IssueCategory { CategoryName = "تصنيف", IsActive = true };
            ctx.Employees.Add(emp);
            ctx.IssueCategories.Add(cat);
            await ctx.SaveChangesAsync();
            empId = emp.Id;

            var c1 = new Case
            {
                CustomerName = "عميل مديونية",
                CategoryId = cat.Id,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedById = emp.Id,
                CreatedBy = null!,
                ReceivedDate = DateTime.MinValue, // sentinel 0001-01-01 -> should fall back to CreatedDate
                CreatedDate = new DateTime(2027, 1, 10),
                DebtAmount = 1450.75m
            };
            ctx.Cases.Add(c1);
            await ctx.SaveChangesAsync();

            ctx.CaseSubscriberTransfers.Add(new CaseSubscriberTransfer
            {
                CaseId = c1.Id,
                SubscriberNumber = "01/02/03/04/05/06/07",
                PreviousCustomerName = "سالم المنقول منه",
                NewCustomerName = "كريم المنقول إليه",
                TransferDate = new DateTime(2027, 1, 5),
                CreatedDate = new DateTime(2027, 1, 10)
            });
            await ctx.SaveChangesAsync();

            // Clear NormalizedSearchText directly to simulate unbackfilled legacy row
            await ctx.Database.ExecuteSqlRawAsync("UPDATE Cases SET NormalizedSearchText = NULL WHERE Id = {0}", c1.Id);
        }

        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee { Id = empId, Name = "موظف", PerformanceNumber = "EMP-017", Role = EmployeeRoles.Admin, IsActive = true });
        var svc = new FlexibleExcelReportService(new SimpleDbContextFactory(options), session);

        // 1. FromDate = 2027-01-01 must include c1 despite ReceivedDate = 0001-01-01, and format DebtAmount
        var preview = await svc.PreviewReportAsync(new FlexibleExcelReportRequest
        {
            Filters = new FlexibleReportFilterCriteria { FromDate = new DateTime(2027, 1, 1) },
            SelectedFieldKeys = new[] { FlexibleReportFieldCatalog.Keys.CustomerName, FlexibleReportFieldCatalog.Keys.DebtAmount }
        });
        Assert.Equal(1, preview.TotalMatchingCases);
        Assert.Equal("1450.75", preview.Rows[0][1]);

        // 2. SearchText must match unbackfilled row by CustomerName AND by Transfer PreviousCustomerName
        var byUnbackfilled = await svc.PreviewReportAsync(new FlexibleExcelReportRequest
        {
            Filters = new FlexibleReportFilterCriteria { SearchText = "عميل مديونية" },
            SelectedFieldKeys = new[] { FlexibleReportFieldCatalog.Keys.CustomerName }
        });
        Assert.Equal(1, byUnbackfilled.TotalMatchingCases);

        var byTransferPrev = await svc.PreviewReportAsync(new FlexibleExcelReportRequest
        {
            Filters = new FlexibleReportFilterCriteria { SearchText = "سالم المنقول منه" },
            SelectedFieldKeys = new[] { FlexibleReportFieldCatalog.Keys.CustomerName }
        });
        Assert.Equal(1, byTransferPrev.TotalMatchingCases);
    }

    private class FailingAttachmentCaseServiceProxy : System.Reflection.DispatchProxy
    {
        protected override object? Invoke(System.Reflection.MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(ICaseService.AddAttachmentAsync))
            {
                return Task.FromException<Attachment>(new IOException("Simulated attachment DB write failure"));
            }

            if (targetMethod?.Name == nameof(ICaseService.LogSystemAuditAsync))
            {
                return Task.CompletedTask;
            }

            throw new NotImplementedException(targetMethod?.Name);
        }
    }

    [Fact]
    public async Task AUD018_WordTemplateService_CleansUpCopiedFileAndReturnsPartialWarningOnAttachmentFailure()
    {
        var options = CreateIsolatedSqliteOptions("aud018.db", out _);
        int empId;
        Case seededCase;
        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync();
            var emp = new Employee { Name = "موظف خطابات", PerformanceNumber = "EMP-018", Role = EmployeeRoles.Admin, IsActive = true };
            var cat = new IssueCategory { CategoryName = "تصنيف خطاب", IsActive = true };
            ctx.Employees.Add(emp);
            ctx.IssueCategories.Add(cat);
            await ctx.SaveChangesAsync();
            empId = emp.Id;

            seededCase = new Case
            {
                CaseNumber = "2027-01-0001",
                CustomerName = "عميل خطاب",
                Title = "موضوع الخطاب",
                CategoryId = cat.Id,
                Category = cat,
                Status = CaseStatuses.New,
                CreatedById = emp.Id,
                CreatedBy = emp
            };
            ctx.Cases.Add(seededCase);
            await ctx.SaveChangesAsync();
        }

        var factory = new SimpleDbContextFactory(options);
        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee { Id = empId, Name = "موظف خطابات", PerformanceNumber = "EMP-018", Role = EmployeeRoles.Admin, IsActive = true });

        var isolatedApp = Path.Combine(_tempRoot, "aud018_app");
        var isolatedLocal = Path.Combine(_tempRoot, "aud018_local");
        var managedAttachments = Path.Combine(_tempRoot, "aud018_attachments");
        Directory.CreateDirectory(isolatedApp);
        Directory.CreateDirectory(isolatedLocal);
        Directory.CreateDirectory(managedAttachments);
        using var scope = DatabasePathResolver.UseTestPathOverrides(isolatedApp, isolatedLocal);

        var fileManager = new FileManagerService(managedAttachments);
        var corrService = new CorrespondenceService(factory, session);
        var failingCaseService = System.Reflection.DispatchProxy.Create<ICaseService, FailingAttachmentCaseServiceProxy>();
        var templateService = new WordTemplateService(failingCaseService, corrService, fileManager, session);

        var templates = templateService.GetAvailableTemplates();
        Assert.NotEmpty(templates);

        var outputDocx = Path.Combine(_tempRoot, "generated_aud018.docx");
        var result = await templateService.GenerateLetterFromTemplateAsync(
            templates[0].FullPath,
            seededCase,
            outputDocx,
            new WordLetterGenerationOptions
            {
                LogAsOutgoingCorrespondence = true,
                AttachToComplaint = true
            });

        Assert.True(File.Exists(result.OutputFilePath));
        Assert.NotNull(result.LoggedCorrespondence);
        Assert.Null(result.AddedAttachment);
        Assert.NotEmpty(result.Warnings);
        Assert.Contains(result.Warnings, w => w.Contains("تعذر إرفاق الخطاب بالشكوى تلقائياً", StringComparison.Ordinal));

        // Verify zero orphaned files left in Case_<id> attachments folder
        var caseFolder = fileManager.GetCaseFolderPath(seededCase.Id);
        if (Directory.Exists(caseFolder))
        {
            Assert.Empty(Directory.GetFiles(caseFolder));
        }
    }

    [Fact]
    public async Task AUD019_PdfWordAndDossierReports_ExcludeSoftDeletedInMemoryCorrespondences()
    {
        var caseWithDeletedCorr = new Case
        {
            Id = 99,
            CaseNumber = "2027-01-0099",
            CustomerName = "عميل اختبار المراسلات",
            Title = "موضوع الاختبار",
            CategoryId = 1,
            Category = new IssueCategory { Id = 1, CategoryName = "تصنيف" },
            Status = CaseStatuses.New,
            CreatedById = 1,
            CreatedBy = new Employee { Id = 1, Name = "موظف", PerformanceNumber = "1" },
            Correspondences = new List<Correspondence>
            {
                new Correspondence
                {
                    Id = 1,
                    CaseId = 99,
                    YearlySequenceNumber = "2027-0001",
                    Sender = "جهة نشطة",
                    MessageContent = "محتوى مراسلة نشطة مرئية",
                    SentDate = new DateTime(2027, 1, 5),
                    IsDeleted = false
                },
                new Correspondence
                {
                    Id = 2,
                    CaseId = 99,
                    YearlySequenceNumber = "2027-0002",
                    Sender = "جهة محذوفة",
                    MessageContent = "SECRET_DELETED_CORRESPONDENCE_MARKER",
                    SentDate = new DateTime(2027, 1, 6),
                    IsDeleted = true
                }
            }
        };

        // 1. Word export must omit deleted correspondence
        var wordService = new WordExportService();
        var docxPath = Path.Combine(_tempRoot, "aud019_card.docx");
        await wordService.ExportCaseCardToWordAsync(caseWithDeletedCorr, docxPath);
        using (var doc = DocumentFormat.OpenXml.Packaging.WordprocessingDocument.Open(docxPath, false))
        {
            var bodyText = doc.MainDocumentPart!.Document!.InnerText;
            Assert.Contains("محتوى مراسلة نشطة مرئية", bodyText, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET_DELETED_CORRESPONDENCE_MARKER", bodyText, StringComparison.Ordinal);
            Assert.DoesNotContain("2027-0002", bodyText, StringComparison.Ordinal);
        }

        // 2. Dossier ZIP must report only 1 active correspondence
        var fileManager = new FileManagerService(Path.Combine(_tempRoot, "aud019_att"));
        var caseServiceProxy = System.Reflection.DispatchProxy.Create<ICaseService, FailingAttachmentCaseServiceProxy>();
        var dossierService = new CaseDossierExportService(caseServiceProxy, wordService, fileManager, new CurrentUserSession());
        var zipPath = Path.Combine(_tempRoot, "aud019_dossier.zip");
        var dossierResult = await dossierService.ExportCaseDossierToZipAsync(caseWithDeletedCorr, zipPath);
        Assert.Equal(1, dossierResult.CorrespondencesCount);

        // 3. PDF single-case & correspondences exports succeed cleanly with filtered list
        var pdfService = new PdfReportService();
        var pdfPath = Path.Combine(_tempRoot, "aud019_case.pdf");
        await pdfService.GenerateSingleCaseReportAsync(caseWithDeletedCorr, pdfPath);
        Assert.True(File.Exists(pdfPath) && new FileInfo(pdfPath).Length > 0);
    }

    [Fact]
    public async Task AUD020_And_AUD021_KpiWildcardFormulasAndAgingUnknownAgeRow_AreAccurate()
    {
        var exportService = new CaseExportService(
            new SimpleDbContextFactory(CreateIsolatedSqliteOptions("aud020.db", out _)));

        var wildcardCat = new IssueCategory { Id = 1, CategoryName = "عدادات *" };
        var normalCat = new IssueCategory { Id = 2, CategoryName = "عدادات منزلية" };
        var emp = new Employee { Id = 1, Name = "موظف <أ>", PerformanceNumber = "1" };

        var cases = new List<Case>
        {
            new Case
            {
                Id = 1,
                CaseNumber = "2027-01-0001",
                CustomerName = "عميل 1",
                CategoryId = 1,
                Category = wildcardCat,
                Status = CaseStatuses.New,
                CreatedById = 1,
                CreatedBy = emp,
                ResponsibleEmployeeId = 1,
                ResponsibleEmployee = emp,
                CreatedDate = DateTime.Today
            },
            new Case
            {
                Id = 2,
                CaseNumber = "2027-01-0002",
                CustomerName = "عميل 2",
                CategoryId = 2,
                Category = normalCat,
                Status = CaseStatuses.New,
                CreatedById = 1,
                CreatedBy = emp,
                CreatedDate = null,
                ReceivedDate = null
            }
        };

        // AUD-020: ClosedXML KPI sheet must use SUMPRODUCT for wildcard/operator labels
        var kpiPath = Path.Combine(_tempRoot, "aud020_kpi.xlsx");
        await exportService.ExportCasesWorkbookWithKpiAsync(cases, kpiPath);
        using (var wb = new ClosedXML.Excel.XLWorkbook(kpiPath))
        {
            var kpiSheet = wb.Worksheet(1);
            var wildcardCell = kpiSheet.CellsUsed().First(c => c.GetString() == "عدادات *");
            var formula = kpiSheet.Cell(wildcardCell.Address.RowNumber, 2).FormulaA1;
            Assert.StartsWith("SUMPRODUCT(", formula, StringComparison.OrdinalIgnoreCase);

            var empCell = kpiSheet.CellsUsed().First(c => c.GetString() == "موظف <أ>");
            var empFormula = kpiSheet.Cell(empCell.Address.RowNumber, 2).FormulaA1;
            Assert.StartsWith("SUMPRODUCT(", empFormula, StringComparison.OrdinalIgnoreCase);
        }

        // AUD-021: Aging Excel must include "غير محدد التاريخ" row and match snapshotActiveCases count
        var agingPath = Path.Combine(_tempRoot, "aud021_aging.xlsx");
        var stats = new CaseStatistics
        {
            TotalCases = 2,
            ActiveCases = 2,
            ActiveCasesUnderOneYear = 1,
            ActiveCasesUnknownAge = 1
        };
        await exportService.ExportAgingReportToExcelAsync(stats, cases, agingPath);
        using (var wb = new ClosedXML.Excel.XLWorkbook(agingPath))
        {
            var summarySheet = wb.Worksheet(1);
            var unknownCell = summarySheet.CellsUsed().FirstOrDefault(c => c.GetString() == "غير محدد التاريخ");
            Assert.NotNull(unknownCell);
            Assert.Equal("1", summarySheet.Cell(unknownCell!.Address.RowNumber, 2).GetString());
        }

        // AUD-021: Statistics PDF with ActiveCasesUnknownAge > 0 generates cleanly
        var pdfService = new PdfReportService();
        var statsPdfPath = Path.Combine(_tempRoot, "aud021_stats.pdf");
        await pdfService.GenerateStatisticsReportAsync(stats, statsPdfPath);
        Assert.True(File.Exists(statsPdfPath) && new FileInfo(statsPdfPath).Length > 0);
    }

    [Fact]
    public async Task AUD022_CustomerLinkAndDelete_BumpsCaseRowVersionAndPreventsStaleResurrection()
    {
        var options = CreateIsolatedSqliteOptions("aud022.db", out _);
        int empId;
        int catId;
        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync();
            var emp = new Employee { Name = "مدير", PerformanceNumber = "ADM-022", Role = EmployeeRoles.Admin, IsActive = true };
            var cat = new IssueCategory { CategoryName = "تصنيف", IsActive = true };
            ctx.Employees.Add(emp);
            ctx.IssueCategories.Add(cat);
            await ctx.SaveChangesAsync();
            empId = emp.Id;
            catId = cat.Id;
        }

        var factory = new SimpleDbContextFactory(options);
        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee { Id = empId, Name = "مدير", PerformanceNumber = "ADM-022", Role = EmployeeRoles.Admin, IsActive = true });
        var caseService = new CaseService(factory, currentUserSession: session);

        var createdCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل مشترك",
            SubscriberNumber = "01/02/03/04/05/06/22",
            CategoryId = catId,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = empId,
            CreatedBy = null!
        }, empId);

        Assert.NotNull(createdCase.CustomerId);
        int staleRowVersion = createdCase.RowVersion;

        // Admin deletes the Customer -> must bump linked Case.RowVersion
        await caseService.DeleteCustomerAsync(createdCase.CustomerId!.Value, empId);

        var reloaded = await caseService.GetCaseByIdAsync(createdCase.Id);
        Assert.Null(reloaded.CustomerId);
        Assert.Equal(staleRowVersion + 1, reloaded.RowVersion);

        // Stale editor holding old RowVersion must get CaseConcurrencyConflictException instead of resurrecting deleted Customer
        createdCase.Title = "تعديل من نافذة قديمة";
        await Assert.ThrowsAsync<CaseConcurrencyConflictException>(() =>
            caseService.UpdateCaseAsync(createdCase, empId));

        Assert.Null(await caseService.GetCustomerBySubscriberNumberAsync("01/02/03/04/05/06/22"));
    }

    [Fact]
    public async Task AUD023_CoreValidationSearchParityAndAuditActorAttribution()
    {
        var options = CreateIsolatedSqliteOptions("aud023.db", out _);
        int activeEmpId;
        int inactiveEmpId;
        int activeCatId;
        int inactiveCatId;

        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync();
            var activeEmp = new Employee { Name = "مدير نشط", PerformanceNumber = "ADM-023", Role = EmployeeRoles.Admin, IsActive = true };
            var inactiveEmp = new Employee { Name = "موظف موقوف", PerformanceNumber = "EMP-OFF", Role = EmployeeRoles.Employee, IsActive = false };
            var activeCat = new IssueCategory { CategoryName = "تصنيف بحث عداد مخصص", IsActive = true };
            var inactiveCat = new IssueCategory { CategoryName = "تصنيف موقوف", IsActive = false };
            ctx.Employees.AddRange(activeEmp, inactiveEmp);
            ctx.IssueCategories.AddRange(activeCat, inactiveCat);
            await ctx.SaveChangesAsync();
            activeEmpId = activeEmp.Id;
            inactiveEmpId = inactiveEmp.Id;
            activeCatId = activeCat.Id;
            inactiveCatId = inactiveCat.Id;
        }

        var factory = new SimpleDbContextFactory(options);
        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee { Id = activeEmpId, Name = "مدير نشط", PerformanceNumber = "ADM-023", Role = EmployeeRoles.Admin, IsActive = true });
        var caseService = new CaseService(factory, currentUserSession: session);
        var corrService = new CorrespondenceService(factory, session);
        var empService = new EmployeeService(factory, session);

        // 1. Core validation guards on CreateCaseAsync
        await Assert.ThrowsAsync<ArgumentException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "   ",
            CategoryId = activeCatId,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = activeEmpId,
            CreatedBy = null!
        }, activeEmpId));

        await Assert.ThrowsAsync<ArgumentException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل",
            CategoryId = activeCatId,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = activeEmpId,
            CreatedBy = null!,
            DebtAmount = -10m
        }, activeEmpId));

        await Assert.ThrowsAsync<InvalidOperationException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل",
            CategoryId = inactiveCatId,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = activeEmpId,
            CreatedBy = null!
        }, activeEmpId));

        await Assert.ThrowsAsync<InvalidOperationException>(() => caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل",
            CategoryId = activeCatId,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = activeEmpId,
            CreatedBy = null!,
            ResponsibleEmployeeId = inactiveEmpId
        }, activeEmpId));

        // 2. EmployeeService rejects blank Name
        await Assert.ThrowsAsync<ArgumentException>(() => empService.CreateEmployeeAsync(new Employee
        {
            Name = "   ",
            PerformanceNumber = "NEW-023",
            Role = EmployeeRoles.Employee
        }));

        // 3. Create valid case with MeterNumber = "MTR 1234" & Category = "عطل عداد"
        var validCase = await caseService.CreateCaseAsync(new Case
        {
            CustomerName = "عميل بحث عداد",
            MeterNumber = "MTR 1234",
            CategoryId = activeCatId,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedById = activeEmpId,
            CreatedBy = null!
        }, activeEmpId);

        // 4. CorrespondenceService rejects blank MessageContent and future SentDate
        await Assert.ThrowsAsync<ArgumentException>(() => corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = validCase.Id,
            MessageContent = "   ",
            SentDate = DateTime.Today,
            CreatedById = activeEmpId
        }, activeEmpId));

        await Assert.ThrowsAsync<ArgumentException>(() => corrService.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = validCase.Id,
            MessageContent = "مراسلة بمستقبل",
            SentDate = DateTime.Today.AddDays(5),
            CreatedById = activeEmpId
        }, activeEmpId));

        // 5. Search parity: SearchCasesAsync matches normalized meter token "MTR-1234",
        //    and SearchCasesComprehensiveAsync matches CategoryName "عطل عداد"
        var meterResults = (await caseService.SearchCasesAsync("MTR-1234")).ToList();
        Assert.Single(meterResults);
        Assert.Equal(validCase.Id, meterResults[0].Id);

        var compResults = (await caseService.SearchCasesComprehensiveAsync(new SearchCriteria
        {
            SearchField = SearchFieldTypes.Comprehensive,
            SearchValue = "تصنيف بحث عداد مخصص"
        })).ToList();
        Assert.Single(compResults);
        Assert.Equal(validCase.Id, compResults[0].Id);

        // 6. ProjectCaseListItemsAsync(includeSummaryDetails: true) backfills NULL NormalizedSearchText
        await using (var rawCtx = new AppDbContext(options))
        {
            await rawCtx.Database.ExecuteSqlRawAsync("UPDATE Cases SET NormalizedSearchText = NULL WHERE Id = {0}", validCase.Id);
        }
        var projected = await caseService.GetCaseListItemsAsync(includeSummaryDetails: true);
        Assert.Single(projected);
        Assert.False(string.IsNullOrWhiteSpace(projected[0].NormalizedSearchText));

        // 7. System audit actor without authenticated session labels PerformedByName as "النظام"
        await using (var auditCtx = new AppDbContext(options))
        {
            var sysActor = await CaseAuditSerializer.ResolveAuditActorAsync(auditCtx, new CurrentUserSession(), preferredActorId: null);
            Assert.NotNull(sysActor);
            Assert.Equal("النظام", sysActor!.Name);
        }
    }

    [Fact]
    public async Task AUD024_AtomicCsvExportAndNestedAttachmentsMigrationGuard()
    {
        var baseDir = Path.Combine(_tempRoot, "aud024_att");
        var nestedDest = Path.Combine(baseDir, "Case_Archive");
        Directory.CreateDirectory(Path.Combine(baseDir, "Case_1"));
        File.WriteAllText(Path.Combine(baseDir, "Case_1", "doc.txt"), "content");

        var fileManager = new FileManagerService(baseDir);

        // Nested destination inside source must be rejected
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fileManager.MigrateManagedAttachmentsDirectoryAsync(baseDir, nestedDest));

        // Non-nested destination moves cleanly with zero stray .tmp files
        var cleanDest = Path.Combine(_tempRoot, "aud024_att_new");
        var moveResult = await fileManager.MigrateManagedAttachmentsDirectoryAsync(baseDir, cleanDest);
        Assert.Equal(1, moveResult.MovedFilesCount);
        Assert.Empty(moveResult.FailedFiles);
        Assert.True(File.Exists(Path.Combine(cleanDest, "Case_1", "doc.txt")));
        Assert.Empty(Directory.GetFiles(cleanDest, "*.tmp", SearchOption.AllDirectories));

        // Atomic CSV export writes cleanly and leaves zero .tmp files
        var csvDir = Path.Combine(_tempRoot, "aud024_csv");
        var csvPath = Path.Combine(csvDir, "audit.csv");
        await AuditLogDiffHelper.ExportAuditLogsToCsvAsync(
            new[]
            {
                new AuditLog
                {
                    Id = 1,
                    ActionType = "تصدير",
                    ActionDescription = "اختبار ذري",
                    PerformedBy = null!,
                    PerformedByName = "مدير",
                    Timestamp = new DateTime(2027, 1, 2, 10, 0, 0)
                }
            },
            csvPath);
        Assert.True(File.Exists(csvPath));
        Assert.Empty(Directory.GetFiles(csvDir, "*.tmp"));
    }

    private sealed class BlockingSingleThreadSyncContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
            // Simulate a blocked UI thread that cannot pump messages until the sync call returns
            throw new InvalidOperationException("Sync-over-async attempted to post back to blocked SynchronizationContext!");
        }
    }

    [Fact]
    public async Task AUD026_ClearLoginLockout_EnforcesAdminRbacLogsAuditAndNeverDeadlocksOnSyncContext()
    {
        var options = CreateIsolatedSqliteOptions("aud026.db", out _);
        int adminId;
        int lockedEmpId;

        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync();
            var admin = new Employee { Name = "مدير", PerformanceNumber = "ADM-026", Role = EmployeeRoles.Admin, IsActive = true };
            var lockedEmp = new Employee
            {
                Name = "موظف مقفول",
                PerformanceNumber = "EMP-026",
                Role = EmployeeRoles.Employee,
                IsActive = true,
                FailedLoginAttempts = 5,
                LockoutEndUtc = DateTime.UtcNow.AddMinutes(5)
            };
            ctx.Employees.AddRange(admin, lockedEmp);
            await ctx.SaveChangesAsync();
            adminId = admin.Id;
            lockedEmpId = lockedEmp.Id;
        }

        var factory = new SimpleDbContextFactory(options);
        var session = new CurrentUserSession();
        var authService = new AuthService(factory, new Pbkdf2PasswordHasher(), session);

        // 1. Unauthenticated caller is blocked
        Assert.Throws<UnauthorizedAccessException>(() => authService.ClearLoginLockout(lockedEmpId));

        // 2. Regular Employee caller is blocked
        session.SetCurrentUser(new Employee { Id = lockedEmpId, Name = "موظف مقفول", PerformanceNumber = "EMP-026", Role = EmployeeRoles.Employee, IsActive = true });
        Assert.Throws<UnauthorizedAccessException>(() => authService.ClearLoginLockout(lockedEmpId));

        // 3. Admin caller succeeds even under a non-pumping SynchronizationContext and writes AuditLog
        session.SetCurrentUser(new Employee { Id = adminId, Name = "مدير", PerformanceNumber = "ADM-026", Role = EmployeeRoles.Admin, IsActive = true });
        var previousCtx = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(new BlockingSingleThreadSyncContext());
            authService.ClearLoginLockout(lockedEmpId);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousCtx);
        }

        await using (var verifyCtx = new AppDbContext(options))
        {
            var reloaded = await verifyCtx.Employees.AsNoTracking().FirstAsync(e => e.Id == lockedEmpId);
            Assert.Equal(0, reloaded.FailedLoginAttempts);
            Assert.Null(reloaded.LockoutEndUtc);

            var audit = await verifyCtx.AuditLogs.AsNoTracking()
                .FirstOrDefaultAsync(a => a.ActionType == "إلغاء قفل تسجيل الدخول");
            Assert.NotNull(audit);
            Assert.Equal(adminId, audit!.PerformedById);
        }
    }

    [Fact]
    public async Task AUD005_ServiceGuards_PreserveRelatedRecordsAndBlockDeletingReferencedCategoriesWithoutSchemaChange()
    {
        var options = CreateIsolatedSqliteOptions("aud005.db", out _);
        int adminId;
        int empTargetId;
        int catInUseId;
        int catUnusedId;
        int caseId;

        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync();
            var applied = (await ctx.Database.GetAppliedMigrationsAsync()).ToList();
            Assert.Equal(23, applied.Count);
            Assert.False(ctx.Database.HasPendingModelChanges());

            var admin = new Employee { Name = "مدير حراسة", PerformanceNumber = "ADM-005", Role = EmployeeRoles.Admin, IsActive = true };
            var empTarget = new Employee { Name = "موظف مرتبط", PerformanceNumber = "EMP-005", Role = EmployeeRoles.Employee, IsActive = true };
            var catInUse = new IssueCategory { CategoryName = "تصنيف مستخدم 005", IsActive = true };
            var catUnused = new IssueCategory { CategoryName = "تصنيف غير مستخدم 005", IsActive = true };
            ctx.Employees.AddRange(admin, empTarget);
            ctx.IssueCategories.AddRange(catInUse, catUnused);
            await ctx.SaveChangesAsync();

            adminId = admin.Id;
            empTargetId = empTarget.Id;
            catInUseId = catInUse.Id;
            catUnusedId = catUnused.Id;

            // Admin creates the Case (empTarget creates 0 Cases), while empTarget owns Correspondence, Attachment, and AuditLog
            var c = new Case
            {
                CustomerName = "عميل حراسة",
                CategoryId = catInUse.Id,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedById = admin.Id,
                CreatedBy = null!
            };
            ctx.Cases.Add(c);
            await ctx.SaveChangesAsync();
            caseId = c.Id;

            ctx.Correspondences.Add(new Correspondence
            {
                CaseId = caseId,
                MessageContent = "مراسلة محمية",
                SentDate = new DateTime(2027, 1, 2),
                CreatedById = empTargetId
            });
            ctx.Attachments.Add(new Attachment
            {
                CaseId = caseId,
                FileName = "guard.pdf",
                FilePath = "Case_1/guard.pdf",
                UploadedById = empTargetId
            });
            ctx.AuditLogs.Add(new AuditLog
            {
                CaseId = caseId,
                ActionType = "اختبار حراسة",
                ActionDescription = "قيد محمي",
                PerformedById = empTargetId,
                PerformedBy = null!,
                PerformedByName = empTarget.Name,
                Timestamp = new DateTime(2027, 1, 2)
            });
            await ctx.SaveChangesAsync();
        }

        var factory = new SimpleDbContextFactory(options);
        var session = new CurrentUserSession();
        session.SetCurrentUser(new Employee { Id = adminId, Name = "مدير حراسة", PerformanceNumber = "ADM-005", Role = EmployeeRoles.Admin, IsActive = true });

        var empService = new EmployeeService(factory, session);
        var caseService = new CaseService(factory, currentUserSession: session);

        // 1. EmployeeService.DeleteEmployeeAsync soft-deactivates only -> ZERO cascade deletion of Correspondences/Attachments/AuditLogs
        await empService.DeleteEmployeeAsync(empTargetId);
        await using (var verifyCtx = new AppDbContext(options))
        {
            var empAfter = await verifyCtx.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == empTargetId);
            Assert.NotNull(empAfter);
            Assert.False(empAfter!.IsActive);
            Assert.Equal(1, await verifyCtx.Correspondences.IgnoreQueryFilters().CountAsync(co => co.CreatedById == empTargetId));
            Assert.Equal(1, await verifyCtx.Attachments.IgnoreQueryFilters().CountAsync(a => a.UploadedById == empTargetId));
            Assert.Equal(1, await verifyCtx.AuditLogs.CountAsync(l => l.PerformedById == empTargetId));
        }

        // 2. CaseService.DeleteCategoryAsync blocks deletion when active Case references it
        await Assert.ThrowsAsync<InvalidOperationException>(() => caseService.DeleteCategoryAsync(catInUseId, adminId));

        // 3. CaseService.DeleteCategoryAsync STILL blocks deletion when referencing Case is soft-deleted (Recycle Bin)
        await caseService.DeleteCaseAsync(caseId, adminId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => caseService.DeleteCategoryAsync(catInUseId, adminId));

        // 4. CaseService.DeleteCategoryAsync allows deletion only when 0 active/deleted Cases reference it
        await caseService.DeleteCategoryAsync(catUnusedId, adminId);
        await using (var verifyCtx2 = new AppDbContext(options))
        {
            Assert.Null(await verifyCtx2.IssueCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == catUnusedId));
            Assert.NotNull(await verifyCtx2.IssueCategories.AsNoTracking().FirstOrDefaultAsync(c => c.Id == catInUseId));
            Assert.Equal(1, await verifyCtx2.Cases.IgnoreQueryFilters().CountAsync(c => c.Id == caseId));
        }
    }
}
