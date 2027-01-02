using CustomerIssuesManager;
using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Services;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using Microsoft.EntityFrameworkCore;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public sealed class Sprint40ReleaseV200PackagingTests
{
    private const string ExpectedVersion = "2.0.0";
    private const string ExpectedFourPartVersion = "2.0.0.0";
    private const string ExpectedAppId = "AppId={{A7F3C91E-4B28-4D6A-9E12-8C5F1B3D7A04}";
    private const string ExpectedAppNameArabic = "نظام إدارة شكاوى العملاء";

    private static string FindRepoRoot()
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

    private static void AssertProjectMetadata(string csprojPath, bool expectTitle)
    {
        var doc = XDocument.Load(csprojPath);
        var pg = doc.Descendants("PropertyGroup").First();

        Assert.Equal(ExpectedVersion, pg.Element("Version")?.Value.Trim());
        Assert.Equal(ExpectedFourPartVersion, pg.Element("AssemblyVersion")?.Value.Trim());
        Assert.Equal(ExpectedFourPartVersion, pg.Element("FileVersion")?.Value.Trim());
        Assert.Equal(ExpectedVersion, pg.Element("InformationalVersion")?.Value.Trim());

        var description = pg.Element("Description")?.Value ?? string.Empty;
        Assert.Contains("شكاوى العملاء", description, StringComparison.Ordinal);
        Assert.DoesNotContain("مشاكل العملاء", description, StringComparison.Ordinal);

        if (expectTitle)
        {
            Assert.Equal(ExpectedAppNameArabic, pg.Element("Title")?.Value.Trim());
        }
    }

    [Fact]
    public void V200_VersionMetadataFallbacksScriptsAndAdr01Naming_AreFullyAligned()
    {
        var root = FindRepoRoot();

        // Projects & ADR-01 metadata + Core WPF-free invariant
        var appCsprojPath = Path.Combine(root, "CustomerIssuesManager", "CustomerIssuesManager.csproj");
        var coreCsprojPath = Path.Combine(root, "CustomerIssuesManager.Core", "CustomerIssuesManager.Core.csproj");
        AssertProjectMetadata(appCsprojPath, expectTitle: true);
        AssertProjectMetadata(coreCsprojPath, expectTitle: false);
        Assert.DoesNotContain("UseWPF", File.ReadAllText(coreCsprojPath), StringComparison.OrdinalIgnoreCase);

        // Compiled assemblies & runtime helpers
        foreach (var assembly in new[] { typeof(DatabasePathResolver).Assembly, typeof(App).Assembly })
        {
            Assert.Equal(new Version(2, 0, 0, 0), assembly.GetName().Version);
            Assert.Equal(ExpectedFourPartVersion, assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version);
            Assert.Equal(ExpectedVersion, assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);
        }

        Assert.Equal(ExpectedVersion, AppVersionHelper.GetDisplayVersion());
        Assert.Equal(ExpectedVersion, BackupService.GetCurrentAppVersion());
        Assert.Equal(ExpectedVersion, new BackupManifest().AppVersion);

        // Source-level fallback constants aligned to 2.0.0
        var appVersionHelperSrc = File.ReadAllText(Path.Combine(root, "CustomerIssuesManager", "AppVersionHelper.cs"));
        var backupServiceSrc = File.ReadAllText(Path.Combine(root, "CustomerIssuesManager.Core", "Services", "BackupService.cs"));
        Assert.Contains("return \"2.0.0\";", appVersionHelperSrc, StringComparison.Ordinal);
        Assert.DoesNotContain("return \"1.0.1\";", appVersionHelperSrc, StringComparison.Ordinal);
        Assert.Contains("return \"2.0.0\";", backupServiceSrc, StringComparison.Ordinal);
        Assert.DoesNotContain("return \"1.0.1\";", backupServiceSrc, StringComparison.Ordinal);

        // app.manifest
        var manifest = File.ReadAllText(Path.Combine(root, "CustomerIssuesManager", "app.manifest"));
        Assert.Contains($"version=\"{ExpectedFourPartVersion}\"", manifest, StringComparison.Ordinal);

        // Packaging & User Guide build scripts
        var buildReleasePs1 = File.ReadAllText(Path.Combine(root, "packaging", "build-release.ps1"));
        Assert.Matches(new Regex(@"\[string\]\$Version\s*=\s*""2\.0\.0""", RegexOptions.CultureInvariant), buildReleasePs1);
        Assert.Contains("CustomerIssuesManager-UserGuide-v$Version.pdf", buildReleasePs1, StringComparison.Ordinal);

        var buildGuidePs1 = File.ReadAllText(Path.Combine(root, "scripts", "build-user-guide.ps1"));
        Assert.Matches(new Regex(@"\[string\]\$Version\s*=\s*""2\.0\.0""", RegexOptions.CultureInvariant), buildGuidePs1);

        var postProcessPy = File.ReadAllText(Path.Combine(root, "scripts", "postprocess_docx_rtl.py"));
        Assert.Contains("version: str = \"2.0.0\"", postProcessPy, StringComparison.Ordinal);
        Assert.Contains("default=\"2.0.0\"", postProcessPy, StringComparison.Ordinal);
    }

    [Fact]
    public void V200_InstallerIss_HasExactUtf8BomStrictCrlfAdr01NamePermanentAppIdAndZeroDataDeletion()
    {
        var root = FindRepoRoot();
        var issPath = Path.Combine(root, "packaging", "installer.iss");
        var raw = File.ReadAllBytes(issPath);

        // Exact UTF-8 BOM (EF BB BF)
        Assert.True(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF,
            "packaging/installer.iss MUST start with UTF-8 BOM (EF BB BF).");

        // Strict CRLF only
        var text = Encoding.UTF8.GetString(raw, 3, raw.Length - 3);
        Assert.True(Regex.Matches(text, "\r\n").Count > 0, "packaging/installer.iss must use CRLF.");
        Assert.Empty(Regex.Matches(text, "(?<!\r)\n"));
        Assert.Empty(Regex.Matches(text, "\r(?!\n)"));

        var activeLines = text
            .Split("\r\n", StringSplitOptions.None)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith(';'))
            .ToList();

        Assert.Contains(activeLines, l => l.Equals($"#define AppVersion \"{ExpectedVersion}\"", StringComparison.Ordinal));
        Assert.Contains(activeLines, l => l.Equals($"#define AppNameArabic \"{ExpectedAppNameArabic}\"", StringComparison.Ordinal));
        Assert.Contains(activeLines, l => l.Equals(ExpectedAppId, StringComparison.Ordinal));
        Assert.Contains(activeLines, l => l.Equals(@"DefaultDirName={autopf}\CustomerIssuesManager", StringComparison.Ordinal));
        Assert.Contains(activeLines, l => l.Contains(@"..\LICENSE", StringComparison.OrdinalIgnoreCase) && l.Contains(@"DestDir: ""{app}""", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(activeLines, l => l.Contains(@"..\NOTICE", StringComparison.OrdinalIgnoreCase) && l.Contains(@"DestDir: ""{app}""", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(activeLines, l => l.Equals("[UninstallDelete]", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(activeLines, l => l.Contains("{localappdata}", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void V200_UserGuideAndLegalArtifacts_AreCurrentSchemaValidAndSupersededV130GuidesRemoved()
    {
        var root = FindRepoRoot();

        // Superseded v1.3.0 guide binaries removed
        Assert.False(File.Exists(Path.Combine(root, "docs", "CustomerIssuesManager-UserGuide-v1.3.0.docx")));
        Assert.False(File.Exists(Path.Combine(root, "docs", "CustomerIssuesManager-UserGuide-v1.3.0.pdf")));

        // Apache-2.0 LICENSE & NOTICE present
        var license = File.ReadAllText(Path.Combine(root, "LICENSE"));
        Assert.Contains("Apache License", license, StringComparison.Ordinal);
        Assert.Contains("Version 2.0", license, StringComparison.Ordinal);

        var notice = File.ReadAllText(Path.Combine(root, "NOTICE"));
        Assert.Contains("Apache License, Version 2.0", notice, StringComparison.Ordinal);
        Assert.Contains("DocumentFormat.OpenXml", notice, StringComparison.Ordinal);

        // user-guide.md covers 23 migrations & 28 Word placeholders & G1-G3 features
        var guideMd = File.ReadAllText(Path.Combine(root, "docs", "user-guide.md"));
        Assert.Contains("23 ترحيلاً", guideMd, StringComparison.Ordinal);
        Assert.Contains("28 متغيراً", guideMd, StringComparison.Ordinal);
        Assert.Contains("الأصل الورقي للمراسلة", guideMd, StringComparison.Ordinal);
        Assert.Contains("العودة للوحة التحكم", guideMd, StringComparison.Ordinal);
        Assert.Contains("تعديل الوصف", guideMd, StringComparison.Ordinal);

        // Generated DOCX exists, is text-only, and passes OpenXmlValidator with 0 errors
        var docxPath = Path.Combine(root, "docs", "CustomerIssuesManager-UserGuide-v2.0.0.docx");
        var pdfPath = Path.Combine(root, "docs", "CustomerIssuesManager-UserGuide-v2.0.0.pdf");
        Assert.True(File.Exists(docxPath), "v2.0.0 User Guide DOCX must exist.");
        Assert.True(File.Exists(pdfPath), "v2.0.0 User Guide PDF must exist.");
        Assert.True(new FileInfo(pdfPath).Length > 100_000, "v2.0.0 User Guide PDF appears unexpectedly small.");

        using (var doc = WordprocessingDocument.Open(docxPath, isEditable: false))
        {
            Assert.NotNull(doc.MainDocumentPart);
            Assert.Empty(doc.MainDocumentPart!.ImageParts);

            var validator = new OpenXmlValidator(FileFormatVersions.Office2019);
            var errors = validator.Validate(doc).ToList();
            Assert.True(
                errors.Count == 0,
                $"OpenXmlValidator found {errors.Count} error(s) in UserGuide v2.0.0 DOCX: " +
                string.Join(" | ", errors.Take(10).Select(e => $"{e.Path?.XPath}: {e.Description}")));
        }

        // Migration inventory remains locked at 23 with zero pending model changes
        var dbPath = Path.Combine(Path.GetTempPath(), $"cust_c_v200_inv_{Guid.NewGuid():N}.db");
        try
        {
            var options = new DbContextOptionsBuilder<AppDbContext>()
                .UseSqlite(DatabasePathResolver.BuildConnectionString(dbPath))
                .Options;
            using var ctx = new AppDbContext(options);
            Assert.Equal(23, ctx.Database.GetMigrations().Count());
            Assert.False(ctx.Database.HasPendingModelChanges());
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (File.Exists(dbPath))
            {
                try { File.Delete(dbPath); } catch { }
            }
        }
    }
}
