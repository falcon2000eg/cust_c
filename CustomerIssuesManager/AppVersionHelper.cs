using System.Reflection;

namespace CustomerIssuesManager;

internal static class AppVersionHelper
{
    public static string GetDisplayVersion()
    {
        var assembly = typeof(App).Assembly;

        var infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var plusIndex = infoVersion.IndexOf('+');
            var cleanVersion = (plusIndex >= 0 ? infoVersion[..plusIndex] : infoVersion).Trim();
            if (!string.IsNullOrEmpty(cleanVersion))
            {
                return cleanVersion;
            }
        }

        var assemblyVersion = assembly.GetName().Version;
        if (assemblyVersion != null)
        {
            int build = assemblyVersion.Build >= 0 ? assemblyVersion.Build : 0;
            return $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{build}";
        }

        return "1.0.0";
    }
}
