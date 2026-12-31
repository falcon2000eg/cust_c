using CustomerIssuesManager.Core.Data;
using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace CustomerIssuesManager.Core.Tests;

internal static class TestPathIsolationInitializer
{
    private static string? _sandboxRoot;

    [ModuleInitializer]
    internal static void Initialize()
    {
        var sandboxRoot = Path.Combine(
            Path.GetTempPath(),
            $"CIM_TestAssemblySandbox_{Environment.ProcessId}_{Guid.NewGuid():N}");
        var fallbackAppBase = Path.Combine(sandboxRoot, "AppBase");
        var fallbackLocalAppData = Path.Combine(sandboxRoot, "LocalAppData");

        Directory.CreateDirectory(fallbackAppBase);
        Directory.CreateDirectory(fallbackLocalAppData);

        _sandboxRoot = sandboxRoot;
        DatabasePathResolver.SetTestProcessFallbackPaths(fallbackAppBase, fallbackLocalAppData);

        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_sandboxRoot) || !Directory.Exists(_sandboxRoot))
            {
                return;
            }

            try
            {
                Directory.Delete(_sandboxRoot, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of test assembly sandbox
            }
        };
    }
}
