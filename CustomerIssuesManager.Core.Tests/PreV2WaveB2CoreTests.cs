using System.Globalization;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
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
}
