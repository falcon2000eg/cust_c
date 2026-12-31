using System;
using System.Collections.Generic;

namespace CustomerIssuesManager.Core.Models
{
    public class CaseStatistics
    {
        public int TotalCases { get; set; }
        public int NewCases { get; set; }
        public int InProgressCases { get; set; }
        public int SolvedCases { get; set; }
        public int ClosedCases { get; set; }
        public int ActiveCases { get; set; }
        public int CasesThisMonth { get; set; }
        public int CasesThisYear { get; set; }
        public double AverageResolutionTime { get; set; }
        public string MostCommonCategory { get; set; } = string.Empty;
        public string MostActiveEmployee { get; set; } = string.Empty;
        public DateTime LastCaseDate { get; set; }
        public int TotalAttachments { get; set; }
        public int TotalCorrespondences { get; set; }
        public int PendingReplyCorrespondencesCount { get; set; }
        public int OverdueExpectedReplyCorrespondencesCount { get; set; }
        public int OverdueSlaCasesCount { get; set; }
        public int DueSoonSlaCasesCount { get; set; }
        public int TotalCustomers { get; set; }
        public int ActiveCasesUnderOneYear { get; set; }
        public int ActiveCasesOneToThreeYears { get; set; }
        public int ActiveCasesThreeToFiveYears { get; set; }
        public int ActiveCasesOverFiveYears { get; set; }
        public int ActiveCasesUnknownAge { get; set; }
        public Dictionary<string, int> ActiveCasesByAgingBucket { get; set; } = new();
        public Dictionary<string, int> CasesByCategory { get; set; } = new();
        public Dictionary<int, int> CasesByYear { get; set; } = new();
        public Dictionary<string, int> CasesByPriority { get; set; } = new();
        public Dictionary<string, int> ActiveCasesByResponsibleEmployee { get; set; } = new();
        public Dictionary<string, int> CasesByRecentMonths { get; set; } = new();
    }
} 