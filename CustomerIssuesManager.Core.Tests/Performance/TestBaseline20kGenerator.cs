using CustomerIssuesManager.Core.Data;
using CustomerIssuesManager.Core.Models;
using CustomerIssuesManager.Core.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Globalization;

namespace CustomerIssuesManager.Core.Tests.Performance;

/// <summary>
/// Deterministic generator for the <c>test-baseline-20k</c> SQLite database (MASTER_IMPROVEMENT_PLAN §5):
/// 20,000 active complaints + 40,000 active correspondences (+ soft-deleted rows, archived category,
/// canonical/legacy/duplicate subscriber numbers, rich Arabic text diversity, pending/overdue replies,
/// and formula-injection edge cases) strictly inside an isolated temp directory.
/// </summary>
public static class TestBaseline20kGenerator
{
    public const int DeterministicSeed = 30_2026;
    public const int DefaultActiveCaseCount = 20_000;
    public const int DefaultSoftDeletedCaseCount = 50;
    public const int DefaultCorrespondencesPerCase = 2; // 20,000 * 2 = 40,000 active correspondences
    public const int DefaultSoftDeletedCorrespondenceCount = 100;

    // Known deterministic probe markers embedded into specific rows for exact search & parity checks
    public const string ProbeHamzaQuery = "ابراهيم";              // matches "إبراهيم" / "أبراهيم" / "آل إبراهيم"
    public const string ProbeTaMarbutaQuery = "الشركه";          // matches "الشركة"
    public const string ProbeYaaQuery = "مصطفي";                 // matches "مصطفى"
    public const string ProbeArabicDigitsQuery = "٠١٠٩١٥";       // matches "01/09/15/..."
    public const string ProbeCorrespondenceUniqueTerm = "فحص تسريب المحطة الرئيسية"; // with ة/ي variations in DB
    public const string ProbeCorrespondenceNormalizedQuery = "فحص تسريب المحطه الرئيسيه";
    public const string ProbeMidWordSubstring = "حمد";           // mid-word substring matching "أحمد" / "محمد" / "محمود"

    private static readonly string[] FirstNames =
    {
        "أحمد", "إبراهيم", "آدم", "محمد", "محمود", "مصطفى", "يحيى", "منى", "سارة", "فاطمة",
        "عبدالله", "خالد", "طارق", "وليد", "هشام", "سميرة", "أميرة", "إيمان", "آية", "علي"
    };

    private static readonly string[] MiddleNames =
    {
        "إسماعيل", "أشرف", "آل حسن", "عبدالرحمن", "سليمان", "حسين", "عمر", "صالح", "نورالدين", "فتحي"
    };

    private static readonly string[] LastNames =
    {
        "المنشاوي", "الشرقاوي", "الألفي", "النجار", "السيد", "الشافعي", "المصري", "الحسيني", "البدري", "العربي"
    };

    private static readonly string[] Streets =
    {
        "شارع الجمهورية", "شارع التحرير", "شارع الأهرام", "شارع النيل", "شارع الوحدة العربية",
        "شارع الإسكندرية", "شارع مصطفى النحاس", "شارع صلاح سالم", "منطقة المعادي", "حي الزهراء"
    };

    private static readonly string[] ComplaintSubjects =
    {
        "مراجعة قراءة العداد الشهرية",
        "اعتراض على قيمة الفاتورة المتراكمة",
        "طلب فحص توصيلة الغاز المنزلية",
        "كسر في زجاج شاشة العداد",
        "إعادة تشغيل الخدمة بعد السداد",
        "تصحيح بيانات المشترك والمنطقة",
        "بلاغ رائحة غاز بالقرب من المحبس",
        "طلب نقل العداد لوحدة سكنية جديدة",
        "تغيير نشاط الوحدة من منزلي إلى تجاري",
        "تعديل المديونية السابقة بالاتفاقية"
    };

    private static readonly string[] ProblemTemplates =
    {
        "تقدم المشترك بشكوى رسمية لإعادة فحص قراءة العداد ومطابقتها مع الاستهلاك الفعلي بالشركة خلال الأشهر الماضية.",
        "أفاد العميل بوجود ارتفاع غير معتاد في الفاتورة رغم انتظام السداد، ويطلب معاينة فنية عاجلة من المختصين.",
        "لوحظ تلف جزئي في غطاء العداد الرئيسي مع الحاجة لاستبدال المحبس وتحديث بيانات السجل التجاري.",
        "يطلب المشترك مراجعة التسوية المالية وإزالة الغرامة الإضافية بناءً على إيصال الدفع المرفق بالشكوى.",
        "توجد حاجة لإعادة معاينة الوصلة الخارجية والتأكد من مطابقة التمديدات لاشتراطات السلامة المهنية."
    };

    private static readonly string[] ActionsTemplates =
    {
        "تم تسجيل الشكوى وإحالتها للفريق الفني للمعاينة الميدانية ومراجعة القراءات.",
        "تمت مطابقة الفواتير السابقة وإعداد مذكرة فنية لإدارة الإيرادات للاعتماد.",
        "جارٍ التنسيق مع قسم الصيانة لتحديد موعد الزيارة وإخطار العميل هاتفياً.",
        "تمت المعاينة وإصلاح العطل وتحديث القراءة النهائية بنجاح وإغلاق الملاحظة.",
        "تمت مخاطبة الجهة المختصة بالشركة وفي انتظار ورود الرد الرسمي لاستكمال الإجراء."
    };

