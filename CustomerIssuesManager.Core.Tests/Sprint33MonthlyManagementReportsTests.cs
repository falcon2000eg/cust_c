using ClosedXML.Excel;
using CustomerIssuesManager;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint33MonthlyManagementReportsTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint33MonthlyManagementReportsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint33_{Guid.NewGuid():N}");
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

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public FakeTimeProvider(DateTimeOffset initial) => _now = initial;

        public override DateTimeOffset GetUtcNow() => _now.ToUniversalTime();
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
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

        throw new InvalidOperationException("Could not locate repository root containing CustomerIssuesManager.sln.");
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
            throw new AggregateException("STA test failed.", captured);
        }
    }

    private async Task<(TestDbContextFactory Factory, Employee Admin, Employee EmpA, Employee EmpB, IssueCategory CatSla5, IssueCategory CatSla10, IssueCategory CatNoSla)> SeedMultiMonthDatasetAsync(
        string dbName,
        DateTime today,
        bool includeFormulaTriggers = false)
    {
        var dbPath = Path.Combine(_tempRoot, $"{dbName}.db");
        var factory = new TestDbContextFactory(dbPath);

        await using var ctx = factory.CreateDbContext();
        await ctx.Database.MigrateAsync();

        var admin = await ctx.Employees.FirstAsync(e => e.Id == 1);
        admin.Role = EmployeeRoles.Admin;
        admin.IsActive = true;
        if (includeFormulaTriggers)
        {
            admin.Name = "=مدير_التقرير";
        }

        var empA = new Employee
        {
            Name = includeFormulaTriggers ? "+أحمد_المسؤول" : "أحمد علي",
            Position = "موظف خدمة",
            PerformanceNumber = "3301",
            Role = EmployeeRoles.Employee,
            IsActive = true,
            CreatedDate = new DateTime(2025, 1, 1)
        };
        var empB = new Employee
        {
            Name = "سارة حسن",
            Position = "موظفة متابعة",
            PerformanceNumber = "3302",
            Role = EmployeeRoles.Employee,
            IsActive = true,
            CreatedDate = new DateTime(2025, 1, 1)
        };
        ctx.Employees.AddRange(empA, empB);

        var catSla5 = await ctx.IssueCategories.FirstAsync(c => c.Id == 1);
        catSla5.SlaTargetDays = 5;
        if (includeFormulaTriggers)
        {
            catSla5.CategoryName = "=تصنيف_عداد";
        }

        var catSla10 = await ctx.IssueCategories.FirstAsync(c => c.Id == 2);
        catSla10.SlaTargetDays = 10;

        var catNoSla = await ctx.IssueCategories.FirstAsync(c => c.Id == 3);
        catNoSla.SlaTargetDays = null;

        await ctx.SaveChangesAsync();

        // Reference today is 2026-12-20
        // Previous month (Nov 2026): 3 received cases (1 solved in Nov, 1 closed in Dec, 1 still active & overdue SLA)
        var novSolvedInNov = new Case
        {
            CaseNumber = "2026-11-0001",
            CustomerName = "عميل نوفمبر 1",
            Title = "شكوى نوفمبر محلولة",
            SubscriberNumber = "01/02/03/04/05/06/01",
            CategoryId = catSla5.Id,
            Category = null!,
            Status = CaseStatuses.Solved,
            Priority = CasePriorities.Medium,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ResponsibleEmployeeId = empA.Id,
            ReceivedDate = new DateTime(2026, 11, 5),
            CreatedDate = new DateTime(2026, 11, 5),
            SolvedDate = new DateTime(2026, 11, 9) // 4 days
        };

        var novClosedInDec = new Case
        {
            CaseNumber = "2026-11-0002",
            CustomerName = "عميل نوفمبر 2",
            Title = "شكوى نوفمبر أغلقت في ديسمبر",
            SubscriberNumber = "01/02/03/04/05/06/02",
            CategoryId = catSla10.Id,
            Category = null!,
            Status = CaseStatuses.Closed,
            Priority = CasePriorities.Normal,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ResponsibleEmployeeId = empB.Id,
            ReceivedDate = new DateTime(2026, 11, 28),
            CreatedDate = new DateTime(2026, 11, 28),
            SolvedDate = new DateTime(2026, 12, 18) // 20 days, resolved in Dec!
        };

        var novStillActiveOverdue = new Case
        {
            CaseNumber = "2026-11-0003",
            CustomerName = "عميل نوفمبر متأخر",
            Title = "شكوى نوفمبر نشطة متأخرة",
            SubscriberNumber = "01/02/03/04/05/06/03",
            CategoryId = catSla5.Id,
            Category = null!,
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Medium,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ResponsibleEmployeeId = empA.Id,
            ReceivedDate = new DateTime(2026, 11, 20),
            CreatedDate = new DateTime(2026, 11, 20)
        };

        // Selected month (Dec 2026): 4 active/solved non-deleted cases + 1 soft-deleted case
        var decOverdueUrgent = new Case
        {
            CaseNumber = "2026-12-0001",
            CustomerName = includeFormulaTriggers ? "@عميل_حقن" : "محمود إبراهيم",
            Title = includeFormulaTriggers ? "-موضوع_حقن_عاجل" : "تسرب غاز بالمدخل",
            Address = includeFormulaTriggers ? "\tحي_المعادي" : "حي المعادي",
            Phone = includeFormulaTriggers ? "\r01012345678" : "01012345678",
            SubscriberNumber = "01/09/15/15/01/01/00",
            CategoryId = catSla5.Id,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Urgent,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ResponsibleEmployeeId = empA.Id,
            ReceivedDate = new DateTime(2026, 12, 1),
            CreatedDate = new DateTime(2026, 12, 1) // Due Dec 6 -> Overdue by 14 days on Dec 20
        };

        var decDueSoon = new Case
        {
            CaseNumber = "2026-12-0002",
            CustomerName = "ليلى محمود",
            Title = "تأخر قراءة العداد",
            SubscriberNumber = "01/09/15/15/01/01/02",
            CategoryId = catSla5.Id,
            Category = null!,
            Status = CaseStatuses.InProgress,
            Priority = CasePriorities.Medium,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ResponsibleEmployeeId = empB.Id,
            ReceivedDate = new DateTime(2026, 12, 17),
            CreatedDate = new DateTime(2026, 12, 17) // Due Dec 22 -> DueSoon (2 days remaining)
        };

        var decOnTrackFallbackCreatedDate = new Case
        {
            CaseNumber = "2026-12-0003",
            CustomerName = "طارق سعيد",
            Title = "استعلام عن وصلة جديدة",
            SubscriberNumber = "01/09/15/15/01/01/03",
            CategoryId = catSla10.Id,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Normal,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ResponsibleEmployeeId = null, // Unassigned -> "غير محدد"
            ReceivedDate = null,
            CreatedDate = new DateTime(2026, 12, 18) // EffectiveDate falls back to CreatedDate; due Dec 28 -> OnTrack
        };

        var decSolvedInDec = new Case
        {
            CaseNumber = "2026-12-0004",
            CustomerName = "نورهان سامي",
            Title = "تصحيح فاتورة ديسمبر",
            SubscriberNumber = "01/09/15/15/01/01/04",
            CategoryId = catNoSla.Id,
            Category = null!,
            Status = CaseStatuses.Solved,
            Priority = CasePriorities.Urgent,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ResponsibleEmployeeId = empA.Id,
            ReceivedDate = new DateTime(2026, 12, 5),
            CreatedDate = new DateTime(2026, 12, 5),
            SolvedDate = new DateTime(2026, 12, 15) // 10 days
        };

        var decSoftDeleted = new Case
        {
            CaseNumber = "2026-12-9999",
            CustomerName = "شكوى محذوفة",
            Title = "يجب استبعادها تماماً",
            SubscriberNumber = "09/09/09/09/09/09/09",
            CategoryId = catSla5.Id,
            Category = null!,
            Status = CaseStatuses.New,
            Priority = CasePriorities.Urgent,
            CreatedById = admin.Id,
            CreatedBy = null!,
            ResponsibleEmployeeId = empA.Id,
            ReceivedDate = new DateTime(2026, 12, 10),
            CreatedDate = new DateTime(2026, 12, 10),
            IsDeleted = true,
            DeletedAt = new DateTime(2026, 12, 11)
        };

        ctx.Cases.AddRange(
            novSolvedInNov,
            novClosedInDec,
            novStillActiveOverdue,
            decOverdueUrgent,
            decDueSoon,
            decOnTrackFallbackCreatedDate,
            decSolvedInDec,
            decSoftDeleted);
        await ctx.SaveChangesAsync();

        // Correspondences
        ctx.Correspondences.AddRange(
            // Dec awaiting reply + overdue
            new Correspondence
            {
                CaseId = decOverdueUrgent.Id,
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0001",
                MessageContent = "مراسلة متأخرة في ديسمبر",
                SentDate = new DateTime(2026, 12, 2),
                RequiresReply = true,
                ExpectedReplyDate = new DateTime(2026, 12, 10),
                CreatedById = admin.Id
            },
            // Dec replied (NOT pending)
            new Correspondence
            {
                CaseId = decDueSoon.Id,
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0002",
                MessageContent = "مراسلة تم الرد عليها",
                SentDate = new DateTime(2026, 12, 17),
                RequiresReply = true,
                ResponseDate = new DateTime(2026, 12, 19),
                ResponseContent = "تم الرد الرسمي",
                CreatedById = admin.Id
            },
            // Nov awaiting reply (not yet overdue)
            new Correspondence
            {
                CaseId = novStillActiveOverdue.Id,
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0003",
                MessageContent = "مراسلة من نوفمبر بانتظار الرد",
                SentDate = new DateTime(2026, 11, 25),
                RequiresReply = true,
                ExpectedReplyDate = today.AddDays(5),
                CreatedById = admin.Id
            },
            // Soft-deleted Dec correspondence -> MUST be excluded
            new Correspondence
            {
                CaseId = decOverdueUrgent.Id,
                CaseSequenceNumber = 2,
                YearlySequenceNumber = "2026-0004",
                MessageContent = "مراسلة محذوفة",
                SentDate = new DateTime(2026, 12, 3),
                RequiresReply = true,
                ExpectedReplyDate = new DateTime(2026, 12, 5),
                IsDeleted = true,
                CreatedById = admin.Id
            },
            // Correspondence under soft-deleted Case -> MUST be excluded
            new Correspondence
            {
                CaseId = decSoftDeleted.Id,
                CaseSequenceNumber = 1,
                YearlySequenceNumber = "2026-0005",
                MessageContent = "مراسلة لشكوى محذوفة",
                SentDate = new DateTime(2026, 12, 10),
                RequiresReply = true,
                ExpectedReplyDate = new DateTime(2026, 12, 12),
                CreatedById = admin.Id
            });

        // CaseActions
        ctx.CaseActions.AddRange(
            new CaseAction { CaseId = decOverdueUrgent.Id, ActionDate = new DateTime(2026, 12, 2), ActionType = CaseActionTypes.TechnicalInspection, Notes = "فحص 1", PerformedByEmployeeId = empA.Id, CreatedDate = new DateTime(2026, 12, 2) },
            new CaseAction { CaseId = decDueSoon.Id, ActionDate = new DateTime(2026, 12, 18), ActionType = CaseActionTypes.FollowUp, Notes = "متابعة 1", PerformedByEmployeeId = empB.Id, CreatedDate = new DateTime(2026, 12, 18) },
            new CaseAction { CaseId = decSolvedInDec.Id, ActionDate = new DateTime(2026, 12, 15), ActionType = CaseActionTypes.StatusUpdate, Notes = "إغلاق", PerformedByEmployeeId = empA.Id, CreatedDate = new DateTime(2026, 12, 15) },
            // Nov action -> excluded from Dec count
            new CaseAction { CaseId = novSolvedInNov.Id, ActionDate = new DateTime(2026, 11, 7), ActionType = CaseActionTypes.FollowUp, Notes = "نوفمبر", PerformedByEmployeeId = empA.Id, CreatedDate = new DateTime(2026, 11, 7) },
            // Soft-deleted action -> excluded
            new CaseAction { CaseId = decOverdueUrgent.Id, ActionDate = new DateTime(2026, 12, 4), ActionType = CaseActionTypes.FollowUp, Notes = "محذوف", PerformedByEmployeeId = empA.Id, CreatedDate = new DateTime(2026, 12, 4), IsDeleted = true },
            // Action on soft-deleted case -> excluded
            new CaseAction { CaseId = decSoftDeleted.Id, ActionDate = new DateTime(2026, 12, 10), ActionType = CaseActionTypes.FollowUp, Notes = "شكوى محذوفة", PerformedByEmployeeId = empA.Id, CreatedDate = new DateTime(2026, 12, 10) });

        await ctx.SaveChangesAsync();

        return (factory, admin, empA, empB, catSla5, catSla10, catNoSla);
    }

    // =========================================================================
    // T31 — Dashboard KPI 1:1 Reconciliation + MoM + SLA + Correspondences + CaseActions + Guards
    // =========================================================================

    [Fact]
    public async Task T31_MonthlyReport_MatchesDashboardKpis1To1_WithMoM_Sla_Correspondences_CaseActions_AndSoftDeleteExclusion()
    {
        var fixedNow = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(fixedNow);
        var (factory, admin, empA, empB, catSla5, _, _) = await SeedMultiMonthDatasetAsync("reconcile_kpi", fixedNow.DateTime.Date);

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);

        var statsService = new CaseStatisticsService(factory, timeProvider);
        var reportService = new MonthlyManagementReportService(factory, statsService, session, timeProvider: timeProvider);

        var stats = await statsService.GetCaseStatisticsAsync();
        var report = await reportService.BuildReportDataAsync(new MonthlyReportRequest
        {
            Year = 2026,
            Month = 12,
            IncludeCaseDetails = true,
            IncludePreviousMonthComparison = true
        });

        // 1. Exact 1:1 Dashboard Snapshot parity
        Assert.Equal(stats.TotalCases, report.DashboardSnapshot.TotalCases);
        Assert.Equal(stats.ActiveCases, report.DashboardSnapshot.ActiveCases);
        Assert.Equal(stats.NewCases, report.DashboardSnapshot.NewCases);
        Assert.Equal(stats.InProgressCases, report.DashboardSnapshot.InProgressCases);
        Assert.Equal(stats.SolvedCases, report.DashboardSnapshot.SolvedCases);
        Assert.Equal(stats.ClosedCases, report.DashboardSnapshot.ClosedCases);
        Assert.Equal(stats.CasesThisMonth, report.DashboardSnapshot.CasesThisMonth);
        Assert.Equal(stats.CasesThisYear, report.DashboardSnapshot.CasesThisYear);
        Assert.Equal(stats.OverdueSlaCasesCount, report.DashboardSnapshot.OverdueSlaCasesCount);
        Assert.Equal(stats.DueSoonSlaCasesCount, report.DashboardSnapshot.DueSoonSlaCasesCount);
        Assert.Equal(stats.PendingReplyCorrespondencesCount, report.DashboardSnapshot.PendingReplyCorrespondencesCount);
        Assert.Equal(stats.OverdueExpectedReplyCorrespondencesCount, report.DashboardSnapshot.OverdueExpectedReplyCorrespondencesCount);
        Assert.Equal(stats.AverageResolutionTime, report.DashboardSnapshot.OverallAverageResolutionDays, precision: 6);
        Assert.Equal(stats.ActiveCasesUnderOneYear, report.DashboardSnapshot.ActiveCasesUnderOneYear);
        Assert.Equal(stats.ActiveCasesOneToThreeYears, report.DashboardSnapshot.ActiveCasesOneToThreeYears);
        Assert.Equal(stats.ActiveCasesThreeToFiveYears, report.DashboardSnapshot.ActiveCasesThreeToFiveYears);
        Assert.Equal(stats.ActiveCasesOverFiveYears, report.DashboardSnapshot.ActiveCasesOverFiveYears);
        Assert.Equal(stats.ActiveCasesUnknownAge, report.DashboardSnapshot.ActiveCasesUnknownAge);

        // 2. Exact CasesThisMonth reconciliation for the current calendar month (4 non-deleted Dec cases)
        Assert.Equal(4, stats.CasesThisMonth);
        Assert.Equal(stats.CasesThisMonth, report.ExecutiveKpis.ReceivedInMonthCount);
        Assert.Equal(2, report.ExecutiveKpis.ResolvedInMonthCount); // decSolvedInDec (10d) + novClosedInDec (20d)
        Assert.Equal(50.0, report.ExecutiveKpis.MonthlyResolutionRatePercent, precision: 1);
        Assert.Equal(15.0, report.ExecutiveKpis.MonthlyAverageResolutionDays, precision: 2);
        Assert.Equal(3, report.ExecutiveKpis.CaseActionsInMonthCount); // Excludes Nov, soft-deleted action, and soft-deleted case action

        // 3. Exact MoM Delta (Nov had 3 received, 1 resolved; Dec had 4 received, 2 resolved)
        Assert.NotNull(report.ExecutiveKpis.ReceivedMoM);
        Assert.Equal(4, report.ExecutiveKpis.ReceivedMoM!.CurrentCount);
        Assert.Equal(3, report.ExecutiveKpis.ReceivedMoM.PreviousCount);
        Assert.Equal(1, report.ExecutiveKpis.ReceivedMoM.Delta);
        Assert.Equal(33.3, report.ExecutiveKpis.ReceivedMoM.PercentChange!.Value, precision: 1);

        Assert.NotNull(report.ExecutiveKpis.ResolvedMoM);
        Assert.Equal(2, report.ExecutiveKpis.ResolvedMoM!.CurrentCount);
        Assert.Equal(1, report.ExecutiveKpis.ResolvedMoM.PreviousCount);
        Assert.Equal(1, report.ExecutiveKpis.ResolvedMoM.Delta);
        Assert.Equal(100.0, report.ExecutiveKpis.ResolvedMoM.PercentChange!.Value, precision: 1);

        // 4. Breakdowns reconcile cleanly to Dashboard active & SLA totals
        Assert.Equal(4, report.StatusBreakdown.Sum(s => s.MonthlyCount));
        Assert.Equal(4, report.PriorityBreakdown.Sum(p => p.MonthlyCount));
        Assert.Equal(stats.ActiveCases, report.CategoryBreakdown.Sum(c => c.ActiveBacklogCount));
        Assert.Equal(stats.OverdueSlaCasesCount, report.CategoryBreakdown.Sum(c => c.OverdueSlaCount));
        Assert.Equal(stats.ActiveCases, report.EmployeePerformance.Sum(e => e.ActiveOpenCount));
        Assert.Equal(stats.OverdueSlaCasesCount, report.EmployeePerformance.Sum(e => e.OverdueSlaCount));

        // Category SLA compliance check for catSla5: 3 active (novStillActiveOverdue + decOverdueUrgent = 2 overdue, decDueSoon = 1 non-overdue) -> 33.3%
        var cat5Row = report.CategoryBreakdown.Single(c => c.CategoryId == catSla5.Id);
        Assert.Equal(5, cat5Row.SlaTargetDays);
        Assert.Equal(3, cat5Row.ActiveBacklogCount);
        Assert.Equal(2, cat5Row.OverdueSlaCount);
        Assert.Equal(33.3, cat5Row.SlaCompliancePercent!.Value, precision: 1);

        // Employee workload check
        var empARow = report.EmployeePerformance.Single(e => e.EmployeeId == empA.Id);
        Assert.Equal(2, empARow.AssignedInMonthCount);
        Assert.Equal(1, empARow.ResolvedInMonthCount);
        Assert.Equal(2, empARow.ActiveOpenCount);
        Assert.Equal(2, empARow.OverdueSlaCount);

        var empBRow = report.EmployeePerformance.Single(e => e.EmployeeId == empB.Id);
        Assert.Equal(1, empBRow.AssignedInMonthCount);
        Assert.Equal(1, empBRow.ResolvedInMonthCount);
        Assert.Equal(1, empBRow.ActiveOpenCount);
        Assert.Equal(0, empBRow.OverdueSlaCount);

        // Correspondences summary
        Assert.Equal(2, report.CorrespondencesSummary.SentInMonthCount);
        Assert.Equal(1, report.CorrespondencesSummary.AwaitingReplyInMonthCount);
        Assert.Equal(1, report.CorrespondencesSummary.OverdueReplyInMonthCount);
        Assert.Equal(2, report.CorrespondencesSummary.OverallPendingReplyCount);
        Assert.Equal(1, report.CorrespondencesSummary.OverallOverdueReplyCount);

        // Urgent/Overdue Focus List (Overdue cases ordered by OverdueDays descending first)
        Assert.Equal(3, report.UrgentAndOverdueFocusCases.Count);
        Assert.Equal("2026-11-0003", report.UrgentAndOverdueFocusCases[0].CaseNumber); // 25 days overdue
        Assert.Equal("2026-12-0001", report.UrgentAndOverdueFocusCases[1].CaseNumber); // 14 days overdue + Urgent
        Assert.Equal("2026-12-0002", report.UrgentAndOverdueFocusCases[2].CaseNumber); // DueSoon

        // Monthly details exclude soft-deleted & Nov cases, ordered chronologically
        Assert.Equal(4, report.MonthlyCases.Count);
        Assert.Equal(new[] { "2026-12-0001", "2026-12-0004", "2026-12-0002", "2026-12-0003" }, report.MonthlyCases.Select(c => c.CaseNumber).ToArray());

        // 5. Optional flags disabled never throw
        var compactReport = await reportService.BuildReportDataAsync(new MonthlyReportRequest
        {
            Year = 2026,
            Month = 12,
            IncludeCaseDetails = false,
            IncludePreviousMonthComparison = false
        });
        Assert.Null(compactReport.ExecutiveKpis.ReceivedMoM);
        Assert.Null(compactReport.ExecutiveKpis.ResolvedMoM);
        Assert.Empty(compactReport.MonthlyCases);

        // 6. Year & Month validation guards
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            reportService.BuildReportDataAsync(new MonthlyReportRequest { Year = 1900, Month = 1 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            reportService.BuildReportDataAsync(new MonthlyReportRequest { Year = 2101, Month = 1 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            reportService.BuildReportDataAsync(new MonthlyReportRequest { Year = 2026, Month = 0 }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            reportService.BuildReportDataAsync(new MonthlyReportRequest { Year = 2026, Month = 13 }));
    }

    // =========================================================================
    // T31 — Empty Month (0 Cases) Safety: Zero NaN/Infinity, Valid Word & Zero Excel Formula Errors
    // =========================================================================

    [Fact]
    public async Task T31_EmptyMonth_ZeroDivisionSafety_ValidWordSchema_AndZeroExcelFormulaErrors()
    {
        var dbPath = Path.Combine(_tempRoot, "empty_month.db");
        var factory = new TestDbContextFactory(dbPath);
        await using (var ctx = factory.CreateDbContext())
        {
            await ctx.Database.MigrateAsync();
        }

        var timeProvider = new FakeTimeProvider(new DateTimeOffset(2026, 2, 10, 9, 0, 0, TimeSpan.Zero));
        var statsService = new CaseStatisticsService(factory, timeProvider);
        var reportService = new MonthlyManagementReportService(factory, statsService, timeProvider: timeProvider);

        var data = await reportService.BuildReportDataAsync(new MonthlyReportRequest
        {
            Year = 2025,
            Month = 1,
            IncludeCaseDetails = true,
            IncludePreviousMonthComparison = true
        });

        Assert.Equal(0, data.ExecutiveKpis.ReceivedInMonthCount);
        Assert.Equal(0, data.ExecutiveKpis.ResolvedInMonthCount);
        Assert.False(double.IsNaN(data.ExecutiveKpis.MonthlyResolutionRatePercent));
        Assert.False(double.IsInfinity(data.ExecutiveKpis.MonthlyResolutionRatePercent));
        Assert.False(double.IsNaN(data.ExecutiveKpis.MonthlyAverageResolutionDays));
        Assert.Equal(0.0, data.ExecutiveKpis.MonthlyResolutionRatePercent);
        Assert.Equal(0.0, data.ExecutiveKpis.MonthlyAverageResolutionDays);
        Assert.NotNull(data.ExecutiveKpis.ReceivedMoM);
        Assert.Null(data.ExecutiveKpis.ReceivedMoM!.PercentChange);
        Assert.Empty(data.MonthlyCases);

        // Word export on empty month passes OpenXmlValidator with 0 errors
        var wordPath = Path.Combine(_tempRoot, "empty_report.docx");
        await reportService.ExportMonthlyReportToWordAsync(data, wordPath);
        Assert.True(File.Exists(wordPath));
        using (var doc = WordprocessingDocument.Open(wordPath, isEditable: false))
        {
            var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
            var errors = validator.Validate(doc).ToList();
            Assert.True(
                errors.Count == 0,
                $"Empty-month .docx had OpenXmlValidator errors: {string.Join(" | ", errors.Select(e => $"{e.Path?.XPath}: {e.Description}"))}");
        }

        // Excel export on empty month has 4 RTL sheets and ZERO formula errors (#REF!, #DIV/0!, #VALUE!, #NAME?)
        var excelPath = Path.Combine(_tempRoot, "empty_report.xlsx");
        await reportService.ExportMonthlyReportToExcelAsync(data, excelPath);
        Assert.True(File.Exists(excelPath));
        using (var wb = new XLWorkbook(excelPath))
        {
            Assert.Equal(4, wb.Worksheets.Count);
            foreach (var ws in wb.Worksheets)
            {
                Assert.True(ws.RightToLeft);
                foreach (var cell in ws.CellsUsed().Where(c => c.HasFormula))
                {
                    var evaluated = cell.Value;
                    Assert.False(
                        evaluated.IsError,
                        $"Formula error on empty-month sheet '{ws.Name}' cell {cell.Address}: formula='{cell.FormulaA1}', value='{evaluated}'");
                }
            }
        }
    }

    // =========================================================================
    // T31 — Word .docx OpenXmlValidator (0 Errors), RTL Structure, Formal Arabic, Audit & .tmp Cleanup
    // =========================================================================

    [Fact]
    public async Task T31_WordExport_OpenXmlValidatorZeroErrors_RtlStructure_FormalArabic_AuditLog_AndTempCleanup()
    {
        var fixedNow = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(fixedNow);
        var (factory, admin, _, _, _, _, _) = await SeedMultiMonthDatasetAsync("word_export", fixedNow.DateTime.Date);

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);
        var statsService = new CaseStatisticsService(factory, timeProvider);
        var reportService = new MonthlyManagementReportService(factory, statsService, session, timeProvider: timeProvider);

        var data = await reportService.BuildReportDataAsync(new MonthlyReportRequest
        {
            Year = 2026,
            Month = 12,
            IncludeCaseDetails = true,
            IncludePreviousMonthComparison = true
        });

        var wordOutDir = Path.Combine(_tempRoot, "word_out");
        Directory.CreateDirectory(wordOutDir);
        var wordPath = Path.Combine(wordOutDir, reportService.GetDefaultWordFileName(2026, 12));

        var savedPath = await reportService.ExportMonthlyReportToWordAsync(data, wordPath);
        Assert.Equal(wordPath, savedPath);
        Assert.True(File.Exists(savedPath));
        Assert.Empty(Directory.GetFiles(wordOutDir, "*.tmp"));

        using (var doc = WordprocessingDocument.Open(savedPath, isEditable: false))
        {
            // 1. Zero OOXML schema errors (prevents Microsoft Word repair prompt)
            var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
            var validationErrors = validator.Validate(doc).ToList();
            Assert.True(
                validationErrors.Count == 0,
                $"Monthly Word report has OpenXmlValidator errors: {string.Join(" | ", validationErrors.Select(e => $"{e.Path?.XPath}: {e.Description}"))}");

            var body = doc.MainDocumentPart!.Document.Body!;
            var allText = body.InnerText;

            // 2. Formal Arabic terminology (zero "قضية") + verbatim SubscriberNumber + executive sections
            Assert.Contains("التقرير الإداري الشهري للشكاوى", allText);
            Assert.Contains("ديسمبر 2026", allText);
            Assert.Contains("01/09/15/15/01/01/00", allText);
            Assert.Contains("رقم الشكوى", allText);
            Assert.Contains("موضوع الشكوى", allText);
            Assert.DoesNotContain("قضية", allText);

            // 3. RTL OOXML structural tags
            Assert.NotEmpty(body.Descendants<BiDi>());
            Assert.NotEmpty(body.Descendants<RightToLeftText>());
            var tables = body.Descendants<Table>().ToList();
            Assert.True(tables.Count >= 7, $"Expected at least 7 executive/breakdown/appendix tables, found {tables.Count}");
            Assert.All(tables, t => Assert.NotNull(t.GetFirstChild<TableProperties>()?.GetFirstChild<BiDiVisual>()));
            Assert.NotEmpty(body.Descendants<TableHeader>());
            Assert.NotEmpty(body.Descendants<CantSplit>());

            // 4. Dynamic PAGE & NUMPAGES fields in Footer
            var footerFieldCodes = doc.MainDocumentPart.FooterParts
                .SelectMany(fp => fp.Footer.Descendants<FieldCode>())
                .Select(fc => fc.Text.Trim())
                .ToList();
            Assert.Contains("PAGE", footerFieldCodes);
            Assert.Contains("NUMPAGES", footerFieldCodes);
        }

        // 5. Compact Word export (IncludeCaseDetails = false, IncludePreviousMonthComparison = false) also passes OpenXmlValidator
        var compactData = await reportService.BuildReportDataAsync(new MonthlyReportRequest
        {
            Year = 2026,
            Month = 12,
            IncludeCaseDetails = false,
            IncludePreviousMonthComparison = false
        });
        var compactWordPath = Path.Combine(wordOutDir, "compact_monthly.docx");
        await reportService.ExportMonthlyReportToWordAsync(compactData, compactWordPath);
        using (var doc = WordprocessingDocument.Open(compactWordPath, isEditable: false))
        {
            var errors = new OpenXmlValidator(FileFormatVersions.Office2019).Validate(doc).ToList();
            Assert.Empty(errors);
        }

        // 6. AuditLog entry recorded with Arabic diff labels
        await using (var ctx = factory.CreateDbContext())
        {
            var audit = await ctx.AuditLogs.AsNoTracking()
                .Where(l => l.ActionType == "تصدير تقرير إداري شهري")
                .OrderByDescending(l => l.Id)
                .FirstOrDefaultAsync();
            Assert.NotNull(audit);
            var diff = AuditLogDiffHelper.ComputeDiff(audit!.OldValues, audit.NewValues);
            Assert.Contains(diff.Rows, r => r.FieldLabel == "سنة التقرير" && r.NewValue == "2026");
            Assert.Contains(diff.Rows, r => r.FieldLabel == "شهر التقرير" && r.NewValue == "12");
            Assert.Contains(diff.Rows, r => r.FieldLabel == "فترة التقرير" && r.NewValue == "2026-12");
        }

        // 7. Cancellation cleans up .tmp and does not create target file
        var cancelWordPath = Path.Combine(wordOutDir, "cancelled_report.docx");
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                reportService.ExportMonthlyReportToWordAsync(data, cancelWordPath, cancellationToken: cts.Token));
        }

        Assert.False(File.Exists(cancelWordPath));
        Assert.Empty(Directory.GetFiles(wordOutDir, "*.tmp"));
    }

    // =========================================================================
    // T31 — Excel 4 RTL Sheets, Live Canonical English Formulas, Formula-Injection Protection & .tmp Cleanup
    // =========================================================================

    [Fact]
    public async Task T31_ExcelExport_FourRtlSheets_LiveFormulas_FormulaInjectionProtection_AndTempCleanup()
    {
        var fixedNow = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(fixedNow);
        var (factory, admin, _, _, _, _, _) = await SeedMultiMonthDatasetAsync(
            "excel_export",
            fixedNow.DateTime.Date,
            includeFormulaTriggers: true);

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);
        var statsService = new CaseStatisticsService(factory, timeProvider);
        var reportService = new MonthlyManagementReportService(factory, statsService, session, timeProvider: timeProvider);

        var data = await reportService.BuildReportDataAsync(new MonthlyReportRequest
        {
            Year = 2026,
            Month = 12,
            IncludeCaseDetails = true,
            IncludePreviousMonthComparison = true
        });

        var excelOutDir = Path.Combine(_tempRoot, "excel_out");
        Directory.CreateDirectory(excelOutDir);
        var excelPath = Path.Combine(excelOutDir, reportService.GetDefaultExcelFileName(2026, 12));

        var savedPath = await reportService.ExportMonthlyReportToExcelAsync(data, excelPath);
        Assert.Equal(excelPath, savedPath);
        Assert.True(File.Exists(savedPath));
        Assert.Empty(Directory.GetFiles(excelOutDir, "*.tmp"));

        using (var wb = new XLWorkbook(savedPath))
        {
            // 1. Exact 4 RTL sheets
            Assert.Equal(
                new[]
                {
                    MonthlyManagementReportService.ExecutiveSummarySheetName,
                    MonthlyManagementReportService.CategoriesSlaSheetName,
                    MonthlyManagementReportService.EmployeePerformanceSheetName,
                    MonthlyManagementReportService.MonthlyCasesSheetName
                },
                wb.Worksheets.Select(w => w.Name).ToArray());

            foreach (var ws in wb.Worksheets)
            {
                Assert.True(ws.RightToLeft);
            }

            // 2. Evaluate EVERY formula cell across all 4 sheets -> 0 errors
            var summarySheet = wb.Worksheet(MonthlyManagementReportService.ExecutiveSummarySheetName);
            var catSheet = wb.Worksheet(MonthlyManagementReportService.CategoriesSlaSheetName);
            var empSheet = wb.Worksheet(MonthlyManagementReportService.EmployeePerformanceSheetName);
            var casesSheet = wb.Worksheet(MonthlyManagementReportService.MonthlyCasesSheetName);

            var allFormulaCells = wb.Worksheets
                .SelectMany(ws => ws.CellsUsed().Where(c => c.HasFormula).Select(c => (Sheet: ws.Name, Cell: c)))
                .ToList();
            Assert.NotEmpty(allFormulaCells);

            foreach (var (sheetName, cell) in allFormulaCells)
            {
                var evaluated = cell.Value;
                Assert.False(
                    evaluated.IsError,
                    $"Formula error on '{sheetName}' {cell.Address}: formula='{cell.FormulaA1}', value='{evaluated}'");
            }

            // Verify canonical single-quoted cross-sheet formulas exist on Executive Summary
            var summaryFormulas = summarySheet.CellsUsed().Where(c => c.HasFormula).Select(c => c.FormulaA1).ToList();
            Assert.Contains(summaryFormulas, f => f.Contains("'شكاوى الشهر'!", StringComparison.Ordinal) && f.StartsWith("COUNTA(", StringComparison.Ordinal));
            Assert.Contains(summaryFormulas, f => f.Contains("'شكاوى الشهر'!", StringComparison.Ordinal) && f.StartsWith("COUNTIF(", StringComparison.Ordinal));
            Assert.Contains(summaryFormulas, f => f.Contains("'التصنيفات وSLA'!", StringComparison.Ordinal) && f.StartsWith("SUM(", StringComparison.Ordinal));
            Assert.Contains(summaryFormulas, f => f.Contains("'أداء الموظفين'!", StringComparison.Ordinal) && f.StartsWith("SUM(", StringComparison.Ordinal));

            // Verify totals on Sheet 2 & Sheet 3 evaluate to exact Dashboard numbers
            var catTotalRow = catSheet.CellsUsed().First(c => c.GetString() == "الإجمالي").Address.RowNumber;
            Assert.Equal(4, (int)catSheet.Cell(catTotalRow, 2).Value.GetNumber()); // Received in Dec
            Assert.Equal(2, (int)catSheet.Cell(catTotalRow, 3).Value.GetNumber()); // Resolved in Dec
            Assert.Equal(4, (int)catSheet.Cell(catTotalRow, 4).Value.GetNumber()); // Active backlog
            Assert.Equal(2, (int)catSheet.Cell(catTotalRow, 6).Value.GetNumber()); // Overdue SLA

            var empTotalRow = empSheet.CellsUsed().First(c => c.GetString() == "الإجمالي").Address.RowNumber;
            Assert.Equal(4, (int)empSheet.Cell(empTotalRow, 2).Value.GetNumber());
            Assert.Equal(2, (int)empSheet.Cell(empTotalRow, 3).Value.GetNumber());
            Assert.Equal(4, (int)empSheet.Cell(empTotalRow, 4).Value.GetNumber());
            Assert.Equal(2, (int)empSheet.Cell(empTotalRow, 5).Value.GetNumber());

            // 3. Sheet 4 (شكاوى الشهر): AutoFilter, Frozen row 1, formal Arabic headers, yyyy/MM/dd dates, verbatim SubscriberNumber
            Assert.True(casesSheet.AutoFilter.IsEnabled);
            Assert.Equal(1, casesSheet.SheetView.SplitRow);
            var headers = Enumerable.Range(1, 14).Select(col => casesSheet.Cell(1, col).GetString()).ToList();
            Assert.Contains("رقم الشكوى", headers);
            Assert.Contains("موضوع الشكوى", headers);
            Assert.Contains("عنوان السكن", headers);
            Assert.All(headers, h => Assert.DoesNotContain("قضية", h));

            Assert.Equal("01/09/15/15/01/01/00", casesSheet.Cell(2, 3).GetString());
            Assert.Equal("2026/12/01", casesSheet.Cell(2, 9).GetString());

            // 4. Formula-Injection protection across ALL 4 sheets (IncludeQuotePrefix = true & "@" text format)
            var preparedByCell = summarySheet.CellsUsed().First(c => c.GetString() == "=مدير_التقرير");
            Assert.True(preparedByCell.Style.IncludeQuotePrefix);
            Assert.Equal("@", preparedByCell.Style.NumberFormat.Format);

            var formulaCatCell = catSheet.CellsUsed().First(c => c.GetString() == "=تصنيف_عداد");
            Assert.True(formulaCatCell.Style.IncludeQuotePrefix);
            Assert.Equal("@", formulaCatCell.Style.NumberFormat.Format);

            var formulaEmpCell = empSheet.CellsUsed().First(c => c.GetString() == "+أحمد_المسؤول");
            Assert.True(formulaEmpCell.Style.IncludeQuotePrefix);
            Assert.Equal("@", formulaEmpCell.Style.NumberFormat.Format);

            // Sheet 4 Row 2 holds decOverdueUrgent with formula-trigger payloads across all 6 OWASP triggers (=, +, -, @, \t, \r)
            foreach (var (col, expectedSubstring) in new[]
            {
                (2, "@عميل_حقن"),
                (4, "01012345678"),      // Raw stored value starts with \r (XML 1.0 normalizes CR->LF on reload; IncludeQuotePrefix protects it!)
                (5, "=تصنيف_عداد"),
                (8, "+أحمد_المسؤول"),
                (13, "-موضوع_حقن_عاجل"),
                (14, "\tحي_المعادي")
            })
            {
                var cell = casesSheet.Cell(2, col);
                Assert.False(cell.HasFormula, $"Cell (2,{col}) must never be parsed as a formula");
                Assert.Contains(expectedSubstring, cell.GetString(), StringComparison.Ordinal);
                Assert.True(cell.Style.IncludeQuotePrefix, $"Missing IncludeQuotePrefix on Sheet 4 cell (2,{col}) for '{expectedSubstring}'");
                Assert.Equal("@", cell.Style.NumberFormat.Format);
            }
        }

        // 5. Cancellation leaves 0 .tmp files and does not create target file
        var cancelExcelPath = Path.Combine(excelOutDir, "cancelled_report.xlsx");
        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                reportService.ExportMonthlyReportToExcelAsync(data, cancelExcelPath, cancellationToken: cts.Token));
        }

        Assert.False(File.Exists(cancelExcelPath));
        Assert.Empty(Directory.GetFiles(excelOutDir, "*.tmp"));
    }

    // =========================================================================
    // T19 / T31 — Core WPF-Free, 19 Untouched Migrations, XAML Hygiene & STA Icon Load
    // =========================================================================

    [Fact]
    public void T19_T31_CoreWpfFree_ZeroPendingMigrations_XamlHygiene_AndStaAppThemeIcon()
    {
        var repoRoot = ResolveRepoRoot();

        // 1. Core remains 100% WPF-free
        foreach (var coreFile in new[]
        {
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Models", "MonthlyManagementReportModels.cs"),
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", "IMonthlyManagementReportService.cs"),
            Path.Combine(repoRoot, "CustomerIssuesManager.Core", "Services", "MonthlyManagementReportService.cs")
        })
        {
            var src = File.ReadAllText(coreFile);
            Assert.DoesNotContain("using System.Windows", src, StringComparison.Ordinal);
            Assert.DoesNotContain("MessageBox.Show", src, StringComparison.Ordinal);
        }

        // 2. MonthlyReportDialog.xaml hygiene: zero hardcoded numeric FontSize, zero raw emojis, zero "قضية", CloseButton not red
        var dialogXaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "MonthlyReportDialog.xaml"));
        var hardcodedFontSizeRegex = new Regex("FontSize=\"[0-9.]+\"", RegexOptions.CultureInvariant);
        Assert.DoesNotMatch(hardcodedFontSizeRegex, dialogXaml);
        Assert.DoesNotContain("قضية", dialogXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("⚠", dialogXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("📋", dialogXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("DangerButtonStyle", dialogXaml, StringComparison.Ordinal);

        // 3. Entry points wired cleanly inside DashboardReportsPrintMenuItem & MainReportsPrintMenuItem (D2.2/D2.3)
        var dashboardXaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "DashboardWindow.xaml"));
        Assert.Contains("x:Name=\"DashboardReportsPrintMenuItem\"", dashboardXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"OpenMonthlyReportMenuItem\"", dashboardXaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"DashboardMoreMenuItem\"", dashboardXaml, StringComparison.Ordinal);
        Assert.Contains("Data=\"{StaticResource IconMoreGeometry}\"", dashboardXaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Header=\"⚙ المزيد\"", dashboardXaml, StringComparison.Ordinal);

        var mainXaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "MainWindow.xaml"));
        Assert.Contains("x:Name=\"MonthlyReportMenuItem\"", mainXaml, StringComparison.Ordinal);

        // 4. Verify 19 migrations intact & zero pending model changes
        var dbPath = Path.Combine(_tempRoot, "migration_check.db");
        var factory = new TestDbContextFactory(dbPath);
        using (var ctx = factory.CreateDbContext())
        {
            Assert.Equal(23, ctx.Database.GetMigrations().Count());
            ctx.Database.Migrate();
            Assert.False(ctx.Database.HasPendingModelChanges());
        }

        // 5. STA load of IconMonthlyReportGeometry from AppTheme.xaml without creating System.Windows.Application
        RunOnStaThread(() =>
        {
            Assert.Null(System.Windows.Application.Current);

            var theme = Sprint32BulkActionsAndExcelImportTests.LoadAppThemeResourceDictionary();
            Assert.True(theme.Contains("IconMonthlyReportGeometry"));
            var geom = Assert.IsType<StreamGeometry>(theme["IconMonthlyReportGeometry"]);
            Assert.False(geom.Bounds.IsEmpty);
        });
    }

    // =========================================================================
    // T31 — MonthlyReportDialog Resource Audit + Real STA Instantiation & Interaction
    // =========================================================================

    [Fact]
    public async Task T31_MonthlyReportDialog_AllStaticResourcesResolve_AndStaInstantiationAndInteractionSucceed()
    {
        var repoRoot = ResolveRepoRoot();
        var dialogXaml = File.ReadAllText(Path.Combine(repoRoot, "CustomerIssuesManager", "MonthlyReportDialog.xaml"));

        var referencedResourceKeys = Regex.Matches(
                dialogXaml,
                @"\{(?:StaticResource|DynamicResource)\s+([^}\s,]+)")
            .Select(m => m.Groups[1].Value)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(referencedResourceKeys);

        var fixedNow = new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        var timeProvider = new FakeTimeProvider(fixedNow);
        var (factory, admin, _, _, _, _, _) = await SeedMultiMonthDatasetAsync("dialog_sta", fixedNow.DateTime.Date);

        var session = new CurrentUserSession();
        session.SetCurrentUser(admin);
        var statsService = new CaseStatisticsService(factory, timeProvider);
        var reportService = new MonthlyManagementReportService(factory, statsService, session, timeProvider: timeProvider);

        RunOnStaThread(() =>
        {
            Assert.Null(System.Windows.Application.Current);

            var mergedResources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();

            // 1. Verify EVERY StaticResource/DynamicResource key resolves
            var missingKeys = referencedResourceKeys
                .Where(key => !mergedResources.Contains(key) || mergedResources[key] == null)
                .ToList();
            Assert.True(
                missingKeys.Count == 0,
                $"MonthlyReportDialog.xaml references missing resource key(s): {string.Join(", ", missingKeys)}");

            // 2. Instantiate dialog on STA -> InitializeComponent() must succeed cleanly
            var dialog = new MonthlyReportDialog(reportService, session, mergedResources, timeProvider);

            Assert.NotNull(dialog.YearComboBox);
            Assert.NotNull(dialog.MonthComboBox);
            Assert.NotNull(dialog.CurrentMonthPresetButton);
            Assert.NotNull(dialog.PreviousMonthPresetButton);
            Assert.NotNull(dialog.IncludeMoMComparisonCheckBox);
            Assert.NotNull(dialog.IncludeCaseDetailsCheckBox);
            Assert.NotNull(dialog.MonthReceivedValueText);
            Assert.NotNull(dialog.MonthResolvedValueText);
            Assert.NotNull(dialog.OverdueSlaValueText);
            Assert.NotNull(dialog.PendingRepliesValueText);
            Assert.NotNull(dialog.ExportWordButton);
            Assert.NotNull(dialog.ExportExcelButton);
            Assert.NotNull(dialog.ExportBothButton);
            Assert.NotNull(dialog.OpenExportFolderButton);
            Assert.NotNull(dialog.CloseButton);

            Assert.Equal(2026, dialog.SelectedYear);
            Assert.Equal(12, dialog.SelectedMonth);
            Assert.False(dialog.OpenExportFolderButton.IsEnabled);

            // 3. Exercise Year/Month selection changes, checkbox toggles, and preset buttons (zero exceptions)
            dialog.MonthComboBox.SelectedIndex = 0; // January
            Assert.Equal(1, dialog.SelectedMonth);

            dialog.YearComboBox.SelectedItem = 2025;
            Assert.Equal(2025, dialog.SelectedYear);

            dialog.IncludeMoMComparisonCheckBox.IsChecked = false;
            dialog.IncludeCaseDetailsCheckBox.IsChecked = false;
            dialog.IncludeMoMComparisonCheckBox.IsChecked = true;
            dialog.IncludeCaseDetailsCheckBox.IsChecked = true;

            dialog.PreviousMonthPresetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2026, dialog.SelectedYear);
            Assert.Equal(11, dialog.SelectedMonth);

            dialog.CurrentMonthPresetButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2026, dialog.SelectedYear);
            Assert.Equal(12, dialog.SelectedMonth);
        });
    }
}

