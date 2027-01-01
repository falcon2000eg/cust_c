using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// Builds persisted normalized Arabic + digit search keys for <see cref="Case"/>,
/// <see cref="Correspondence"/>, and <see cref="Attachment"/> entities so SQLite can filter
/// natively via <c>instr(...)</c> / <c>JOIN</c> with 100% parity against <see cref="ArabicTextNormalizer"/>.
/// </summary>
public static class SearchNormalizationHelper
{
    public const char FieldSeparator = '\u001F';

    public static string BuildNormalizedSubscriberDigits(string? subscriberNumber)
    {
        if (string.IsNullOrWhiteSpace(subscriberNumber))
        {
            return string.Empty;
        }

        return SubscriberNumberFormatter.StripSlashes(subscriberNumber)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
    }

    /// <summary>
    /// Normalizes a meter number for separator-insensitive and Arabic-Indic-digit-insensitive search
    /// (normalizes ٠–٩ / ۰–۹ to 0–9, strips '/', '-', '_', and whitespace, lowercases ASCII letters).
    /// </summary>
    public static string BuildNormalizedMeterToken(string? meterNumber)
    {
        if (string.IsNullOrWhiteSpace(meterNumber))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(meterNumber.Length);
        foreach (char c in meterNumber)
        {
            if (c is '/' or '-' or '_' or ' ' or '\t' or '\r' or '\n')
            {
                continue;
            }

            if (SubscriberNumberFormatter.TryNormalizeDigit(c, out char asciiDigit))
            {
                sb.Append(asciiDigit);
            }
            else if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    public static bool MatchesMeterNumber(string? storedMeterNumber, string? searchTerm)
    {
        if (string.IsNullOrWhiteSpace(storedMeterNumber) || string.IsNullOrWhiteSpace(searchTerm))
        {
            return false;
        }

        var normalizedSearch = ArabicTextNormalizer.Normalize(searchTerm);
        var normalizedToken = BuildNormalizedMeterToken(searchTerm);
        return MatchesMeterNumberPreNormalized(storedMeterNumber, normalizedSearch, normalizedToken);
    }

    public static bool MatchesMeterNumberPreNormalized(
        string? storedMeterNumber,
        string normalizedSearch,
        string normalizedMeterToken)
    {
        if (string.IsNullOrWhiteSpace(storedMeterNumber))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(normalizedSearch) &&
            ArabicTextNormalizer.ContainsPreNormalized(storedMeterNumber, normalizedSearch))
        {
            return true;
        }

        if (!string.IsNullOrEmpty(normalizedMeterToken))
        {
            var storedToken = BuildNormalizedMeterToken(storedMeterNumber);
            if (!string.IsNullOrEmpty(storedToken) &&
                storedToken.Contains(normalizedMeterToken, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static string BuildCaseNormalizedSearchText(Case caseEntity)
    {
        ArgumentNullException.ThrowIfNull(caseEntity);
        return BuildCaseNormalizedSearchText(
            caseEntity.CaseNumber,
            caseEntity.CustomerName,
            caseEntity.Title,
            caseEntity.SubscriberNumber,
            caseEntity.Phone,
            caseEntity.Address,
            caseEntity.ProblemDescription,
            caseEntity.ActionsTaken,
            caseEntity.MeterNumber);
    }

    public static string BuildCaseNormalizedSearchText(
        string? caseNumber,
        string? customerName,
        string? title,
        string? subscriberNumber,
        string? phone,
        string? address,
        string? problemDescription,
        string? actionsTaken) =>
        BuildCaseNormalizedSearchText(
            caseNumber,
            customerName,
            title,
            subscriberNumber,
            phone,
            address,
            problemDescription,
            actionsTaken,
            meterNumber: null);

    public static string BuildCaseNormalizedSearchText(
        string? caseNumber,
        string? customerName,
        string? title,
        string? subscriberNumber,
        string? phone,
        string? address,
        string? problemDescription,
        string? actionsTaken,
        string? meterNumber)
    {
        var sb = new StringBuilder(256);
        AppendSegment(sb, ArabicTextNormalizer.Normalize(caseNumber));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(customerName));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(title));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(subscriberNumber));

        var strippedSub = SubscriberNumberFormatter.StripSlashes(subscriberNumber);
        if (!string.IsNullOrEmpty(strippedSub))
        {
            AppendSegment(sb, strippedSub.ToLowerInvariant());
        }

        AppendSegment(sb, CaseFilterHelper.NormalizePhoneForSearch(phone));

        var normalizedMeter = ArabicTextNormalizer.Normalize(meterNumber);
        AppendSegment(sb, normalizedMeter);
        var strippedMeter = BuildNormalizedMeterToken(meterNumber);
        if (!string.IsNullOrEmpty(strippedMeter) &&
            !string.Equals(strippedMeter, normalizedMeter, StringComparison.Ordinal))
        {
            AppendSegment(sb, strippedMeter);
        }

        AppendSegment(sb, ArabicTextNormalizer.Normalize(address));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(problemDescription));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(actionsTaken));
        return sb.ToString();
    }

