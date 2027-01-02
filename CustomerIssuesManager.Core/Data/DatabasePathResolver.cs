using Microsoft.Data.Sqlite;
using System;
using System.IO;
using System.Threading;

namespace CustomerIssuesManager.Core.Data;

/// <summary>
/// يوفر المصدر الموحد لوضع التخزين (القياسي أو المحمول) ومسارات البيانات وسلسلة اتصال SQLite.
/// </summary>
public static class DatabasePathResolver
{
    public const string DefaultDatabaseFileName = "CustomerIssues.db";
    public const string DefaultBackupsFolderName = "Backups";
    public const string DefaultAttachmentsFolderName = "Attachments";
    public const string DefaultLogsFolderName = "Logs";
    public const string DefaultTemplatesFolderName = "Templates";
    public const string DefaultSettingsFileName = "settings.json";
    public const string AppDataFolderName = "CustomerIssuesManager";
    public const string PortableModeMarkerFileName = "portable.mode";

    public const string StandardModeArabicLabel = "الوضع القياسي (مجلد بيانات المستخدم)";
    public const string PortableModeArabicLabel = "الوضع المحمول (Portable Mode)";

    private sealed record PathOverrides(string? AppBaseDirectory, string? LocalAppDataDirectory);

    private static readonly AsyncLocal<PathOverrides?> TestPathOverrides = new();
    private static string? _testProcessFallbackAppBase;
    private static string? _testProcessFallbackLocalAppData;

    /// <summary>
    /// مسار احتياطي معزول على مستوى عملية الاختبار فقط لمنع أي اختبار من لمس %LocalAppData% الحقيقي.
    /// </summary>
    internal static void SetTestProcessFallbackPaths(string? appBaseDirectory, string? localAppDataDirectory)
    {
        _testProcessFallbackAppBase = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? null
            : NormalizeDirectory(appBaseDirectory);
        _testProcessFallbackLocalAppData = string.IsNullOrWhiteSpace(localAppDataDirectory)
            ? null
            : NormalizeDirectory(localAppDataDirectory);
    }

    private sealed class TestOverrideScope : IDisposable
    {
        private readonly PathOverrides? _previous;
        private int _disposed;

