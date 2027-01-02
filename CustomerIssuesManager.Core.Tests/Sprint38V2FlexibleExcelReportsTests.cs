using ClosedXML.Excel;
using CustomerIssuesManager;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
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
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint38V2FlexibleExcelReportsTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint38V2FlexibleExcelReportsTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint38_{Guid.NewGuid():N}");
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
                .UseSqlite($"Data Source={dbPath};Foreign Keys=True;")
                .Options;
        }

        public AppDbContext CreateDbContext() => new(_options);

        public Task<AppDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new AppDbContext(_options));
    }

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;

        public FixedTimeProvider(DateTime localDateTime)
        {
            var offset = TimeZoneInfo.Local.GetUtcOffset(localDateTime);
            _utcNow = new DateTimeOffset(localDateTime, offset).ToUniversalTime();
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Local;
    }

    private sealed record SeededEnvironment(
        string DbPath,
        TestDbContextFactory Factory,
        Employee Admin,
        Employee Staff,
        IssueCategory CategoryMain,
        IssueCategory CategoryOther,
        BusinessActivity ActivityBakery,
        MeterCode MeterCodeDigital,
        MeterFaultType FaultTypeStopped,
        TamperingType TamperingTypeSeal);

    private async Task<SeededEnvironment> CreateSeededEnvironmentAsync(string name)
    {
        var dbPath = Path.Combine(_tempRoot, $"{name}.db");
        var factory = new TestDbContextFactory(dbPath);
        await using (var ctx = await factory.CreateDbContextAsync())
        {
            await ctx.Database.MigrateAsync();

            var admin = new Employee
            {
                Name = "مدير النظام",
                PerformanceNumber = "ADM-38",
                Role = EmployeeRoles.Admin,
                IsActive = true,
                PasswordHash = "hash"
            };
            var staff = new Employee
            {
                Name = "موظف خدمة العملاء",
                PerformanceNumber = "EMP-38",
                Role = EmployeeRoles.Employee,
                IsActive = true,
                PasswordHash = "hash"
            };
            ctx.Employees.AddRange(admin, staff);

            var catMain = new IssueCategory { CategoryName = "أعطال وقراءات", IsActive = true };
            var catOther = new IssueCategory { CategoryName = "طلبات نقل وتعاقد", IsActive = true };
            ctx.IssueCategories.AddRange(catMain, catOther);

            var now = new DateTime(2027, 1, 1, 10, 0, 0);
            var bakery = new BusinessActivity { Name = "مخبز بلدي", IsActive = true, CreatedDate = now };
            var meterCode = new MeterCode { Name = "G4-رقمي", IsActive = true, CreatedDate = now };
            var faultType = new MeterFaultType { Name = "توقف كلي للعداد", IsActive = true, CreatedDate = now };
            var tamperingType = new TamperingType { Name = "كسر الختم الرصاصي", IsActive = true, CreatedDate = now };

            ctx.BusinessActivities.Add(bakery);
            ctx.MeterCodes.Add(meterCode);
            ctx.MeterFaultTypes.Add(faultType);
            ctx.TamperingTypes.Add(tamperingType);

            await ctx.SaveChangesAsync();

            return new SeededEnvironment(
                dbPath,
                factory,
                admin,
                staff,
                catMain,
                catOther,
                bakery,
                meterCode,
                faultType,
                tamperingType);
        }
    }

    private static IReadOnlyList<ValidationErrorInfo> ValidateOpenXmlSchema(string xlsxPath)
    {
        using var doc = SpreadsheetDocument.Open(xlsxPath, isEditable: false);
        var validator = new OpenXmlValidator();
        return validator.Validate(doc).ToList();
    }

    #region 1. Catalog, RBAC, ADR-01 Terminology & Audit Labels

    [Fact]
    public async Task V2_FlexibleCatalog_EnforcesRbacAdr01TerminologyColumnOrderAndAuditLabels()
    {
        var env = await CreateSeededEnvironmentAsync("rbac_catalog");
        var timeProvider = new FixedTimeProvider(new DateTime(2027, 1, 15, 12, 0, 0));

        // 1. ADR-01 terminology check across every single field definition
        var allFields = FlexibleReportFieldCatalog.GetAllFields();
        Assert.True(allFields.Count >= 40);
        foreach (var field in allFields)
        {
            Assert.DoesNotContain("قضية", field.ArabicHeader, StringComparison.Ordinal);
            Assert.DoesNotContain("مشكلة", field.ArabicHeader, StringComparison.Ordinal);
            Assert.DoesNotContain("قضية", field.GroupArabicTitle, StringComparison.Ordinal);
            Assert.DoesNotContain("مشكلة", field.GroupArabicTitle, StringComparison.Ordinal);
        }

        // 2. Worksheet names strictly <= 31 chars with zero Excel-illegal characters
        foreach (var sheetName in new[]
                 {
                     FlexibleReportFieldCatalog.MainSheetName,
                     FlexibleReportFieldCatalog.MeterFaultsSheetName,
                     FlexibleReportFieldCatalog.CaseActionsSheetName
                 })
        {
            Assert.InRange(sheetName.Length, 1, 31);
            Assert.Equal(sheetName, FlexibleExcelReportService.SanitizeWorksheetName(sheetName));
        }

        // 3. AuditLogDiffHelper formal Arabic labels for flexible Excel export
        var actionLabel = AuditLogDiffHelper.GetArabicActionTypeLabel(
            FlexibleReportFieldCatalog.AuditActionTypeFlexibleExport);
        Assert.Equal("تصدير تقرير Excel مرن", actionLabel);
        Assert.Equal("عدد الأعمدة", AuditLogDiffHelper.GetArabicFieldLabel("ColumnCount"));
        Assert.Equal("تضمين ورقة أعطال العدادات", AuditLogDiffHelper.GetArabicFieldLabel("IncludeMeterFaultsSheet"));
        Assert.Equal("تضمين ورقة السجل الزمني للإجراءات", AuditLogDiffHelper.GetArabicFieldLabel("IncludeCaseActionsSheet"));

        // 4. RBAC filtering in Core catalog & service
        var session = new CurrentUserSession();
        var service = new FlexibleExcelReportService(env.Factory, session, timeProvider);

        // Unauthenticated caller must be rejected
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.PreviewReportAsync(new FlexibleExcelReportRequest
            {
                SelectedFieldKeys = new[] { FlexibleReportFieldCatalog.Keys.CaseNumber }
            }));

        // Employee session
        session.SetCurrentUser(env.Staff);
        var employeeFields = service.GetAvailableFields();
        Assert.DoesNotContain(employeeFields, f => f.AdminOnly);
        Assert.DoesNotContain(employeeFields, f => f.Key == FlexibleReportFieldCatalog.Keys.CaseId);
        Assert.DoesNotContain(employeeFields, f => f.Key == FlexibleReportFieldCatalog.Keys.CreatedByName);

        // Employee requesting an AdminOnly key via direct service call MUST be rejected (preview + export)
        var unauthorizedReq = new FlexibleExcelReportRequest
        {
            SelectedFieldKeys = new[]
            {
                FlexibleReportFieldCatalog.Keys.CaseNumber,
                FlexibleReportFieldCatalog.Keys.CaseId
            }
        };

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.PreviewReportAsync(unauthorizedReq));
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            service.ExportReportToExcelAsync(unauthorizedReq, Path.Combine(_tempRoot, "blocked.xlsx")));

        // Empty column selection rejected cleanly
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.PreviewReportAsync(new FlexibleExcelReportRequest
            {
                SelectedFieldKeys = Array.Empty<string>()
            }));

        // Admin session sees and resolves AdminOnly fields in exact requested order (deduplicating repeats)
        session.SetCurrentUser(env.Admin);
        var adminFields = service.GetAvailableFields();
        Assert.Contains(adminFields, f => f.Key == FlexibleReportFieldCatalog.Keys.CaseId && f.AdminOnly);
        Assert.Contains(adminFields, f => f.Key == FlexibleReportFieldCatalog.Keys.CreatedByName && f.AdminOnly);

        var customOrder = new[]
        {
            FlexibleReportFieldCatalog.Keys.MeterNumber,
            FlexibleReportFieldCatalog.Keys.CaseId,
            FlexibleReportFieldCatalog.Keys.CustomerName,
            FlexibleReportFieldCatalog.Keys.CaseNumber,
            FlexibleReportFieldCatalog.Keys.CustomerName // duplicate should be collapsed preserving first position
        };

        var preview = await service.PreviewReportAsync(new FlexibleExcelReportRequest
        {
            SelectedFieldKeys = customOrder
        });

        Assert.Equal(4, preview.Columns.Count);
        Assert.Equal(
            new[]
            {
                FlexibleReportFieldCatalog.Keys.MeterNumber,
                FlexibleReportFieldCatalog.Keys.CaseId,
                FlexibleReportFieldCatalog.Keys.CustomerName,
                FlexibleReportFieldCatalog.Keys.CaseNumber
            },
            preview.Columns.Select(c => c.Key).ToArray());
    }

    #endregion

    #region 2. Filter Engine, Risk #3 Decimal Comparison, Dynamic Calculators & Bounded Preview

    [Fact]
    public async Task V2_FlexibleFilterEngine_AppliesAllFiltersDynamicCalculatorsLegacyNullsAndExcludesSoftDeleted()
    {
        var env = await CreateSeededEnvironmentAsync("filters_dynamic");
        var fixedToday = new DateTime(2027, 1, 20, 14, 0, 0);
        var timeProvider = new FixedTimeProvider(fixedToday);
        var session = new CurrentUserSession();
        session.SetCurrentUser(env.Admin);

        await using (var ctx = await env.Factory.CreateDbContextAsync())
        {
            // Case 1: Commercial + Bakery + Digital Meter + Arabic-Indic meter digits + 2 faults (1 closed 10d, 1 ongoing 5d -> 15d) + 1 soft-deleted fault (excluded!)
            //         + Reading error AgainstSubscriber with Wrong=90, Correct=1000 (Risk #3 SQLite TEXT "90" > "1000" trap!)
            //         + Tampering + Transfer + 2 actions (1 active, 1 soft-deleted)
            var case1 = new Case
            {
                CaseNumber = "2027-01-0001",
                CustomerName = "شركة النيل التجارية",
                Title = "توقف عداد تجاري مع خطأ قراءة",
                SubscriberNumber = "01/09/15/15/01/01/01",
                Phone = "01012345678",
                Address = "شارع النيل 10",
                SubscriberType = SubscriberTypes.Commercial,
                BusinessActivityId = env.ActivityBakery.Id,
                MeterNumber = "MTR-1234/56",
                MeterCodeId = env.MeterCodeDigital.Id,
                CategoryId = env.CategoryMain.Id,
                Category = null!,
                Status = CaseStatuses.InProgress,
                Priority = CasePriorities.Urgent,
                ReceivedDate = new DateTime(2027, 1, 10),
                CreatedDate = new DateTime(2027, 1, 11),
                CreatedById = env.Admin.Id,
                CreatedBy = null!,
                ResponsibleEmployeeId = env.Staff.Id,
                LastMeterReading = 1000.5m,
                LastReadingDate = new DateTime(2027, 1, 12)
            };

            // Case 2: Legacy null fields (SubscriberType=null, BusinessActivity=null, MeterCode=null)
            //         + Reading error InFavorOfSubscriber (Wrong=1500, Correct=800)
            var case2 = new Case
            {
                CaseNumber = "2027-01-0002",
                CustomerName = "عميل قديم غير محدد",
                Title = "شكوى تاريخية",
                SubscriberNumber = "LEGACY-99",
                SubscriberType = null,
                BusinessActivityId = null,
                MeterNumber = null,
                MeterCodeId = null,
                CategoryId = env.CategoryOther.Id,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                ReceivedDate = new DateTime(2027, 1, 5),
                CreatedDate = new DateTime(2027, 1, 5),
                CreatedById = env.Admin.Id,
                CreatedBy = null!
            };

            // Case 3: Soft-deleted complaint (must NEVER appear in any query or child count!)
            var case3Deleted = new Case
            {
                CaseNumber = "2027-01-0003",
                CustomerName = "شكوى محذوفة",
                Title = "محذوفة",
                SubscriberNumber = "01/09/15/15/01/01/03",
                SubscriberType = SubscriberTypes.Commercial,
                BusinessActivityId = env.ActivityBakery.Id,
                MeterNumber = "MTR-1234/56",
                MeterCodeId = env.MeterCodeDigital.Id,
                CategoryId = env.CategoryMain.Id,
                Category = null!,
                Status = CaseStatuses.InProgress,
                Priority = CasePriorities.Urgent,
                ReceivedDate = new DateTime(2027, 1, 10),
                CreatedDate = new DateTime(2027, 1, 11),
                CreatedById = env.Admin.Id,
                CreatedBy = null!,
                IsDeleted = true,
                DeletedAt = new DateTime(2027, 1, 15)
            };

            ctx.Cases.AddRange(case1, case2, case3Deleted);
            await ctx.SaveChangesAsync();

            // Faults on Case 1: closed [Jan 1, Jan 11) = 10 days; ongoing [Jan 16, null) on Jan 20 = 5 days -> total 15 days
            ctx.CaseMeterFaults.AddRange(
                new CaseMeterFault
                {
                    CaseId = case1.Id,
                    FaultTypeId = env.FaultTypeStopped.Id,
                    FaultStartDate = new DateTime(2027, 1, 1),
                    MeterReturnDate = new DateTime(2027, 1, 11),
                    BillingPeriodFrom = new DateTime(2027, 1, 1),
                    BillingPeriodTo = new DateTime(2027, 1, 31),
                    Notes = "فترة مغلقة",
                    CreatedDate = fixedToday
                },
                new CaseMeterFault
                {
                    CaseId = case1.Id,
                    FaultTypeId = env.FaultTypeStopped.Id,
                    FaultStartDate = new DateTime(2027, 1, 16),
                    MeterReturnDate = null,
                    Notes = "فترة مستمرة",
                    CreatedDate = fixedToday
                },
                new CaseMeterFault
                {
                    CaseId = case1.Id,
                    FaultTypeId = env.FaultTypeStopped.Id,
                    FaultStartDate = new DateTime(2026, 12, 1),
                    MeterReturnDate = new DateTime(2026, 12, 10),
                    Notes = "عطل محذوف مؤقتاً",
                    CreatedDate = fixedToday,
                    IsDeleted = true
                },
                new CaseMeterFault
                {
                    CaseId = case3Deleted.Id,
                    FaultTypeId = env.FaultTypeStopped.Id,
                    FaultStartDate = new DateTime(2027, 1, 2),
                    MeterReturnDate = null,
                    CreatedDate = fixedToday
                });

            // Reading errors: Case 1 (Wrong=90, Correct=1000 -> AgainstSubscriber! Risk #3 proof!)
            ctx.CaseMeterReadingErrors.AddRange(
                new CaseMeterReadingError
                {
                    CaseId = case1.Id,
                    WrongReading = 90m,
                    CorrectReading = 1000m,
                    CausedBy = "قارئ العداد",
                    ErrorStartDate = new DateTime(2026, 11, 1),
                    CorrectReadingDate = new DateTime(2027, 1, 1),
                    ConsumptionDifferenceHandling = "تسوية فنية",
                    CreatedDate = fixedToday
                },
                new CaseMeterReadingError
                {
                    CaseId = case2.Id,
                    WrongReading = 1500m,
                    CorrectReading = 800m,
                    CausedBy = "إدخال خاطئ",
                    ErrorStartDate = new DateTime(2026, 12, 1),
                    CorrectReadingDate = new DateTime(2026, 12, 16),
                    ConsumptionDifferenceHandling = "تصحيح القراءة",
                    CreatedDate = fixedToday
                });

            ctx.CaseMeterTamperings.Add(new CaseMeterTampering
            {
                CaseId = case1.Id,
                TamperingTypeId = env.TamperingTypeSeal.Id,
                DetectedDate = new DateTime(2027, 1, 14),
                Details = "محضر ضبط فني",
                CreatedDate = fixedToday
            });

            ctx.CaseSubscriberTransfers.Add(new CaseSubscriberTransfer
            {
                CaseId = case1.Id,
                SubscriberNumber = "01/09/15/15/01/01/01",
                PreviousCustomerName = "المالك السابق",
                NewCustomerName = "شركة النيل التجارية",
                TransferDate = new DateTime(2027, 1, 8),
                ActualGasConsumptionStartDate = new DateTime(2027, 1, 9),
                Notes = "نقل رسمي",
                CreatedDate = fixedToday
            });

            ctx.CaseActions.AddRange(
                new CaseAction
                {
                    CaseId = case1.Id,
                    ActionDate = new DateTime(2027, 1, 12),
                    ActionType = CaseActionTypes.TechnicalInspection,
                    Notes = "تم فحص العداد ميدانياً",
                    PerformedByEmployeeId = env.Staff.Id,
                    CreatedDate = fixedToday
                },
                new CaseAction
                {
                    CaseId = case1.Id,
                    ActionDate = new DateTime(2027, 1, 13),
                    ActionType = CaseActionTypes.FollowUp,
                    Notes = "إجراء محذوف",
                    PerformedByEmployeeId = env.Staff.Id,
                    CreatedDate = fixedToday,
                    IsDeleted = true
                });

            await ctx.SaveChangesAsync();
        }

        var service = new FlexibleExcelReportService(env.Factory, session, timeProvider);

        // Date validation: FromDate > ToDate must fail with clear Arabic error
        var badDateEx = await Assert.ThrowsAsync<ArgumentException>(() =>
            service.PreviewReportAsync(new FlexibleExcelReportRequest
            {
                SelectedFieldKeys = new[] { FlexibleReportFieldCatalog.Keys.CaseNumber },
                Filters = new FlexibleReportFilterCriteria
                {
                    FromDate = new DateTime(2027, 2, 1),
                    ToDate = new DateTime(2027, 1, 1)
                }
            }));
        Assert.Contains("تاريخ البداية", badDateEx.Message, StringComparison.Ordinal);

        // Combined filter test including Arabic-Indic meter search ("١٢٣٤٥٦") and Risk #3 ReadingErrorDirection = AgainstSubscriber
        var combinedPreview = await service.PreviewReportAsync(new FlexibleExcelReportRequest
        {
            SelectedFieldKeys = new[]
            {
                FlexibleReportFieldCatalog.Keys.CaseNumber,
                FlexibleReportFieldCatalog.Keys.SubscriberType,
                FlexibleReportFieldCatalog.Keys.BusinessActivityName,
                FlexibleReportFieldCatalog.Keys.MeterCodeName,
                FlexibleReportFieldCatalog.Keys.MeterFaultsCount,
                FlexibleReportFieldCatalog.Keys.TotalMeterFaultDays,
                FlexibleReportFieldCatalog.Keys.HasOngoingMeterFault,
                FlexibleReportFieldCatalog.Keys.ReadingErrorDifference,
                FlexibleReportFieldCatalog.Keys.ReadingErrorDirection,
                FlexibleReportFieldCatalog.Keys.ReadingErrorDuration,
                FlexibleReportFieldCatalog.Keys.TamperingTypeName,
                FlexibleReportFieldCatalog.Keys.TransferNewCustomerName
            },
            IncludeMeterFaultsSheet = true,
            IncludeCaseActionsSheet = true,
            Filters = new FlexibleReportFilterCriteria
            {
                DateField = FlexibleReportDateField.ReceivedDate,
                FromDate = new DateTime(2027, 1, 10),
                ToDate = new DateTime(2027, 1, 10),
                Status = CaseStatuses.InProgress,
                Priority = CasePriorities.Urgent,
                CategoryId = env.CategoryMain.Id,
                ResponsibleEmployeeId = env.Staff.Id,
                SubscriberType = SubscriberTypes.Commercial,
                BusinessActivityId = env.ActivityBakery.Id,
                MeterCodeId = env.MeterCodeDigital.Id,
                HasMeterFault = true,
                HasOngoingMeterFault = true,
                HasReadingError = true,
                HasTampering = true,
                HasTransfer = true,
                ReadingErrorDirection = MeterReadingErrorDirection.AgainstSubscriber,
                SearchText = "١٢٣٤٥٦" // Arabic-Indic digits without separators matching "MTR-1234/56"
            }
        });

        Assert.Equal(1, combinedPreview.TotalMatchingCases);
        Assert.Equal(2, combinedPreview.MatchingMeterFaultRowsCount); // soft-deleted fault excluded
        Assert.Equal(1, combinedPreview.MatchingCaseActionRowsCount); // soft-deleted action excluded

        var r1 = Assert.Single(combinedPreview.Rows);
        Assert.Equal("2027-01-0001", r1[0]);
        Assert.Equal(SubscriberTypes.CommercialDisplay, r1[1]);
        Assert.Equal("مخبز بلدي", r1[2]);
        Assert.Equal("G4-رقمي", r1[3]);
        Assert.Equal("2", r1[4]);
        Assert.Equal("15", r1[5]); // 10 closed + 5 ongoing dynamically via FakeTimeProvider
        Assert.Equal("نعم", r1[6]);
        Assert.Equal("910", r1[7]); // |90 - 1000|
        Assert.Equal(MeterReadingErrorCalculator.AgainstSubscriberLabel, r1[8]);
        Assert.Contains("شهران", r1[9], StringComparison.Ordinal);
        Assert.Equal("كسر الختم الرصاصي", r1[10]);
        Assert.Equal("شركة النيل التجارية", r1[11]);

        // Verify legacy null formatting ("غير محدد") & InFavorOfSubscriber direction on Case 2
        var legacyPreview = await service.PreviewReportAsync(new FlexibleExcelReportRequest
        {
            SelectedFieldKeys = new[]
            {
                FlexibleReportFieldCatalog.Keys.CaseNumber,
                FlexibleReportFieldCatalog.Keys.SubscriberType,
                FlexibleReportFieldCatalog.Keys.BusinessActivityName,
                FlexibleReportFieldCatalog.Keys.MeterCodeName,
                FlexibleReportFieldCatalog.Keys.ReadingErrorDirection,
                FlexibleReportFieldCatalog.Keys.MeterFaultsCount,
                FlexibleReportFieldCatalog.Keys.HasOngoingMeterFault
            },
            Filters = new FlexibleReportFilterCriteria
            {
                ReadingErrorDirection = MeterReadingErrorDirection.InFavorOfSubscriber
            }
        });

        Assert.Equal(1, legacyPreview.TotalMatchingCases);
        var r2 = Assert.Single(legacyPreview.Rows);
        Assert.Equal("2027-01-0002", r2[0]);
        Assert.Equal("غير محدد", r2[1]);
        Assert.Equal("غير محدد", r2[2]);
        Assert.Equal("غير محدد", r2[3]);
        Assert.Equal(MeterReadingErrorCalculator.InFavorOfSubscriberLabel, r2[4]);
        Assert.Equal("0", r2[5]);
        Assert.Equal("لا", r2[6]);

        // Bounded preview check: limit=1 while 2 non-deleted cases exist
        var bounded = await service.PreviewReportAsync(
            new FlexibleExcelReportRequest
            {
                SelectedFieldKeys = new[] { FlexibleReportFieldCatalog.Keys.CaseNumber },
                IncludeMeterFaultsSheet = true
            },
            maxPreviewRows: 1);

        Assert.Equal(2, bounded.TotalMatchingCases);
        Assert.Single(bounded.Rows);
        Assert.Equal(2, bounded.MatchingMeterFaultRowsCount);
    }

    #endregion

    #region 3. Multi-Sheet Export, 25+ Columns (A..AB), 6-Trigger OWASP & OpenXmlValidator (ClosedXML + SAX)

    [Theory]
    [InlineData(false)] // ClosedXML path
    [InlineData(true)]  // OpenXmlWriter SAX streaming path
    public async Task V2_FlexibleExport_28ColumnsMultiSheetSixOwaspTriggersAndFallbackCaseLink_ValidatesOnBothEngines(bool forceSaxStreaming)
    {
        var env = await CreateSeededEnvironmentAsync($"export_28cols_{(forceSaxStreaming ? "sax" : "closedxml")}");
        var fixedToday = new DateTime(2027, 1, 25, 9, 30, 0);
        var timeProvider = new FixedTimeProvider(fixedToday);
        var session = new CurrentUserSession();
        session.SetCurrentUser(env.Admin);

        int legacyEmptyCaseNumId;
        await using (var ctx = await env.Factory.CreateDbContextAsync())
        {
            // Seed 6 cases covering ALL 6 OWASP formula triggers (=, +, -, @, \t, \r) on BOTH main and child sheets
            var triggers = new[]
            {
                "=CMD|' /C calc'!A0",
                "+SUM(1,2)",
                "-2-3",
                "@SUM(A1:A2)",
                "\t=HYPERLINK(\"http://evil\")",
                "\r=1+1"
            };

            for (int i = 0; i < triggers.Length; i++)
            {
                var c = new Case
                {
                    CaseNumber = i == 0 ? null : $"2027-01-010{i}", // Case 0 has empty CaseNumber -> must link via "#{Id}"
                    CustomerName = triggers[i],
                    Title = $"موضوع {triggers[i]}",
                    SubscriberNumber = $"01/09/15/15/01/01/1{i}",
                    Phone = "0100000000" + i,
                    Address = $"عنوان السكن {i}",
                    SubscriberType = SubscriberTypes.Commercial,
                    BusinessActivityId = env.ActivityBakery.Id,
                    MeterNumber = $"MTR-200{i}",
                    MeterCodeId = env.MeterCodeDigital.Id,
                    CategoryId = env.CategoryMain.Id,
                    Category = null!,
                    Status = CaseStatuses.New,
                    Priority = CasePriorities.Medium,
                    ProblemDescription = triggers[i],
                    ActionsTaken = triggers[i],
                    ReceivedDate = new DateTime(2027, 1, 1 + i),
                    CreatedDate = new DateTime(2027, 1, 1 + i),
                    CreatedById = env.Admin.Id,
                    CreatedBy = null!,
                    ResponsibleEmployeeId = env.Staff.Id
                };
                ctx.Cases.Add(c);
                await ctx.SaveChangesAsync();

                ctx.CaseMeterFaults.Add(new CaseMeterFault
                {
                    CaseId = c.Id,
                    FaultTypeId = env.FaultTypeStopped.Id,
                    FaultStartDate = new DateTime(2027, 1, 10),
                    MeterReturnDate = i % 2 == 0 ? null : new DateTime(2027, 1, 15),
                    Notes = triggers[i],
                    CreatedDate = fixedToday
                });

                ctx.CaseActions.Add(new CaseAction
                {
                    CaseId = c.Id,
                    ActionDate = new DateTime(2027, 1, 12),
                    ActionType = CaseActionTypes.FollowUp,
                    Notes = triggers[i],
                    PerformedByEmployeeId = env.Staff.Id,
                    CreatedDate = fixedToday
                });
            }

            await ctx.SaveChangesAsync();
            legacyEmptyCaseNumId = await ctx.Cases
                .AsNoTracking()
                .Where(c => c.CaseNumber == null)
                .Select(c => c.Id)
                .FirstAsync();
        }

        // Select 28 columns (spanning A..AB — proving 21-column ceiling is broken!)
        var selected28Keys = new[]
        {
            FlexibleReportFieldCatalog.Keys.CaseNumber,
            FlexibleReportFieldCatalog.Keys.CustomerName,
            FlexibleReportFieldCatalog.Keys.Title,
            FlexibleReportFieldCatalog.Keys.CategoryName,
            FlexibleReportFieldCatalog.Keys.Status,
            FlexibleReportFieldCatalog.Keys.Priority,
            FlexibleReportFieldCatalog.Keys.ResponsibleEmployeeName,
            FlexibleReportFieldCatalog.Keys.ReceivedDate,
            FlexibleReportFieldCatalog.Keys.CreatedDate,
            FlexibleReportFieldCatalog.Keys.ClosedDate,
            FlexibleReportFieldCatalog.Keys.Description,
            FlexibleReportFieldCatalog.Keys.ActionsTaken,
            FlexibleReportFieldCatalog.Keys.SubscriberNumber,
            FlexibleReportFieldCatalog.Keys.Phone,
            FlexibleReportFieldCatalog.Keys.Address,
            FlexibleReportFieldCatalog.Keys.SubscriberType,
            FlexibleReportFieldCatalog.Keys.BusinessActivityName,
            FlexibleReportFieldCatalog.Keys.MeterNumber,
            FlexibleReportFieldCatalog.Keys.MeterCodeName,
            FlexibleReportFieldCatalog.Keys.LastMeterReading,
            FlexibleReportFieldCatalog.Keys.LastReadingDate,
            FlexibleReportFieldCatalog.Keys.MeterFaultsCount,
            FlexibleReportFieldCatalog.Keys.TotalMeterFaultDays,
            FlexibleReportFieldCatalog.Keys.HasOngoingMeterFault,
            FlexibleReportFieldCatalog.Keys.ReadingErrorDirection,
            FlexibleReportFieldCatalog.Keys.TamperingTypeName,
            FlexibleReportFieldCatalog.Keys.TransferDate,
            FlexibleReportFieldCatalog.Keys.CaseId
        };
        Assert.Equal(28, selected28Keys.Length);

        var service = new FlexibleExcelReportService(env.Factory, session, timeProvider)
        {
            StreamingRowThreshold = forceSaxStreaming ? 0 : CaseExportService.StreamingExportThresholdRows
        };

        var outPath = Path.Combine(_tempRoot, $"flexible_28cols_{(forceSaxStreaming ? "sax" : "closedxml")}.xlsx");
        var exportResult = await service.ExportReportToExcelAsync(
            new FlexibleExcelReportRequest
            {
                SelectedFieldKeys = selected28Keys,
                IncludeMeterFaultsSheet = true,
                IncludeCaseActionsSheet = true
            },
            outPath);

        Assert.True(File.Exists(outPath));
        Assert.Equal(forceSaxStreaming, exportResult.UsedStreamingExport);
        Assert.Equal(6, exportResult.ExportedCasesCount);
        Assert.Equal(28, exportResult.ExportedColumnsCount);
        Assert.Equal(6, exportResult.ExportedMeterFaultRowsCount);
        Assert.Equal(6, exportResult.ExportedCaseActionRowsCount);

        // 1. ECMA-376 OpenXmlValidator MUST report 0 schema errors!
        var schemaErrors = ValidateOpenXmlSchema(outPath);
        Assert.Empty(schemaErrors);

        // 2. Inspect workbook via ClosedXML
        using var wb = new XLWorkbook(outPath);
        Assert.Equal(3, wb.Worksheets.Count);
        Assert.Equal(FlexibleReportFieldCatalog.MainSheetName, wb.Worksheet(1).Name);
        Assert.Equal(FlexibleReportFieldCatalog.MeterFaultsSheetName, wb.Worksheet(2).Name);
        Assert.Equal(FlexibleReportFieldCatalog.CaseActionsSheetName, wb.Worksheet(3).Name);

        var mainWs = wb.Worksheet(1);
        var faultsWs = wb.Worksheet(2);
        var actionsWs = wb.Worksheet(3);

        Assert.True(mainWs.RightToLeft);
        Assert.True(faultsWs.RightToLeft);
        Assert.True(actionsWs.RightToLeft);

        // Verify exact 28-column header order (including columns AA & AB!)
        var expectedDefs = FlexibleReportFieldCatalog.ValidateAndResolveFields(selected28Keys, isAdmin: true);
        for (int col = 0; col < 28; col++)
        {
            Assert.Equal(expectedDefs[col].ArabicHeader, mainWs.Cell(1, col + 1).GetString());
        }

        // Verify fallback "#{Id}" linking across all 3 worksheets for legacy empty CaseNumber row
        string expectedFallbackLink = $"#{legacyEmptyCaseNumId}";
        var mainCaseNumbers = Enumerable.Range(2, 6).Select(r => mainWs.Cell(r, 1).GetString()).ToList();
        var faultCaseNumbers = Enumerable.Range(2, 6).Select(r => faultsWs.Cell(r, 1).GetString()).ToList();
        var actionCaseNumbers = Enumerable.Range(2, 6).Select(r => actionsWs.Cell(r, 1).GetString()).ToList();

        Assert.Contains(expectedFallbackLink, mainCaseNumbers);
        Assert.Contains(expectedFallbackLink, faultCaseNumbers);
        Assert.Contains(expectedFallbackLink, actionCaseNumbers);

        // Verify ALL 6 OWASP triggers are neutralized (IncludeQuotePrefix == true, HasFormula == false)
        // on Main sheet (col 2 = CustomerName), Faults sheet (col 11 = Notes), and Actions sheet (col 4 = Description)
        for (int row = 2; row <= 7; row++)
        {
            var mainCell = mainWs.Cell(row, 2);
            Assert.False(mainCell.HasFormula);
            Assert.True(mainCell.Style.IncludeQuotePrefix, $"Main sheet row {row} value '{mainCell.GetString()}' missing quotePrefix");

            var faultNotesCell = faultsWs.Cell(row, 11);
            Assert.False(faultNotesCell.HasFormula);
            Assert.True(faultNotesCell.Style.IncludeQuotePrefix, $"Faults sheet row {row} value '{faultNotesCell.GetString()}' missing quotePrefix");

            var actionNotesCell = actionsWs.Cell(row, 4);
            Assert.False(actionNotesCell.HasFormula);
            Assert.True(actionNotesCell.Style.IncludeQuotePrefix, $"Actions sheet row {row} value '{actionNotesCell.GetString()}' missing quotePrefix");
        }

        // 3. Verify system AuditLog (CaseId = null) was recorded
        await using var verifyCtx = await env.Factory.CreateDbContextAsync();
        var audit = await verifyCtx.AuditLogs
            .AsNoTracking()
            .OrderByDescending(a => a.Id)
            .FirstOrDefaultAsync(a => a.ActionType == FlexibleReportFieldCatalog.AuditActionTypeFlexibleExport);
        Assert.NotNull(audit);
        Assert.Null(audit.CaseId);
        Assert.Contains("6 شكوى", audit.ActionDescription);
        Assert.Contains("28 عمود", audit.ActionDescription);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task V2_FlexibleExport_EmptyChildSheetsAndZeroMatchingRows_PassOpenXmlValidatorOnBothEngines(bool forceSaxStreaming)
    {
        var env = await CreateSeededEnvironmentAsync($"empty_sheets_{(forceSaxStreaming ? "sax" : "closedxml")}");
        var timeProvider = new FixedTimeProvider(new DateTime(2027, 1, 25));
        var session = new CurrentUserSession();
        session.SetCurrentUser(env.Admin);

        // Seed 1 case with ZERO faults and ZERO actions
        await using (var ctx = await env.Factory.CreateDbContextAsync())
        {
            ctx.Cases.Add(new Case
            {
                CaseNumber = "2027-01-0500",
                CustomerName = "عميل بلا أعطال",
                Title = "استفسار عام",
                CategoryId = env.CategoryMain.Id,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                ReceivedDate = new DateTime(2027, 1, 15),
                CreatedDate = new DateTime(2027, 1, 15),
                CreatedById = env.Admin.Id,
                CreatedBy = null!
            });
            await ctx.SaveChangesAsync();
        }

        var service = new FlexibleExcelReportService(env.Factory, session, timeProvider)
        {
            StreamingRowThreshold = forceSaxStreaming ? 0 : CaseExportService.StreamingExportThresholdRows
        };

        // Case A: 1 main row, 0 fault rows, 0 action rows
        var outPathA = Path.Combine(_tempRoot, $"empty_children_{(forceSaxStreaming ? "sax" : "closedxml")}.xlsx");
        var resA = await service.ExportReportToExcelAsync(
            new FlexibleExcelReportRequest
            {
                SelectedFieldKeys = FlexibleReportFieldCatalog.GetDefaultFieldKeys(),
                IncludeMeterFaultsSheet = true,
                IncludeCaseActionsSheet = true
            },
            outPathA);

        Assert.Equal(1, resA.ExportedCasesCount);
        Assert.Equal(0, resA.ExportedMeterFaultRowsCount);
        Assert.Equal(0, resA.ExportedCaseActionRowsCount);
        Assert.Empty(ValidateOpenXmlSchema(outPathA));

        using (var wbA = new XLWorkbook(outPathA))
        {
            Assert.Equal(3, wbA.Worksheets.Count);
            Assert.Equal(1, wbA.Worksheet(2).LastRowUsed()?.RowNumber());
            Assert.Equal(1, wbA.Worksheet(3).LastRowUsed()?.RowNumber());
        }

        // Case B: 0 matching complaints (filter matches nothing) + both child sheets enabled
        var outPathB = Path.Combine(_tempRoot, $"zero_rows_{(forceSaxStreaming ? "sax" : "closedxml")}.xlsx");
        var resB = await service.ExportReportToExcelAsync(
            new FlexibleExcelReportRequest
            {
                SelectedFieldKeys = FlexibleReportFieldCatalog.GetDefaultFieldKeys(),
                IncludeMeterFaultsSheet = true,
                IncludeCaseActionsSheet = true,
                Filters = new FlexibleReportFilterCriteria { Status = CaseStatuses.Closed }
            },
            outPathB);

        Assert.Equal(0, resB.ExportedCasesCount);
        Assert.Equal(0, resB.ExportedMeterFaultRowsCount);
        Assert.Equal(0, resB.ExportedCaseActionRowsCount);
        Assert.Empty(ValidateOpenXmlSchema(outPathB));
    }

    #endregion

    #region 4. ToExcelColumnName, >500 Batched Child Queries, Cancellation & Zero Migrations

    [Theory]
    [InlineData(0, "A")]
    [InlineData(25, "Z")]
    [InlineData(26, "AA")]
    [InlineData(51, "AZ")]
    [InlineData(52, "BA")]
    [InlineData(701, "ZZ")]
    [InlineData(702, "AAA")]
    public void V2_StreamingExcelExporter_ToExcelColumnName_HandlesAllEdgeCases(int index, string expected)
    {
        Assert.Equal(expected, StreamingExcelExporter.ToExcelColumnName(index));
    }

    [Fact]
    public void V2_StreamingExcelExporter_ToExcelColumnName_RejectsNegativeIndex()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => StreamingExcelExporter.ToExcelColumnName(-1));
    }

    [Fact]
    public async Task V2_FlexibleReport_BatchedChildQueriesOver500Cases_CancellationAndZeroMigrations()
    {
        var env = await CreateSeededEnvironmentAsync("batch_520");
        var fixedToday = new DateTime(2027, 1, 20);
        var timeProvider = new FixedTimeProvider(fixedToday);
        var session = new CurrentUserSession();
        session.SetCurrentUser(env.Admin);

        // 1. Verify strictly 23 EF Core migrations and 0 pending model changes
        await using (var ctx = await env.Factory.CreateDbContextAsync())
        {
            var migrationsAssembly = ctx.GetService<IMigrationsAssembly>();
            Assert.Equal(23, migrationsAssembly.Migrations.Count);
            Assert.False(ctx.Database.HasPendingModelChanges());

            // 2. Seed 520 cases (> IdQueryBatchSize = 500) with 1 fault on every even case (260) and 1 action on every 5th case (104)
            var cases = new List<Case>(520);
            for (int i = 0; i < 520; i++)
            {
                cases.Add(new Case
                {
                    CaseNumber = $"2027-01-{(i + 1):D4}",
                    CustomerName = $"عميل دفعة {i + 1}",
                    Title = $"موضوع {i + 1}",
                    CategoryId = env.CategoryMain.Id,
                    Category = null!,
                    Status = CaseStatuses.New,
                    Priority = CasePriorities.Normal,
                    ReceivedDate = new DateTime(2027, 1, 10),
                    CreatedDate = new DateTime(2027, 1, 10),
                    CreatedById = env.Admin.Id,
                    CreatedBy = null!
                });
            }

            ctx.Cases.AddRange(cases);
            await ctx.SaveChangesAsync();

            for (int i = 0; i < cases.Count; i++)
            {
                if (i % 2 == 0)
                {
                    ctx.CaseMeterFaults.Add(new CaseMeterFault
                    {
                        CaseId = cases[i].Id,
                        FaultTypeId = env.FaultTypeStopped.Id,
                        FaultStartDate = new DateTime(2027, 1, 15),
                        MeterReturnDate = new DateTime(2027, 1, 18),
                        CreatedDate = fixedToday
                    });
                }

                if (i % 5 == 0)
                {
                    ctx.CaseActions.Add(new CaseAction
                    {
                        CaseId = cases[i].Id,
                        ActionDate = new DateTime(2027, 1, 16),
                        ActionType = CaseActionTypes.FollowUp,
                        Notes = "متابعة دورية",
                        PerformedByEmployeeId = env.Staff.Id,
                        CreatedDate = fixedToday
                    });
                }
            }

            await ctx.SaveChangesAsync();
        }

        var service = new FlexibleExcelReportService(env.Factory, session, timeProvider)
        {
            StreamingRowThreshold = 400 // forces SAX path on 520 cases
        };

        var request = new FlexibleExcelReportRequest
        {
            SelectedFieldKeys = new[]
            {
                FlexibleReportFieldCatalog.Keys.CaseNumber,
                FlexibleReportFieldCatalog.Keys.MeterFaultsCount,
                FlexibleReportFieldCatalog.Keys.TotalMeterFaultDays
            },
            IncludeMeterFaultsSheet = true,
            IncludeCaseActionsSheet = true
        };

        // Preview returns bounded 200 rows + exact totals across all 520 cases
        var preview = await service.PreviewReportAsync(request, maxPreviewRows: 200);
        Assert.Equal(520, preview.TotalMatchingCases);
        Assert.Equal(200, preview.Rows.Count);
        Assert.Equal(260, preview.MatchingMeterFaultRowsCount);
        Assert.Equal(104, preview.MatchingCaseActionRowsCount);

        // Export across >500 batch boundary produces zero Cartesian duplication
        var outPath = Path.Combine(_tempRoot, "batch_520_export.xlsx");
        var exportRes = await service.ExportReportToExcelAsync(request, outPath);
        Assert.True(exportRes.UsedStreamingExport);
        Assert.Equal(520, exportRes.ExportedCasesCount);
        Assert.Equal(260, exportRes.ExportedMeterFaultRowsCount);
        Assert.Equal(104, exportRes.ExportedCaseActionRowsCount);
        Assert.Empty(ValidateOpenXmlSchema(outPath));

        // Cancellation test leaves zero temp/output files behind
        var cancelDir = Path.Combine(_tempRoot, "cancel_test");
        Directory.CreateDirectory(cancelDir);
        var cancelOut = Path.Combine(cancelDir, "cancelled.xlsx");
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ExportReportToExcelAsync(request, cancelOut, cancellationToken: cts.Token));
        Assert.False(File.Exists(cancelOut));
        Assert.Empty(Directory.GetFiles(cancelDir, "*.tmp"));
    }

    #endregion

    #region 5. Headless STA Window Tests & XAML Hygiene

    [Fact]
    public async Task V2_FlexibleReportBuilderWindow_StaInstantiationReorderLiveSessionRbacAndXamlHygiene()
    {
        var env = await CreateSeededEnvironmentAsync("sta_window");
        var fixedToday = new DateTime(2027, 1, 20);
        var timeProvider = new FixedTimeProvider(fixedToday);
        var session = new CurrentUserSession();
        session.SetCurrentUser(env.Admin);

        await using (var ctx = await env.Factory.CreateDbContextAsync())
        {
            ctx.Cases.Add(new Case
            {
                CaseNumber = "2027-01-0777",
                CustomerName = "عميل اختبار الواجهة",
                Title = "موضوع اختبار",
                CategoryId = env.CategoryMain.Id,
                Category = null!,
                Status = CaseStatuses.New,
                Priority = CasePriorities.Normal,
                ReceivedDate = new DateTime(2027, 1, 15),
                CreatedDate = new DateTime(2027, 1, 15),
                CreatedById = env.Admin.Id,
                CreatedBy = null!
            });
            await ctx.SaveChangesAsync();
        }

        // 1. Static XAML hygiene verification on FlexibleReportBuilderWindow.xaml
        var solutionRoot = LocateSolutionRoot();
        var xamlPath = Path.Combine(solutionRoot, "CustomerIssuesManager", "FlexibleReportBuilderWindow.xaml");
        Assert.True(File.Exists(xamlPath));
        var xamlText = await File.ReadAllTextAsync(xamlPath);

        // Zero hardcoded numeric FontSize attributes
        Assert.DoesNotMatch(new Regex(@"FontSize\s*=\s*""\d"), xamlText);
        // Zero raw emojis (BMP symbols/dingbats or surrogate pairs)
        Assert.DoesNotContain(xamlText, ch => char.IsHighSurrogate(ch));
        Assert.DoesNotMatch(new Regex(@"[\u2600-\u27BF]"), xamlText);
        // 100% ADR-01 terminology
        Assert.DoesNotContain("قضية", xamlText, StringComparison.Ordinal);
        Assert.DoesNotContain("مشكلة", xamlText, StringComparison.Ordinal);

        // 2. Headless STA instantiation, column reorder, preview & live Admin->Employee session switch
        var reportService = new FlexibleExcelReportService(env.Factory, session, timeProvider);
        var settingsService = new SettingsService(session);
        var fileManager = new FileManagerService(settingsService, session, timeProvider: timeProvider);
        var corrService = new CorrespondenceService(env.Factory, session, loggingService: null, timeProvider: timeProvider);
        var exportService = new CaseExportService(env.Factory, session, timeProvider);
        var statsService = new CaseStatisticsService(env.Factory, timeProvider);
        var recycleService = new RecycleBinService(env.Factory, fileManager, session, loggingService: null, timeProvider: timeProvider);
        var caseService = new CaseService(
            env.Factory,
            fileManager,
            session,
            corrService,
            exportService,
            statsService,
            recycleService,
            loggingService: null,
            timeProvider: timeProvider);
        var employeeService = new EmployeeService(env.Factory, session, new Pbkdf2PasswordHasher(), loggingService: null, timeProvider: timeProvider);
        var lookupService = new LookupManagementService(env.Factory, session, loggingService: null, timeProvider: timeProvider);

        RunOnStaThread(() =>
        {
            var theme = Sprint32BulkActionsAndExcelImportTests.LoadAppThemeResourceDictionary();

            var window = new FlexibleReportBuilderWindow(
                reportService,
                caseService,
                employeeService,
                lookupService,
                session,
                theme,
                timeProvider);

            // Admin can select an AdminOnly field (CaseId)
            window.SetFieldSelected(FlexibleReportFieldCatalog.Keys.CaseId, true);
            var keysWithAdmin = window.GetSelectedFieldKeysSnapshot();
            Assert.Contains(FlexibleReportFieldCatalog.Keys.CaseId, keysWithAdmin);

            // Reorder columns and verify exact sequence
            int countBefore = keysWithAdmin.Count;
            string secondBefore = keysWithAdmin[1];
            string firstBefore = keysWithAdmin[0];
            Assert.True(window.MoveSelectedColumnUp(1));
            var afterMoveUp = window.GetSelectedFieldKeysSnapshot();
            Assert.Equal(secondBefore, afterMoveUp[0]);
            Assert.Equal(firstBefore, afterMoveUp[1]);

            Assert.True(window.MoveSelectedColumnDown(0));
            var afterMoveDown = window.GetSelectedFieldKeysSnapshot();
            Assert.Equal(firstBefore, afterMoveDown[0]);

            // Remove a column cleanly
            Assert.True(window.RemoveSelectedColumnAt(0));
            Assert.Equal(countBefore - 1, window.GetSelectedFieldKeysSnapshot().Count);

            // Live RBAC downgrade (Admin -> Employee): CaseId must be dropped immediately!
            session.SetCurrentUser(env.Staff);
            window.ApplySessionChangeForTest();
            var keysAfterDowngrade = window.GetSelectedFieldKeysSnapshot();
            Assert.DoesNotContain(FlexibleReportFieldCatalog.Keys.CaseId, keysAfterDowngrade);

            // Clear filters and run live bounded preview
            window.ClearAllFilters();
            window.RunPreviewAsync().GetAwaiter().GetResult();

            var grid = Assert.IsType<DataGrid>(window.FindName("PreviewDataGrid"));
            Assert.Equal(keysAfterDowngrade.Count, grid.Columns.Count);
            var rows = Assert.IsAssignableFrom<IReadOnlyList<string[]>>(grid.ItemsSource);
            Assert.Single(rows);

            window.Close();
        });
    }

    private static string LocateSolutionRoot()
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
        throw new DirectoryNotFoundException("Could not locate CustomerIssuesManager.sln");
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

    #endregion
}

