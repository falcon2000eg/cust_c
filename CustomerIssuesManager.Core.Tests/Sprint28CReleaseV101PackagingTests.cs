using CustomerIssuesManager.Core.Services;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint28CReleaseV101PackagingTests
{
    private const string ExpectedVersion = "2.0.0";
    private const string ExpectedFourPartVersion = "2.0.0.0";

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

    private static void AssertProjectVersionMetadata(string csprojPath)
    {
        var doc = XDocument.Load(csprojPath);
        var propertyGroup = doc.Descendants("PropertyGroup").First();

        Assert.Equal(ExpectedVersion, propertyGroup.Element("Version")?.Value.Trim());
        Assert.Equal(ExpectedFourPartVersion, propertyGroup.Element("AssemblyVersion")?.Value.Trim());
        Assert.Equal(ExpectedFourPartVersion, propertyGroup.Element("FileVersion")?.Value.Trim());
        Assert.Equal(ExpectedVersion, propertyGroup.Element("InformationalVersion")?.Value.Trim());
    }

    [Fact]
    public void ReleaseVersionParity_ShouldMatchV101AcrossProjectsManifestInstallerScriptAndChangelog()
    {
        var root = FindRepoRoot();

        // 1. Both application and core .csproj files
        AssertProjectVersionMetadata(Path.Combine(root, "CustomerIssuesManager", "CustomerIssuesManager.csproj"));
        AssertProjectVersionMetadata(Path.Combine(root, "CustomerIssuesManager.Core", "CustomerIssuesManager.Core.csproj"));

        // 2. app.manifest assemblyIdentity version
        var manifestContent = File.ReadAllText(Path.Combine(root, "CustomerIssuesManager", "app.manifest"));
        Assert.Contains($"version=\"{ExpectedFourPartVersion}\"", manifestContent, StringComparison.Ordinal);

        // 3. packaging/installer.iss default AppVersion
        var installerContent = File.ReadAllText(Path.Combine(root, "packaging", "installer.iss"));
        Assert.Matches(
            new Regex(@"#define\s+AppVersion\s+""2\.0\.0""", RegexOptions.CultureInvariant),
            installerContent);

        // 4. packaging/build-release.ps1 default $Version
        var buildScriptContent = File.ReadAllText(Path.Combine(root, "packaging", "build-release.ps1"));
        Assert.Matches(
            new Regex(@"\[string\]\$Version\s*=\s*""2\.0\.0""", RegexOptions.CultureInvariant),
            buildScriptContent);

        // 5. CHANGELOG.md [2.0.0], historical [1.3.0] & [1.0.1] sections + v1.0.0 upgrade note
        var changelogContent = File.ReadAllText(Path.Combine(root, "CHANGELOG.md"));
        Assert.Contains("## [2.0.0]", changelogContent, StringComparison.Ordinal);
        Assert.Contains("## [1.3.0]", changelogContent, StringComparison.Ordinal);
        Assert.Contains("## [1.0.1]", changelogContent, StringComparison.Ordinal);
        Assert.Contains("AddPersistentLoginLockout", changelogContent, StringComparison.Ordinal);
        Assert.Contains("v1.0.0", changelogContent, StringComparison.Ordinal);

        // 6. Dynamic BackupManifest AppVersion reflects 2.0.0 with no +hash suffix
        Assert.Equal(ExpectedVersion, BackupService.GetCurrentAppVersion());
        Assert.Equal(ExpectedVersion, new BackupManifest().AppVersion);
    }

    [Fact]
    public void LegalFiles_Apache20LicenseAndNotice_ShouldExistAndBeBundledInInstallerAndPortablePipeline()
    {
        var root = FindRepoRoot();

        // Root LICENSE is Apache-2.0 and NOTICE exists
        var licensePath = Path.Combine(root, "LICENSE");
        var noticePath = Path.Combine(root, "NOTICE");
        Assert.True(File.Exists(licensePath), "Root LICENSE file must exist.");
        Assert.True(File.Exists(noticePath), "Root NOTICE file must exist.");

        var licenseText = File.ReadAllText(licensePath);
        Assert.Contains("Apache License", licenseText, StringComparison.Ordinal);
        Assert.Contains("Version 2.0", licenseText, StringComparison.Ordinal);

        var noticeText = File.ReadAllText(noticePath);
        Assert.Contains("Apache License, Version 2.0", noticeText, StringComparison.Ordinal);

        // packaging/build-release.ps1 copies and verifies LICENSE + NOTICE
        var buildScript = File.ReadAllText(Path.Combine(root, "packaging", "build-release.ps1"));
        Assert.Contains("LICENSE", buildScript, StringComparison.Ordinal);
        Assert.Contains("NOTICE", buildScript, StringComparison.Ordinal);
        Assert.Contains("Apache License", buildScript, StringComparison.Ordinal);

        // packaging/installer.iss explicitly bundles LICENSE + NOTICE while preserving in-place upgrade identity
        var installerPath = Path.Combine(root, "packaging", "installer.iss");
        var rawBytes = File.ReadAllBytes(installerPath);
        Assert.True(
            rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF,
            "packaging/installer.iss must remain UTF-8 with BOM.");

        var installerLines = File.ReadAllText(installerPath)
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith(';'))
            .ToList();

        Assert.Contains(installerLines, l =>
            l.Contains(@"..\LICENSE", StringComparison.OrdinalIgnoreCase) &&
            l.Contains(@"DestDir: ""{app}""", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(installerLines, l =>
            l.Contains(@"..\NOTICE", StringComparison.OrdinalIgnoreCase) &&
            l.Contains(@"DestDir: ""{app}""", StringComparison.OrdinalIgnoreCase));

        // In-place upgrade identity invariants from v1.0.0
        Assert.Contains(installerLines, l => l.Equals("AppId={{A7F3C91E-4B28-4D6A-9E12-8C5F1B3D7A04}", StringComparison.Ordinal));
        Assert.Contains(installerLines, l => l.Equals(@"DefaultDirName={autopf}\CustomerIssuesManager", StringComparison.Ordinal));
        Assert.Contains(installerLines, l => l.Equals(@"#define AppNameArabic ""نظام إدارة شكاوى العملاء""", StringComparison.Ordinal));
    }

    [Fact]
    public void PortableAndInstallerExclusionRules_ShouldRemainStrictlyEnforced()
    {
        var root = FindRepoRoot();
        var buildScript = File.ReadAllText(Path.Combine(root, "packaging", "build-release.ps1"));
        var installerContent = File.ReadAllText(Path.Combine(root, "packaging", "installer.iss"));

        // Publish & Portable ZIP sanity checks forbid runtime/dev artifacts
        foreach (var forbidden in new[] { "*.db", "*.db-wal", "*.db-shm", "*.pdb", "settings.json", "portable.mode" })
        {
            Assert.Contains(forbidden, buildScript, StringComparison.Ordinal);
        }

        foreach (var forbiddenDir in new[] { "Logs", "Backups", "Attachments" })
        {
            Assert.Contains($"\"{forbiddenDir}\"", buildScript, StringComparison.Ordinal);
        }

        // Post-ZIP verification checks portable.mode, LICENSE, NOTICE and forbidden entries
        Assert.Contains("OpenRead($portableZipPath)", buildScript, StringComparison.Ordinal);
        Assert.Contains("\"portable.mode\", \"LICENSE\", \"NOTICE\"", buildScript, StringComparison.Ordinal);

        // Installer excludes runtime data and portable.mode
        foreach (var excluded in new[] { "portable.mode", "*.pdb", "*.db", "*.db-wal", "*.db-shm", "settings.json", @"Logs\*", @"Backups\*", @"Attachments\*" })
        {
            Assert.Contains(excluded, installerContent, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void ReleaseGuide_ShouldDocumentV101UpgradeSmartScreenChecksumsAndCriticalGates()
    {
        var root = FindRepoRoot();
        var guide = File.ReadAllText(Path.Combine(root, "RELEASE_GUIDE.md"));

        Assert.Contains("v1.0.1", guide, StringComparison.Ordinal);
        Assert.Contains("In-Place Upgrade", guide, StringComparison.Ordinal);
        Assert.Contains("SHA256SUMS.txt", guide, StringComparison.Ordinal);
        Assert.Contains("SmartScreen", guide, StringComparison.Ordinal);
        Assert.Contains("AddPersistentLoginLockout", guide, StringComparison.Ordinal);

        foreach (var gate in new[] { "`T1`", "`T6`", "`T16`", "`T19`", "`T20`", "`T22`" })
        {
            Assert.Contains(gate, guide, StringComparison.Ordinal);
        }
    }
}