    public static string BuildCorrespondenceNormalizedSearchText(Correspondence correspondence)
    {
        ArgumentNullException.ThrowIfNull(correspondence);
        return BuildCorrespondenceNormalizedSearchText(
            correspondence.MessageContent,
            correspondence.ManualReferenceNumber,
            correspondence.Subject,
            correspondence.Receiver,
            correspondence.ResponseContent);
    }

    public static string BuildCorrespondenceNormalizedSearchText(
        string? messageContent,
        string? manualReferenceNumber,
        string? subject,
        string? receiver,
        string? responseContent)
    {
        var sb = new StringBuilder(256);
        AppendSegment(sb, ArabicTextNormalizer.Normalize(messageContent));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(manualReferenceNumber));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(subject));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(receiver));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(responseContent));
        return sb.ToString();
    }

    public static string BuildAttachmentNormalizedSearchText(Attachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        return BuildAttachmentNormalizedSearchText(attachment.Description, attachment.FileName);
    }

    public static string BuildAttachmentNormalizedSearchText(string? description, string? fileName)
    {
        var sb = new StringBuilder(128);
        AppendSegment(sb, ArabicTextNormalizer.Normalize(description));
        AppendSegment(sb, ArabicTextNormalizer.Normalize(fileName));
        return sb.ToString();
    }

    /// <summary>
    /// Expands shorthand case-number search inputs (e.g., "2026-12-1", "12-42", "2026-5", "00001")
    /// into canonical padded substring patterns matching stored <c>YYYY-MM-NNNN</c> values in SQL.
    /// </summary>
    public static List<string> BuildCaseNumberSqlPatterns(string? searchTerm)
    {
        var patterns = new List<string>(3);
        var normalizedQuery = CaseNumberHelper.NormalizeDigits(searchTerm);
        if (string.IsNullOrEmpty(normalizedQuery))
        {
            return patterns;
        }

        patterns.Add(normalizedQuery);

        var queryParts = normalizedQuery.Split('-');
        if (queryParts.Length == 3 &&
            int.TryParse(queryParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qYear) &&
            int.TryParse(queryParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qMonth) &&
            int.TryParse(queryParts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qSeq) &&
            qYear > 0 && qMonth >= 1 && qMonth <= 12 && qSeq >= 0)
        {
            AddUnique(patterns, CaseNumberHelper.Format(qYear, qMonth, qSeq));
        }
        else if (queryParts.Length == 2 &&
                 int.TryParse(queryParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qPart1) &&
                 int.TryParse(queryParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qPart2))
        {
            if (qPart1 >= 1 && qPart1 <= 12 && qPart2 >= 0)
            {
                AddUnique(patterns, string.Create(CultureInfo.InvariantCulture, $"-{qPart1:D2}-{qPart2:D4}"));
            }

            if (qPart1 > 1900 && qPart2 >= 1 && qPart2 <= 12)
            {
                AddUnique(patterns, CaseNumberHelper.FormatPrefix(qPart1, qPart2));
            }
        }
        else if (queryParts.Length == 1 &&
                 int.TryParse(queryParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int qSeqOnly) &&
                 qSeqOnly >= 0)
        {
            AddUnique(patterns, string.Create(CultureInfo.InvariantCulture, $"-{qSeqOnly:D4}"));
        }

        return patterns;
    }

    private static void AddUnique(List<string> list, string candidate)
    {
        if (!string.IsNullOrEmpty(candidate) && !list.Any(existing => string.Equals(existing, candidate, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(candidate);
        }
    }

    private static void AppendSegment(StringBuilder sb, string? segment)
    {
        if (string.IsNullOrEmpty(segment))
        {
            return;
        }

        if (sb.Length > 0)
        {
            sb.Append(FieldSeparator);
        }

        sb.Append(segment);
    }
}
