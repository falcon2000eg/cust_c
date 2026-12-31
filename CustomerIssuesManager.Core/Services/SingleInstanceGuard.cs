using CustomerIssuesManager.Core.Data;
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// حارس منع تشغيل أكثر من نسخة متزامنة من البرنامج على نفس مجلد البيانات باستخدام Named Mutex.
/// </summary>
public sealed class SingleInstanceGuard : IDisposable
{
    private static readonly ConcurrentDictionary<string, byte> ActiveInProcessMutexes =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly Mutex _mutex;
    private int _disposed;

    public string MutexName { get; }
    public bool RecoveredFromAbandonedMutex { get; }

    private SingleInstanceGuard(Mutex mutex, string mutexName, bool recoveredFromAbandoned)
    {
        _mutex = mutex;
        MutexName = mutexName;
        RecoveredFromAbandonedMutex = recoveredFromAbandoned;
    }

    public static string BuildMutexName(string? scopeDirectory = null)
    {
        var rawScope = string.IsNullOrWhiteSpace(scopeDirectory)
            ? DatabasePathResolver.DataRootPath
            : scopeDirectory.Trim();

        string normalizedScope;
        try
        {
            normalizedScope = Path.GetFullPath(rawScope)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .ToLowerInvariant();
        }
        catch
        {
            normalizedScope = rawScope.ToLowerInvariant();
        }

        var hashBytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalizedScope));
        var hashPrefix = Convert.ToHexString(hashBytes)[..16];
        return $"Local\\CustomerIssuesManager_SingleInstance_{hashPrefix}";
    }

    public static bool TryAcquire(
        string? scopeDirectory,
        out SingleInstanceGuard? guard,
        out bool recoveredFromAbandoned)
    {
        guard = null;
        recoveredFromAbandoned = false;

        var mutexName = BuildMutexName(scopeDirectory);

        // Prevent same-thread re-entrant Mutex acquisition within the same process
        if (!ActiveInProcessMutexes.TryAdd(mutexName, 0))
        {
            return false;
        }

        Mutex? mutex = null;
        bool acquired = false;

        try
        {
            mutex = new Mutex(initiallyOwned: false, name: mutexName);
            try
            {
                acquired = mutex.WaitOne(TimeSpan.Zero, exitContext: false);
            }
            catch (AbandonedMutexException)
            {
                // Previous instance terminated unexpectedly without releasing the mutex; ownership is now ours.
                acquired = true;
                recoveredFromAbandoned = true;
            }

            if (!acquired)
            {
                mutex.Dispose();
                ActiveInProcessMutexes.TryRemove(mutexName, out _);
                return false;
            }

            guard = new SingleInstanceGuard(mutex, mutexName, recoveredFromAbandoned);
            return true;
        }
        catch
        {
            mutex?.Dispose();
            ActiveInProcessMutexes.TryRemove(mutexName, out _);
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Mutex was released or owned by another thread during shutdown
        }
        catch (ObjectDisposedException)
        {
            // Already disposed
        }
        finally
        {
            _mutex.Dispose();
            ActiveInProcessMutexes.TryRemove(MutexName, out _);
        }
    }
}