    private static readonly string[] CorrespondenceSubjects =
    {
        "مذكرة إحالة للمعاينة الفنية",
        "استفسار حول تسوية المديونية",
        "إفادة قسم قراءة العدادات",
        "تأكيد استلام مستندات المشترك",
        "متابعة الرد من إدارة التحصيل"
    };

    private static readonly string[] CorrespondenceMessages =
    {
        "يرجى التكرم بإجراء المعاينة الفنية اللازمة وموافاتنا بتقرير القراءة الفعلي في أقرب وقت ممكن.",
        "نفيدكم بمراجعة ملف المشترك لدى الشركة وتبين وجود قراءة تقديرية تتطلب التعديل المحاسبي.",
        "برجاء إرفاق صورة البطاقة وإيصال آخر سداد لاستكمال إجراءات التسوية وإعادة الخدمة.",
        "تم إخطار إدارة الصيانة الطارئة للتوجه للعنوان المذكور ومراجعة سلامة الوصلة والعداد.",
        "بناءً على طلب العميل، يرجى تأكيد موقف المديونية الحالية وإرسال كشف الحساب المعتمد."
    };

    public sealed record GeneratedBaselineInfo(
        string DatabasePath,
        int ActiveCasesCount,
        int SoftDeletedCasesCount,
        int ActiveCorrespondencesCount,
        int SoftDeletedCorrespondencesCount,
        DateTime ReferenceNow,
        long SeedDurationMs);