        public TestOverrideScope(PathOverrides? previous)
        {
            _previous = previous;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                TestPathOverrides.Value = _previous;
            }
        }
    }

    /// <summary>
    /// يعيّن مسارات بديلة معزولة على مستوى الـ AsyncLocal لاختبارات الوحدة فقط،
    /// ويستعيد القيم السابقة تلقائياً عند Dispose.
    /// </summary>
    public static IDisposable UseTestPathOverrides(string? appBaseDirectory, string? localAppDataDirectory)
    {
        var previous = TestPathOverrides.Value;
        var normalizedBase = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? null
            : NormalizeDirectory(appBaseDirectory);
        var normalizedLocalAppData = string.IsNullOrWhiteSpace(localAppDataDirectory)
            ? null
            : NormalizeDirectory(localAppDataDirectory);

        TestPathOverrides.Value = new PathOverrides(normalizedBase, normalizedLocalAppData);
        return new TestOverrideScope(previous);
    }

    public static string AppBaseDirectory =>
        NormalizeDirectory(
            TestPathOverrides.Value?.AppBaseDirectory
            ?? _testProcessFallbackAppBase
            ?? AppContext.BaseDirectory);

    public static string LocalApplicationDataPath
    {
        get
        {
            var overridePath = TestPathOverrides.Value?.LocalAppDataDirectory
                ?? _testProcessFallbackLocalAppData;
            if (!string.IsNullOrWhiteSpace(overridePath))
            {
                return NormalizeDirectory(overridePath);
            }

            var systemLocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrWhiteSpace(systemLocalAppData))
            {
                return NormalizeDirectory(systemLocalAppData);
            }

            var fallbackAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return !string.IsNullOrWhiteSpace(fallbackAppData)
                ? NormalizeDirectory(fallbackAppData)
                : AppBaseDirectory;
        }
    }

    public static bool IsPortableMode => IsPortableModeEnabled(AppBaseDirectory);

    public static string DataRootPath => GetDataRootPath(AppBaseDirectory, LocalApplicationDataPath);

    public static string DatabasePath => GetDefaultDatabasePath(DataRootPath);

    public static string AttachmentsPath => GetDefaultAttachmentsDirectory(DataRootPath);

    public static string BackupsPath => GetDefaultBackupsDirectory(DataRootPath);

    public static string LogsPath => GetLogsDirectory(DataRootPath);

    public static string TemplatesPath => GetTemplatesDirectory(DataRootPath);

    public static string SettingsFilePath => GetSettingsFilePath(DataRootPath);

    public static string StorageModeDisplayName =>
        IsPortableMode ? PortableModeArabicLabel : StandardModeArabicLabel;

    public static bool IsPortableModeEnabled(string? appBaseDirectory = null)
    {
        var resolvedBase = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? AppBaseDirectory
            : NormalizeDirectory(appBaseDirectory);

        var markerPath = Path.Combine(resolvedBase, PortableModeMarkerFileName);
        return File.Exists(markerPath);
    }

    public static string GetDataRootPath(string? appBaseDirectory = null, string? localAppDataDirectory = null)
    {
        var resolvedBase = string.IsNullOrWhiteSpace(appBaseDirectory)
            ? AppBaseDirectory
            : NormalizeDirectory(appBaseDirectory);

        if (IsPortableModeEnabled(resolvedBase))
        {
            return resolvedBase;
        }

        var resolvedLocalAppData = string.IsNullOrWhiteSpace(localAppDataDirectory)
            ? LocalApplicationDataPath
            : NormalizeDirectory(localAppDataDirectory);

        if (string.IsNullOrWhiteSpace(resolvedLocalAppData))
        {
            return resolvedBase;
        }

        return Path.GetFullPath(Path.Combine(resolvedLocalAppData, AppDataFolderName));
    }

    public static string GetDefaultDatabasePath(string? baseDirectory = null)
    {
        var rootDirectory = ResolveRootDirectory(baseDirectory);
        return Path.GetFullPath(Path.Combine(rootDirectory, DefaultDatabaseFileName));
    }

    public static string GetDefaultBackupsDirectory(string? baseDirectory = null)
    {
        var rootDirectory = ResolveRootDirectory(baseDirectory);
        return Path.GetFullPath(Path.Combine(rootDirectory, DefaultBackupsFolderName));
    }

    public static string GetLogsDirectory(string? baseDirectory = null)
    {
        var rootDirectory = ResolveRootDirectory(baseDirectory);
        return Path.GetFullPath(Path.Combine(rootDirectory, DefaultLogsFolderName));
    }

    public static string GetTemplatesDirectory(string? baseDirectory = null)
    {
        var rootDirectory = ResolveRootDirectory(baseDirectory);
        return Path.GetFullPath(Path.Combine(rootDirectory, DefaultTemplatesFolderName));
    }

    public static string GetSettingsFilePath(string? baseDirectory = null)
    {
        var rootDirectory = ResolveRootDirectory(baseDirectory);
        return Path.GetFullPath(Path.Combine(rootDirectory, DefaultSettingsFileName));
    }

    public static void EnsureDataDirectoriesExist(string? dataRootDirectory = null)
    {
        var root = ResolveRootDirectory(dataRootDirectory);
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(GetDefaultAttachmentsDirectory(root));
        Directory.CreateDirectory(GetDefaultBackupsDirectory(root));
        Directory.CreateDirectory(GetLogsDirectory(root));
        Directory.CreateDirectory(GetTemplatesDirectory(root));
    }

    public static string ResolveBackupsDirectory(string? configuredPath = null, string? baseDirectory = null)
    {
        var rootDirectory = ResolveRootDirectory(baseDirectory);

        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return GetDefaultBackupsDirectory(rootDirectory);
        }

        var candidate = configuredPath.Trim();
        if (Path.IsPathFullyQualified(candidate))
        {
            return TryGetFullPathOrFallback(candidate, GetDefaultBackupsDirectory(rootDirectory));
        }

        var relativeCandidate = SanitizeNonFullyQualifiedRelativeCandidate(candidate);
        if (string.IsNullOrWhiteSpace(relativeCandidate) ||
            string.Equals(relativeCandidate, DefaultBackupsFolderName, StringComparison.OrdinalIgnoreCase))
        {
            return GetDefaultBackupsDirectory(rootDirectory);
        }

        return TryGetFullPathOrFallback(
            Path.Combine(rootDirectory, relativeCandidate),
            GetDefaultBackupsDirectory(rootDirectory));
    }

    public static string GetDefaultAttachmentsDirectory(string? baseDirectory = null)
    {
        var rootDirectory = ResolveRootDirectory(baseDirectory);
        return Path.GetFullPath(Path.Combine(rootDirectory, DefaultAttachmentsFolderName));
    }

    public static string ResolveAttachmentsDirectory(
        string? configuredPath = null,
        string? baseDirectory = null,
        string defaultRelativeFolder = DefaultAttachmentsFolderName)
    {
        var rootDirectory = ResolveRootDirectory(baseDirectory);

        var fallbackFolder = string.IsNullOrWhiteSpace(defaultRelativeFolder)
            ? DefaultAttachmentsFolderName
            : defaultRelativeFolder.Trim();

        var fallbackFullPath = TryGetFullPathOrFallback(
            Path.Combine(rootDirectory, fallbackFolder),
            GetDefaultAttachmentsDirectory(rootDirectory));

        var candidate = string.IsNullOrWhiteSpace(configuredPath)
            ? fallbackFolder
            : configuredPath.Trim();

        if (Path.IsPathFullyQualified(candidate))
        {
            return TryGetFullPathOrFallback(candidate, fallbackFullPath);
        }

        var relativeCandidate = SanitizeNonFullyQualifiedRelativeCandidate(candidate);
        if (string.IsNullOrWhiteSpace(relativeCandidate))
        {
            relativeCandidate = fallbackFolder;
        }

        return TryGetFullPathOrFallback(Path.Combine(rootDirectory, relativeCandidate), fallbackFullPath);
    }

    public static string ResolveDatabasePath(string? configuredPath = null, string? baseDirectory = null)
    {
        var rootDirectory = ResolveRootDirectory(baseDirectory);
        var defaultPath = GetDefaultDatabasePath(rootDirectory);

        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return defaultPath;
        }

        var candidate = configuredPath.Trim();

        if (IsInMemoryDatabasePath(candidate))
        {
            return ":memory:";
        }

        if (LooksLikeConnectionString(candidate))
        {
            try
            {
                var builder = new SqliteConnectionStringBuilder(candidate);
                candidate = builder.DataSource?.Trim() ?? string.Empty;
            }
            catch
            {
                candidate = string.Empty;
            }
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return defaultPath;
        }

        if (IsInMemoryDatabasePath(candidate))
        {
            return ":memory:";
        }

        if (Path.IsPathFullyQualified(candidate))
        {
            return TryGetFullPathOrFallback(candidate, defaultPath);
        }

        var relativeCandidate = SanitizeNonFullyQualifiedRelativeCandidate(candidate);
        if (string.IsNullOrWhiteSpace(relativeCandidate))
        {
            return defaultPath;
        }

        return TryGetFullPathOrFallback(Path.Combine(rootDirectory, relativeCandidate), defaultPath);
    }

    public static void EnsureDatabaseDirectoryExists(string databasePath)
    {
        if (IsInMemoryDatabasePath(databasePath))
        {
            return;
        }

        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    public static string BuildConnectionString(string databasePath)
    {
        var trimmed = databasePath?.Trim() ?? string.Empty;
        if (LooksLikeConnectionString(trimmed))
        {
            try
            {
                var builder = new SqliteConnectionStringBuilder(trimmed);
                var rawDataSource = builder.DataSource?.Trim();
                builder.DataSource = ResolveDatabasePath(rawDataSource);
                return builder.ToString();
            }
            catch
            {
                // Fall back to standard path resolution below
            }
        }

        var resolvedPath = ResolveDatabasePath(trimmed);
        return new SqliteConnectionStringBuilder
        {
            DataSource = resolvedPath
        }.ToString();
    }

    /// <summary>
    /// يحوّل المسار إلى مسار نسبي محمول إذا كان يقع داخل مجلد البيانات الأساسي،
    /// ويُبقي المسارات الخارجية المطلقة كما هي بدون تغيير.
    /// </summary>
    public static string ToPortableRelativePathIfUnderBase(string? path, string? baseDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var trimmed = path.Trim();
        var rootDirectory = NormalizeDirectory(ResolveRootDirectory(baseDirectory));

        try
        {
            string resolved = Path.IsPathFullyQualified(trimmed)
                ? Path.GetFullPath(trimmed)
                : Path.GetFullPath(Path.Combine(rootDirectory, SanitizeNonFullyQualifiedRelativeCandidate(trimmed)));

            var rootWithSeparator = rootDirectory.EndsWith(Path.DirectorySeparatorChar)
                ? rootDirectory
                : rootDirectory + Path.DirectorySeparatorChar;
            if (resolved.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            {
                var relative = Path.GetRelativePath(rootDirectory, resolved);
                if (!string.IsNullOrWhiteSpace(relative) &&
                    !relative.Equals(".", StringComparison.Ordinal) &&
                    !relative.StartsWith("..", StringComparison.Ordinal))
                {
                    return relative.Replace('\\', '/');
                }
            }

            return Path.IsPathFullyQualified(trimmed) ? resolved : trimmed.Replace('\\', '/');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return trimmed;
        }
    }

    private static string ResolveRootDirectory(string? baseDirectory)
    {
        return string.IsNullOrWhiteSpace(baseDirectory)
            ? DataRootPath
            : NormalizeDirectory(baseDirectory);
    }

    private static string NormalizeDirectory(string directory)
    {
        var full = Path.GetFullPath(directory.Trim());
        var root = Path.GetPathRoot(full);
        if (!string.IsNullOrWhiteSpace(root) && full.Length > root.Length)
        {
            full = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return full;
    }

    private static bool IsInMemoryDatabasePath(string? candidate) =>
        string.Equals(candidate?.Trim(), ":memory:", StringComparison.OrdinalIgnoreCase);

    private static bool LooksLikeConnectionString(string candidate) =>
        candidate.Contains("Data Source=", StringComparison.OrdinalIgnoreCase) ||
        candidate.Contains("DataSource=", StringComparison.OrdinalIgnoreCase) ||
        candidate.Contains("Filename=", StringComparison.OrdinalIgnoreCase);

    private static string SanitizeNonFullyQualifiedRelativeCandidate(string candidate)
    {
        var relative = candidate.TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        // Drive-relative paths like "C:custom.db" are rooted on Windows without being fully qualified;
        // strip the drive prefix so Path.Combine stays strictly contained under rootDirectory.
        if (relative.Length >= 2 && char.IsLetter(relative[0]) && relative[1] == ':')
        {
            relative = relative[2..].TrimStart(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        return relative;
    }

    private static string TryGetFullPathOrFallback(string path, string fallback)
    {
        try
        {
            if (path.IndexOf('\0') >= 0)
            {
                return fallback;
            }

            return Path.GetFullPath(path);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return fallback;
        }
    }
}
