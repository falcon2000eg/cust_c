using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

public interface IBackupService
{
    Task CreateBackupAsync();
    Task<string> CreatePreMigrationBackupAsync(string databasePath, string? backupDirectory = null);
    void CleanupOldBackups();
}
