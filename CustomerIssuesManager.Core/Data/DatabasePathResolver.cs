using Microsoft.Data.Sqlite;
using System;
using System.IO;

namespace CustomerIssuesManager.Core.Data;

/// <summary>
/// يوفر المسار الموحد لقاعدة بيانات SQLite وسلسلة الاتصال الخاصة بها.
/// </summary>
public static class DatabasePathResolver
{
    public const string DefaultDatabaseFileName = "CustomerIssues.db";

    public static string GetDefaultDatabasePath(string? baseDirectory = null)
    {
        var rootDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;

        return Path.GetFullPath(Path.Combine(rootDirectory, DefaultDatabaseFileName));
    }

    public static string ResolveDatabasePath(string? configuredPath = null, string? baseDirectory = null)
    {
        var rootDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;

        if (string.IsNullOrWhiteSpace(configuredPath))
        {
            return GetDefaultDatabasePath(rootDirectory);
        }

        var candidate = configuredPath.Trim();

        if (candidate.Contains("Data Source=", StringComparison.OrdinalIgnoreCase))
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
            return GetDefaultDatabasePath(rootDirectory);
        }

        return Path.IsPathRooted(candidate)
            ? Path.GetFullPath(candidate)
            : Path.GetFullPath(Path.Combine(rootDirectory, candidate));
    }

    public static void EnsureDatabaseDirectoryExists(string databasePath)
    {
        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }
    }

    public static string BuildConnectionString(string databasePath)
    {
        var resolvedPath = ResolveDatabasePath(databasePath);
        return new SqliteConnectionStringBuilder
        {
            DataSource = resolvedPath
        }.ToString();
    }
}