[Collection(RealAppDiValidationCollection.Name)]
public sealed class Sprint38RealAppDiValidationTests : IDisposable
{
    private readonly string _tempRoot;

    public Sprint38RealAppDiValidationTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"cust_c_sprint38_di_{Guid.NewGuid():N}");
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
    public void V2_RealAppConfigureServices_ValidatesSprint38ServiceAndWindowConstructorsWithStrictValidation()
    {
        Assert.Single(typeof(FlexibleExcelReportService).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
        Assert.Single(typeof(FlexibleReportBuilderWindow).GetConstructors(BindingFlags.Public | BindingFlags.Instance));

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

            var report1 = provider.GetRequiredService<IFlexibleExcelReportService>();
            var report2 = provider.GetRequiredService<IFlexibleExcelReportService>();
            Assert.Same(report1, report2);
            Assert.IsType<FlexibleExcelReportService>(report1);

            foreach (var windowType in new[]
                     {
                         typeof(FlexibleReportBuilderWindow),
                         typeof(DashboardWindow),
                         typeof(MainWindow),
                         typeof(AllCasesWindow)
                     })
            {
                var ctor = Assert.Single(windowType.GetConstructors(BindingFlags.Public | BindingFlags.Instance));
                foreach (var param in ctor.GetParameters())
                {
                    if (!param.HasDefaultValue)
                    {
                        Assert.NotNull(provider.GetRequiredService(param.ParameterType));
                    }
                }
            }
        }
    }
}
