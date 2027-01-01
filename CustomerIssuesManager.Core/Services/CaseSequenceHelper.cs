using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// Shared sequence allocation, SQLite transient error detection, and retry constants
/// used by <see cref="CaseService"/> and <see cref="CorrespondenceService"/>.
/// </summary>
internal static class CaseSequenceHelper
{
    public const int MaxCorrespondenceSequenceRetries = 5;
    public const int MaxCaseNumberRetries = 5;
    public const int TransientRetryDelayStepMs = 25;
    public const int IdQueryBatchSize = 500;

    private const int SqliteBusyErrorCode = 5;
    private const int SqliteLockedErrorCode = 6;
    private const int SqliteConstraintErrorCode = 19;

    public static string BuildCaseSequenceKey(int year, int month) =>
        string.Create(CultureInfo.InvariantCulture, $"CASE:{year:D4}-{month:D2}");

    public static string BuildCorrespondenceYearSequenceKey(int year) =>
        string.Create(CultureInfo.InvariantCulture, $"CORR:{year:D4}");

    public static string BuildCaseCorrespondenceSequenceKey(int caseId) =>
        string.Create(CultureInfo.InvariantCulture, $"CASE_CORR:{caseId}");

    public static bool TryParseLeadingPositiveInt(string? text, out int value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        int len = 0;
        while (len < trimmed.Length && trimmed[len] >= '0' && trimmed[len] <= '9')
        {
            len++;
        }

        return len > 0 &&
               int.TryParse(trimmed[..len], NumberStyles.Integer, CultureInfo.InvariantCulture, out value) &&
               value > 0;
    }

    public static async Task<SequenceCounter> UpsertSequenceCounterAsync(
        AppDbContext context,
        string sequenceKey,
        int year,
        int lastValue,
        DateTime now)
    {
        var counter = await context.SequenceCounters
            .FirstOrDefaultAsync(sc => sc.SequenceKey == sequenceKey);

        if (counter == null)
        {
            counter = new SequenceCounter
            {
                SequenceKey = sequenceKey,
                Year = year,
                LastValue = lastValue,
                UpdatedAt = now
            };
            context.SequenceCounters.Add(counter);
        }
        else
        {
            counter.Year = year;
            if (lastValue > counter.LastValue)
            {
                counter.LastValue = lastValue;
            }
            counter.UpdatedAt = now;
        }

        return counter;
    }

    public static async Task<(string CaseNumber, SequenceCounter Counter)> AllocateNextCaseNumberAsync(
        AppDbContext context,
        int year,
        int month,
        DateTime now)
    {
        var prefix = CaseNumberHelper.FormatPrefix(year, month);
        var existingNumbers = await context.Cases
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.CaseNumber != null && c.CaseNumber.StartsWith(prefix))
            .Select(c => c.CaseNumber!)
            .ToListAsync();

        var existingSet = new HashSet<string>(existingNumbers, StringComparer.Ordinal);
        var maxSequence = 0;

        foreach (var existingNumber in existingNumbers)
        {
            if (!string.IsNullOrWhiteSpace(existingNumber) &&
                existingNumber.StartsWith(prefix, StringComparison.Ordinal))
            {
                var suffix = existingNumber[prefix.Length..];
                if (TryParseLeadingPositiveInt(suffix, out var parsed) && parsed > maxSequence)
                {
                    maxSequence = parsed;
                }
            }
        }

        var seqKey = BuildCaseSequenceKey(year, month);
        var existingCounter = await context.SequenceCounters
            .AsNoTracking()
            .FirstOrDefaultAsync(sc => sc.SequenceKey == seqKey);
        if (existingCounter != null && existingCounter.LastValue > maxSequence)
        {
            maxSequence = existingCounter.LastValue;
        }

        var nextSequence = maxSequence + 1;
        var candidate = CaseNumberHelper.Format(year, month, nextSequence);
        while (existingSet.Contains(candidate))
        {
            nextSequence++;
            candidate = CaseNumberHelper.Format(year, month, nextSequence);
        }

