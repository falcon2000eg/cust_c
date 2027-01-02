using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;

namespace CustomerIssuesManager.Core.Data;

public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<Employee> Employees { get; set; }
    public DbSet<IssueCategory> IssueCategories { get; set; }
    public DbSet<BusinessActivity> BusinessActivities { get; set; }
    public DbSet<MeterCode> MeterCodes { get; set; }
    public DbSet<MeterFaultType> MeterFaultTypes { get; set; }
    public DbSet<TamperingType> TamperingTypes { get; set; }
    public DbSet<Customer> Customers { get; set; }
    public DbSet<Case> Cases { get; set; }
    public DbSet<Correspondence> Correspondences { get; set; }
    public DbSet<Attachment> Attachments { get; set; }
    public DbSet<CaseAction> CaseActions { get; set; }
    public DbSet<CaseMeterFault> CaseMeterFaults { get; set; }
    public DbSet<CaseMeterReadingError> CaseMeterReadingErrors { get; set; }
    public DbSet<CaseMeterTampering> CaseMeterTamperings { get; set; }
    public DbSet<CaseSubscriberTransfer> CaseSubscriberTransfers { get; set; }
    public DbSet<AuditLog> AuditLogs { get; set; }
    public DbSet<SequenceCounter> SequenceCounters { get; set; }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        SynchronizeNormalizedSearchColumns();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        SynchronizeNormalizedSearchColumns();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void SynchronizeNormalizedSearchColumns()
    {
        foreach (var entry in ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified))
            {
                continue;
            }

            switch (entry.Entity)
            {
                case Case c:
                    c.NormalizedSearchText = SearchNormalizationHelper.BuildCaseNormalizedSearchText(c);
                    c.NormalizedSubscriberDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(c.SubscriberNumber);
                    break;
                case Correspondence co:
                    co.NormalizedSearchText = SearchNormalizationHelper.BuildCorrespondenceNormalizedSearchText(co);
                    break;
                case Attachment a:
                    a.NormalizedSearchText = SearchNormalizationHelper.BuildAttachmentNormalizedSearchText(a);
                    break;
                case CaseSubscriberTransfer tr:
                    tr.NormalizedSubscriberDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(tr.SubscriberNumber);
                    break;
            }
        }
    }

    // OnConfiguring is removed

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // --- تكوين العلاقات ---

        // القيمة الافتراضية لأولوية المشكلة
        modelBuilder.Entity<Case>()
            .Property(c => c.Priority)
            .HasDefaultValue(CasePriorities.Default);

        modelBuilder.Entity<Case>()
            .Property(c => c.CaseNumber)
            .HasMaxLength(20);

        // تحويل دفاعي لقراءة العداد القديمة المخزنة كنص (AUD-007): يطبّع الأرقام العربية/الفارسية
        // ويتجنب تعطل القراءة على القيم النصية غير الرقمية مع الحفاظ على نوع العمود TEXT بلا تغيير في المخطط.
        var safeNullableDecimalConverter = new ValueConverter<decimal?, string?>(
            v => v.HasValue ? v.Value.ToString(CultureInfo.InvariantCulture) : null,
            s => ParseLegacyDecimalOrNull(s));

        modelBuilder.Entity<Case>()
            .Property(c => c.LastMeterReading)
            .HasConversion(safeNullableDecimalConverter);

        // رمز التزامن التفاؤلي لحماية التعديل المتزامن على المشاكل
        modelBuilder.Entity<Case>()
            .Property(c => c.RowVersion)
            .IsRequired()
            .HasDefaultValue(1)
            .IsConcurrencyToken();

        // الحذف المؤقت (سلة المحذوفات) وفلاتر الاستعلام العامة
        modelBuilder.Entity<Case>()
            .Property(c => c.IsDeleted)
            .IsRequired()
            .HasDefaultValue(false);

        modelBuilder.Entity<Case>()
            .HasOne(c => c.DeletedBy)
            .WithMany()
            .HasForeignKey(c => c.DeletedById)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Case>()
            .HasQueryFilter(c => !c.IsDeleted);

        modelBuilder.Entity<Correspondence>()
            .Property(co => co.IsDeleted)
            .IsRequired()
            .HasDefaultValue(false);

        modelBuilder.Entity<Correspondence>()
            .Property(co => co.RequiresReply)
            .IsRequired()
            .HasDefaultValue(true);

        modelBuilder.Entity<Customer>()
            .Property(cu => cu.CustomerName)
            .IsRequired()
            .HasMaxLength(200);

        modelBuilder.Entity<Customer>()
            .Property(cu => cu.SubscriberNumber)
            .IsRequired()
            .HasMaxLength(64);

        modelBuilder.Entity<Customer>()
            .Property(cu => cu.NormalizedSubscriberNumber)
            .IsRequired()
            .HasMaxLength(64);

        modelBuilder.Entity<Customer>()
            .HasOne(cu => cu.CreatedBy)
            .WithMany()
            .HasForeignKey(cu => cu.CreatedById)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Customer>()
            .HasOne(cu => cu.ModifiedBy)
            .WithMany()
            .HasForeignKey(cu => cu.ModifiedById)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Customer>()
            .HasIndex(cu => cu.NormalizedSubscriberNumber)
            .IsUnique()
            .HasFilter("\"NormalizedSubscriberNumber\" IS NOT NULL AND trim(\"NormalizedSubscriberNumber\") <> ''");

        modelBuilder.Entity<Customer>()
            .HasIndex(cu => cu.CustomerName);

        modelBuilder.Entity<Customer>()
            .HasIndex(cu => cu.Phone);

        modelBuilder.Entity<Case>()
            .HasOne(c => c.Customer)
            .WithMany(cu => cu.Cases)
            .HasForeignKey(c => c.CustomerId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Correspondence>()
            .HasOne(co => co.DeletedBy)
            .WithMany()
            .HasForeignKey(co => co.DeletedById)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<Correspondence>()
            .HasQueryFilter(co => !co.IsDeleted && !co.Case!.IsDeleted);

        modelBuilder.Entity<Attachment>()
            .HasQueryFilter(a => !a.Case!.IsDeleted);

        modelBuilder.Entity<CaseAction>()
            .Property(ca => ca.ActionType)
            .IsRequired()
            .HasMaxLength(CaseAction.MaxActionTypeLength)
            .HasDefaultValue(CaseActionTypes.Default);

        modelBuilder.Entity<CaseAction>()
            .Property(ca => ca.Notes)
            .IsRequired()
            .HasMaxLength(CaseAction.MaxNotesLength);

        modelBuilder.Entity<CaseAction>()
            .Property(ca => ca.IsDeleted)
            .IsRequired()
            .HasDefaultValue(false);

        modelBuilder.Entity<CaseAction>()
            .HasOne(ca => ca.Case)
            .WithMany(c => c.CaseActions)
            .HasForeignKey(ca => ca.CaseId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<CaseAction>()
            .HasOne(ca => ca.PerformedBy)
            .WithMany()
            .HasForeignKey(ca => ca.PerformedByEmployeeId)
            .OnDelete(DeleteBehavior.SetNull);

        modelBuilder.Entity<CaseAction>()
            .HasQueryFilter(ca => !ca.IsDeleted && !ca.Case!.IsDeleted);

        modelBuilder.Entity<CaseAction>()
            .HasIndex(ca => new { ca.CaseId, ca.IsDeleted, ca.ActionDate });

        modelBuilder.Entity<CaseAction>()
            .HasIndex(ca => ca.PerformedByEmployeeId);

        // --- أعطال العداد (1:N) وخطأ القراءة (1:0..1) (v2.0 - Sprint 36) ---
        modelBuilder.Entity<CaseMeterFault>(entity =>
        {
            entity.Property(f => f.Notes)
                .HasMaxLength(CaseMeterFault.MaxNotesLength);

            entity.Property(f => f.IsDeleted)
                .IsRequired()
                .HasDefaultValue(false);

            entity.HasOne(f => f.Case)
                .WithMany(c => c.MeterFaults)
                .HasForeignKey(f => f.CaseId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(f => f.FaultType)
                .WithMany(ft => ft.CaseMeterFaults)
                .HasForeignKey(f => f.FaultTypeId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasQueryFilter(f => !f.IsDeleted && !f.Case!.IsDeleted);

            entity.HasIndex(f => new { f.CaseId, f.IsDeleted, f.FaultStartDate });
            entity.HasIndex(f => f.FaultTypeId);

            // قيد فريد جزئي على مستوى قاعدة البيانات يمنع وجود أكثر من عطل مستمر نشط واحد لكل شكوى
            entity.HasIndex(f => f.CaseId)
                .IsUnique()
                .HasFilter("\"IsDeleted\" = 0 AND \"MeterReturnDate\" IS NULL");
        });

        modelBuilder.Entity<CaseMeterReadingError>(entity =>
        {
            entity.Property(e => e.CausedBy)
                .HasMaxLength(CaseMeterReadingError.MaxCausedByLength);

            entity.Property(e => e.ConsumptionDifferenceHandling)
                .HasMaxLength(CaseMeterReadingError.MaxHandlingLength);

            entity.HasOne(e => e.Case)
                .WithOne(c => c.MeterReadingError)
                .HasForeignKey<CaseMeterReadingError>(e => e.CaseId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasQueryFilter(e => !e.Case!.IsDeleted);

            entity.HasIndex(e => e.CaseId)
                .IsUnique();
        });

        // --- العبث بالعداد (1:0..1) ونقل رقم المشترك (1:0..1 + سجل زمني) (v2.0 - Sprint 37) ---
        modelBuilder.Entity<CaseMeterTampering>(entity =>
        {
            entity.Property(t => t.Details)
                .HasMaxLength(CaseMeterTampering.MaxDetailsLength);

            entity.HasOne(t => t.Case)
                .WithOne(c => c.MeterTampering)
                .HasForeignKey<CaseMeterTampering>(t => t.CaseId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasOne(t => t.TamperingType)
                .WithMany(tt => tt.CaseMeterTamperings)
                .HasForeignKey(t => t.TamperingTypeId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasQueryFilter(t => !t.Case!.IsDeleted);

            entity.HasIndex(t => t.CaseId)
                .IsUnique();

            entity.HasIndex(t => t.TamperingTypeId);
        });

        modelBuilder.Entity<CaseSubscriberTransfer>(entity =>
        {
            entity.Property(tr => tr.SubscriberNumber)
                .IsRequired()
                .HasMaxLength(CaseSubscriberTransfer.MaxSubscriberNumberLength);

            entity.Property(tr => tr.NormalizedSubscriberDigits)
                .IsRequired()
                .HasMaxLength(CaseSubscriberTransfer.MaxSubscriberNumberLength);

            entity.Property(tr => tr.PreviousCustomerName)
                .IsRequired()
                .HasMaxLength(CaseSubscriberTransfer.MaxCustomerNameLength);

            entity.Property(tr => tr.NewCustomerName)
                .IsRequired()
                .HasMaxLength(CaseSubscriberTransfer.MaxCustomerNameLength);

            entity.Property(tr => tr.Notes)
                .HasMaxLength(CaseSubscriberTransfer.MaxNotesLength);

            entity.HasOne(tr => tr.Case)
                .WithOne(c => c.SubscriberTransfer)
                .HasForeignKey<CaseSubscriberTransfer>(tr => tr.CaseId)
                .OnDelete(DeleteBehavior.Cascade);

            entity.HasQueryFilter(tr => !tr.Case!.IsDeleted);

            entity.HasIndex(tr => tr.CaseId)
                .IsUnique();

            entity.HasIndex(tr => new { tr.NormalizedSubscriberDigits, tr.TransferDate, tr.Id });
        });

        modelBuilder.Entity<SequenceCounter>()
            .HasKey(sc => sc.SequenceKey);

        modelBuilder.Entity<SequenceCounter>()
            .Property(sc => sc.SequenceKey)
            .HasMaxLength(64)
            .IsRequired();

        modelBuilder.Entity<SequenceCounter>()
            .Property(sc => sc.Year)
            .IsRequired();

        modelBuilder.Entity<SequenceCounter>()
            .Property(sc => sc.LastValue)
            .IsRequired();

        modelBuilder.Entity<SequenceCounter>()
            .Property(sc => sc.UpdatedAt)
            .IsRequired();

        // إعدادات المصادقة والصلاحيات للموظفين
        modelBuilder.Entity<Employee>()
            .Property(e => e.PasswordHash)
            .HasMaxLength(256);

        modelBuilder.Entity<Employee>()
            .Property(e => e.Role)
            .IsRequired()
            .HasMaxLength(32)
            .HasDefaultValue(EmployeeRoles.Default);

        modelBuilder.Entity<Employee>()
            .Property(e => e.MustChangePassword)
            .IsRequired()
            .HasDefaultValue(false);

        var utcNullableDateTimeConverter = new ValueConverter<DateTime?, DateTime?>(
            toProvider => toProvider.HasValue
                ? (toProvider.Value.Kind == DateTimeKind.Local
                    ? toProvider.Value.ToUniversalTime()
                    : DateTime.SpecifyKind(toProvider.Value, DateTimeKind.Utc))
                : null,
            fromProvider => fromProvider.HasValue
                ? DateTime.SpecifyKind(fromProvider.Value, DateTimeKind.Utc)
                : null);

        modelBuilder.Entity<Employee>()
            .Property(e => e.FailedLoginAttempts)
            .IsRequired()
            .HasDefaultValue(0);

        modelBuilder.Entity<Employee>()
            .Property(e => e.LockoutEndUtc)
            .HasConversion(utcNullableDateTimeConverter);

        modelBuilder.Entity<IssueCategory>()
            .Property(ic => ic.IsActive)
            .IsRequired()
            .HasDefaultValue(true);

        // --- القوائم المرجعية المُدارة بواسطة المدير (v2.0) ---
        modelBuilder.Entity<BusinessActivity>(entity =>
        {
            entity.Property(b => b.Name)
                .IsRequired()
                .HasMaxLength(BusinessActivity.MaxNameLength);
            entity.Property(b => b.IsActive)
                .IsRequired()
                .HasDefaultValue(true);
            entity.HasIndex(b => b.Name).IsUnique();
            entity.HasIndex(b => b.IsActive);
        });

        modelBuilder.Entity<MeterCode>(entity =>
        {
            entity.Property(m => m.Name)
                .IsRequired()
                .HasMaxLength(MeterCode.MaxNameLength);
            entity.Property(m => m.IsActive)
                .IsRequired()
                .HasDefaultValue(true);
            entity.HasIndex(m => m.Name).IsUnique();
            entity.HasIndex(m => m.IsActive);
        });

        modelBuilder.Entity<MeterFaultType>(entity =>
        {
            entity.Property(f => f.Name)
                .IsRequired()
                .HasMaxLength(MeterFaultType.MaxNameLength);
            entity.Property(f => f.IsActive)
                .IsRequired()
                .HasDefaultValue(true);
            entity.HasIndex(f => f.Name).IsUnique();
            entity.HasIndex(f => f.IsActive);
        });

        modelBuilder.Entity<TamperingType>(entity =>
        {
            entity.Property(t => t.Name)
                .IsRequired()
                .HasMaxLength(TamperingType.MaxNameLength);
            entity.Property(t => t.IsActive)
                .IsRequired()
                .HasDefaultValue(true);
            entity.HasIndex(t => t.Name).IsUnique();
            entity.HasIndex(t => t.IsActive);
        });

        modelBuilder.Entity<Case>()
            .Property(c => c.MeterNumber)
            .HasMaxLength(64);

        modelBuilder.Entity<Case>()
            .HasOne(c => c.BusinessActivity)
            .WithMany(b => b.Cases)
            .HasForeignKey(c => c.BusinessActivityId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Case>()
            .HasOne(c => c.MeterCode)
            .WithMany(m => m.Cases)
            .HasForeignKey(c => c.MeterCodeId)
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.SubscriberType);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.BusinessActivityId);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.MeterNumber);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.MeterCodeId);

        // علاقة Case مع Employee (CreatedBy)
        modelBuilder.Entity<Case>()
            .HasOne(c => c.CreatedBy)
            .WithMany(e => e.CreatedCases)
            .HasForeignKey(c => c.CreatedById)
            .OnDelete(DeleteBehavior.Restrict); // منع حذف الموظف إذا كان قد أنشأ مشاكل

        // علاقة Case مع Employee (ModifiedBy)
        modelBuilder.Entity<Case>()
            .HasOne(c => c.ModifiedBy)
            .WithMany(e => e.ModifiedCases)
            .HasForeignKey(c => c.ModifiedById)
            .OnDelete(DeleteBehavior.SetNull); // عند حذف الموظف، اجعل الحقل فارغًا

        // علاقة Case مع Employee (SolvedBy)
        modelBuilder.Entity<Case>()
            .HasOne(c => c.SolvedBy)
            .WithMany(e => e.SolvedCases)
            .HasForeignKey(c => c.SolvedById)
            .OnDelete(DeleteBehavior.SetNull); // عند حذف الموظف، اجعل الحقل فارغًا

        // علاقة Case مع Employee (ResponsibleEmployee)
        modelBuilder.Entity<Case>()
            .HasOne(c => c.ResponsibleEmployee)
            .WithMany(e => e.ResponsibleCases)
            .HasForeignKey(c => c.ResponsibleEmployeeId)
            .OnDelete(DeleteBehavior.SetNull); // عند حذف الموظف، اجعل الحقل فارغًا

        // علاقة Correspondence مع Case
        modelBuilder.Entity<Correspondence>()
            .HasOne(corr => corr.Case)
            .WithMany(c => c.Correspondences)
            .HasForeignKey(corr => corr.CaseId)
                            .OnDelete(DeleteBehavior.Cascade); // حذف المراسلات عند حذف المشكلة

        // علاقة Attachment مع Case
        modelBuilder.Entity<Attachment>()
            .HasOne(att => att.Case)
            .WithMany(c => c.Attachments)
            .HasForeignKey(att => att.CaseId)
                            .OnDelete(DeleteBehavior.Cascade); // حذف المرفقات عند حذف المشكلة

        // علاقة Attachment الاختيارية مع Correspondence (تعيين فارغ عند الحذف النهائي للمراسلة مع بقاء المرفق بالشكوى)
        modelBuilder.Entity<Attachment>()
            .HasOne(att => att.Correspondence)
            .WithMany(corr => corr.Attachments)
            .HasForeignKey(att => att.CorrespondenceId)
            .OnDelete(DeleteBehavior.SetNull);

        // علاقة AuditLog مع Case
        modelBuilder.Entity<AuditLog>()
            .HasOne(log => log.Case)
            .WithMany(c => c.AuditLogs)
            .HasForeignKey(log => log.CaseId)
            .OnDelete(DeleteBehavior.SetNull); // الاحتفاظ بسجل التدقيق عند حذف المشكلة
            
        // --- القيود الفريدة ---
        modelBuilder.Entity<Case>()
            .HasIndex(c => c.CaseNumber)
            .IsUnique()
            .HasFilter("\"CaseNumber\" IS NOT NULL");

        modelBuilder.Entity<Employee>()
            .HasIndex(e => e.PerformanceNumber)
            .IsUnique();

        modelBuilder.Entity<IssueCategory>()
            .HasIndex(ic => ic.CategoryName)
            .IsUnique();

        // --- فهارس الأداء (غير فريدة للحفاظ على التوافق مع قواعد البيانات القديمة) ---
        modelBuilder.Entity<Case>()
            .HasIndex(c => c.SubscriberNumber);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.CustomerId);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.ReceivedDate);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.Phone);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.Status);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.CategoryId);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.CreatedDate);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.Priority);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.ResponsibleEmployeeId);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.IsDeleted);

        modelBuilder.Entity<Case>()
            .Property(c => c.NormalizedSubscriberDigits)
            .HasMaxLength(64);

        modelBuilder.Entity<Case>()
            .HasIndex(c => c.NormalizedSubscriberDigits);

        modelBuilder.Entity<Case>()
            .HasIndex(c => new { c.IsDeleted, c.Status, c.CreatedDate });

        modelBuilder.Entity<Correspondence>()
            .HasIndex(c => c.CaseId);

        modelBuilder.Entity<Correspondence>()
            .HasIndex(c => c.YearlySequenceNumber)
            .IsUnique()
            .HasFilter("\"YearlySequenceNumber\" IS NOT NULL AND trim(\"YearlySequenceNumber\") <> ''");

        modelBuilder.Entity<Correspondence>()
            .HasIndex(c => c.IsDeleted);

        modelBuilder.Entity<Correspondence>()
            .HasIndex(c => c.ManualReferenceNumber);

        modelBuilder.Entity<Correspondence>()
            .HasIndex(c => new { c.RequiresReply, c.ExpectedReplyDate });

        modelBuilder.Entity<Attachment>()
            .HasIndex(a => a.CaseId);

        modelBuilder.Entity<Attachment>()
            .HasIndex(a => a.CorrespondenceId);

        modelBuilder.Entity<AuditLog>()
            .HasIndex(l => l.CaseId);

        modelBuilder.Entity<AuditLog>()
            .HasIndex(l => l.Timestamp);

        // --- البيانات الأولية (Seed Data) ---

        // إضافة موظف افتراضي
        modelBuilder.Entity<Employee>().HasData(
            new Employee { Id = 1, Name = "مدير النظام", Position = "Admin", PerformanceNumber = "1", CreatedDate = new System.DateTime(2024, 1, 1) }
        );

        // إضافة تصنيفات مشاكل افتراضية (محسنة لتطابق النسخة الأصلية)
        modelBuilder.Entity<IssueCategory>().HasData(
            new IssueCategory { Id = 1, CategoryName = "عبث بالعداد", Description = "التلاعب في قراءات العداد أو كسره", ColorCode = "#e74c3c" },
            new IssueCategory { Id = 2, CategoryName = "توصيلات غير شرعية", Description = "توصيلات غاز غير مرخصة", ColorCode = "#e67e22" },
            new IssueCategory { Id = 3, CategoryName = "خطأ قراءة", Description = "خطأ في قراءة العداد", ColorCode = "#f39c12" },
            new IssueCategory { Id = 4, CategoryName = "مشكلة فواتير", Description = "مشاكل في الفواتير والمدفوعات", ColorCode = "#9b59b6" },
            new IssueCategory { Id = 5, CategoryName = "تغيير نشاط", Description = "طلب تغيير نوع النشاط", ColorCode = "#3498db" },
            new IssueCategory { Id = 6, CategoryName = "تصحيح رقم عداد", Description = "تصحيح أرقام العدادات", ColorCode = "#1abc9c" },
            new IssueCategory { Id = 7, CategoryName = "نقل رقم مشترك", Description = "نقل الاشتراك لموقع آخر", ColorCode = "#2ecc71" },
            new IssueCategory { Id = 8, CategoryName = "كسر بالشاشة", Description = "كسر أو تلف شاشة العداد", ColorCode = "#e74c3c" },
            new IssueCategory { Id = 9, CategoryName = "عطل عداد", Description = "أعطال فنية في العداد", ColorCode = "#c0392b" },
            new IssueCategory { Id = 10, CategoryName = "هدم وازالة", Description = "طلبات هدم أو إزالة التوصيلات", ColorCode = "#7f8c8d" },
            new IssueCategory { Id = 11, CategoryName = "أخرى", Description = "مشاكل أخرى غير مصنفة", ColorCode = "#95a5a6" }
        );
    }

    internal static decimal? ParseLegacyDecimalOrNull(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var trimmed = raw.Trim();
        Span<char> buffer = trimmed.Length <= 64 ? stackalloc char[trimmed.Length] : new char[trimmed.Length];
        for (int i = 0; i < trimmed.Length; i++)
        {
            char ch = trimmed[i];
            if (ch >= '\u0660' && ch <= '\u0669')
            {
                buffer[i] = (char)('0' + (ch - '\u0660'));
            }
            else if (ch >= '\u06F0' && ch <= '\u06F9')
            {
                buffer[i] = (char)('0' + (ch - '\u06F0'));
            }
            else if (ch == '\u066B')
            {
                buffer[i] = '.';
            }
            else if (ch == '\u066C')
            {
                buffer[i] = ',';
            }
            else
            {
                buffer[i] = ch;
            }
        }

        return decimal.TryParse(buffer, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }
}
