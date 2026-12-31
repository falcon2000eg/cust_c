using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using CustomerIssuesManager.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class SubscriberNumberTests : IDisposable
{
    private readonly string _tempRoot;

    public SubscriberNumberTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"SubscriberNumberTests_{Guid.NewGuid():N}");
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

    [Theory]
    [InlineData("01091515010100", "01/09/15/15/01/01/00")]
    [InlineData("01/09/15/15/01/01/00", "01/09/15/15/01/01/00")]
    [InlineData(" 01 09 15 15 01 01 00 ", "01/09/15/15/01/01/00")]
    [InlineData("01 / 09 / 15 / 15 / 01 / 01 / 00", "01/09/15/15/01/01/00")]
    [InlineData("٠١٠٩١٥١٥٠١٠١٠٠", "01/09/15/15/01/01/00")]
    [InlineData("٠١/٠٩/١٥/١٥/٠١/٠١/٠٠", "01/09/15/15/01/01/00")]
    public void TryFormat_AcceptsValid14DigitInputs(string input, string expected)
    {
        bool ok = SubscriberNumberFormatter.TryFormat(input, out string canonical);

        Assert.True(ok);
        Assert.Equal(expected, canonical);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("//////")]
    [InlineData("01/09/15")]
    [InlineData("0109151501010")]      // 13 digits
    [InlineData("010915150101001")]    // 15 digits
    [InlineData("01/09/15/15/01/01/AB")]
    [InlineData("01-09-15-15-01-01-00")]
    [InlineData("LEGACY-123")]
    public void TryFormat_RejectsPartialAndInvalidInputs(string? input)
    {
        bool ok = SubscriberNumberFormatter.TryFormat(input, out string canonical);

        Assert.False(ok);
        Assert.Equal(string.Empty, canonical);
    }

    [Theory]
    [InlineData("01/09/15/15/01/01/00", true)]
    [InlineData("99/88/77/66/55/44/33", true)]
    [InlineData("01091515010100", false)]
    [InlineData("٠١/٠٩/١٥/١٥/٠١/٠١/٠٠", false)]
    [InlineData("010/9/15/15/01/01/00", false)]
    [InlineData("01//09/15/15/01/01/00", false)]
    [InlineData(" 01/09/15/15/01/01/00 ", false)]
    [InlineData("01/09/15", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsValidCanonical_ValidatesExact7x2SlashFormat(string? input, bool expected)
    {
        Assert.Equal(expected, SubscriberNumberFormatter.IsValidCanonical(input));
    }

    [Theory]
    [InlineData("01/09/15/15/01/01/00", "01091515010100")]
    [InlineData(" 01 / 09 / 15 ", "010915")]
    [InlineData("٠١/٠٩/١٥", "010915")]
    [InlineData("01091515010100", "01091515010100")]
    [InlineData("///", "")]
    [InlineData("   ", "")]
    [InlineData(null, "")]
    public void StripSlashes_NormalizesForSearchAndDuplicateMatching(string? input, string expected)
    {
        Assert.Equal(expected, SubscriberNumberFormatter.StripSlashes(input));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("0", "0")]
    [InlineData("01", "01")]
    [InlineData("010", "01/0")]
    [InlineData("0109", "01/09")]
    [InlineData("01/09/15/15/01/01/00", "01/09/15/15/01/01/00")]
    [InlineData("01091515010100999", "01/09/15/15/01/01/00")]
    [InlineData("٠١٠٩١٥", "01/09/15")]
    public void FormatPartialForInput_FormatsProgressivelyAndCapsAt14Digits(string input, string expected)
    {
        Assert.Equal(expected, SubscriberNumberFormatter.FormatPartialForInput(input));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(4, 5)]
    [InlineData(5, 7)]
    [InlineData(13, 19)]
    [InlineData(14, 20)]
    [InlineData(20, 20)]
    public void MapDigitCountToFormattedIndex_MapsLogicalDigitPositionsCorrectly(int digitCount, int expectedIndex)
    {
        Assert.Equal(expectedIndex, SubscriberNumberFormatter.MapDigitCountToFormattedIndex(digitCount));
    }

    [Theory]
    [InlineData("01/09/15/15/01/01/00", "01/09/15/15/01/01/00")]
    [InlineData("01091515010100", "01/09/15/15/01/01/00")]
    [InlineData("12345", "12345")]
    [InlineData("OLD-ABC", "OLD-ABC")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void FormatForDisplay_Formats14DigitsAndPreservesLegacyValues(string? stored, string expected)
    {
        Assert.Equal(expected, SubscriberNumberFormatter.FormatForDisplay(stored));
    }

    [Theory]
    [InlineData("01/09/15/15/01/01/00", "01091515010100", true)]
    [InlineData("01/09/15/15/01/01/00", "091515", true)]
    [InlineData("01/09/15/15/01/01/00", "09/15/15", true)]
    [InlineData("01/09/15/15/01/01/00", "٠١٠٩١٥", true)]
    [InlineData("01091515010100", "01/09/15/15/01/01/00", true)]
    [InlineData("01091515010100", "01/09", true)]
    [InlineData("LEGACY-42", "legacy", true)]
    [InlineData("01/09/15/15/01/01/00", "99/99", false)]
    [InlineData(null, "01/09", false)]
    [InlineData("01/09/15/15/01/01/00", "///", false)]
    public void MatchesSearch_HandlesSlashesLegacyAndArabicDigits(string? stored, string? query, bool expected)
    {
        Assert.Equal(expected, SubscriberNumberFormatter.MatchesSearch(stored, query));
    }

    [Fact]
    public async Task FindCasesBySubscriberNumberAsync_MatchesCanonicalAndLegacyAndExcludesCurrentCaseId()
    {
        var dbPath = Path.Combine(_tempRoot, "duplicate_test.db");
        var backupDir = Path.Combine(_tempRoot, "backups");
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir));

        int canonicalCaseId;
        int legacyUnformattedCaseId;

        await using (var context = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(context, backupDir);
            var employee = await context.Employees.SingleAsync(e => e.Id == 1);
            var category = await context.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(context);

            var canonicalCase = await service.CreateCaseAsync(new Case
            {
                CustomerName = "عميل قياسي",
                SubscriberNumber = "01/09/15/15/01/01/00",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            canonicalCaseId = canonicalCase.Id;

            var legacyUnformattedCase = await service.CreateCaseAsync(new Case
            {
                CustomerName = "عميل قديم بدون شرطات",
                SubscriberNumber = "01091515010100",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.InProgress,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
            legacyUnformattedCaseId = legacyUnformattedCase.Id;

            // Blank / null subscriber numbers should never be flagged as duplicates
            await service.CreateCaseAsync(new Case
            {
                CustomerName = "عميل بدون رقم مشترك",
                SubscriberNumber = null,
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);

            await service.CreateCaseAsync(new Case
            {
                CustomerName = "عميل برقم فاضي",
                SubscriberNumber = "",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var service = new CaseService(verifyContext);

            // Create mode (excludeCaseId = null): finds BOTH canonical and legacy unformatted matches
            var allMatchesFromCanonical = await service.FindCasesBySubscriberNumberAsync("01/09/15/15/01/01/00");
            Assert.Equal(2, allMatchesFromCanonical.Count);
            Assert.Contains(allMatchesFromCanonical, c => c.Id == canonicalCaseId);
            Assert.Contains(allMatchesFromCanonical, c => c.Id == legacyUnformattedCaseId);

            // Query with slash-less input also finds both
            var allMatchesFromDigitsOnly = await service.FindCasesBySubscriberNumberAsync("01091515010100");
            Assert.Equal(2, allMatchesFromDigitsOnly.Count);

            // Query with Arabic-Indic digits also finds both
            var allMatchesFromArabicDigits = await service.FindCasesBySubscriberNumberAsync("٠١/٠٩/١٥/١٥/٠١/٠١/٠٠");
            Assert.Equal(2, allMatchesFromArabicDigits.Count);

            // Edit mode: excluding canonicalCaseId only returns legacyUnformattedCaseId
            var editMatches = await service.FindCasesBySubscriberNumberAsync("01/09/15/15/01/01/00", excludeCaseId: canonicalCaseId);
            Assert.Single(editMatches);
            Assert.Equal(legacyUnformattedCaseId, editMatches[0].Id);

            // Blank / slash-only queries never match blank/null DB rows
            Assert.Empty(await service.FindCasesBySubscriberNumberAsync(""));
            Assert.Empty(await service.FindCasesBySubscriberNumberAsync("   "));
            Assert.Empty(await service.FindCasesBySubscriberNumberAsync("///"));
        }
    }

    [Fact]
    public async Task SearchMethods_MatchWithOrWithoutSlashes_AndPreserveLegacyRows()
    {
        var dbPath = Path.Combine(_tempRoot, "search_test.db");
        var backupDir = Path.Combine(_tempRoot, "backups");
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir));

        int canonicalCaseId;
        int legacyDigitsCaseId;
        int legacyNonConformingCaseId;

        await using (var context = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(context, backupDir);
            var employee = await context.Employees.SingleAsync(e => e.Id == 1);
            var category = await context.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(context);

            canonicalCaseId = (await service.CreateCaseAsync(new Case
            {
                CustomerName = "أحمد محمد",
                SubscriberNumber = "01/09/15/15/01/01/00",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id)).Id;

            legacyDigitsCaseId = (await service.CreateCaseAsync(new Case
            {
                CustomerName = "محمود حسن",
                SubscriberNumber = "01091515010100",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id)).Id;

            legacyNonConformingCaseId = (await service.CreateCaseAsync(new Case
            {
                CustomerName = "عميل قديم",
                SubscriberNumber = "OLD-987",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id)).Id;

            // Row with null subscriber number to verify SQL null safety
            await service.CreateCaseAsync(new Case
            {
                CustomerName = "عميل بدون رقم",
                SubscriberNumber = null,
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id);
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var service = new CaseService(verifyContext);

            // SearchCasesAsync without slashes matches canonical + legacy slash-less
            var quickNoSlashes = (await service.SearchCasesAsync("01091515")).ToList();
            Assert.Equal(2, quickNoSlashes.Count);
            Assert.Contains(quickNoSlashes, c => c.Id == canonicalCaseId);
            Assert.Contains(quickNoSlashes, c => c.Id == legacyDigitsCaseId);

            // SearchCasesAsync with slashes matches canonical + legacy slash-less
            var quickWithSlashes = (await service.SearchCasesAsync("01/09/15")).ToList();
            Assert.Equal(2, quickWithSlashes.Count);

            // AdvancedSearchCasesAsync matches with and without slashes
            var advNoSlashes = (await service.AdvancedSearchCasesAsync(null, "01091515010100", null, null, null, null, null, null, null)).ToList();
            Assert.Equal(2, advNoSlashes.Count);

            var advWithSlashes = (await service.AdvancedSearchCasesAsync(null, "01/09/15/15/01/01/00", null, null, null, null, null, null, null)).ToList();
            Assert.Equal(2, advWithSlashes.Count);

            // SearchCasesComprehensiveAsync - specific SubscriberNumber field
            var compSpecific = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
            {
                SubscriberNumber = "01/09/15"
            })).ToList();
            Assert.Equal(2, compSpecific.Count);

            // SearchCasesComprehensiveAsync - Comprehensive mode
            var compAll = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
            {
                SearchField = SearchFieldTypes.Comprehensive,
                SearchValue = "01091515"
            })).ToList();
            Assert.Equal(2, compAll.Count);

            // Legacy non-conforming row opens with exact stored value untouched
            var loadedLegacy = await service.GetCaseByIdAsync(legacyNonConformingCaseId);
            Assert.NotNull(loadedLegacy);
            Assert.Equal("OLD-987", loadedLegacy.SubscriberNumber);

            // Report & Print display consistently (formats 14-digit legacy, keeps non-conforming legacy)
            var legacy14Report = await service.GenerateCaseReportAsync(legacyDigitsCaseId);
            Assert.Contains("رقم المشترك: 01/09/15/15/01/01/00", legacy14Report);

            var legacyNonConformingReport = await service.GenerateCaseReportAsync(legacyNonConformingCaseId);
            Assert.Contains("رقم المشترك: OLD-987", legacyNonConformingReport);

            var printService = new PrintService(service);
            var preview = printService.GeneratePrintPreview(new List<Case>
            {
                await service.GetCaseByIdAsync(legacyDigitsCaseId),
                loadedLegacy
            });
            Assert.Contains("رقم المشترك: 01/09/15/15/01/01/00", preview);
            Assert.Contains("رقم المشترك: OLD-987", preview);
        }
    }

    [Fact]
    public async Task SearchAndDuplicateChecks_MatchLegacyRowsStoredWithArabicIndicDigits_WhilePreservingVerbatimStorage()
    {
        var dbPath = Path.Combine(_tempRoot, "arabic_indic_legacy.db");
        var backupDir = Path.Combine(_tempRoot, "backups_arabic_indic");
        var migrationService = new DatabaseMigrationService(new BackupService(dbPath, backupDir));

        int slashedArabicId;
        int rawArabicId;

        await using (var context = CreateContext(dbPath))
        {
            await migrationService.InitializeDatabaseAsync(context, backupDir);
            var employee = await context.Employees.SingleAsync(e => e.Id == 1);
            var category = await context.IssueCategories.SingleAsync(c => c.Id == 1);
            var service = new CaseService(context);

            slashedArabicId = (await service.CreateCaseAsync(new Case
            {
                CustomerName = "عميل أرقام عربية بشرطات",
                SubscriberNumber = "٠١/٠٩/١٥/١٥/٠١/٠١/٠٠",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.New,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id)).Id;

            rawArabicId = (await service.CreateCaseAsync(new Case
            {
                CustomerName = "عميل أرقام عربية بدون شرطات",
                SubscriberNumber = "٠١٠٩١٥١٥٠١٠١٠٠",
                CategoryId = category.Id,
                Category = category,
                Status = CaseStatuses.InProgress,
                CreatedById = employee.Id,
                CreatedBy = employee
            }, employee.Id)).Id;
        }

        await using (var verifyContext = CreateContext(dbPath))
        {
            var service = new CaseService(verifyContext);

            // Duplicate check with ASCII canonical or ASCII digits matches BOTH legacy Arabic-Indic rows
            var dupMatchesAscii = await service.FindCasesBySubscriberNumberAsync("01/09/15/15/01/01/00");
            Assert.Equal(2, dupMatchesAscii.Count);
            Assert.Contains(dupMatchesAscii, c => c.Id == slashedArabicId);
            Assert.Contains(dupMatchesAscii, c => c.Id == rawArabicId);

            // Quick search with ASCII digits matches BOTH legacy Arabic-Indic rows
            var quickMatches = (await service.SearchCasesAsync("01091515")).ToList();
            Assert.Equal(2, quickMatches.Count);

            // Advanced search with ASCII digits matches BOTH legacy Arabic-Indic rows
            var advMatches = (await service.AdvancedSearchCasesAsync(null, "01/09/15", null, null, null, null, null, null, null)).ToList();
            Assert.Equal(2, advMatches.Count);

            // Comprehensive search (specific SubscriberNumber & Comprehensive mode) matches BOTH rows
            var compSpecific = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
            {
                SubscriberNumber = "01091515010100"
            })).ToList();
            Assert.Equal(2, compSpecific.Count);

            var compAll = (await service.SearchCasesComprehensiveAsync(new SearchCriteria
            {
                SearchField = SearchFieldTypes.Comprehensive,
                SearchValue = "01/09/15/15"
            })).ToList();
            Assert.Equal(2, compAll.Count);

            // Verbatim stored DB values remain untouched
            var loadedSlashed = await service.GetCaseByIdAsync(slashedArabicId);
            var loadedRaw = await service.GetCaseByIdAsync(rawArabicId);
            Assert.Equal("٠١/٠٩/١٥/١٥/٠١/٠١/٠٠", loadedSlashed.SubscriberNumber);
            Assert.Equal("٠١٠٩١٥١٥٠١٠١٠٠", loadedRaw.SubscriberNumber);
        }
    }

    private static AppDbContext CreateContext(string dbPath)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
            .Options;

        return new AppDbContext(options);
    }
}
