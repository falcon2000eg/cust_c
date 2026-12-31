using CustomerIssuesManager.Core.Data;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Xunit;

namespace CustomerIssuesManager.Core.Tests;

public class Sprint27CReleasePackagingTests
{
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

    [Fact]
    public void CoreAssembly_ShouldHaveConsistentReleaseVersionMetadata()
    {
        var coreAssembly = typeof(DatabasePathResolver).Assembly;

        var assemblyVersion = coreAssembly.GetName().Version;
        Assert.NotNull(assemblyVersion);
        Assert.Equal(new Version(1, 0, 1, 0), assemblyVersion);

        var fileVersionAttr = coreAssembly.GetCustomAttribute<AssemblyFileVersionAttribute>();
        Assert.NotNull(fileVersionAttr);
        Assert.Equal("1.0.1.0", fileVersionAttr!.Version);

        var infoVersionAttr = coreAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>();
        Assert.NotNull(infoVersionAttr);
        Assert.Equal("1.0.1", infoVersionAttr!.InformationalVersion);

        var productAttr = coreAssembly.GetCustomAttribute<AssemblyProductAttribute>();
        Assert.NotNull(productAttr);
        Assert.Equal("Customer Issues Manager", productAttr!.Product);
    }

    [Fact]
    public void ReleasePackagingFiles_ShouldAllExist()
    {
        var root = FindRepoRoot();

        Assert.True(File.Exists(Path.Combine(root, "packaging", "build-release.ps1")));
        Assert.True(File.Exists(Path.Combine(root, "packaging", "installer.iss")));
        Assert.True(File.Exists(Path.Combine(root, "CHANGELOG.md")));
        Assert.True(File.Exists(Path.Combine(root, "RELEASE_GUIDE.md")));
        Assert.True(File.Exists(Path.Combine(root, "CustomerIssuesManager", "Assets", "app.ico")));
    }

    [Fact]
    public void AppIcon_ShouldContainMultiResolutionFrames()
    {
        var root = FindRepoRoot();
        var icoPath = Path.Combine(root, "CustomerIssuesManager", "Assets", "app.ico");
        var bytes = File.ReadAllBytes(icoPath);

        Assert.True(bytes.Length > 22, "ICO file is too small.");
        Assert.Equal((ushort)0, BitConverter.ToUInt16(bytes, 0)); // Reserved
        Assert.Equal((ushort)1, BitConverter.ToUInt16(bytes, 2)); // Type = ICO

        var count = BitConverter.ToUInt16(bytes, 4);
        Assert.True(count >= 4, $"Expected at least 4 icon sizes, found {count}.");

        var dimensions = new HashSet<int>();
        for (int i = 0; i < count; i++)
        {
            int entryOffset = 6 + (i * 16);
            int width = bytes[entryOffset] == 0 ? 256 : bytes[entryOffset];
            int height = bytes[entryOffset + 1] == 0 ? 256 : bytes[entryOffset + 1];
            Assert.Equal(width, height);
            dimensions.Add(width);
        }

        Assert.Contains(16, dimensions);
        Assert.Contains(32, dimensions);
        Assert.Contains(48, dimensions);
        Assert.Contains(256, dimensions);
    }

    [Fact]
    public void InstallerScript_ShouldHaveFixedEscapedAppId_ExcludePortableMode_AndPreserveLocalAppData()
    {
        var root = FindRepoRoot();
        var issPath = Path.Combine(root, "packaging", "installer.iss");

        // Verify UTF-8 BOM for proper Inno Setup Arabic RTL rendering
        var rawBytes = File.ReadAllBytes(issPath);
        Assert.True(
            rawBytes.Length >= 3 && rawBytes[0] == 0xEF && rawBytes[1] == 0xBB && rawBytes[2] == 0xBF,
            "packaging/installer.iss must be saved as UTF-8 with BOM for Arabic RTL support.");

        var content = File.ReadAllText(issPath);
        var activeLines = content
            .Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
            .Select(l => l.Trim())
            .Where(l => !string.IsNullOrEmpty(l) && !l.StartsWith(';'))
            .ToList();

        // Permanent fixed AppId with doubled opening brace escaping
        Assert.Contains(activeLines, l => Regex.IsMatch(
            l,
            @"^AppId=\{\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}$"));

        // 64-bit architecture and privilege override support
        Assert.Contains(activeLines, l => l.Equals("ArchitecturesAllowed=x64compatible", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(activeLines, l => l.Equals("ArchitecturesInstallIn64BitMode=x64compatible", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(activeLines, l => l.Equals("PrivilegesRequired=admin", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(activeLines, l => l.Equals("PrivilegesRequiredOverridesAllowed=dialog", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(activeLines, l => l.Equals("CloseApplications=yes", StringComparison.OrdinalIgnoreCase));

        // Arabic + English languages wired cleanly
        Assert.Contains(activeLines, l => l.Contains(@"compiler:Languages\Arabic.isl", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(activeLines, l => l.Contains(@"compiler:Default.isl", StringComparison.OrdinalIgnoreCase));

        // UninstallDisplayIcon wired
        Assert.Contains(activeLines, l => l.StartsWith("UninstallDisplayIcon=", StringComparison.OrdinalIgnoreCase));

        // Excludes portable.mode from installed files
        Assert.Contains(activeLines, l =>
            l.StartsWith("Source:", StringComparison.OrdinalIgnoreCase) &&
            l.Contains("Excludes:", StringComparison.OrdinalIgnoreCase) &&
            l.Contains("portable.mode", StringComparison.OrdinalIgnoreCase));

        // Critical data safety: NEVER delete LocalAppData on uninstall
        Assert.DoesNotContain(activeLines, l => l.Contains("{localappdata}", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(activeLines, l => l.Contains("%localappdata%", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(activeLines, l => l.Equals("[UninstallDelete]", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildReleaseScript_AndGitIgnore_ShouldEnforceSelfContainedFolderAndCleanWorkspace()
    {
        var root = FindRepoRoot();
        var scriptContent = File.ReadAllText(Path.Combine(root, "packaging", "build-release.ps1"));
        var gitIgnoreLines = File.ReadAllLines(Path.Combine(root, ".gitignore"))
            .Select(l => l.Trim())
            .ToList();

        Assert.Contains("$ErrorActionPreference = \"Stop\"", scriptContent);
        Assert.Contains("PublishSingleFile=false", scriptContent);
        Assert.Contains("--self-contained", scriptContent);
        Assert.Contains("$LASTEXITCODE", scriptContent);
        Assert.Contains("SHA256SUMS.txt", scriptContent);
        Assert.Contains("portable.mode", scriptContent);
        Assert.Contains("artifacts/", gitIgnoreLines);
    }
}
