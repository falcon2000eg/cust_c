using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public partial class CaseService
    {
        public async Task<List<Case>> FindCasesBySubscriberNumberAsync(string subscriberNumber, int? excludeCaseId = null)
        {
            var normalized = SubscriberNumberFormatter.StripSlashes(subscriberNumber).Replace("-", "");
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return new List<Case>();
            }

            await using var lease = await AcquireContextAsync();
            var query = lease.Context.Cases
                .AsNoTracking()
                .Include(c => c.Category)
                .Where(c =>
                    c.SubscriberNumber != null &&
                    c.SubscriberNumber
                        .Replace("/", "").Replace("-", "").Replace(" ", "")
                        .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                        .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                        .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                        .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                    == normalized);

            if (excludeCaseId.HasValue)
            {
                query = query.Where(c => c.Id != excludeCaseId.Value);
            }

            return await query
                .OrderByDescending(c => c.CreatedDate)
                .ToListAsync();
        }

        public async Task<List<RelatedCaseItem>> GetRelatedCasesAsync(
            int currentCaseId,
            string? subscriberNumber,
            string? phone,
            CancellationToken cancellationToken = default)
        {
            var normalizedSubLookup = SubscriberNumberFormatter.NormalizeForLookup(subscriberNumber);
            var strippedSubUpper = SubscriberNumberFormatter.StripSlashes(subscriberNumber)
                .Replace("-", "")
                .ToUpperInvariant();
            var normalizedPhone = PhoneNumberNormalizer.Normalize(phone);

            bool hasSub = !string.IsNullOrWhiteSpace(normalizedSubLookup) || !string.IsNullOrWhiteSpace(strippedSubUpper);
            bool hasPhone = !string.IsNullOrWhiteSpace(normalizedPhone);

            if (!hasSub && !hasPhone)
            {
                return new List<RelatedCaseItem>();
            }

            await using var lease = await AcquireContextAsync();
            var baseQuery = lease.Context.Cases
                .AsNoTracking()
                .Include(c => c.Category)
                .Where(c => !c.IsDeleted && c.Id != currentCaseId);

            IQueryable<Case> filteredQuery;
            if (hasSub && hasPhone)
            {
                filteredQuery = baseQuery.Where(c =>
                    (c.SubscriberNumber != null && (
                        c.SubscriberNumber
                            .Replace("/", "").Replace("-", "").Replace(" ", "")
                            .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                            .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                            .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                            .ToUpper() == strippedSubUpper ||
                        c.SubscriberNumber.Trim().ToUpper() == normalizedSubLookup))
                    ||
                    (c.Phone != null &&
                        c.Phone
                            .Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "").Replace("+", "").Replace(".", "").Replace("/", "")
                            .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                            .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                            .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                            .ToUpper() == normalizedPhone));
            }
            else if (hasSub)
            {
                filteredQuery = baseQuery.Where(c =>
                    c.SubscriberNumber != null && (
                        c.SubscriberNumber
                            .Replace("/", "").Replace("-", "").Replace(" ", "")
                            .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                            .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                            .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                            .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                            .ToUpper() == strippedSubUpper ||
                        c.SubscriberNumber.Trim().ToUpper() == normalizedSubLookup));
            }
            else
            {
                filteredQuery = baseQuery.Where(c =>
                    c.Phone != null &&
                    c.Phone
                        .Replace(" ", "").Replace("-", "").Replace("(", "").Replace(")", "").Replace("+", "").Replace(".", "").Replace("/", "")
                        .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                        .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                        .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                        .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                        .ToUpper() == normalizedPhone);
            }

            var candidates = await filteredQuery.ToListAsync(cancellationToken);
            var results = new List<RelatedCaseItem>(candidates.Count);

            foreach (var c in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();

                bool subMatches = false;
                if (hasSub && !string.IsNullOrWhiteSpace(c.SubscriberNumber))
                {
                    var candidateLookup = SubscriberNumberFormatter.NormalizeForLookup(c.SubscriberNumber);
                    var candidateStripped = SubscriberNumberFormatter.StripSlashes(c.SubscriberNumber)
                        .Replace("-", "")
                        .ToUpperInvariant();

                    subMatches =
                        (!string.IsNullOrEmpty(normalizedSubLookup) &&
                         string.Equals(candidateLookup, normalizedSubLookup, StringComparison.OrdinalIgnoreCase))
                        ||
                        (!string.IsNullOrEmpty(strippedSubUpper) &&
                         string.Equals(candidateStripped, strippedSubUpper, StringComparison.OrdinalIgnoreCase));
                }

                bool phoneMatches = false;
                if (hasPhone && !string.IsNullOrWhiteSpace(c.Phone))
                {
                    var candidatePhone = PhoneNumberNormalizer.Normalize(c.Phone);
                    phoneMatches = !string.IsNullOrEmpty(candidatePhone) &&
                                   string.Equals(candidatePhone, normalizedPhone, StringComparison.OrdinalIgnoreCase);
                }

                if (!subMatches && !phoneMatches)
                {
                    continue;
                }

                var reason = (subMatches, phoneMatches) switch
                {
                    (true, true) => RelatedCaseMatchReason.Both,
                    (true, false) => RelatedCaseMatchReason.SubscriberNumber,
                    _ => RelatedCaseMatchReason.Phone
                };

                results.Add(new RelatedCaseItem
                {
                    CaseId = c.Id,
                    CaseNumber = c.CaseNumber,
                    DisplayNumber = CaseNumberHelper.GetDisplayNumber(c),
                    CustomerName = c.CustomerName,
                    SubscriberNumber = c.SubscriberNumber,
                    Phone = c.Phone,
                    Title = c.Title,
                    CategoryName = c.Category?.CategoryName ?? string.Empty,
                    Status = c.Status,
                    Priority = CasePriorities.Normalize(c.Priority),
                    DisplayDate = c.ReceivedDate ?? c.CreatedDate,
                    MatchReason = reason
                });
            }

            return results
                .OrderByDescending(r => r.DisplayDate ?? DateTime.MinValue)
                .ThenByDescending(r => r.CaseId)
                .ToList();
        }

        private static IQueryable<Case> ApplySubscriberNumberSqlFilter(IQueryable<Case> query, string subscriberNumber)
        {
            var trimmedSubUpper = subscriberNumber.Trim().ToUpper();
            var normalizedSubUpper = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(subscriberNumber);
            var hasNormalizedSub = !string.IsNullOrEmpty(normalizedSubUpper);
            return query.Where(c =>
                c.SubscriberNumber != null && (
                    c.SubscriberNumber.ToUpper().Contains(trimmedSubUpper) ||
                    (hasNormalizedSub && c.NormalizedSubscriberDigits != null && c.NormalizedSubscriberDigits.Contains(normalizedSubUpper)) ||
                    (hasNormalizedSub && c.NormalizedSubscriberDigits == null &&
                     c.SubscriberNumber
                         .Replace("/", "").Replace("-", "").Replace(" ", "")
                         .Replace("٠", "0").Replace("١", "1").Replace("٢", "2").Replace("٣", "3").Replace("٤", "4")
                         .Replace("٥", "5").Replace("٦", "6").Replace("٧", "7").Replace("٨", "8").Replace("٩", "9")
                         .Replace("۰", "0").Replace("۱", "1").Replace("۲", "2").Replace("۳", "3").Replace("۴", "4")
                         .Replace("۵", "5").Replace("۶", "6").Replace("۷", "7").Replace("۸", "8").Replace("۹", "9")
                         .ToUpper()
                         .Contains(normalizedSubUpper))));
        }

        private static IQueryable<Case> ApplyAgingBucketSqlFilter(
            IQueryable<Case> query,
            string agingBucket,
            DateTime referenceToday)
        {
            var minValidDate = new DateTime(1901, 1, 1);
            var (cutoff1, cutoff3, cutoff5) = CaseAgingHelper.GetBucketCutoffs(referenceToday);
            var cutoff1Exclusive = cutoff1.AddDays(1);
            var cutoff3Exclusive = cutoff3.AddDays(1);
            var cutoff5Exclusive = cutoff5.AddDays(1);

            query = query.Where(c => c.Status != CaseStatuses.Solved && c.Status != CaseStatuses.Closed);

            return agingBucket switch
            {
                CaseAgingHelper.UnderOneYear => query.Where(c =>
                    (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate && c.ReceivedDate.Value >= cutoff1Exclusive) ||
                    ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                     c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate && c.CreatedDate.Value >= cutoff1Exclusive)),

                CaseAgingHelper.OneToThreeYears => query.Where(c =>
                    (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
                     c.ReceivedDate.Value < cutoff1Exclusive && c.ReceivedDate.Value >= cutoff3Exclusive) ||
                    ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                     c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
                     c.CreatedDate.Value < cutoff1Exclusive && c.CreatedDate.Value >= cutoff3Exclusive)),

                CaseAgingHelper.ThreeToFiveYears => query.Where(c =>
                    (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate &&
                     c.ReceivedDate.Value < cutoff3Exclusive && c.ReceivedDate.Value >= cutoff5Exclusive) ||
                    ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                     c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate &&
                     c.CreatedDate.Value < cutoff3Exclusive && c.CreatedDate.Value >= cutoff5Exclusive)),

                CaseAgingHelper.OverFiveYears => query.Where(c =>
                    (c.ReceivedDate.HasValue && c.ReceivedDate.Value >= minValidDate && c.ReceivedDate.Value < cutoff5Exclusive) ||
                    ((!c.ReceivedDate.HasValue || c.ReceivedDate.Value < minValidDate) &&
                     c.CreatedDate.HasValue && c.CreatedDate.Value >= minValidDate && c.CreatedDate.Value < cutoff5Exclusive)),

                _ => query
            };
        }

        private static async Task<List<Case>> FetchCasesByIdsAsync(
            AppDbContext context,
            IReadOnlyCollection<int> ids,
            CancellationToken cancellationToken = default)
        {
            if (ids.Count == 0)
            {
                return new List<Case>();
            }

            var (categories, employees) = await LoadCaseLookupDictionariesAsync(context, cancellationToken);

            if (ids.Count <= IdQueryBatchSize)
            {
                var list = await context.Cases
                    .AsNoTracking()
                    .Where(c => ids.Contains(c.Id))
                    .ToListAsync(cancellationToken);
                AttachLookupReferences(list, categories, employees);
                return list;
            }

            var results = new List<Case>(ids.Count);
            foreach (var batch in ids.Chunk(IdQueryBatchSize))
            {
                var batchList = await context.Cases
                    .AsNoTracking()
                    .Where(c => batch.Contains(c.Id))
                    .ToListAsync(cancellationToken);
                results.AddRange(batchList);
            }

            AttachLookupReferences(results, categories, employees);
            return results;
        }

        private static async Task<HashSet<int>> FindCaseIdsMatchingCorrespondenceTextAsync(
            AppDbContext context,
            IReadOnlyCollection<int> candidateCaseIds,
            string normalizedQuery)
        {
            var matchedIds = new HashSet<int>();
            if (candidateCaseIds.Count == 0 || string.IsNullOrEmpty(normalizedQuery))
            {
                return matchedIds;
            }

            foreach (var batch in candidateCaseIds.Chunk(IdQueryBatchSize))
            {
                var rows = await context.Correspondences
                    .AsNoTracking()
                    .Where(co => batch.Contains(co.CaseId))
                    .Select(co => new
                    {
                        co.CaseId,
                        co.MessageContent,
                        co.ManualReferenceNumber,
                        co.Subject,
                        co.Receiver,
                        co.ResponseContent
                    })
                    .ToListAsync();

                foreach (var co in rows)
                {
                    if (matchedIds.Contains(co.CaseId))
                    {
                        continue;
                    }

                    if (ArabicTextNormalizer.ContainsPreNormalized(co.MessageContent, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(co.ManualReferenceNumber, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(co.Subject, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(co.Receiver, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(co.ResponseContent, normalizedQuery))
                    {
                        matchedIds.Add(co.CaseId);
                    }
                }
            }

            return matchedIds;
        }

        private static async Task<HashSet<int>> FindCaseIdsMatchingAttachmentTextAsync(
            AppDbContext context,
            IReadOnlyCollection<int> candidateCaseIds,
            string normalizedQuery)
        {
            var matchedIds = new HashSet<int>();
            if (candidateCaseIds.Count == 0 || string.IsNullOrEmpty(normalizedQuery))
            {
                return matchedIds;
            }

            foreach (var batch in candidateCaseIds.Chunk(IdQueryBatchSize))
            {
                var rows = await context.Attachments
                    .AsNoTracking()
                    .Where(a => batch.Contains(a.CaseId))
                    .Select(a => new
                    {
                        a.CaseId,
                        a.Description,
                        a.FileName
                    })
                    .ToListAsync();

                foreach (var a in rows)
                {
                    if (matchedIds.Contains(a.CaseId))
                    {
                        continue;
                    }

                    if (ArabicTextNormalizer.ContainsPreNormalized(a.Description, normalizedQuery) ||
                        ArabicTextNormalizer.ContainsPreNormalized(a.FileName, normalizedQuery))
                    {
                        matchedIds.Add(a.CaseId);
                    }
                }
            }

            return matchedIds;
        }

        public async Task<IEnumerable<Case>> SearchCasesAsync(string searchTerm)
        {
            if (string.IsNullOrWhiteSpace(searchTerm))
            {
                return await GetAllCasesAsync();
            }

            var normalizedQuery = ArabicTextNormalizer.Normalize(searchTerm);
            if (string.IsNullOrEmpty(normalizedQuery))
            {
                return await GetAllCasesAsync();
            }

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var (categories, employees) = await LoadCaseLookupDictionariesAsync(context);

            var matchedCategoryIds = categories.Values
                .Where(cat => ArabicTextNormalizer.ContainsPreNormalized(cat.CategoryName, normalizedQuery))
                .Select(cat => cat.Id)
                .ToList();

            var matchedResponsibleIds = employees.Values
                .Where(emp => ArabicTextNormalizer.ContainsPreNormalized(emp.Name, normalizedQuery))
                .Select(emp => emp.Id)
                .ToList();

            var distinctStatuses = await context.Cases
                .AsNoTracking()
                .Select(c => c.Status)
                .Distinct()
                .ToListAsync();
            var matchedStatuses = distinctStatuses
                .Where(s => ArabicTextNormalizer.ContainsPreNormalized(s, normalizedQuery))
                .ToList();

            var normalizedPhone = CaseFilterHelper.NormalizePhoneForSearch(searchTerm);
            var normalizedSubDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(searchTerm);
            var normalizedMeterToken = SearchNormalizationHelper.BuildNormalizedMeterToken(searchTerm);
            var caseNumberPatterns = SearchNormalizationHelper.BuildCaseNumberSqlPatterns(searchTerm);
            string? cnPattern0 = caseNumberPatterns.Count > 0 ? caseNumberPatterns[0] : null;
            string? cnPattern1 = caseNumberPatterns.Count > 1 ? caseNumberPatterns[1] : null;
            string? cnPattern2 = caseNumberPatterns.Count > 2 ? caseNumberPatterns[2] : null;

            bool hasCatMatch = matchedCategoryIds.Count > 0;
            bool hasRespMatch = matchedResponsibleIds.Count > 0;
            bool hasStatusMatch = matchedStatuses.Count > 0;
            bool hasPhone = !string.IsNullOrEmpty(normalizedPhone);
            bool hasSubDigits = !string.IsNullOrEmpty(normalizedSubDigits);
            bool hasMeterToken = !string.IsNullOrEmpty(normalizedMeterToken);

            // Stage 1: Native SQLite pre-filter using NormalizedSearchText + NormalizedSubscriberDigits + lookup IDs
            // (includes NormalizedSearchText == null fallback for any legacy/unbackfilled rows)
            var sqlCandidates = await context.Cases
                .AsNoTracking()
                .Where(c =>
                    c.NormalizedSearchText == null ||
                    c.NormalizedSearchText.Contains(normalizedQuery) ||
                    (hasSubDigits && c.NormalizedSubscriberDigits != null && c.NormalizedSubscriberDigits.Contains(normalizedSubDigits)) ||
                    (hasPhone && c.NormalizedSearchText.Contains(normalizedPhone)) ||
                    (hasMeterToken && c.NormalizedSearchText.Contains(normalizedMeterToken)) ||
                    (cnPattern0 != null && c.CaseNumber != null && c.CaseNumber.Contains(cnPattern0)) ||
                    (cnPattern1 != null && c.CaseNumber != null && c.CaseNumber.Contains(cnPattern1)) ||
                    (cnPattern2 != null && c.CaseNumber != null && c.CaseNumber.Contains(cnPattern2)) ||
                    (hasCatMatch && matchedCategoryIds.Contains(c.CategoryId)) ||
                    (hasStatusMatch && matchedStatuses.Contains(c.Status)) ||
                    (hasRespMatch && c.ResponsibleEmployeeId.HasValue && matchedResponsibleIds.Contains(c.ResponsibleEmployeeId.Value)))
                .OrderByDescending(c => c.CreatedDate)
                .ToListAsync();

            AttachLookupReferences(sqlCandidates, categories, employees);

            // Stage 2: Exact C# parity verification (fast-path when NormalizedSearchText already proved the match)
            var exactMatches = new List<Case>(sqlCandidates.Count);
            foreach (var c in sqlCandidates)
            {
                if ((!string.IsNullOrEmpty(c.NormalizedSearchText) &&
                     c.NormalizedSearchText.Contains(normalizedQuery, StringComparison.Ordinal)) ||
                    CaseNumberHelper.MatchesSearch(c.CaseNumber, searchTerm) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Title, normalizedQuery) ||
                    SubscriberNumberFormatter.MatchesSearch(c.SubscriberNumber, searchTerm) ||
                    CaseFilterHelper.MatchesPhonePreNormalized(c.Phone, normalizedPhone) ||
                    SearchNormalizationHelper.MatchesMeterNumberPreNormalized(c.MeterNumber, normalizedQuery, normalizedMeterToken) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Address, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ProblemDescription, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ActionsTaken, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Category?.CategoryName, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.Status, normalizedQuery) ||
                    ArabicTextNormalizer.ContainsPreNormalized(c.ResponsibleEmployee?.Name, normalizedQuery))
                {
                    exactMatches.Add(c);
                }
            }

            return exactMatches;
        }

        public async Task<IEnumerable<Case>> AdvancedSearchCasesAsync(
            string? customerName,
            string? subscriberNumber,
            string? address,
            string? status,
            int? year,
            string? dateField,
            string? category,
            string? correspondenceText,
            string? attachmentText,
            string? title = null,
            int? month = null,
            string? caseNumber = null)
        {
            await using var lease = await AcquireContextAsync();
            var context = lease.Context;
            var query = context.Cases.AsNoTracking().AsQueryable();

            // Stage 1: Push all structured/exact filters directly to SQLite
            if (!string.IsNullOrWhiteSpace(subscriberNumber))
                query = ApplySubscriberNumberSqlFilter(query, subscriberNumber);
            if (!string.IsNullOrWhiteSpace(status))
                query = query.Where(c => c.Status == status);
            if (!string.IsNullOrWhiteSpace(category))
                query = query.Where(c => c.Category.CategoryName == category);

            // فلترة بالسنة والشهر حسب الحقل المختار
            var effectiveDateField = string.IsNullOrWhiteSpace(dateField) ? "CreatedDate" : dateField;
            if (year.HasValue)
            {
                if (effectiveDateField == "CreatedDate")
                    query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year == year.Value);
                else if (effectiveDateField == "ReceivedDate")
                    query = query.Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year == year.Value);
            }

            if (month.HasValue && month.Value >= 1 && month.Value <= 12)
            {
                if (effectiveDateField == "CreatedDate")
                    query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year > 1900 && c.CreatedDate.Value.Month == month.Value);
                else if (effectiveDateField == "ReceivedDate")
                    query = query.Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year > 1900 && c.ReceivedDate.Value.Month == month.Value);
            }

            var trimmedCaseNumber = caseNumber?.Trim();
            var normCustomer = ArabicTextNormalizer.Normalize(customerName);
            var normTitle = ArabicTextNormalizer.Normalize(title);
            var normAddress = ArabicTextNormalizer.Normalize(address);
            var normCorrespondence = ArabicTextNormalizer.Normalize(correspondenceText);
            var normAttachment = ArabicTextNormalizer.Normalize(attachmentText);

            bool hasTextFilters =
                !string.IsNullOrEmpty(trimmedCaseNumber) ||
                !string.IsNullOrEmpty(normCustomer) ||
                !string.IsNullOrEmpty(normTitle) ||
                !string.IsNullOrEmpty(normAddress) ||
                !string.IsNullOrEmpty(normCorrespondence) ||
                !string.IsNullOrEmpty(normAttachment);

            if (!hasTextFilters)
            {
                return await FetchCasesWithLookupDictionariesAsync(
                    context,
                    query.OrderByDescending(c => c.CreatedDate));
            }

            // Stage 2: Push normalized Arabic & SQL EXISTS semi-join filters into SQLite
            if (!string.IsNullOrEmpty(trimmedCaseNumber))
            {
                var patterns = SearchNormalizationHelper.BuildCaseNumberSqlPatterns(trimmedCaseNumber);
                string? p0 = patterns.Count > 0 ? patterns[0] : null;
                string? p1 = patterns.Count > 1 ? patterns[1] : null;
                string? p2 = patterns.Count > 2 ? patterns[2] : null;
                query = query.Where(c =>
                    c.CaseNumber != null &&
                    ((p0 != null && c.CaseNumber.Contains(p0)) ||
                     (p1 != null && c.CaseNumber.Contains(p1)) ||
                     (p2 != null && c.CaseNumber.Contains(p2))));
            }

            if (!string.IsNullOrEmpty(normCustomer))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normCustomer));
            if (!string.IsNullOrEmpty(normTitle))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normTitle));
            if (!string.IsNullOrEmpty(normAddress))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normAddress));
            if (!string.IsNullOrEmpty(normCorrespondence))
            {
                query = query.Where(c => context.Correspondences.Any(co =>
                    co.CaseId == c.Id &&
                    (co.NormalizedSearchText == null || co.NormalizedSearchText.Contains(normCorrespondence))));
            }
            if (!string.IsNullOrEmpty(normAttachment))
            {
                query = query.Where(c => context.Attachments.Any(a =>
                    a.CaseId == c.Id &&
                    (a.NormalizedSearchText == null || a.NormalizedSearchText.Contains(normAttachment))));
            }

            var sqlMatchedCases = await FetchCasesWithLookupDictionariesAsync(
                context,
                query.OrderByDescending(c => c.CreatedDate));

            // Stage 3: Exact field-level verification on the compact SQL result set (guarantees 100% parity)
            var filteredCases = new List<Case>(sqlMatchedCases.Count);
            foreach (var c in sqlMatchedCases)
            {
                if (!string.IsNullOrEmpty(trimmedCaseNumber) &&
                    !CaseNumberHelper.MatchesSearch(c.CaseNumber, trimmedCaseNumber))
                    continue;
                if (!string.IsNullOrEmpty(normCustomer) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normCustomer))
                    continue;
                if (!string.IsNullOrEmpty(normTitle) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.Title, normTitle))
                    continue;
                if (!string.IsNullOrEmpty(normAddress) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.Address, normAddress))
                    continue;

                filteredCases.Add(c);
            }

            // If any correspondence/attachment rows had NULL NormalizedSearchText, verify exact match for those IDs
            if (filteredCases.Count > 0 && !string.IsNullOrEmpty(normCorrespondence))
            {
                var ids = filteredCases.Select(c => c.Id).ToList();
                bool hasUnbackfilledCorr = await context.Correspondences
                    .AsNoTracking()
                    .AnyAsync(co => ids.Contains(co.CaseId) && co.NormalizedSearchText == null);
                if (hasUnbackfilledCorr)
                {
                    var corrMatched = await FindCaseIdsMatchingCorrespondenceTextAsync(context, ids, normCorrespondence);
                    filteredCases = filteredCases.Where(c => corrMatched.Contains(c.Id)).ToList();
                }
            }

            if (filteredCases.Count > 0 && !string.IsNullOrEmpty(normAttachment))
            {
                var ids = filteredCases.Select(c => c.Id).ToList();
                bool hasUnbackfilledAtt = await context.Attachments
                    .AsNoTracking()
                    .AnyAsync(a => ids.Contains(a.CaseId) && a.NormalizedSearchText == null);
                if (hasUnbackfilledAtt)
                {
                    var attMatched = await FindCaseIdsMatchingAttachmentTextAsync(context, ids, normAttachment);
                    filteredCases = filteredCases.Where(c => attMatched.Contains(c.Id)).ToList();
                }
            }

            return filteredCases;
        }


        // New comprehensive search methods
        public async Task<IEnumerable<Case>> SearchCasesComprehensiveAsync(SearchCriteria criteria)
        {
            ArgumentNullException.ThrowIfNull(criteria);

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;
            var query = context.Cases.AsNoTracking().AsQueryable();

            // Stage 1: Push structured/exact SQL filters first
            var effectiveDateField = string.IsNullOrWhiteSpace(criteria.DateField)
                ? DateFieldTypes.CreatedDate
                : criteria.DateField;

            if (criteria.Year.HasValue)
            {
                switch (effectiveDateField)
                {
                    case DateFieldTypes.CreatedDate:
                        query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year == criteria.Year.Value);
                        break;
                    case DateFieldTypes.ReceivedDate:
                        query = query.Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year == criteria.Year.Value);
                        break;
                    case DateFieldTypes.ModifiedDate:
                        query = query.Where(c => c.ModifiedDate.HasValue && c.ModifiedDate.Value.Year == criteria.Year.Value);
                        break;
                    case DateFieldTypes.SolvedDate:
                        query = query.Where(c => c.SolvedDate.HasValue && c.SolvedDate.Value.Year == criteria.Year.Value);
                        break;
                }
            }

            if (criteria.Month.HasValue && criteria.Month.Value >= 1 && criteria.Month.Value <= 12)
            {
                switch (effectiveDateField)
                {
                    case DateFieldTypes.CreatedDate:
                        query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year > 1900 && c.CreatedDate.Value.Month == criteria.Month.Value);
                        break;
                    case DateFieldTypes.ReceivedDate:
                        query = query.Where(c => c.ReceivedDate.HasValue && c.ReceivedDate.Value.Year > 1900 && c.ReceivedDate.Value.Month == criteria.Month.Value);
                        break;
                    case DateFieldTypes.ModifiedDate:
                        query = query.Where(c => c.ModifiedDate.HasValue && c.ModifiedDate.Value.Year > 1900 && c.ModifiedDate.Value.Month == criteria.Month.Value);
                        break;
                    case DateFieldTypes.SolvedDate:
                        query = query.Where(c => c.SolvedDate.HasValue && c.SolvedDate.Value.Year > 1900 && c.SolvedDate.Value.Month == criteria.Month.Value);
                        break;
                }
            }

            bool isComprehensive = criteria.SearchField == SearchFieldTypes.Comprehensive &&
                                   !string.IsNullOrWhiteSpace(criteria.SearchValue);

            if (CaseAgingHelper.IsSpecificAgingFilter(criteria.AgingBucket))
            {
                query = ApplyAgingBucketSqlFilter(query, criteria.AgingBucket!.Trim(), _timeProvider.GetLocalNow().Date);
            }

            if (!isComprehensive)
            {
                if (!string.IsNullOrWhiteSpace(criteria.SubscriberNumber))
                    query = ApplySubscriberNumberSqlFilter(query, criteria.SubscriberNumber);

                if (!string.IsNullOrWhiteSpace(criteria.Status))
                    query = query.Where(c => c.Status == criteria.Status);

                if (!string.IsNullOrWhiteSpace(criteria.Category))
                    query = query.Where(c => c.Category.CategoryName == criteria.Category);

                if (!string.IsNullOrWhiteSpace(criteria.EmployeeName))
                    query = query.Where(c =>
                        c.CreatedBy.Name == criteria.EmployeeName ||
                        (c.ModifiedBy != null && c.ModifiedBy.Name == criteria.EmployeeName) ||
                        (c.ResponsibleEmployee != null && c.ResponsibleEmployee.Name == criteria.EmployeeName));
            }

            if (isComprehensive)
            {
                var rawSearchValue = criteria.SearchValue!;
                var normSearch = ArabicTextNormalizer.Normalize(rawSearchValue);
                if (string.IsNullOrEmpty(normSearch))
                {
                    return await FetchCasesWithLookupDictionariesAsync(
                        context,
                        query.OrderByDescending(c => c.ModifiedDate).ThenByDescending(c => c.CreatedDate));
                }

                var (categories, employees) = await LoadCaseLookupDictionariesAsync(context);
                var matchedCategoryIds = categories.Values
                    .Where(cat => ArabicTextNormalizer.ContainsPreNormalized(cat.CategoryName, normSearch))
                    .Select(cat => cat.Id)
                    .ToList();
                var matchedResponsibleIds = employees.Values
                    .Where(emp => ArabicTextNormalizer.ContainsPreNormalized(emp.Name, normSearch))
                    .Select(emp => emp.Id)
                    .ToList();
                var distinctStatuses = await context.Cases
                    .AsNoTracking()
                    .Select(c => c.Status)
                    .Distinct()
                    .ToListAsync();
                var matchedStatuses = distinctStatuses
                    .Where(s => ArabicTextNormalizer.ContainsPreNormalized(s, normSearch))
                    .ToList();

                var normalizedPhone = CaseFilterHelper.NormalizePhoneForSearch(rawSearchValue);
                var normalizedSubDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(rawSearchValue);
                var normalizedMeterToken = SearchNormalizationHelper.BuildNormalizedMeterToken(rawSearchValue);
                var caseNumberPatterns = SearchNormalizationHelper.BuildCaseNumberSqlPatterns(rawSearchValue);
                string? cn0 = caseNumberPatterns.Count > 0 ? caseNumberPatterns[0] : null;
                string? cn1 = caseNumberPatterns.Count > 1 ? caseNumberPatterns[1] : null;
                string? cn2 = caseNumberPatterns.Count > 2 ? caseNumberPatterns[2] : null;

                bool hasCat = matchedCategoryIds.Count > 0;
                bool hasStatus = matchedStatuses.Count > 0;
                bool hasResp = matchedResponsibleIds.Count > 0;
                bool hasPhone = !string.IsNullOrEmpty(normalizedPhone);
                bool hasSub = !string.IsNullOrEmpty(normalizedSubDigits);
                bool hasMeter = !string.IsNullOrEmpty(normalizedMeterToken);

                // Single native SQLite query: Cases normalized search OR Correspondences EXISTS semi-join OR Attachments EXISTS semi-join
                var sqlMatches = await query
                    .Where(c =>
                        c.NormalizedSearchText == null ||
                        c.NormalizedSearchText.Contains(normSearch) ||
                        (hasSub && c.NormalizedSubscriberDigits != null && c.NormalizedSubscriberDigits.Contains(normalizedSubDigits)) ||
                        (hasPhone && c.NormalizedSearchText.Contains(normalizedPhone)) ||
                        (hasMeter && c.NormalizedSearchText.Contains(normalizedMeterToken)) ||
                        (cn0 != null && c.CaseNumber != null && c.CaseNumber.Contains(cn0)) ||
                        (cn1 != null && c.CaseNumber != null && c.CaseNumber.Contains(cn1)) ||
                        (cn2 != null && c.CaseNumber != null && c.CaseNumber.Contains(cn2)) ||
                        (hasCat && matchedCategoryIds.Contains(c.CategoryId)) ||
                        (hasStatus && matchedStatuses.Contains(c.Status)) ||
                        (hasResp && c.ResponsibleEmployeeId.HasValue && matchedResponsibleIds.Contains(c.ResponsibleEmployeeId.Value)) ||
                        context.Correspondences.Any(co =>
                            co.CaseId == c.Id &&
                            (co.NormalizedSearchText == null || co.NormalizedSearchText.Contains(normSearch))) ||
                        context.Attachments.Any(a =>
                            a.CaseId == c.Id &&
                            (a.NormalizedSearchText == null || a.NormalizedSearchText.Contains(normSearch))))
                    .OrderByDescending(c => c.ModifiedDate)
                    .ThenByDescending(c => c.CreatedDate)
                    .ToListAsync();

                AttachLookupReferences(sqlMatches, categories, employees);

                // Fast verification only for any candidate that didn't directly match a Case field
                var verified = new List<Case>(sqlMatches.Count);
                var needsChildVerifyIds = new List<int>();
                var byId = new Dictionary<int, Case>(sqlMatches.Count);

                foreach (var c in sqlMatches)
                {
                    byId[c.Id] = c;
                    if (CaseNumberHelper.MatchesSearch(c.CaseNumber, rawSearchValue) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Title, normSearch) ||
                        SubscriberNumberFormatter.MatchesSearch(c.SubscriberNumber, rawSearchValue) ||
                        CaseFilterHelper.MatchesPhonePreNormalized(c.Phone, normalizedPhone) ||
                        SearchNormalizationHelper.MatchesMeterNumberPreNormalized(c.MeterNumber, normSearch, normalizedMeterToken) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Address, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.ProblemDescription, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.ActionsTaken, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Category?.CategoryName, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.Status, normSearch) ||
                        ArabicTextNormalizer.ContainsPreNormalized(c.ResponsibleEmployee?.Name, normSearch))
                    {
                        verified.Add(c);
                    }
                    else
                    {
                        needsChildVerifyIds.Add(c.Id);
                    }
                }

                if (needsChildVerifyIds.Count > 0)
                {
                    // Check if any unbackfilled null child rows exist among these few IDs; if all are backfilled, SQL already proved the match!
                    bool anyNullChild =
                        await context.Correspondences.AsNoTracking().AnyAsync(co => needsChildVerifyIds.Contains(co.CaseId) && co.NormalizedSearchText == null) ||
                        await context.Attachments.AsNoTracking().AnyAsync(a => needsChildVerifyIds.Contains(a.CaseId) && a.NormalizedSearchText == null);

                    if (!anyNullChild)
                    {
                        foreach (var id in needsChildVerifyIds)
                        {
                            verified.Add(byId[id]);
                        }
                    }
                    else
                    {
                        var corrMatched = await FindCaseIdsMatchingCorrespondenceTextAsync(context, needsChildVerifyIds, normSearch);
                        var stillRemaining = needsChildVerifyIds.Where(id => !corrMatched.Contains(id)).ToList();
                        var attMatched = stillRemaining.Count > 0
                            ? await FindCaseIdsMatchingAttachmentTextAsync(context, stillRemaining, normSearch)
                            : new HashSet<int>();

                        foreach (var id in needsChildVerifyIds)
                        {
                            if (corrMatched.Contains(id) || attMatched.Contains(id))
                            {
                                verified.Add(byId[id]);
                            }
                        }
                    }
                }

                return verified
                    .OrderByDescending(c => c.ModifiedDate)
                    .ThenByDescending(c => c.CreatedDate)
                    .ToList();
            }

            var trimmedCaseNumber = criteria.CaseNumber?.Trim();
            var trimmedPhone = criteria.Phone?.Trim();
            var normPhone = CaseFilterHelper.NormalizePhoneForSearch(trimmedPhone);
            var normCustomer = ArabicTextNormalizer.Normalize(criteria.CustomerName);
            var normTitle = ArabicTextNormalizer.Normalize(criteria.Title);
            var normAddress = ArabicTextNormalizer.Normalize(criteria.Address);
            var normProblem = ArabicTextNormalizer.Normalize(criteria.ProblemDescription);
            var normActions = ArabicTextNormalizer.Normalize(criteria.ActionsTaken);
            var normCorrespondence = ArabicTextNormalizer.Normalize(criteria.CorrespondenceText);
            var normAttachment = ArabicTextNormalizer.Normalize(criteria.AttachmentText);

            bool hasTextFilters =
                !string.IsNullOrEmpty(trimmedCaseNumber) ||
                !string.IsNullOrEmpty(trimmedPhone) ||
                !string.IsNullOrEmpty(normCustomer) ||
                !string.IsNullOrEmpty(normTitle) ||
                !string.IsNullOrEmpty(normAddress) ||
                !string.IsNullOrEmpty(normProblem) ||
                !string.IsNullOrEmpty(normActions) ||
                !string.IsNullOrEmpty(normCorrespondence) ||
                !string.IsNullOrEmpty(normAttachment);

            if (!hasTextFilters)
            {
                return await FetchCasesWithLookupDictionariesAsync(
                    context,
                    query.OrderByDescending(c => c.ModifiedDate).ThenByDescending(c => c.CreatedDate));
            }

            // Push all text predicates + Correspondence/Attachment EXISTS semi-joins directly into SQLite
            if (!string.IsNullOrEmpty(trimmedCaseNumber))
            {
                var patterns = SearchNormalizationHelper.BuildCaseNumberSqlPatterns(trimmedCaseNumber);
                string? p0 = patterns.Count > 0 ? patterns[0] : null;
                string? p1 = patterns.Count > 1 ? patterns[1] : null;
                string? p2 = patterns.Count > 2 ? patterns[2] : null;
                query = query.Where(c =>
                    c.CaseNumber != null &&
                    ((p0 != null && c.CaseNumber.Contains(p0)) ||
                     (p1 != null && c.CaseNumber.Contains(p1)) ||
                     (p2 != null && c.CaseNumber.Contains(p2))));
            }

            if (!string.IsNullOrEmpty(normPhone))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normPhone));
            if (!string.IsNullOrEmpty(normCustomer))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normCustomer));
            if (!string.IsNullOrEmpty(normTitle))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normTitle));
            if (!string.IsNullOrEmpty(normAddress))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normAddress));
            if (!string.IsNullOrEmpty(normProblem))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normProblem));
            if (!string.IsNullOrEmpty(normActions))
                query = query.Where(c => c.NormalizedSearchText == null || c.NormalizedSearchText.Contains(normActions));
            if (!string.IsNullOrEmpty(normCorrespondence))
            {
                query = query.Where(c => context.Correspondences.Any(co =>
                    co.CaseId == c.Id &&
                    (co.NormalizedSearchText == null || co.NormalizedSearchText.Contains(normCorrespondence))));
            }
            if (!string.IsNullOrEmpty(normAttachment))
            {
                query = query.Where(c => context.Attachments.Any(a =>
                    a.CaseId == c.Id &&
                    (a.NormalizedSearchText == null || a.NormalizedSearchText.Contains(normAttachment))));
            }

            var sqlSpecificCases = await FetchCasesWithLookupDictionariesAsync(
                context,
                query.OrderByDescending(c => c.ModifiedDate).ThenByDescending(c => c.CreatedDate));

            var finalCases = new List<Case>(sqlSpecificCases.Count);
            foreach (var c in sqlSpecificCases)
            {
                if (!string.IsNullOrEmpty(trimmedCaseNumber) &&
                    !CaseNumberHelper.MatchesSearch(c.CaseNumber, trimmedCaseNumber))
                    continue;
                if (!string.IsNullOrEmpty(trimmedPhone) &&
                    !CaseFilterHelper.MatchesPhonePreNormalized(c.Phone, normPhone))
                    continue;
                if (!string.IsNullOrEmpty(normCustomer) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.CustomerName, normCustomer))
                    continue;
                if (!string.IsNullOrEmpty(normTitle) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.Title, normTitle))
                    continue;
                if (!string.IsNullOrEmpty(normAddress) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.Address, normAddress))
                    continue;
                if (!string.IsNullOrEmpty(normProblem) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.ProblemDescription, normProblem))
                    continue;
                if (!string.IsNullOrEmpty(normActions) &&
                    !ArabicTextNormalizer.ContainsPreNormalized(c.ActionsTaken, normActions))
                    continue;

                finalCases.Add(c);
            }

            if (finalCases.Count > 0 && !string.IsNullOrEmpty(normCorrespondence))
            {
                var ids = finalCases.Select(c => c.Id).ToList();
                bool hasUnbackfilledCorr = await context.Correspondences
                    .AsNoTracking()
                    .AnyAsync(co => ids.Contains(co.CaseId) && co.NormalizedSearchText == null);
                if (hasUnbackfilledCorr)
                {
                    var corrMatched = await FindCaseIdsMatchingCorrespondenceTextAsync(context, ids, normCorrespondence);
                    finalCases = finalCases.Where(c => corrMatched.Contains(c.Id)).ToList();
                }
            }

            if (finalCases.Count > 0 && !string.IsNullOrEmpty(normAttachment))
            {
                var ids = finalCases.Select(c => c.Id).ToList();
                bool hasUnbackfilledAtt = await context.Attachments
                    .AsNoTracking()
                    .AnyAsync(a => ids.Contains(a.CaseId) && a.NormalizedSearchText == null);
                if (hasUnbackfilledAtt)
                {
                    var attMatched = await FindCaseIdsMatchingAttachmentTextAsync(context, ids, normAttachment);
                    finalCases = finalCases.Where(c => attMatched.Contains(c.Id)).ToList();
                }
            }

            return finalCases;
        }

        public async Task<IEnumerable<Case>> GetCasesByYearAsync(int? year = null)
        {
            await using var lease = await AcquireContextAsync();
            var query = lease.Context.Cases
                .AsNoTracking()
                .Include(c => c.Category)
                .Include(c => c.CreatedBy)
                .Include(c => c.ModifiedBy)
                .Include(c => c.SolvedBy)
                .Include(c => c.ResponsibleEmployee)
                .AsQueryable();

            if (year.HasValue)
            {
                query = query.Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year == year.Value);
            }

            return await query.OrderByDescending(c => c.ModifiedDate).ThenByDescending(c => c.CreatedDate).ToListAsync();
        }

        public async Task<IEnumerable<string>> GetAvailableYearsAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Cases
                .AsNoTracking()
                .Where(c => c.CreatedDate.HasValue && c.CreatedDate.Value.Year > 1)
                .Select(c => c.CreatedDate!.Value.Year.ToString())
                .Distinct()
                .OrderByDescending(y => y)
                .ToListAsync();
        }

        public async Task<IEnumerable<string>> GetAvailableCategoriesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.IssueCategories
                .AsNoTracking()
                .Select(c => c.CategoryName)
                .OrderBy(c => c)
                .ToListAsync();
        }

        public async Task<IEnumerable<string>> GetAvailableStatusesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Cases
                .AsNoTracking()
                .Select(c => c.Status)
                .Distinct()
                .OrderBy(s => s)
                .ToListAsync();
        }

        public async Task<IEnumerable<string>> GetAvailableEmployeesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.Employees
                .AsNoTracking()
                .Where(e => e.IsActive)
                .Select(e => e.Name)
                .Distinct()
                .ToListAsync();
        }



        public Task LogSystemAuditAsync(
            string actionType,
            string actionDescription,
            object? oldValues = null,
            object? newValues = null,
            int? caseId = null,
            int? actorId = null) =>
            CaseAuditSerializer.LogSystemAuditAsync(
                _contextFactory,
                _sharedContext,
                _currentUserSession,
                _timeProvider,
                actionType,
                actionDescription,
                oldValues,
                newValues,
                caseId,
                actorId);

        public async Task<List<string>> GetDistinctAuditActionTypesAsync()
        {
            await using var lease = await AcquireContextAsync();
            return await lease.Context.AuditLogs
                .AsNoTracking()
                .Where(l => l.ActionType != null && l.ActionType != "")
                .Select(l => l.ActionType)
                .Distinct()
                .OrderBy(a => a)
                .ToListAsync();
        }

        public async Task<AuditLogQueryResult> GetAuditLogsAsync(AuditLogQuery? query = null)
        {
            var effectiveQuery = query ?? new AuditLogQuery();
            var maxRows = effectiveQuery.MaxRows > 0 ? effectiveQuery.MaxRows : AuditLogQuery.DefaultMaxRows;

            await using var lease = await AcquireContextAsync();
            var context = lease.Context;

            var dbQuery = context.AuditLogs
                .AsNoTracking()
                .AsQueryable();

            if (!string.IsNullOrWhiteSpace(effectiveQuery.ActionType))
            {
                var action = effectiveQuery.ActionType.Trim();
                dbQuery = dbQuery.Where(l => l.ActionType == action);
            }

            if (effectiveQuery.PerformedById.HasValue && effectiveQuery.PerformedById.Value > 0)
            {
                var performerId = effectiveQuery.PerformedById.Value;
                dbQuery = dbQuery.Where(l => l.PerformedById == performerId);
            }

            if (effectiveQuery.CaseId.HasValue && effectiveQuery.CaseId.Value > 0)
            {
                var targetCaseId = effectiveQuery.CaseId.Value;
                dbQuery = dbQuery.Where(l => l.CaseId == targetCaseId);
            }

            if (effectiveQuery.FromDate.HasValue)
            {
                var start = effectiveQuery.FromDate.Value.Date;
                dbQuery = dbQuery.Where(l => l.Timestamp >= start);
            }

            if (effectiveQuery.ToDate.HasValue)
            {
                var endExclusive = effectiveQuery.ToDate.Value.Date.AddDays(1);
                dbQuery = dbQuery.Where(l => l.Timestamp < endExclusive);
            }

            var normalizedSearch = ArabicTextNormalizer.Normalize(effectiveQuery.SearchText);
            if (string.IsNullOrEmpty(normalizedSearch))
            {
                var totalCount = await dbQuery.CountAsync();
                var logs = await dbQuery
                    .Include(l => l.PerformedBy)
                    .OrderByDescending(l => l.Timestamp)
                    .ThenByDescending(l => l.Id)
                    .Take(maxRows)
                    .ToListAsync();

                return new AuditLogQueryResult
                {
                    Logs = logs,
                    TotalMatchingCount = totalCount,
                    IsTruncated = totalCount > logs.Count
                };
            }

            // Text search with Arabic normalization over SQL-filtered lightweight projection first
            var candidates = await dbQuery
                .OrderByDescending(l => l.Timestamp)
                .ThenByDescending(l => l.Id)
                .Select(l => new
                {
                    l.Id,
                    l.CaseId,
                    l.ActionType,
                    l.ActionDescription,
                    l.PerformedByName,
                    PerformerName = l.PerformedBy != null ? l.PerformedBy.Name : null,
                    l.OldValues,
                    l.NewValues
                })
                .ToListAsync();

            var matchedIds = new List<int>();
            var rawSearch = effectiveQuery.SearchText!.Trim();
            foreach (var row in candidates)
            {
                if (ArabicTextNormalizer.ContainsPreNormalized(row.ActionType, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.ActionDescription, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.PerformedByName, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.PerformerName, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.OldValues, normalizedSearch) ||
                    ArabicTextNormalizer.ContainsPreNormalized(row.NewValues, normalizedSearch) ||
                    (row.CaseId.HasValue && row.CaseId.Value.ToString(CultureInfo.InvariantCulture).Contains(rawSearch, StringComparison.OrdinalIgnoreCase)))
                {
                    matchedIds.Add(row.Id);
                }
            }

            var totalMatched = matchedIds.Count;
            var pageIds = matchedIds.Take(maxRows).ToList();
            var matchedLogs = new List<AuditLog>(pageIds.Count);

            foreach (var batch in pageIds.Chunk(IdQueryBatchSize))
            {
                var batchItems = await context.AuditLogs
                    .AsNoTracking()
                    .Include(l => l.PerformedBy)
                    .Where(l => batch.Contains(l.Id))
                    .ToListAsync();
                matchedLogs.AddRange(batchItems);
            }

            matchedLogs = matchedLogs
                .OrderByDescending(l => l.Timestamp)
                .ThenByDescending(l => l.Id)
                .ToList();

            return new AuditLogQueryResult
            {
                Logs = matchedLogs,
                TotalMatchingCount = totalMatched,
                IsTruncated = totalMatched > matchedLogs.Count
            };
        }

    }
}
