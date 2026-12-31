using CustomerIssuesManager.Core.Models;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Services;

/// <summary>
/// خدمة إدارة وتوليد خطابات Word (.docx) من قوالب قابلة للتعديل بواسطة المستخدم،
/// مع دعم دمج المتغيرات المقسّمة عبر Runs وتسجيل تلقائي اختياري في المراسلات والمرفقات.
/// </summary>
public interface IWordTemplateService
{
    string GetTemplatesDirectory();

    IReadOnlyList<WordTemplatePlaceholderInfo> GetSupportedPlaceholders();

    void EnsureStarterTemplatesSeeded();

    IReadOnlyList<WordTemplateInfo> GetAvailableTemplates();

    Task<WordLetterGenerationResult> GenerateLetterFromTemplateAsync(
        string templatePath,
        Case caseData,
        string outputFilePath,
        WordLetterGenerationOptions? options = null,
        CancellationToken cancellationToken = default);
}