    public static async Task<GeneratedBaselineInfo> GenerateAsync(
        string databasePath,
        int activeCaseCount = DefaultActiveCaseCount,
        int correspondencesPerCase = DefaultCorrespondencesPerCase,
        int softDeletedCaseCount = DefaultSoftDeletedCaseCount,
        int softDeletedCorrespondenceCount = DefaultSoftDeletedCorrespondenceCount,
        DateTime? referenceNow = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var now = referenceNow ?? new DateTime(2026, 6, 15, 10, 30, 0, DateTimeKind.Local);

        var dir = Path.GetDirectoryName(Path.GetFullPath(databasePath));
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (File.Exists(databasePath))
        {
            SqliteConnection.ClearAllPools();
            File.Delete(databasePath);
        }

        var connString = DatabasePathResolver.BuildConnectionString(databasePath);
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite(connString)
            .Options;

        await using (var ctx = new AppDbContext(options))
        {
            await ctx.Database.MigrateAsync(cancellationToken);
        }

        SqliteConnection.ClearAllPools();

        var rng = new Random(DeterministicSeed);
        await using var connection = new SqliteConnection(connString);
        await connection.OpenAsync(cancellationToken);

        await using (var pragmaCmd = connection.CreateCommand())
        {
            pragmaCmd.CommandText = "PRAGMA synchronous = OFF; PRAGMA journal_mode = WAL; PRAGMA temp_store = MEMORY;";
            await pragmaCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        // 1. Seed Employees (Admin Id=1 already seeded by migration; update role + add 6 active + 1 inactive)
        await ExecuteNonQueryAsync(connection, transaction,
            """
            UPDATE "Employees"
            SET "Role" = 'Admin', "IsActive" = 1, "Position" = 'مدير النظام'
            WHERE "Id" = 1;
            """, cancellationToken);

        var extraEmployees = new (int Id, string Name, string Position, string PerfNum, string Role, int IsActive)[]
        {
            (2, "أحمد إبراهيم المنشاوي", "مهندس فني", "1002", EmployeeRoles.Employee, 1),
            (3, "سارة مصطفى السيد", "أخصائي خدمة عملاء", "1003", EmployeeRoles.Employee, 1),
            (4, "محمد عبدالرحمن النجار", "مراجع فواتير", "1004", EmployeeRoles.Employee, 1),
            (5, "إيمان خالد الشرقاوي", "منسق شكاوى", "1005", EmployeeRoles.Employee, 1),
            (6, "طارق حسين الألفي", "فني صيانة", "1006", EmployeeRoles.Employee, 1),
            (7, "فاطمة علي الشافعي", "مشرف متابعة", "1007", EmployeeRoles.Admin, 1),
            (8, "وليد عمر السابق", "موظف سابق", "1008", EmployeeRoles.Employee, 0)
        };

        await using (var empCmd = connection.CreateCommand())
        {
            empCmd.Transaction = (SqliteTransaction)transaction;
            empCmd.CommandText =
                """
                INSERT INTO "Employees"
                    ("Id", "Name", "Position", "PerformanceNumber", "CreatedDate", "IsActive", "Role", "MustChangePassword", "FailedLoginAttempts")
                VALUES
                    ($id, $name, $pos, $perf, $created, $active, $role, 0, 0);
                """;
            var pId = empCmd.Parameters.Add("$id", SqliteType.Integer);
            var pName = empCmd.Parameters.Add("$name", SqliteType.Text);
            var pPos = empCmd.Parameters.Add("$pos", SqliteType.Text);
            var pPerf = empCmd.Parameters.Add("$perf", SqliteType.Text);
            var pCreated = empCmd.Parameters.Add("$created", SqliteType.Text);
            var pActive = empCmd.Parameters.Add("$active", SqliteType.Integer);
            var pRole = empCmd.Parameters.Add("$role", SqliteType.Text);

            foreach (var emp in extraEmployees)
            {
                pId.Value = emp.Id;
                pName.Value = emp.Name;
                pPos.Value = emp.Position;
                pPerf.Value = emp.PerfNum;
                pCreated.Value = FormatSqliteDate(new DateTime(2024, 1, 15));
                pActive.Value = emp.IsActive;
                pRole.Value = emp.Role;
                await empCmd.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        // 2. Add 1 archived category (Id=12) alongside the 11 seeded active categories
        await ExecuteNonQueryAsync(connection, transaction,
            """
            INSERT INTO "IssueCategories" ("Id", "CategoryName", "Description", "ColorCode", "IsActive")
            VALUES (12, 'تصنيف قديم مؤرشف', 'تصنيف تاريخي مؤرشف لاختبار التوافق', '#64748b', 0);
            """, cancellationToken);

        // 3. Seed 500 canonical Customers so CustomerId FK links are exercised too
        await using (var custCmd = connection.CreateCommand())
        {
            custCmd.Transaction = (SqliteTransaction)transaction;
            custCmd.CommandText =
                """
                INSERT INTO "Customers"
                    ("Id", "CustomerName", "SubscriberNumber", "NormalizedSubscriberNumber", "Phone", "Address", "CreatedDate", "CreatedById")
                VALUES
                    ($id, $name, $sub, $normSub, $phone, $addr, $created, 1);
                """;
            var cId = custCmd.Parameters.Add("$id", SqliteType.Integer);
            var cName = custCmd.Parameters.Add("$name", SqliteType.Text);
            var cSub = custCmd.Parameters.Add("$sub", SqliteType.Text);
            var cNormSub = custCmd.Parameters.Add("$normSub", SqliteType.Text);
            var cPhone = custCmd.Parameters.Add("$phone", SqliteType.Text);
            var cAddr = custCmd.Parameters.Add("$addr", SqliteType.Text);
            var cCreated = custCmd.Parameters.Add("$created", SqliteType.Text);

            for (int i = 1; i <= 500; i++)
            {
                string canonical = BuildCanonicalSubscriber(i);
                cId.Value = i;
                cName.Value = $"{FirstNames[i % FirstNames.Length]} {MiddleNames[i % MiddleNames.Length]} {LastNames[i % LastNames.Length]}";
                cSub.Value = canonical;
                cNormSub.Value = canonical;
                cPhone.Value = $"010{(10000000 + i * 137) % 90000000:D8}";
                cAddr.Value = $"{Streets[i % Streets.Length]} - عمارة {1 + (i % 80)}";
                cCreated.Value = FormatSqliteDate(now.AddDays(-(i % 700)));
                await custCmd.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        // 4. Seed Cases (activeCaseCount active + softDeletedCaseCount soft-deleted)
        bool hasCaseNormalizedSearch = await ColumnExistsAsync(connection, "Cases", "NormalizedSearchText", cancellationToken);
        bool hasCaseNormalizedSubDigits = await ColumnExistsAsync(connection, "Cases", "NormalizedSubscriberDigits", cancellationToken);

        var statuses = new[] { CaseStatuses.New, CaseStatuses.InProgress, CaseStatuses.Solved, CaseStatuses.Closed };
        var priorities = new[] { CasePriorities.Normal, CasePriorities.Medium, CasePriorities.Urgent };
        var caseMonthSeq = new Dictionary<(int Year, int Month), int>();
        var totalCases = activeCaseCount + softDeletedCaseCount;

        var caseInsertSql = hasCaseNormalizedSearch && hasCaseNormalizedSubDigits
            ? """
              INSERT INTO "Cases"
                  ("Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber", "CustomerId", "Phone", "Address",
                   "CategoryId", "Status", "Priority", "ProblemDescription", "ActionsTaken",
                   "LastMeterReading", "LastReadingDate", "DebtAmount",
                   "ReceivedDate", "CreatedDate", "CreatedById", "ModifiedDate", "ModifiedById",
                   "SolvedDate", "SolvedById", "ResponsibleEmployeeId", "RowVersion",
                   "IsDeleted", "DeletedAt", "DeletedById", "NormalizedSearchText", "NormalizedSubscriberDigits")
              VALUES
                  ($id, $caseNum, $custName, $title, $sub, $custId, $phone, $addr,
                   $catId, $status, $priority, $desc, $actions,
                   $meter, $meterDate, $debt,
                   $recDate, $creDate, $creBy, $modDate, $modBy,
                   $solDate, $solBy, $respBy, 1,
                   $isDel, $delAt, $delBy, $normSearch, $normSubDigits);
              """
            : """
              INSERT INTO "Cases"
                  ("Id", "CaseNumber", "CustomerName", "Title", "SubscriberNumber", "CustomerId", "Phone", "Address",
                   "CategoryId", "Status", "Priority", "ProblemDescription", "ActionsTaken",
                   "LastMeterReading", "LastReadingDate", "DebtAmount",
                   "ReceivedDate", "CreatedDate", "CreatedById", "ModifiedDate", "ModifiedById",
                   "SolvedDate", "SolvedById", "ResponsibleEmployeeId", "RowVersion",
                   "IsDeleted", "DeletedAt", "DeletedById")
              VALUES
                  ($id, $caseNum, $custName, $title, $sub, $custId, $phone, $addr,
                   $catId, $status, $priority, $desc, $actions,
                   $meter, $meterDate, $debt,
                   $recDate, $creDate, $creBy, $modDate, $modBy,
                   $solDate, $solBy, $respBy, 1,
                   $isDel, $delAt, $delBy);
              """;

        var caseCreatedDates = new DateTime[totalCases + 1];

        await using (var caseCmd = connection.CreateCommand())
        {
            caseCmd.Transaction = (SqliteTransaction)transaction;
            caseCmd.CommandText = caseInsertSql;

            var pId = caseCmd.Parameters.Add("$id", SqliteType.Integer);
            var pCaseNum = caseCmd.Parameters.Add("$caseNum", SqliteType.Text);
            var pCustName = caseCmd.Parameters.Add("$custName", SqliteType.Text);
            var pTitle = caseCmd.Parameters.Add("$title", SqliteType.Text);
            var pSub = caseCmd.Parameters.Add("$sub", SqliteType.Text);
            var pCustId = caseCmd.Parameters.Add("$custId", SqliteType.Integer);
            var pPhone = caseCmd.Parameters.Add("$phone", SqliteType.Text);
            var pAddr = caseCmd.Parameters.Add("$addr", SqliteType.Text);
            var pCatId = caseCmd.Parameters.Add("$catId", SqliteType.Integer);
            var pStatus = caseCmd.Parameters.Add("$status", SqliteType.Text);
            var pPriority = caseCmd.Parameters.Add("$priority", SqliteType.Text);
            var pDesc = caseCmd.Parameters.Add("$desc", SqliteType.Text);
            var pActions = caseCmd.Parameters.Add("$actions", SqliteType.Text);
            var pMeter = caseCmd.Parameters.Add("$meter", SqliteType.Text);
            var pMeterDate = caseCmd.Parameters.Add("$meterDate", SqliteType.Text);
            var pDebt = caseCmd.Parameters.Add("$debt", SqliteType.Text);
            var pRecDate = caseCmd.Parameters.Add("$recDate", SqliteType.Text);
            var pCreDate = caseCmd.Parameters.Add("$creDate", SqliteType.Text);
            var pCreBy = caseCmd.Parameters.Add("$creBy", SqliteType.Integer);
            var pModDate = caseCmd.Parameters.Add("$modDate", SqliteType.Text);
            var pModBy = caseCmd.Parameters.Add("$modBy", SqliteType.Integer);
            var pSolDate = caseCmd.Parameters.Add("$solDate", SqliteType.Text);
            var pSolBy = caseCmd.Parameters.Add("$solBy", SqliteType.Integer);
            var pRespBy = caseCmd.Parameters.Add("$respBy", SqliteType.Integer);
            var pIsDel = caseCmd.Parameters.Add("$isDel", SqliteType.Integer);
            var pDelAt = caseCmd.Parameters.Add("$delAt", SqliteType.Text);
            var pDelBy = caseCmd.Parameters.Add("$delBy", SqliteType.Integer);
            SqliteParameter? pNormSearch = hasCaseNormalizedSearch ? caseCmd.Parameters.Add("$normSearch", SqliteType.Text) : null;
            SqliteParameter? pNormSubDigits = hasCaseNormalizedSubDigits ? caseCmd.Parameters.Add("$normSubDigits", SqliteType.Text) : null;

            for (int id = 1; id <= totalCases; id++)
            {
                bool isDeleted = id > activeCaseCount;

                // Spread dates across 6 years (2021-01 to 2026-06), ensuring ~600 cases in current month (2026-06)
                DateTime createdDate;
                if (id <= 600)
                {
                    createdDate = new DateTime(now.Year, now.Month, 1 + (id % 14), 8 + (id % 10), id % 60, 0);
                }
                else
                {
                    int daysBack = 15 + rng.Next(0, 365 * 5 + 150);
                    createdDate = now.Date.AddDays(-daysBack).AddHours(8 + rng.Next(0, 10)).AddMinutes(rng.Next(0, 60));
                }

                caseCreatedDates[id] = createdDate;
                DateTime? receivedDate = (id % 12 == 0) ? null : createdDate.Date.AddDays(-rng.Next(0, 4));
                var monthKey = (createdDate.Year, createdDate.Month);
                int seq = caseMonthSeq.TryGetValue(monthKey, out var currentSeq) ? currentSeq + 1 : 1;
                caseMonthSeq[monthKey] = seq;
                string caseNumber = $"{createdDate.Year:D4}-{createdDate.Month:D2}-{seq:D4}";

                // Status distribution: ~25% New, ~25% InProgress, ~25% Solved, ~25% Closed
                string status = statuses[rng.Next(statuses.Length)];
                // Priority distribution: ~15% Urgent, ~45% Medium, ~40% Normal
                int pRoll = rng.Next(100);
                string priority = pRoll < 15 ? CasePriorities.Urgent : (pRoll < 60 ? CasePriorities.Medium : CasePriorities.Normal);

                // Category: mostly 1..11 active, 2% archived category 12
                int categoryId = rng.Next(100) < 2 ? 12 : (1 + rng.Next(11));

                int createdById = 1 + rng.Next(7); // Ids 1..7 active
                int? modifiedById = rng.Next(100) < 60 ? (1 + rng.Next(7)) : null;
                DateTime? modifiedDate = modifiedById.HasValue ? createdDate.AddDays(rng.Next(0, 15)) : null;
                bool isTerminal = CaseStatuses.IsTerminal(status);
                DateTime? solvedDate = isTerminal ? createdDate.AddDays(1 + rng.Next(1, 30)) : null;
                int? solvedById = isTerminal ? (1 + rng.Next(7)) : null;
                int? responsibleId = rng.Next(100) < 12 ? null : (1 + rng.Next(8)); // includes inactive #8 on old rows

                string customerName = $"{FirstNames[rng.Next(FirstNames.Length)]} {MiddleNames[rng.Next(MiddleNames.Length)]} {LastNames[rng.Next(LastNames.Length)]}";
                string title = ComplaintSubjects[rng.Next(ComplaintSubjects.Length)];
                string address = $"{Streets[rng.Next(Streets.Length)]} - مبنى {1 + rng.Next(150)}";
                string description = ProblemTemplates[rng.Next(ProblemTemplates.Length)];
                string actions = ActionsTemplates[rng.Next(ActionsTemplates.Length)];

                // Inject realistic formula-trigger & Arabic normalization edge cases on deterministic rows
                if (id == 1)
                {
                    customerName = "=أحمد إبراهيم الشركة";
                    title = "+مراجعة فاتورة مصطفى";
                    description = "-وصف يحتوي على أرقام عربية ٠١٠٩١٥ و همزات أ/إ/آ وتاء مربوطة ة وألف مقصورة ى";
                    actions = "@إجراء متابعة من الشركة";
                }
                else if (id == 2)
                {
                    customerName = "\tإبراهيم مصطفى";
                    title = "\rشكوى الشركة الرئيسية";
                }

                // Subscriber numbers: canonical (85%), intentional duplicates (10%), legacy non-conforming (5%)
                string subscriberNumber;
                int? customerId = null;
                if (id <= 500)
                {
                    subscriberNumber = BuildCanonicalSubscriber(id);
                    customerId = id;
                }
                else if (id % 20 == 0)
                {
                    subscriberNumber = $"OLD-{id:D5}"; // Legacy non-conforming
                }
                else if (id % 10 == 0)
                {
                    int dupBase = 1 + (id % 50);
                    subscriberNumber = BuildCanonicalSubscriber(dupBase); // Intentional duplicate
                    customerId = dupBase;
                }
                else
                {
                    subscriberNumber = BuildCanonicalSubscriber(id);
                }

                string phone = id % 15 == 0
                    ? $"٠١٠{(10000000 + id * 97) % 90000000:D8}" // Arabic-Indic digits phone
                    : $"01{(id % 3 == 0 ? "0" : id % 3 == 1 ? "1" : "2")}{(10000000 + id * 97) % 90000000:D8}";

                pId.Value = id;
                pCaseNum.Value = caseNumber;
                pCustName.Value = customerName;
                pTitle.Value = title;
                pSub.Value = subscriberNumber;
                pCustId.Value = customerId.HasValue ? customerId.Value : DBNull.Value;
                pPhone.Value = phone;
                pAddr.Value = address;
                pCatId.Value = categoryId;
                pStatus.Value = status;
                pPriority.Value = priority;
                pDesc.Value = description;
                pActions.Value = actions;
                pMeter.Value = (1000 + rng.Next(0, 90000)).ToString(CultureInfo.InvariantCulture);
                pMeterDate.Value = FormatSqliteDate(createdDate.Date.AddDays(-rng.Next(1, 30)));
                pDebt.Value = (rng.Next(0, 15000) / 10.0m).ToString("0.##", CultureInfo.InvariantCulture);
                pRecDate.Value = receivedDate.HasValue ? FormatSqliteDate(receivedDate.Value) : DBNull.Value;
                pCreDate.Value = FormatSqliteDate(createdDate);
                pCreBy.Value = createdById;
                pModDate.Value = modifiedDate.HasValue ? FormatSqliteDate(modifiedDate.Value) : DBNull.Value;
                pModBy.Value = modifiedById.HasValue ? modifiedById.Value : DBNull.Value;
                pSolDate.Value = solvedDate.HasValue ? FormatSqliteDate(solvedDate.Value) : DBNull.Value;
                pSolBy.Value = solvedById.HasValue ? solvedById.Value : DBNull.Value;
                pRespBy.Value = responsibleId.HasValue ? responsibleId.Value : DBNull.Value;
                pIsDel.Value = isDeleted ? 1 : 0;
                pDelAt.Value = isDeleted ? FormatSqliteDate(now.AddDays(-1)) : DBNull.Value;
                pDelBy.Value = isDeleted ? 1 : DBNull.Value;

                if (pNormSearch != null && pNormSubDigits != null)
                {
                    pNormSearch.Value = SearchNormalizationHelper.BuildCaseNormalizedSearchText(
                        caseNumber, customerName, title, subscriberNumber, phone, address, description, actions);
                    pNormSubDigits.Value = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(subscriberNumber);
                }

                await caseCmd.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        // 5. Seed Correspondences (activeCaseCount * correspondencesPerCase + softDeletedCorrespondenceCount)
        bool hasCorrNormalizedSearch = await ColumnExistsAsync(connection, "Correspondences", "NormalizedSearchText", cancellationToken);
        var corrInsertSql = hasCorrNormalizedSearch
            ? """
              INSERT INTO "Correspondences"
                  ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "ManualReferenceNumber",
                   "Sender", "Receiver", "Subject", "MessageContent",
                   "SentDate", "DateReceived", "ResponseContent", "ResponseDate",
                   "RequiresReply", "ExpectedReplyDate", "CreatedById", "CreatedDate",
                   "IsDeleted", "DeletedAt", "DeletedById", "NormalizedSearchText")
              VALUES
                  ($id, $caseId, $caseSeq, $yearlySeq, $manualRef,
                   $sender, $receiver, $subject, $msg,
                   $sentDate, $dateRec, $respContent, $respDate,
                   $reqReply, $expReply, $creBy, $creDate,
                   $isDel, $delAt, $delBy, $normSearch);
              """
            : """
              INSERT INTO "Correspondences"
                  ("Id", "CaseId", "CaseSequenceNumber", "YearlySequenceNumber", "ManualReferenceNumber",
                   "Sender", "Receiver", "Subject", "MessageContent",
                   "SentDate", "DateReceived", "ResponseContent", "ResponseDate",
                   "RequiresReply", "ExpectedReplyDate", "CreatedById", "CreatedDate",
                   "IsDeleted", "DeletedAt", "DeletedById")
              VALUES
                  ($id, $caseId, $caseSeq, $yearlySeq, $manualRef,
                   $sender, $receiver, $subject, $msg,
                   $sentDate, $dateRec, $respContent, $respDate,
                   $reqReply, $expReply, $creBy, $creDate,
                   $isDel, $delAt, $delBy);
              """;

        var corrYearSeq = new Dictionary<int, int>();
        int corrId = 0;

        await using (var corrCmd = connection.CreateCommand())
        {
            corrCmd.Transaction = (SqliteTransaction)transaction;
            corrCmd.CommandText = corrInsertSql;

            var pId = corrCmd.Parameters.Add("$id", SqliteType.Integer);
            var pCaseId = corrCmd.Parameters.Add("$caseId", SqliteType.Integer);
            var pCaseSeq = corrCmd.Parameters.Add("$caseSeq", SqliteType.Integer);
            var pYearlySeq = corrCmd.Parameters.Add("$yearlySeq", SqliteType.Text);
            var pManualRef = corrCmd.Parameters.Add("$manualRef", SqliteType.Text);
            var pSender = corrCmd.Parameters.Add("$sender", SqliteType.Text);
            var pReceiver = corrCmd.Parameters.Add("$receiver", SqliteType.Text);
            var pSubject = corrCmd.Parameters.Add("$subject", SqliteType.Text);
            var pMsg = corrCmd.Parameters.Add("$msg", SqliteType.Text);
            var pSentDate = corrCmd.Parameters.Add("$sentDate", SqliteType.Text);
            var pDateRec = corrCmd.Parameters.Add("$dateRec", SqliteType.Text);
            var pRespContent = corrCmd.Parameters.Add("$respContent", SqliteType.Text);
            var pRespDate = corrCmd.Parameters.Add("$respDate", SqliteType.Text);
            var pReqReply = corrCmd.Parameters.Add("$reqReply", SqliteType.Integer);
            var pExpReply = corrCmd.Parameters.Add("$expReply", SqliteType.Text);
            var pCreBy = corrCmd.Parameters.Add("$creBy", SqliteType.Integer);
            var pCreDate = corrCmd.Parameters.Add("$creDate", SqliteType.Text);
            var pIsDel = corrCmd.Parameters.Add("$isDel", SqliteType.Integer);
            var pDelAt = corrCmd.Parameters.Add("$delAt", SqliteType.Text);
            var pDelBy = corrCmd.Parameters.Add("$delBy", SqliteType.Integer);
            SqliteParameter? pNormSearch = hasCorrNormalizedSearch ? corrCmd.Parameters.Add("$normSearch", SqliteType.Text) : null;

            for (int caseId = 1; caseId <= activeCaseCount; caseId++)
            {
                var baseDate = caseCreatedDates[caseId];
                for (int seqNum = 1; seqNum <= correspondencesPerCase; seqNum++)
                {
                    corrId++;
                    var sentDate = baseDate.AddDays(seqNum);
                    int yr = sentDate.Year;
                    int ySeq = corrYearSeq.TryGetValue(yr, out var curY) ? curY + 1 : 1;
                    corrYearSeq[yr] = ySeq;
                    string yearlyNum = $"{yr:D4}-{ySeq:D4}";

                    bool requiresReply = seqNum == 1 && (caseId % 4 == 0);
                    bool hasReply = !requiresReply || (caseId % 12 != 0);
                    DateTime? expectedReply = requiresReply ? sentDate.Date.AddDays(7) : null;
                    DateTime? responseDate = hasReply ? sentDate.Date.AddDays(3) : null;
                    string? responseContent = hasReply ? "تمت المراجعة والرد الرسمي من الإدارة المختصة." : null;

                    string subject = CorrespondenceSubjects[(caseId + seqNum) % CorrespondenceSubjects.Length];
                    string message = CorrespondenceMessages[(caseId + seqNum) % CorrespondenceMessages.Length];
                    string receiver = (caseId % 2 == 0) ? "إدارة المعاينة والصيانة" : "إدارة الفواتير والإيرادات";
                    string? manualRef = (caseId % 5 == 0) ? $"REF-{yr}-{corrId:D6}" : null;

                    // Embed deterministic Arabic correspondence probe across 35 spread-out cases
                    if (seqNum == 2 && caseId % 570 == 17)
                    {
                        message = $"مذكرة عاجلة بشأن {ProbeCorrespondenceUniqueTerm} للشكوى رقم {caseId} ومتابعة شركة الغاز.";
                    }

                    pId.Value = corrId;
                    pCaseId.Value = caseId;
                    pCaseSeq.Value = seqNum;
                    pYearlySeq.Value = yearlyNum;
                    pManualRef.Value = manualRef != null ? manualRef : DBNull.Value;
                    pSender.Value = "قسم خدمة العملاء";
                    pReceiver.Value = receiver;
                    pSubject.Value = subject;
                    pMsg.Value = message;
                    pSentDate.Value = FormatSqliteDate(sentDate);
                    pDateRec.Value = FormatSqliteDate(sentDate.Date);
                    pRespContent.Value = responseContent != null ? responseContent : DBNull.Value;
                    pRespDate.Value = responseDate.HasValue ? FormatSqliteDate(responseDate.Value) : DBNull.Value;
                    pReqReply.Value = requiresReply ? 1 : 0;
                    pExpReply.Value = expectedReply.HasValue ? FormatSqliteDate(expectedReply.Value) : DBNull.Value;
                    pCreBy.Value = 1 + (corrId % 7);
                    pCreDate.Value = FormatSqliteDate(sentDate);
                    pIsDel.Value = 0;
                    pDelAt.Value = DBNull.Value;
                    pDelBy.Value = DBNull.Value;

                    if (pNormSearch != null)
                    {
                        pNormSearch.Value = BuildCorrespondenceNormalizedSearchBlob(
                            message, manualRef, subject, receiver, responseContent);
                    }

                    await corrCmd.ExecuteNonQueryAsync(cancellationToken);
                }
            }

            // Soft-deleted correspondences (must be excluded by Global Query Filter!)
            for (int d = 1; d <= softDeletedCorrespondenceCount; d++)
            {
                corrId++;
                int caseId = 1 + (d % Math.Max(1, activeCaseCount));
                var sentDate = now.AddDays(-10);
                int yr = sentDate.Year;
                int ySeq = corrYearSeq.TryGetValue(yr, out var curY) ? curY + 1 : 1;
                corrYearSeq[yr] = ySeq;
                string message = $"مراسلة محذوفة تحتوي على {ProbeCorrespondenceUniqueTerm}";

                pId.Value = corrId;
                pCaseId.Value = caseId;
                pCaseSeq.Value = correspondencesPerCase + d;
                pYearlySeq.Value = $"{yr:D4}-{ySeq:D4}";
                pManualRef.Value = DBNull.Value;
                pSender.Value = "قسم خدمة العملاء";
                pReceiver.Value = "الأرشيف";
                pSubject.Value = "مراسلة محذوفة";
                pMsg.Value = message;
                pSentDate.Value = FormatSqliteDate(sentDate);
                pDateRec.Value = DBNull.Value;
                pRespContent.Value = DBNull.Value;
                pRespDate.Value = DBNull.Value;
                pReqReply.Value = 0;
                pExpReply.Value = DBNull.Value;
                pCreBy.Value = 1;
                pCreDate.Value = FormatSqliteDate(sentDate);
                pIsDel.Value = 1;
                pDelAt.Value = FormatSqliteDate(now.AddDays(-1));
                pDelBy.Value = 1;

                if (pNormSearch != null)
                {
                    pNormSearch.Value = BuildCorrespondenceNormalizedSearchBlob(
                        message, null, "مراسلة محذوفة", "الأرشيف", null);
                }

                await corrCmd.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        // 6. Seed SequenceCounters consistent with Cases & Correspondences
        await using (var seqCmd = connection.CreateCommand())
        {
            seqCmd.Transaction = (SqliteTransaction)transaction;
            seqCmd.CommandText =
                """
                INSERT INTO "SequenceCounters" ("SequenceKey", "Year", "LastValue", "UpdatedAt")
                VALUES ($key, $year, $val, $updated);
                """;
            var sKey = seqCmd.Parameters.Add("$key", SqliteType.Text);
            var sYear = seqCmd.Parameters.Add("$year", SqliteType.Integer);
            var sVal = seqCmd.Parameters.Add("$val", SqliteType.Integer);
            var sUpd = seqCmd.Parameters.Add("$updated", SqliteType.Text);

            foreach (var kvp in caseMonthSeq)
            {
                sKey.Value = $"CASE:{kvp.Key.Year:D4}-{kvp.Key.Month:D2}";
                sYear.Value = kvp.Key.Year;
                sVal.Value = kvp.Value;
                sUpd.Value = FormatSqliteDate(now);
                await seqCmd.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var kvp in corrYearSeq)
            {
                sKey.Value = $"CORR:{kvp.Key:D4}";
                sYear.Value = kvp.Key;
                sVal.Value = kvp.Value;
                sUpd.Value = FormatSqliteDate(now);
                await seqCmd.ExecuteNonQueryAsync(cancellationToken);
            }
        }

        // 7. Seed sample AuditLogs (both linked and CaseId = NULL)
        await ExecuteNonQueryAsync(connection, transaction,
            $"""
             INSERT INTO "AuditLogs" ("CaseId", "ActionType", "ActionDescription", "PerformedById", "PerformedByName", "Timestamp")
             VALUES
                 (1, 'إنشاء شكوى', 'إنشاء شكوى مرجعية', 1, 'مدير النظام', '{FormatSqliteDate(now.AddDays(-2))}'),
                 (NULL, 'نظام', 'سجل تدقيق عام غير مرتبط بشكوى', 1, 'مدير النظام', '{FormatSqliteDate(now.AddDays(-1))}');
             """, cancellationToken);

        await transaction.CommitAsync(cancellationToken);

        await using (var analyzeCmd = connection.CreateCommand())
        {
            analyzeCmd.CommandText = "PRAGMA synchronous = NORMAL; ANALYZE;";
            await analyzeCmd.ExecuteNonQueryAsync(cancellationToken);
        }

        await connection.CloseAsync();
        SqliteConnection.ClearAllPools();

        sw.Stop();
        return new GeneratedBaselineInfo(
            databasePath,
            activeCaseCount,
            softDeletedCaseCount,
            activeCaseCount * correspondencesPerCase,
            softDeletedCorrespondenceCount,
            now,
            sw.ElapsedMilliseconds);
    }

    private static string BuildCanonicalSubscriber(int seed)
    {
        int g1 = 1 + (seed % 9);
        int g2 = 1 + ((seed / 9) % 15);
        int g3 = 1 + ((seed / 135) % 25);
        int g4 = 1 + ((seed / 25) % 30);
        int g5 = 1 + (seed % 20);
        int g6 = 1 + ((seed / 3) % 40);
        int g7 = seed % 100;
        return $"{g1:D2}/{g2:D2}/{g3:D2}/{g4:D2}/{g5:D2}/{g6:D2}/{g7:D2}";
    }

    private static string BuildCaseNormalizedSearchBlob(
        string? caseNumber,
        string? customerName,
        string? title,
        string? subscriberNumber,
        string? phone,
        string? address,
        string? problemDescription,
        string? actionsTaken)
    {
        return string.Join(
            '\u001F',
            ArabicTextNormalizer.Normalize(caseNumber),
            ArabicTextNormalizer.Normalize(customerName),
            ArabicTextNormalizer.Normalize(title),
            ArabicTextNormalizer.Normalize(subscriberNumber),
            CaseFilterHelper.NormalizePhoneForSearch(phone),
            ArabicTextNormalizer.Normalize(address),
            ArabicTextNormalizer.Normalize(problemDescription),
            ArabicTextNormalizer.Normalize(actionsTaken));
    }

    private static string BuildCorrespondenceNormalizedSearchBlob(
        string? messageContent,
        string? manualRef,
        string? subject,
        string? receiver,
        string? responseContent)
    {
        return string.Join(
            '\u001F',
            ArabicTextNormalizer.Normalize(messageContent),
            ArabicTextNormalizer.Normalize(manualRef),
            ArabicTextNormalizer.Normalize(subject),
            ArabicTextNormalizer.Normalize(receiver),
            ArabicTextNormalizer.Normalize(responseContent));
    }

    private static string NormalizeSubscriberDigits(string? subscriberNumber)
    {
        if (string.IsNullOrWhiteSpace(subscriberNumber))
        {
            return string.Empty;
        }

        return SubscriberNumberFormatter.StripSlashes(subscriberNumber)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToUpperInvariant();
    }

    private static string FormatSqliteDate(DateTime value) =>
        value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static async Task ExecuteNonQueryAsync(
        SqliteConnection connection,
        System.Data.Common.DbTransaction transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.Transaction = (SqliteTransaction)transaction;
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> ColumnExistsAsync(
        SqliteConnection connection,
        string tableName,
        string columnName,
        CancellationToken cancellationToken)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"PRAGMA table_info(\"{tableName}\");";
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            if (string.Equals(reader.GetString(1), columnName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
