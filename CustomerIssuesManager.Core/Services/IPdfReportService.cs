using CustomerIssuesManager.Core.Models;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services
{
    public interface IPdfReportService
    {
        /// <summary>
        /// تهيئة ترخيص QuestPDF وتسجيل الخطوط العربية المدمجة داخل التطبيق لمرة واحدة فقط.
        /// </summary>
        void EnsureInitialized();

        /// <summary>
        /// إنشاء تقرير PDF تفصيلي لحالة واحدة وحفظه في ملف.
        /// </summary>
        Task GenerateSingleCaseReportAsync(Case caseData, string filePath);

        /// <summary>
        /// إنشاء تقرير PDF تفصيلي لحالة واحدة وكتابته في Stream.
        /// </summary>
        Task GenerateSingleCaseReportAsync(Case caseData, Stream outputStream);

        /// <summary>
        /// إنشاء تقرير PDF تفصيلي لحالة واحدة بشكل متزامن داخل Stream.
        /// </summary>
        void GenerateSingleCaseReport(Case caseData, Stream outputStream);

        /// <summary>
        /// إنشاء تقرير PDF ملخص لقائمة المشاكل المفلترة المعروضة على الشاشة مع الإجماليات وحفظه في ملف.
        /// </summary>
        Task GenerateFilteredCasesSummaryReportAsync(
            IEnumerable<Case> cases,
            string filePath,
            string? reportTitle = null,
            string? filterSummary = null);

        /// <summary>
        /// إنشاء تقرير PDF ملخص لقائمة المشاكل المفلترة مع الإجماليات وكتابته في Stream.
        /// </summary>
        Task GenerateFilteredCasesSummaryReportAsync(
            IEnumerable<Case> cases,
            Stream outputStream,
            string? reportTitle = null,
            string? filterSummary = null);

        /// <summary>
        /// إنشاء تقرير PDF ملخص لقائمة المشاكل المفلترة بشكل متزامن داخل Stream.
        /// </summary>
        void GenerateFilteredCasesSummaryReport(
            IEnumerable<Case> cases,
            Stream outputStream,
            string? reportTitle = null,
            string? filterSummary = null);

        /// <summary>
        /// إنشاء تقرير PDF للمراسلات وحفظه في ملف.
        /// </summary>
        Task GenerateCorrespondenceReportAsync(
            IEnumerable<Correspondence> correspondences,
            string filePath,
            string? reportTitle = null,
            Case? singleCaseContext = null);

        /// <summary>
        /// إنشاء تقرير PDF للمراسلات وكتابته في Stream.
        /// </summary>
        Task GenerateCorrespondenceReportAsync(
            IEnumerable<Correspondence> correspondences,
            Stream outputStream,
            string? reportTitle = null,
            Case? singleCaseContext = null);

        /// <summary>
        /// إنشاء تقرير PDF للمراسلات بشكل متزامن داخل Stream.
        /// </summary>
        void GenerateCorrespondenceReport(
            IEnumerable<Correspondence> correspondences,
            Stream outputStream,
            string? reportTitle = null,
            Case? singleCaseContext = null);

        /// <summary>
        /// إنشاء تقرير PDF لإحصائيات لوحة التحكم وحفظه في ملف.
        /// </summary>
        Task GenerateStatisticsReportAsync(
            CaseStatistics statistics,
            string filePath,
            string? reportTitle = null);

        /// <summary>
        /// إنشاء تقرير PDF لإحصائيات لوحة التحكم وكتابته في Stream.
        /// </summary>
        Task GenerateStatisticsReportAsync(
            CaseStatistics statistics,
            Stream outputStream,
            string? reportTitle = null);

        /// <summary>
        /// إنشاء تقرير PDF لإحصائيات لوحة التحكم بشكل متزامن داخل Stream.
        /// </summary>
        void GenerateStatisticsReport(
            CaseStatistics statistics,
            Stream outputStream,
            string? reportTitle = null);
    }
}