/// <summary>
/// Shares RealAppDiValidationCollection so DatabasePathResolver.UseTestPathOverrides never races.
/// </summary>
[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint33RealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint33RealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_33_di_{Guid.NewGuid():N}");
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
    public void T20_AppConfigureServices_ResolvesSprint33ServicesAndSinglePublicConstructors_WithoutTouchingLocalAppData()
    {
        var realLocalAppDataRoot = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            DatabasePathResolver.AppDataFolderName);
        var existedBefore = Directory.Exists(realLocalAppDataRoot);
        var snapshotBefore = SnapshotDirectory(realLocalAppDataRoot);

        // Single unambiguous public constructor check on every new/modified DI type
        foreach (var type in new[]
        {
            typeof(MonthlyManagementReportService),
            typeof(MonthlyReportDialog),
            typeof(DashboardWindow),
            typeof(MainWindow)
        })
        {
            var publicCtors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            Assert.Single(publicCtors);
        }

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

            var reportService = provider.GetRequiredService<IMonthlyManagementReportService>();
            Assert.IsType<MonthlyManagementReportService>(reportService);

            var dialogDescriptor = services.FirstOrDefault(s => s.ServiceType == typeof(MonthlyReportDialog));
            Assert.NotNull(dialogDescriptor);
            Assert.Equal(ServiceLifetime.Transient, dialogDescriptor!.Lifetime);

            // Verify every constructor parameter of MonthlyReportDialog resolves from real App.ConfigureServices
            var dialogCtor = Assert.Single(typeof(MonthlyReportDialog).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
            foreach (var param in dialogCtor.GetParameters())
            {
                var resolved = param.HasDefaultValue
                    ? provider.GetService(param.ParameterType)
                    : provider.GetRequiredService(param.ParameterType);
                Assert.NotNull(resolved);
            }

            // Instantiate MonthlyReportDialog on STA using real DI-resolved services (zero System.Windows.Application)
            Exception? staError = null;
            var thread = new Thread(() =>
            {
                try
                {
                    Assert.Null(System.Windows.Application.Current);
                    var mergedResources = Sprint32BulkActionsAndExcelImportTests.LoadMergedAppResources();
                    var dialog = new MonthlyReportDialog(
                        provider.GetRequiredService<IMonthlyManagementReportService>(),
                        provider.GetRequiredService<ICurrentUserSession>(),
                        mergedResources,
                        provider.GetRequiredService<TimeProvider>());
                    Assert.NotNull(dialog.ExportWordButton);
                    Assert.NotNull(dialog.ExportExcelButton);
                    Assert.NotNull(dialog.ExportBothButton);
                }
                catch (Exception ex)
                {
                    staError = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            Assert.Null(staError);
        }

        // Verify %LocalAppData%\CustomerIssuesManager was 100% untouched
        Assert.Equal(existedBefore, Directory.Exists(realLocalAppDataRoot));
        var snapshotAfter = SnapshotDirectory(realLocalAppDataRoot);
        Assert.Equal(snapshotBefore, snapshotAfter);
    }
}
