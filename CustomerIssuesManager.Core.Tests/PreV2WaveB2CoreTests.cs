using System.Globalization;
using CustomerIssuesManager.Core.Data;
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
}
