using CustomerIssuesManager.Core.Data;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public class BackupService : IBackupService
{
    private const string BackupFolderName = "backups";
    private const int MaxBackupsToKeep = 10;

    private readonly ISettingsService? _settingsService;
    private readonly string? _explicitDatabasePath;
    private readonly string _backupDirectory;

    [ActivatorUtilitiesConstructor]
    public BackupService(ISettingsService? settingsService = null)
    {
        _settingsService = settingsService;
        _backupDirectory = Path.Combine(AppContext.BaseDirectory, BackupFolderName);
    }

    public BackupService(string databasePath, string backupDirectory)
    {
        _explicitDatabasePath = databasePath;
        _backupDirectory = backupDirectory;
    }

    public Task CreateBackupAsync()
    {
        return Task.Run(() =>
        {
            var dbPath = ResolveDatabasePath();
            if (!File.Exists(dbPath) || new FileInfo(dbPath).Length == 0)
            {
                return; // No database to backup
            }

            Directory.CreateDirectory(_backupDirectory);

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            var backupFileName = $"backup_{timestamp}.db";
            var backupPath = Path.Combine(_backupDirectory, backupFileName);

            CreateSqliteBackupFile(dbPath, backupPath);
        });
    }

    public Task<string> CreatePreMigrationBackupAsync(string databasePath, string? backupDirectory = null)
    {
        return Task.Run(() =>
        {
            var resolvedDbPath = DatabasePathResolver.ResolveDatabasePath(databasePath);
            if (!File.Exists(resolvedDbPath))
            {
                throw new FileNotFoundException("ملف قاعدة البيانات غير موجود لإنشاء نسخة احتياطية قبل التحديث.", resolvedDbPath);
            }

            var targetDirectory = string.IsNullOrWhiteSpace(backupDirectory)
                ? _backupDirectory
                : backupDirectory;

            Directory.CreateDirectory(targetDirectory);

            var timestamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss-fff");
            var uniqueSuffix = Guid.NewGuid().ToString("N")[..6];
            var backupFileName = $"pre_migration_{timestamp}_{uniqueSuffix}.db";
            var backupPath = Path.Combine(targetDirectory, backupFileName);

            CreateSqliteBackupFile(resolvedDbPath, backupPath);

            if (!File.Exists(backupPath) || new FileInfo(backupPath).Length == 0)
            {
                throw new IOException("تعذر التحقق من سلامة النسخة الاحتياطية المنشأة قبل تحديث قاعدة البيانات.");
            }

            return backupPath;
        });
    }

    public void CleanupOldBackups()
    {
        if (!Directory.Exists(_backupDirectory))
        {
            return;
        }

        var backupFiles = new DirectoryInfo(_backupDirectory)
            .GetFiles("backup_*.db")
            .OrderByDescending(f => f.CreationTime)
            .Skip(MaxBackupsToKeep);

        foreach (var file in backupFiles)
        {
            try
            {
                file.Delete();
            }
            catch (Exception ex)
            {
                // Log the error but don't throw to avoid breaking the cleanup process
                System.Diagnostics.Debug.WriteLine($"Error deleting old backup file {file.Name}: {ex.Message}");
            }
        }
    }

    private string ResolveDatabasePath()
    {
        return DatabasePathResolver.ResolveDatabasePath(
            _explicitDatabasePath ?? _settingsService?.GetDatabasePath());
    }

    private static void CreateSqliteBackupFile(string sourceDatabasePath, string destinationBackupPath)
    {
        var sourceConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = sourceDatabasePath,
            Mode = SqliteOpenMode.ReadWrite,
            Pooling = false
        }.ToString();

        var destinationConnectionString = new SqliteConnectionStringBuilder
        {
            DataSource = destinationBackupPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString();

        try
        {
            using var sourceConnection = new SqliteConnection(sourceConnectionString);
            using var destinationConnection = new SqliteConnection(destinationConnectionString);

            sourceConnection.Open();
            destinationConnection.Open();
            sourceConnection.BackupDatabase(destinationConnection);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
        }
    }
}
