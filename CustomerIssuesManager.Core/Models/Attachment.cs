using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace CustomerIssuesManager.Core.Models;

/// <summary>
/// يمثل جدول المرفقات
/// </summary>
public class Attachment
{
    [Key]
    public int Id { get; set; }

    [Required]
    public int CaseId { get; set; }
    [ForeignKey("CaseId")]
    public virtual Case? Case { get; set; }

    /// <summary>
    /// معرّف المراسلة المرتبطة بهذا المرفق (اختياري — يبقى فارغاً للمرفقات العامة للشكوى).
    /// </summary>
    public int? CorrespondenceId { get; set; }
    [ForeignKey("CorrespondenceId")]
    public virtual Correspondence? Correspondence { get; set; }

    [Required]
    public string FileName { get; set; } = string.Empty;

    [Required]
    public string FilePath { get; set; } = string.Empty;

    public string? FileType { get; set; }
    public string? Description { get; set; }
    public DateTime UploadDate { get; set; } = DateTime.Now;

    public long? FileSize { get; set; } // الحجم بالبايت

    [NotMapped]
    public string FormattedFileSize => FileSize.HasValue
        ? Services.FileManagerService.FormatFileSizeBytes(FileSize.Value)
        : "—";

    [NotMapped]
    public string? UploadedByName => UploadedBy?.Name;

    [NotMapped]
    public bool IsLinkedToCorrespondence =>
        CorrespondenceId.HasValue && (Correspondence == null || !Correspondence.IsDeleted);

    [NotMapped]
    public string LinkedCorrespondenceDisplay
    {
        get
        {
            if (!CorrespondenceId.HasValue)
            {
                return "—";
            }

            if (Correspondence != null)
            {
                if (Correspondence.IsDeleted)
                {
                    return "—";
                }

                if (!string.IsNullOrWhiteSpace(Correspondence.YearlySequenceNumber))
                {
                    return !string.IsNullOrWhiteSpace(Correspondence.ManualReferenceNumber)
                        ? $"{Correspondence.YearlySequenceNumber} ({Correspondence.ManualReferenceNumber})"
                        : Correspondence.YearlySequenceNumber;
                }

                if (!string.IsNullOrWhiteSpace(Correspondence.ManualReferenceNumber))
                {
                    return Correspondence.ManualReferenceNumber;
                }
            }

            return $"مراسلة #{CorrespondenceId.Value}";
        }
    }

    [Required]
    public int UploadedById { get; set; }
    [ForeignKey("UploadedById")]
    public virtual Employee? UploadedBy { get; set; }

    /// <summary>
    /// Pre-normalized Arabic + digits search key maintained automatically for fast SQLite attachment search.
    /// </summary>
    public string? NormalizedSearchText { get; set; }
}
