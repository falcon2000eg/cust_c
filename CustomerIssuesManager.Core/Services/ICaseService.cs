using CustomerIssuesManager.Core.Models;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public interface ICaseService
    {
        Task<IEnumerable<Case>> GetAllCasesAsync();
        Task<IEnumerable<Case>> GetActiveCasesAsync();
        Task<List<CaseListItem>> GetCaseListItemsAsync(bool includeSummaryDetails = false, CancellationToken cancellationToken = default);
        Task<List<CaseListItem>> GetActiveCaseListItemsAsync(bool includeSummaryDetails = true, CancellationToken cancellationToken = default);
        Task<List<Case>> GetCasesByIdsForExportAsync(IReadOnlyCollection<int> caseIds, CancellationToken cancellationToken = default);
        Task<Case> GetCaseByIdAsync(int caseId);
        Task<Case> CreateCaseAsync(Case newCase, int creatorId);
        Task UpdateCaseAsync(Case caseToUpdate, int modifierId);
        Task DeleteCaseAsync(int caseId, int deleterId);
        Task<Attachment> AddAttachmentAsync(Attachment attachment);
        Task<Attachment> AddAttachmentAsync(Attachment attachment, int? actorId, bool? isCopiedToCaseFolder = null);
        Task<Attachment> UpdateAttachmentDescriptionAsync(int attachmentId, string? description, int? actorId = null);
        Task<Attachment> LinkAttachmentToCorrespondenceAsync(int attachmentId, int correspondenceId, int? actorId = null);
        Task<Attachment> UnlinkAttachmentFromCorrespondenceAsync(int attachmentId, int? actorId = null);
        Task<Attachment> AddCorrespondenceAttachmentFromBytesAsync(
            int caseId,
            int correspondenceId,
            byte[] content,
            string suggestedFileName,
            string? description = null,
            int? actorId = null,
            CancellationToken cancellationToken = default);
        Task<Attachment> MoveAttachmentToCaseAsync(int attachmentId, int targetCaseId, int modifierId);
        Task<LinkedAttachmentsMigrationResult> MigrateLinkedAttachmentsAsync(
            int? actorId = null,
            System.Threading.CancellationToken cancellationToken = default);
        Task<Correspondence> AddCorrespondenceAsync(Correspondence correspondence);
        Task<Correspondence> AddCorrespondenceAsync(Correspondence correspondence, int modifierId, int? authorEmployeeId = null);
        Task<Correspondence> UpdateCorrespondenceAsync(Correspondence correspondenceToUpdate, int modifierId);
        Task<Correspondence> UpdateCorrespondenceAsync(Correspondence correspondenceToUpdate, int modifierId, int authorEmployeeId);
        Task<IEnumerable<IssueCategory>> GetAllCategoriesAsync();
        Task<List<IssueCategory>> GetActiveCategoriesAsync();
        Task<List<CategorySummary>> GetCategorySummariesAsync();
        Task<IssueCategory> CreateCategoryAsync(string categoryName, string? description = null, string? colorCode = null, int? actorId = null, int? slaTargetDays = null);
        Task<IssueCategory> UpdateCategoryAsync(int categoryId, string categoryName, string? description, string? colorCode, bool isActive, int? actorId = null, int? slaTargetDays = null);
        Task<IssueCategory> ToggleCategoryActiveAsync(int categoryId, bool isActive, int? actorId = null);
        Task DeleteCategoryAsync(int categoryId, int? actorId = null);
        Task<IEnumerable<Case>> SearchCasesAsync(string searchTerm);
        Task<IEnumerable<Case>> AdvancedSearchCasesAsync(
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
            string? caseNumber = null);
        Task DeleteAttachmentAsync(int attachmentId);
        Task DeleteAttachmentAsync(int attachmentId, int? actorId);
        Task DeleteCorrespondenceAsync(int correspondenceId);
        Task DeleteCorrespondenceAsync(int correspondenceId, int? deleterId);
        Task<IEnumerable<Case>> SearchCasesComprehensiveAsync(SearchCriteria criteria);
        Task<IEnumerable<Case>> GetCasesByYearAsync(int? year = null);
        Task<IEnumerable<string>> GetAvailableYearsAsync();
        Task<IEnumerable<string>> GetAvailableCategoriesAsync();
        Task<IEnumerable<string>> GetAvailableStatusesAsync();
        Task<IEnumerable<string>> GetAvailableEmployeesAsync();
        
        // New methods for print and export functionality
        Task<string> GenerateCaseReportAsync(int caseId);
        Task<string> ExportCasesToCsvAsync(IEnumerable<Case> cases, string filePath);
        Task<string> ExportCasesToCsvAsync(
            IEnumerable<Case> cases,
            string filePath,
            IProgress<ExportProgressInfo>? progress = null,
            CancellationToken cancellationToken = default);
        Task<string> ExportCasesToExcelAsync(IEnumerable<Case> cases, string filePath);
        Task<string> ExportCasesToExcelAsync(
            IEnumerable<Case> cases,
            string filePath,
            IProgress<ExportProgressInfo>? progress = null,
            CancellationToken cancellationToken = default);
        Task<string> ExportCasesWorkbookWithKpiAsync(
            IEnumerable<Case> cases,
            string filePath,
            string? reportTitle = null,
            string? filterSummary = null,
            IProgress<ExportProgressInfo>? progress = null,
            CancellationToken cancellationToken = default);
        Task<string> ExportAgingReportToExcelAsync(
            CaseStatistics statistics,
            IEnumerable<Case> activeCases,
            string filePath,
            IProgress<ExportProgressInfo>? progress = null,
            CancellationToken cancellationToken = default);
        Task<IEnumerable<Case>> GetCasesForExportAsync();
        Task<CaseStatistics> GetCaseStatisticsAsync();
        Task<QuickFilterChipCountsSummary> GetQuickFilterChipCountsAsync(CancellationToken cancellationToken = default);

        // Standalone Subscriber Registry & Profile (Customers)
        Task<List<CustomerListItem>> GetCustomersAsync(string? searchTerm = null);
        Task<Customer?> GetCustomerByIdAsync(int customerId);
        Task<Customer?> GetCustomerBySubscriberNumberAsync(string subscriberNumber);
        Task<Customer> CreateCustomerAsync(Customer customer, int actorId);
        Task<Customer> UpdateCustomerAsync(Customer customer, int actorId);
        Task DeleteCustomerAsync(int customerId, int? actorId = null);
        Task<SubscriberProfileSummary?> GetSubscriberProfileAsync(string subscriberNumber);
        Task<SubscriberProfileSummary?> GetSubscriberProfileByCustomerIdAsync(int customerId);
        
        // New methods for yearly numbering and search
        Task<string> GetNextYearlySequenceNumberAsync(int year);
        Task<IEnumerable<Correspondence>> SearchCorrespondencesByYearlyNumberAsync(string yearlyNumber);
        Task<IEnumerable<Correspondence>> GetAllCorrespondencesAsync();
        Task<List<PendingCorrespondenceItem>> GetPendingReplyCorrespondencesAsync();
        Task<Correspondence?> GetCorrespondenceByIdAsync(int correspondenceId);
        Task<List<Attachment>> GetCorrespondenceAttachmentsAsync(int correspondenceId);
        Task<List<Case>> FindCasesBySubscriberNumberAsync(string subscriberNumber, int? excludeCaseId = null);
        Task<List<RelatedCaseItem>> GetRelatedCasesAsync(
            int currentCaseId,
            string? subscriberNumber,
            string? phone,
            CancellationToken cancellationToken = default);

        // Audit log querying & system-level audit trail
        Task<AuditLogQueryResult> GetAuditLogsAsync(AuditLogQuery? query = null);
        Task<List<string>> GetDistinctAuditActionTypesAsync();
        Task LogSystemAuditAsync(
            string actionType,
            string actionDescription,
            object? oldValues = null,
            object? newValues = null,
            int? caseId = null,
            int? actorId = null);

        // Recycle Bin (Admin-only restore & permanent delete)
        Task<List<DeletedCaseItem>> GetDeletedCasesAsync();
        Task<List<DeletedCorrespondenceItem>> GetDeletedCorrespondencesAsync();
        Task RestoreCaseAsync(int caseId, int? actorId = null);
        Task RestoreCorrespondenceAsync(int correspondenceId, int? actorId = null);
        Task<PermanentDeleteResult> PermanentDeleteCaseAsync(int caseId, int? actorId = null);
        Task PermanentDeleteCorrespondenceAsync(int correspondenceId, int? actorId = null);
        Task<PermanentDeleteResult> EmptyRecycleBinAsync(int? actorId = null);
    }

    public sealed class LinkedAttachmentsMigrationResult
    {
        public int TotalScanned { get; set; }
        public int AlreadyManagedCount { get; set; }
        public int MigratedCount { get; set; }
        public List<string> MissingOrFailedFiles { get; set; } = new();
    }
}
