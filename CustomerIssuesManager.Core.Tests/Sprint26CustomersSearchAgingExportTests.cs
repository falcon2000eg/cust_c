using ClosedXML.Excel;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint26CustomersSearchAgingExportTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint26CustomersSearchAgingExportTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"Sprint26Tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempRoot);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try { Directory.Delete(_tempRoot, recursive: true); } catch { }
        }
    }

    private sealed class TestDbContextFactory : IDbContextFactory<AppDbContext>
    {
        private readonly DbContextOptions<AppDbContext> _options;
        public TestDbContextFactory(DbContextOptions<AppDbContext> options) => _options = options;
        public AppDbContext CreateDbContext() => new AppDbContext(_options);
        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AppDbContext(_options));
    }

    private async Task<(IDbContextFactory<AppDbContext> Factory, string DbPath, Employee Admin, Employee Staff)> CreateMigratedEnvAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var backupDir = Path.Combine(_tempRoot, $"{name}_backups");
        var cs = new SqliteConnectionStringBuilder(DatabasePathResolver.BuildConnectionString(dbPath))
        {
            Pooling = false
        }.ToString();
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(cs)
            .Options;
        var factory = new TestDbContextFactory(options);

        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir), factory);
        await migrationService.InitializeDatabaseAsync();

        await using var ctx = await factory.CreateDbContextAsync();
        var admin = await ctx.Employees.SingleAsync(e => e.Id == 1);
        admin.Role = EmployeeRoles.Admin;
        admin.IsActive = true;

        var staff = new Employee
        {
            Name = "موظف خدمة عملاء",
            PerformanceNumber = "EMP-26",
            Role = EmployeeRoles.Employee,
            IsActive = true,
            CreatedDate = DateTime.Now
        };
        ctx.Employees.Add(staff);
        await ctx.SaveChangesAsync();

        return (factory, dbPath, admin, staff);
    }

    private static ICurrentUserSession CreateSession(Employee user)
    {
        var session = new CurrentUserSession();
        session.SetCurrentUser(user);
        return session;
    }

    // =========================================================================
    // 1. Subscriber Registry & Profile Tests
    // =========================================================================

    [Fact]
    public async Task SubscriberProfile_AggregatesCanonicalFormats_SupportsLegacy_AndExcludesSoftDeleted()
    {
        var (factory, _, admin, _) = await CreateMigratedEnvAsync("subscriber_profile");
        var session = CreateSession(admin);
        var service = new CaseService(factory, currentUserSession: session);

        // Create 3 cases for the same canonical subscriber using 3 different input formats + 1 soft-deleted case
        var case1 = await service.CreateCaseAsync(new Case
        {
            CustomerName = "محمد حسن",
            SubscriberNumber = "01/09/15/15/01/01/00",
            Phone = "01001234567",
            Address = "المعادي",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ReceivedDate = DateTime.Today.AddYears(-2),
            CreatedBy = null!
        }, admin.Id);

        var case2 = await service.CreateCaseAsync(new Case
        {
            CustomerName = "محمد حسن (اسم بديل)",
            SubscriberNumber = "٠١٠٩١٥١٥٠١٠١٠٠", // Arabic digits, no slashes
            CategoryId = 2,
            Category = null!,
            Status = CaseStatuses.Solved,
            ReceivedDate = DateTime.Today.AddDays(-10),
            SolvedDate = DateTime.Today.AddDays(-5),
            CreatedBy = null!
        }, admin.Id);

        var caseDeleted = await service.CreateCaseAsync(new Case
        {
            CustomerName = "محمد حسن",
            SubscriberNumber = "01-09-15-15-01-01-00", // Dashed variant
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            CreatedBy = null!
        }, admin.Id);

        // Add correspondences (1 active pending, 1 soft-deleted) & 1 attachment
        var activeCorr = await service.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = case1.Id,
            Sender = "خدمة العملاء",
            MessageContent = "مراسلة نشطة",
            SentDate = DateTime.Today.AddDays(-5),
            RequiresReply = true,
            ExpectedReplyDate = DateTime.Today.AddDays(-1),
            CreatedById = admin.Id
        }, admin.Id);

        var deletedCorr = await service.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = case1.Id,
            Sender = "خدمة العملاء",
            MessageContent = "مراسلة محذوفة",
            SentDate = DateTime.Today.AddDays(-4),
            RequiresReply = true,
            CreatedById = admin.Id
        }, admin.Id);

        await service.AddAttachmentAsync(new Attachment
        {
            CaseId = case1.Id,
            FileName = "bill.pdf",
            FilePath = "Case_1/bill.pdf",
            UploadedById = admin.Id,
            UploadDate = DateTime.Now
        }, admin.Id);

        // Soft-delete caseDeleted and deletedCorr
        await service.DeleteCaseAsync(caseDeleted.Id, admin.Id);
        await service.DeleteCorrespondenceAsync(deletedCorr.Id, admin.Id);

        // Query profile using unslashed format
        var profile = await service.GetSubscriberProfileAsync("01091515010100");
        Assert.NotNull(profile);
        Assert.Equal("01/09/15/15/01/01/00", profile!.DisplaySubscriberNumber);
        Assert.True(profile.IsCanonicalSubscriberNumber);
        Assert.Equal(2, profile.TotalCases); // Excludes soft-deleted caseDeleted
        Assert.Equal(1, profile.OpenCases);
        Assert.Equal(1, profile.SolvedCases);
        Assert.Equal(1, profile.OverdueCases); // case1 is 2 years old & active
        Assert.Equal(1, profile.TotalCorrespondences); // Excludes deletedCorr
        Assert.Equal(1, profile.PendingReplyCorrespondences);
        Assert.Equal(1, profile.OverdueReplyCorrespondences);
        Assert.Equal(1, profile.TotalAttachments);
        Assert.Contains("محمد حسن", profile.KnownCustomerNames);
        Assert.Contains("محمد حسن (اسم بديل)", profile.KnownCustomerNames);
        Assert.DoesNotContain(profile.Cases, c => c.CaseId == caseDeleted.Id);

        // Legacy non-conforming subscriber fallback (inserted directly without Customer row)
        await using (var ctx = await factory.CreateDbContextAsync())
        {
            ctx.Cases.Add(new Case
            {
                CustomerName = "مشترك قديم",
                SubscriberNumber = "OLD-9988",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.New,
                CreatedDate = DateTime.Today.AddDays(-20),
                CreatedById = admin.Id,
                CreatedBy = null!
            });
            await ctx.SaveChangesAsync();
        }

        var legacyProfile = await service.GetSubscriberProfileAsync("old-9988");
        Assert.NotNull(legacyProfile);
        Assert.False(legacyProfile!.IsCanonicalSubscriberNumber);
        Assert.Equal("OLD-9988", legacyProfile.DisplaySubscriberNumber);
        Assert.Equal(1, legacyProfile.TotalCases);
    }

    [Fact]
    public async Task CustomerCrud_EmployeeCanAddEdit_OnlyAdminCanDelete_AndAuditJsonIsFlat()
    {
        var (factory, _, admin, staff) = await CreateMigratedEnvAsync("customer_rbac");
        var staffService = new CaseService(factory, currentUserSession: CreateSession(staff));
        var adminService = new CaseService(factory, currentUserSession: CreateSession(admin));

        // Employee can create & edit customer
        var created = await staffService.CreateCustomerAsync(new Customer
        {
            CustomerName = "منى السيد",
            SubscriberNumber = "02030405060708",
            Phone = "01112223334",
            Address = "مدينة نصر",
            Notes = "ملاحظة مبدئية"
        }, staff.Id);

        Assert.Equal("02/03/04/05/06/07/08", created.SubscriberNumber);
        Assert.Equal("02/03/04/05/06/07/08", created.NormalizedSubscriberNumber);

        created.Phone = "01199998888";
        created.Notes = "تم تحديث الرقم";
        var updated = await staffService.UpdateCustomerAsync(created, staff.Id);
        Assert.Equal("01199998888", updated.Phone);

        // Link a case to this customer
        var linkedCase = await staffService.CreateCaseAsync(new Case
        {
            CustomerName = "منى السيد",
            SubscriberNumber = "02/03/04/05/06/07/08",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            CreatedBy = null!
        }, staff.Id);
        Assert.Equal(created.Id, linkedCase.CustomerId);

        // Employee CANNOT delete customer
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => staffService.DeleteCustomerAsync(created.Id, staff.Id));

        // Admin CAN delete customer, preserving linked case (CustomerId becomes NULL)
        await adminService.DeleteCustomerAsync(created.Id, admin.Id);

        await using var verifyCtx = await factory.CreateDbContextAsync();
        Assert.Null(await verifyCtx.Customers.FirstOrDefaultAsync(c => c.Id == created.Id));
        var persistedCase = await verifyCtx.Cases.SingleAsync(c => c.Id == linkedCase.Id);
        Assert.Null(persistedCase.CustomerId);

        // Verify flat JSON audit logs (zero navigation properties like "Cases")
        var customerAudits = await verifyCtx.AuditLogs
            .AsNoTracking()
            .Where(l => l.ActionType == "إضافة مشترك" || l.ActionType == "تعديل مشترك" || l.ActionType == "حذف مشترك")
            .ToListAsync();
        Assert.Equal(3, customerAudits.Count);
        foreach (var log in customerAudits)
        {
            if (log.NewValues != null)
            {
                Assert.DoesNotContain("\"Cases\"", log.NewValues);
            }
            if (log.OldValues != null)
            {
                Assert.DoesNotContain("\"Cases\"", log.OldValues);
            }
        }
    }

    // =========================================================================
    // 2. Case Aging & Enhanced Global Search Tests
    // =========================================================================

    [Fact]
    public async Task CaseAgingAndGlobalSearch_BoundaryBuckets_PhoneSearch_FullText_AndSoftDeleteExclusion()
    {
        var (factory, _, admin, _) = await CreateMigratedEnvAsync("aging_search");
        var service = new CaseService(factory, currentUserSession: CreateSession(admin));
        var today = DateTime.Today;

        // Boundary active cases across all 4 aging buckets
        var cUnder1 = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل حديث",
            Phone = "010-5555-1234",
            Address = "شارع الهرم الرئيسي",
            ProblemDescription = "تسريب غاز بالمطبخ",
            ActionsTaken = "إغلاق المحبس فوراً",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ReceivedDate = today.AddYears(-1).AddDays(1), // Just inside <1 year
            CreatedBy = null!
        }, admin.Id);

        var c1To3 = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل سنة إلى ثلاث",
            Phone = "٠١٢٢٩٩٩٨٨٧٧",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            ReceivedDate = today.AddYears(-1), // Exact 1-year boundary -> 1–3 سنوات
            CreatedBy = null!
        }, admin.Id);

        var c3To5 = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل ثلاث إلى خمس",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ReceivedDate = today.AddYears(-3), // Exact 3-year boundary -> 3–5 سنوات
            CreatedBy = null!
        }, admin.Id);

        var cOver5 = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل قديم جداً",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            ReceivedDate = today.AddYears(-5), // Exact 5-year boundary -> أكثر من 5 سنوات
            CreatedBy = null!
        }, admin.Id);

        // Solved old case (must NOT appear in ANY active aging bucket!)
        var cSolvedOld = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل محلول قديم",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.Solved,
            ReceivedDate = today.AddYears(-6),
            SolvedDate = today.AddYears(-5),
            CreatedBy = null!
        }, admin.Id);

        // Soft-deleted case with unique phone/text (must NEVER appear in search or aging!)
        var cDeleted = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل محذوف",
            Phone = "01555550000",
            ProblemDescription = "كلمة سرية محذوفة",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.New,
            ReceivedDate = today.AddYears(-6),
            CreatedBy = null!
        }, admin.Id);
        await service.DeleteCaseAsync(cDeleted.Id, admin.Id);

        var allLoaded = (await service.GetAllCasesAsync()).ToList();
        Assert.Equal(5, allLoaded.Count);

        // CaseFilterHelper aging bucket checks
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "", "الكل", "الكل", "الكل", "الكل", agingFilter: CaseAgingHelper.UnderOneYear, referenceToday: today), c => c.Id == cUnder1.Id);
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "", "الكل", "الكل", "الكل", "الكل", agingFilter: CaseAgingHelper.OneToThreeYears, referenceToday: today), c => c.Id == c1To3.Id);
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "", "الكل", "الكل", "الكل", "الكل", agingFilter: CaseAgingHelper.ThreeToFiveYears, referenceToday: today), c => c.Id == c3To5.Id);
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "", "الكل", "الكل", "الكل", "الكل", agingFilter: CaseAgingHelper.OverFiveYears, referenceToday: today), c => c.Id == cOver5.Id);
        Assert.Null(CaseAgingHelper.GetActiveCaseAgingBucket(cSolvedOld, today));

        // SQL SearchCasesComprehensiveAsync aging parity
        var sqlOver5 = (await service.SearchCasesComprehensiveAsync(new SearchCriteria { AgingBucket = CaseAgingHelper.OverFiveYears })).ToList();
        Assert.Single(sqlOver5);
        Assert.Equal(cOver5.Id, sqlOver5[0].Id);

        // Phone search (with dashes, ASCII, and Eastern-Arabic digits)
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "01055551234", CaseFilterHelper.PhoneSearchType, "الكل", "الكل", "الكل"), c => c.Id == cUnder1.Id);
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "٠١٠٥٥٥٥١٢٣٤", "الكل", "الكل", "الكل", "الكل"), c => c.Id == cUnder1.Id);
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "01229998877", CaseFilterHelper.PhoneSearchType, "الكل", "الكل", "الكل"), c => c.Id == c1To3.Id);
        var advPhoneHits = (await service.SearchCasesComprehensiveAsync(new SearchCriteria { Phone = "01229998877" })).ToList();
        Assert.Single(advPhoneHits, c => c.Id == c1To3.Id);

        // Full-text toggle in CaseFilterHelper (Arabic normalization: أ/ا, ة/ه)
        Assert.Empty(CaseFilterHelper.FilterCases(allLoaded, "اغلاق المحبس", "الكل", "الكل", "الكل", "الكل", includeFullText: false));
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "اغلاق المحبس", "الكل", "الكل", "الكل", "الكل", includeFullText: true), c => c.Id == cUnder1.Id);
        Assert.Single(CaseFilterHelper.FilterCases(allLoaded, "بالمطبخ", "الكل", "الكل", "الكل", "الكل", includeFullText: true), c => c.Id == cUnder1.Id);

        // Soft-deleted case excluded from SearchCasesAsync & SearchCasesComprehensiveAsync
        Assert.Empty(await service.SearchCasesAsync("كلمة سرية محذوفة"));
        Assert.Empty(await service.SearchCasesComprehensiveAsync(new SearchCriteria { Phone = "01555550000" }));
    }

    // =========================================================================
    // 3. Expected Reply Options & Audit Labels Tests
    // =========================================================================

    [Fact]
    public async Task ExpectedReply_RequiresReplyToggle_FutureDateAllowed_OverdueDetection_AndAuditDiffLabels()
    {
        var (factory, _, admin, _) = await CreateMigratedEnvAsync("expected_reply");
        var service = new CaseService(factory, currentUserSession: CreateSession(admin));
        var today = DateTime.Today;

        var c = await service.CreateCaseAsync(new Case
        {
            CustomerName = "عميل مراسلات",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.InProgress,
            CreatedBy = null!
        }, admin.Id);

        // 1. Future ExpectedReplyDate is ALLOWED
        var futureCorr = await service.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = c.Id,
            Sender = "خدمة العملاء",
            MessageContent = "مراسلة بموعد مستقبلي",
            SentDate = today,
            RequiresReply = true,
            ExpectedReplyDate = today.AddDays(10),
            CreatedById = admin.Id
        }, admin.Id);
        Assert.Equal(today.AddDays(10), futureCorr.ExpectedReplyDate);

        // 2. ExpectedReplyDate BEFORE SentDate is BLOCKED
        await Assert.ThrowsAsync<ArgumentException>(() => service.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = c.Id,
            Sender = "خدمة العملاء",
            MessageContent = "تاريخ قبل الإرسال",
            SentDate = today,
            RequiresReply = true,
            ExpectedReplyDate = today.AddDays(-1),
            CreatedById = admin.Id
        }, admin.Id));

        // 3. RequiresReply = false is EXCLUDED from Pending Replies
        var fyiCorr = await service.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = c.Id,
            Sender = "خدمة العملاء",
            MessageContent = "إخطار للعلم فقط",
            SentDate = today.AddDays(-5),
            RequiresReply = false,
            ExpectedReplyDate = today.AddDays(3), // Should be cleared automatically
            CreatedById = admin.Id
        }, admin.Id);
        Assert.False(fyiCorr.RequiresReply);
        Assert.Null(fyiCorr.ExpectedReplyDate);

        // 4. Overdue expected reply detected accurately
        var overdueCorr = await service.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = c.Id,
            Sender = "خدمة العملاء",
            MessageContent = "مراسلة متأخرة عن الموعد",
            SentDate = today.AddDays(-10),
            RequiresReply = true,
            ExpectedReplyDate = today.AddDays(-3),
            CreatedById = admin.Id
        }, admin.Id);

        // 5. Legacy null ExpectedReplyDate remains valid & editable
        var legacyNullCorr = await service.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = c.Id,
            Sender = "خدمة العملاء",
            MessageContent = "مراسلة بدون موعد رد",
            SentDate = today.AddDays(-2),
            RequiresReply = true,
            ExpectedReplyDate = null,
            CreatedById = admin.Id
        }, admin.Id);

        legacyNullCorr.Subject = "موضوع محدّث";
        await service.UpdateCorrespondenceAsync(legacyNullCorr, admin.Id);

        var pending = await service.GetPendingReplyCorrespondencesAsync();
        Assert.Equal(3, pending.Count); // futureCorr + overdueCorr + legacyNullCorr (excludes fyiCorr)
        Assert.DoesNotContain(pending, p => p.CorrespondenceId == fyiCorr.Id);

        var overdueItem = Assert.Single(pending, p => p.CorrespondenceId == overdueCorr.Id);
        Assert.True(overdueItem.IsOverdueExpectedReply);
        Assert.Equal(3, overdueItem.DaysPastExpectedReply);
        Assert.Equal("Critical", overdueItem.WaitingSeverity);
        Assert.Contains("متأخر", overdueItem.ExpectedReplyStatusLabel);

        var futureItem = Assert.Single(pending, p => p.CorrespondenceId == futureCorr.Id);
        Assert.False(futureItem.IsOverdueExpectedReply);
        Assert.Contains("متبقي", futureItem.ExpectedReplyStatusLabel);

        // Verify AuditLogDiffHelper Arabic field labels
        Assert.Equal("تحتاج رد", AuditLogDiffHelper.GetArabicFieldLabel("RequiresReply"));
        Assert.Equal("موعد الرد المتوقع", AuditLogDiffHelper.GetArabicFieldLabel("ExpectedReplyDate"));
        Assert.Equal("رقم ملف المشترك", AuditLogDiffHelper.GetArabicFieldLabel("CustomerId"));
        Assert.Equal("رقم المشترك الموحّد", AuditLogDiffHelper.GetArabicFieldLabel("NormalizedSubscriberNumber"));
        Assert.Equal("ملاحظات", AuditLogDiffHelper.GetArabicFieldLabel("Notes"));
    }

    // =========================================================================
    // 4. Dashboard Analytics (5.4 + Aging + Negative/Zero-Division Guards)
    // =========================================================================

    [Fact]
    public async Task DashboardAnalytics_UsesReceivedDateFallback_GuardsNegativeAndEmptyDb_AndExcludesSoftDeleted()
    {
        var (factory, _, admin, _) = await CreateMigratedEnvAsync("dashboard_analytics");
        var service = new CaseService(factory, currentUserSession: CreateSession(admin));

        // Empty DB safety
        var emptyStats = await service.GetCaseStatisticsAsync();
        Assert.Equal(0, emptyStats.TotalCases);
        Assert.Equal(0.0, emptyStats.AverageResolutionTime);
        Assert.Equal(0, emptyStats.ActiveCasesUnderOneYear);
        Assert.Equal(0, emptyStats.ActiveCasesOverFiveYears);
        Assert.Equal(0, emptyStats.PendingReplyCorrespondencesCount);
        Assert.Equal(0, emptyStats.OverdueExpectedReplyCorrespondencesCount);

        var today = DateTime.Today;

        // Solved case where ReceivedDate is 10 days before SolvedDate, CreatedDate is 2 days before SolvedDate
        // Item 5.4: AverageResolutionTime MUST use ReceivedDate (10 days), NOT CreatedDate (2 days)!
        await service.CreateCaseAsync(new Case
        {
            CustomerName = "حالة محلولة باستلام",
            CategoryId = 1,
            Category = null!,
            Status = CaseStatuses.Solved,
            ReceivedDate = today.AddDays(-10),
            CreatedDate = today.AddDays(-2),
            SolvedDate = today,
            CreatedBy = null!
        }, admin.Id);

        // Legacy corrupted case where SolvedDate < ReceivedDate (negative duration -> must be guarded, never negative average!)
        await using (var ctx = await factory.CreateDbContextAsync())
        {
            ctx.Cases.Add(new Case
            {
                CustomerName = "حالة قديمة معكوسة التواريخ",
                CategoryId = 1,
                Category = null!,
                Status = CaseStatuses.Solved,
                ReceivedDate = today.AddDays(-1),
                CreatedDate = today.AddDays(-1),
                SolvedDate = today.AddDays(-20), // Corrupt legacy negative duration
                CreatedById = admin.Id,
                CreatedBy = null!
            });
            await ctx.SaveChangesAsync();
        }

        // Active case aged 4 years + soft-deleted active case aged 6 years
        var active4y = await service.CreateCaseAsync(new Case
        {
            CustomerName = "حالة نشطة 4 سنوات",
            SubscriberNumber = "03/03/03/03/03/03/03",
            CategoryId = 2,
            Category = null!,
            Status = CaseStatuses.InProgress,
            ReceivedDate = today.AddYears(-4),
            CreatedBy = null!
        }, admin.Id);

        var deleted6y = await service.CreateCaseAsync(new Case
        {
            CustomerName = "حالة محذوفة 6 سنوات",
            CategoryId = 2,
            Category = null!,
            Status = CaseStatuses.New,
            ReceivedDate = today.AddYears(-6),
            CreatedBy = null!
        }, admin.Id);
        await service.DeleteCaseAsync(deleted6y.Id, admin.Id);

        await service.AddCorrespondenceAsync(new Correspondence
        {
            CaseId = active4y.Id,
            Sender = "المتابعة",
            MessageContent = "متابعة متأخرة",
            SentDate = today.AddDays(-8),
            RequiresReply = true,
            ExpectedReplyDate = today.AddDays(-2),
            CreatedById = admin.Id
        }, admin.Id);

        var stats = await service.GetCaseStatisticsAsync();
        Assert.Equal(3, stats.TotalCases); // Excludes deleted6y
        Assert.Equal(1, stats.ActiveCases);
        Assert.Equal(1, stats.ActiveCasesThreeToFiveYears);
        Assert.Equal(0, stats.ActiveCasesOverFiveYears); // Excludes deleted6y
        Assert.Equal(1, stats.PendingReplyCorrespondencesCount);
        Assert.Equal(1, stats.OverdueExpectedReplyCorrespondencesCount);
        Assert.Equal(1, stats.TotalCustomers);
        // Must equal 10.0 (from ReceivedDate, ignoring the corrupt negative-duration row)
        Assert.InRange(stats.AverageResolutionTime, 9.9, 10.1);
    }

    // =========================================================================
    // 5. Cancellable Non-Blocking Excel Export & Zero-Row Guard Tests
    // =========================================================================

    [Fact]
    public async Task ExcelExport_ProgressAndCompletionAudit_ZeroRowSafe_OwaspSanitized_AndCleanCancellation()
    {
        var (factory, _, admin, _) = await CreateMigratedEnvAsync("excel_export");
        var service = new CaseService(factory, currentUserSession: CreateSession(admin));

        var cat = new IssueCategory { Id = 1, CategoryName = "فواتير" };
        var cases = Enumerable.Range(1, 600).Select(i => new Case
        {
            Id = i,
            CaseNumber = $"2026-01-{i:D4}",
            CustomerName = i == 1 ? "=CMD|' /C calc'!A0" : $"عميل {i}",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = 1,
            Category = cat,
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Medium,
            Address = i == 1 ? "+SUM(A1:A5)" : "القاهرة",
            ProblemDescription = i == 1 ? "-2+3" : "وصف المشكلة",
            ActionsTaken = i == 1 ? "@HYPERLINK(\"http://x\")" : "إجراء متخذ",
            LastMeterReading = 1234.5m,
            LastReadingDate = new DateTime(2026, 1, 10),
            DebtAmount = 500m,
            ReceivedDate = DateTime.Today.AddMonths(-6),
            CreatedDate = DateTime.Today.AddMonths(-6),
            CreatedById = admin.Id,
            CreatedBy = admin
        }).ToList();

        // A. Mid-export cancellation -> ZERO target file, ZERO temp files, ZERO false export audit log
        var cancelledDir = Path.Combine(_tempRoot, "cancel_run");
        Directory.CreateDirectory(cancelledDir);
        var cancelledTarget = Path.Combine(cancelledDir, "should_not_exist.xlsx");

        using var cts = new CancellationTokenSource();
        var cancelProgress = new SyncProgress<ExportProgressInfo>(info =>
        {
            if (info.ProcessedRows >= 250)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ExportCasesToExcelAsync(cases, cancelledTarget, cancelProgress, cts.Token));

        Assert.False(File.Exists(cancelledTarget));
        Assert.Empty(Directory.GetFiles(cancelledDir)); // No .tmp files left behind!

        await using (var ctxCheckCancel = await factory.CreateDbContextAsync())
        {
            var falseAudits = await ctxCheckCancel.AuditLogs
                .Where(l => l.ActionType == "تصدير بيانات")
                .CountAsync();
            Assert.Equal(0, falseAudits);
        }

        // B. Zero-row export -> valid 21-column workbook + no NaN/division by zero in ExportProgressInfo
        var zeroProgress = new ExportProgressInfo { ProcessedRows = 0, TotalRows = 0, IsIndeterminate = false };
        Assert.Equal(100.0, zeroProgress.Percentage);
        var emptyXlsx = Path.Combine(_tempRoot, "empty_cases.xlsx");
        await service.ExportCasesToExcelAsync(Array.Empty<Case>(), emptyXlsx);
        Assert.True(File.Exists(emptyXlsx));
        using (var wbEmpty = new XLWorkbook(emptyXlsx))
        {
            var wsEmpty = wbEmpty.Worksheets.First();
            Assert.Equal(25, wsEmpty.LastColumnUsed()!.ColumnNumber());
            Assert.Equal(1, wsEmpty.LastRowUsed()!.RowNumber());
        }

        // C. Successful export with progress callbacks, OWASP formula protection on new columns, and AuditLog written
        var progressEvents = new List<ExportProgressInfo>();
        var successTarget = Path.Combine(_tempRoot, "success_cases.xlsx");
        await service.ExportCasesToExcelAsync(
            cases,
            successTarget,
            new SyncProgress<ExportProgressInfo>(p => progressEvents.Add(p)),
            CancellationToken.None);

        Assert.True(File.Exists(successTarget));
        Assert.NotEmpty(progressEvents);
        Assert.Equal(600, progressEvents[^1].ProcessedRows);

        using (var wb = new XLWorkbook(successTarget))
        {
            var ws = wb.Worksheets.First();
            Assert.Equal(601, ws.LastRowUsed()!.RowNumber());
            Assert.Equal(25, ws.LastColumnUsed()!.ColumnNumber());

            // Row 2 has OWASP formula payloads across CustomerName (2), Address (16), ProblemDescription (17), ActionsTaken (18)
            foreach (int col in new[] { 2, 16, 17, 18 })
            {
                var cell = ws.Cell(2, col);
                Assert.False(cell.HasFormula);
                Assert.Equal(XLDataType.Text, cell.DataType);
                Assert.True(cell.Style.IncludeQuotePrefix);
            }
        }

        // D. Aging report export produces 2 sheets (Summary + Details)
        var agingReportPath = Path.Combine(_tempRoot, "aging_report.xlsx");
        var stats = await service.GetCaseStatisticsAsync();
        await service.ExportAgingReportToExcelAsync(stats, cases.Take(10).ToList(), agingReportPath);
        Assert.True(File.Exists(agingReportPath));
        using (var wbAging = new XLWorkbook(agingReportPath))
        {
            Assert.Equal(2, wbAging.Worksheets.Count);
            Assert.Equal("ملخص عمر الشكاوى", wbAging.Worksheet(1).Name);
            Assert.Equal("تفاصيل الشكاوى النشطة", wbAging.Worksheet(2).Name);
        }

        // Verify export audit logs written ONLY for the 3 completed exports (zero for cancelled export)
        await using (var ctxCheckSuccess = await factory.CreateDbContextAsync())
        {
            var exportAudits = await ctxCheckSuccess.AuditLogs
                .Where(l => l.ActionType == "تصدير بيانات")
                .CountAsync();
            Assert.Equal(3, exportAudits);
        }
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        public SyncProgress(Action<T> handler) => _handler = handler;
        public void Report(T value) => _handler(value);
    }
}