        var trackedCounter = await UpsertSequenceCounterAsync(context, seqKey, year, nextSequence, now);
        return (candidate, trackedCounter);
    }

    public static async Task<string> PreviewNextYearlySequenceNumberAsync(AppDbContext context, int year)
    {
        var yearPrefix = $"{year:D4}-";
        var existingNumbers = await context.Correspondences
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.SentDate.Year == year || c.YearlySequenceNumber.StartsWith(yearPrefix))
            .Select(c => c.YearlySequenceNumber)
            .ToListAsync();

        var existingSet = new HashSet<string>(existingNumbers, StringComparer.Ordinal);
        var maxSequence = 0;

        foreach (var existingNumber in existingNumbers)
        {
            if (!string.IsNullOrWhiteSpace(existingNumber) &&
                existingNumber.StartsWith(yearPrefix, StringComparison.Ordinal))
            {
                var suffix = existingNumber[yearPrefix.Length..];
                if (TryParseLeadingPositiveInt(suffix, out var parsed) && parsed > maxSequence)
                {
                    maxSequence = parsed;
                }
            }
        }

        var seqKey = BuildCorrespondenceYearSequenceKey(year);
        var existingCounter = await context.SequenceCounters
            .AsNoTracking()
            .FirstOrDefaultAsync(sc => sc.SequenceKey == seqKey);
        if (existingCounter != null && existingCounter.LastValue > maxSequence)
        {
            maxSequence = existingCounter.LastValue;
        }

        var nextSequence = maxSequence + 1;
        var candidate = $"{year:D4}-{nextSequence:D4}";
        while (existingSet.Contains(candidate))
        {
            nextSequence++;
            candidate = $"{year:D4}-{nextSequence:D4}";
        }

        return candidate;
    }

    public static async Task<(string YearlyNumber, SequenceCounter Counter)> AllocateNextYearlySequenceNumberAsync(
        AppDbContext context,
        int year,
        DateTime now)
    {
        var yearPrefix = $"{year:D4}-";
        var existingNumbers = await context.Correspondences
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.SentDate.Year == year || c.YearlySequenceNumber.StartsWith(yearPrefix))
            .Select(c => c.YearlySequenceNumber)
            .ToListAsync();

        var existingSet = new HashSet<string>(existingNumbers, StringComparer.Ordinal);
        var maxSequence = 0;

        foreach (var existingNumber in existingNumbers)
        {
            if (!string.IsNullOrWhiteSpace(existingNumber) &&
                existingNumber.StartsWith(yearPrefix, StringComparison.Ordinal))
            {
                var suffix = existingNumber[yearPrefix.Length..];
                if (TryParseLeadingPositiveInt(suffix, out var parsed) && parsed > maxSequence)
                {
                    maxSequence = parsed;
                }
            }
        }

        var seqKey = BuildCorrespondenceYearSequenceKey(year);
        var existingCounter = await context.SequenceCounters
            .AsNoTracking()
            .FirstOrDefaultAsync(sc => sc.SequenceKey == seqKey);
        if (existingCounter != null && existingCounter.LastValue > maxSequence)
        {
            maxSequence = existingCounter.LastValue;
        }

        var nextSequence = maxSequence + 1;
        var candidate = $"{year:D4}-{nextSequence:D4}";
        while (existingSet.Contains(candidate))
        {
            nextSequence++;
            candidate = $"{year:D4}-{nextSequence:D4}";
        }

        var trackedCounter = await UpsertSequenceCounterAsync(context, seqKey, year, nextSequence, now);
        return (candidate, trackedCounter);
    }

    public static async Task<(int CaseSequence, SequenceCounter Counter)> AllocateNextCaseCorrespondenceSequenceAsync(
        AppDbContext context,
        int caseId,
        DateTime now)
    {
        var maxCaseSequence = await context.Correspondences
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(c => c.CaseId == caseId)
            .Select(c => (int?)c.CaseSequenceNumber)
            .MaxAsync() ?? 0;

        var seqKey = BuildCaseCorrespondenceSequenceKey(caseId);
        var existingCounter = await context.SequenceCounters
            .AsNoTracking()
            .FirstOrDefaultAsync(sc => sc.SequenceKey == seqKey);
        if (existingCounter != null && existingCounter.LastValue > maxCaseSequence)
        {
            maxCaseSequence = existingCounter.LastValue;
        }

        var nextSeq = maxCaseSequence + 1;
        var trackedCounter = await UpsertSequenceCounterAsync(context, seqKey, 0, nextSeq, now);
        return (nextSeq, trackedCounter);
    }

    public static bool IsTransientSqliteConcurrencyException(Exception ex)
    {
        if (ex is SqliteException sqliteEx)
        {
            return sqliteEx.SqliteErrorCode is SqliteBusyErrorCode or SqliteLockedErrorCode or SqliteConstraintErrorCode;
        }

        if (ex is DbUpdateException dbUpdateEx && dbUpdateEx.InnerException is SqliteException innerSqliteEx)
        {
            return innerSqliteEx.SqliteErrorCode is SqliteBusyErrorCode or SqliteLockedErrorCode or SqliteConstraintErrorCode;
        }

        return false;
    }

    /// <summary>
    /// Collision-free batch allocator for sequential <c>YYYY-MM-NNNN</c> complaint numbers
    /// inside a single multi-row transaction (e.g., controlled Excel import).
    /// Respects soft-deleted rows (<see cref="EntityFrameworkQueryableExtensions.IgnoreQueryFilters{TEntity}"/>)
    /// and existing <see cref="SequenceCounter"/> floors, and flushes updated counters once before commit.
    /// </summary>
    internal sealed class CaseSequenceBatchAllocator
    {
        private sealed class BucketState
        {
            public required HashSet<string> ExistingNumbers { get; init; }
            public int LastSequence { get; set; }
            public bool Touched { get; set; }
        }

        private readonly Dictionary<(int Year, int Month), BucketState> _buckets = new();

        public async Task<string> AllocateNextAsync(
            AppDbContext context,
            int year,
            int month,
            System.Threading.CancellationToken cancellationToken = default)
        {
            var key = (year, month);
            if (!_buckets.TryGetValue(key, out var bucket))
            {
                var prefix = CaseNumberHelper.FormatPrefix(year, month);
                var existingNumbers = await context.Cases
                    .IgnoreQueryFilters()
                    .AsNoTracking()
                    .Where(c => c.CaseNumber != null && c.CaseNumber.StartsWith(prefix))
                    .Select(c => c.CaseNumber!)
                    .ToListAsync(cancellationToken);

                var existingSet = new HashSet<string>(existingNumbers, StringComparer.Ordinal);
                var maxSequence = 0;

                foreach (var existingNumber in existingNumbers)
                {
                    if (!string.IsNullOrWhiteSpace(existingNumber) &&
                        existingNumber.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        var suffix = existingNumber[prefix.Length..];
                        if (TryParseLeadingPositiveInt(suffix, out var parsed) && parsed > maxSequence)
                        {
                            maxSequence = parsed;
                        }
                    }
                }

                var seqKey = BuildCaseSequenceKey(year, month);
                var existingCounter = await context.SequenceCounters
                    .AsNoTracking()
                    .FirstOrDefaultAsync(sc => sc.SequenceKey == seqKey, cancellationToken);
                if (existingCounter != null && existingCounter.LastValue > maxSequence)
                {
                    maxSequence = existingCounter.LastValue;
                }

                bucket = new BucketState
                {
                    ExistingNumbers = existingSet,
                    LastSequence = maxSequence
                };
                _buckets[key] = bucket;
            }

            var nextSequence = bucket.LastSequence + 1;
            var candidate = CaseNumberHelper.Format(year, month, nextSequence);
            while (bucket.ExistingNumbers.Contains(candidate))
            {
                nextSequence++;
                candidate = CaseNumberHelper.Format(year, month, nextSequence);
            }

            bucket.LastSequence = nextSequence;
            bucket.ExistingNumbers.Add(candidate);
            bucket.Touched = true;
            return candidate;
        }

        public async Task FlushSequenceCountersAsync(
            AppDbContext context,
            DateTime now)
        {
            foreach (var ((year, month), bucket) in _buckets)
            {
                if (!bucket.Touched)
                {
                    continue;
                }

                var seqKey = BuildCaseSequenceKey(year, month);
                await UpsertSequenceCounterAsync(context, seqKey, year, bucket.LastSequence, now);
            }
        }
    }
}
