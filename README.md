# نظام إدارة شكاوى العملاء — Customer Issues Manager (`cust_c`)

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6)](#)
[![Framework](https://img.shields.io/badge/.NET-10%20LTS%20WPF-512BD4)](#)
[![Database](https://img.shields.io/badge/Database-SQLite%20%2B%20EF%20Core%2010%20(23%20Migrations)-003B57)](#)
[![Release](https://img.shields.io/badge/Release-v2.0.0%20(Packaged%20%E2%80%94%20Pending%20Publication)-blue)](CHANGELOG.md)
[![Latest Published](https://img.shields.io/badge/Published%20on%20GitHub-v1.3.0-brightgreen)](CHANGELOG.md)
[![License](https://img.shields.io/badge/License-Apache--2.0%20%2B%20NOTICE-blue)](LICENSE)

> **العربية أدناه · English follows below**

---

## القسم العربي (Arabic)

### نظرة عامة
**نظام إدارة شكاوى العملاء (`Customer Issues Manager`)** هو تطبيق سطح مكتب محلي لنظام Windows مبني بـ **`.NET 10 (LTS)` WPF** و **`EF Core 10`** (`10.0.16`) مع قاعدة بيانات **SQLite** مدمجة (**23 ترحيلاً ثابتاً لقاعدة البيانات**). صُمّم التطبيق لفرق خدمة العملاء والمكاتب الإدارية (بما في ذلك مرافق الغاز والخدمات) لإدارة الشكاوى، وسجل المشتركين، وبيانات المشترك والعداد والتفاصيل الفنية للعدادات ونقل أرقام المشتركين، والسجل الزمني للإجراءات ومهل `SLA`، والمراسلات (مع ربط الأصل الورقي متعدد الصفحات بالمرفقات)، والمرفقات المدارة (بما في ذلك تعديل الوصف)، ومخرجات Word و Excel القابلة للتعديل، و**منشئ تقارير Excel المرنة**، والتقارير الإدارية الشهرية، وسجل التدقيق، والنسخ الاحتياطي الذرّي والاستعادة الآمنة دون الحاجة لخادم قواعد بيانات خارجي.

> **حدود النطاق:** النظام مخصص لتوثيق وإدارة الشكاوى والتقارير التشغيلية والإدارية فقط، **ولا يقوم بأي حسابات مالية أو فواتير أو غرامات أو تسويات أو تقدير استهلاك**.

### دليل المستخدم الرسمي (`v2.0.0`)
دليل نصي عربي شامل (بدون لقطات شاشة) يغطي جميع مزايا `v1.x` و `v2.0`:
- **المصدر النصي (Markdown):** [`docs/user-guide.md`](docs/user-guide.md)
- **نسخة Word قابلة للتحرير (عربي RTL):** [`docs/CustomerIssuesManager-UserGuide-v2.0.0.docx`](docs/CustomerIssuesManager-UserGuide-v2.0.0.docx)
- **نسخة PDF جاهزة للطباعة (عربي RTL):** [`docs/CustomerIssuesManager-UserGuide-v2.0.0.pdf`](docs/CustomerIssuesManager-UserGuide-v2.0.0.pdf)

### أبرز المزايا في `v2.0` (فوق أساس `v1.3.0` المنشور)
- **القوائم المرجعية المُدارة بواسطة المدير (`إدارة القوائم المرجعية`):** إدارة غير تدميرية لأربع قوائم مرجعية (**الأنشطة التجارية**، **أكواد العدادات**، **أنواع أعطال العدادات**، **أنواع العبث بالعدادات**) مع الحفاظ الكامل على العناصر المعطّلة (`(غير نشط)`) في الشكاوى التاريخية دون منع التعديل أو الحفظ.
- **نوع المشترك والنشاط التجاري وبيانات العداد:** تصنيف الشكوى (`غير محدد` / `منزلي` / `تجاري` مع إلزامية النشاط التجاري عند التجاري فقط)، وإضافة **رقم العداد** (مفهرس ضمن البحث السريع والشامل) و **كود العداد**.
- **تبويب «بيانات العداد والنقل» الفني:**
  - **أعطال العداد (`1:N`):** تسجيل أعطال متعددة مع قاعدة حساب ديناميكية دقيقة `[تاريخ البدء، تاريخ العودة)` للعطل المغلق و`(اليوم - البدء) + 1` للعطل **«مستمر»**، ومنع تداخل الفترات، وفترة المحاسبة الاختيارية، وإجمالي أيام الأعطال.
  - **خطأ القراءة (`1:0..1`):** تسجيل القراءة الخاطئة والصحيحة والمتسبب والمدة وإجراء المعالجة مع حساب تلقائي للفرق واتجاهه (**«لصالح المشترك (يُرد له)»** / **«عليه»**) والمدة بالأيام والأشهر التقويمية.
  - **العبث بالعداد (`1:0..1`):** توثيق نوع العبث وتاريخ الضبط وتفاصيل الواقعة.
  - **نقل رقم المشترك (`1:0..1` + سجل تاريخي `A ← B ← C`):** عرض السلسلة الزمنية للنقل داخل «ملف المشترك» مع **ثبات كامل لاسم العميل في الشكاوى التاريخية** وتنبيه غير مانع عند الملء التلقائي بعد النقل.
- **منشئ تقارير Excel المرنة (بدون SQL):** اختيار حر للحقول وترتيب الأعمدة وفق الصلاحيات (`RBAC`)، فلاتر هيكلية شاملة، معاينة حية محدودة (`200` صف + الإجمالي)، أوراق `1:N` مرتبطة بـ **رقم الشكوى** (أعطال العدادات والسجل الزمني)، تصدير متدفق تلقائي فوق `10,000` صف، وحماية OWASP من حقن المعادلات على جميع الأوراق.
- **تحصين الاستعادة والترقية في `v2.0` (`R1–R5`):** حارس منع استعادة نسخ الإصدارات الأحدث، إشعار ترقية المخطط في معاينة الاستعادة عند استعادة نسخ `v1.0.0` / `v1.0.1` / `v1.3.0`، تنبيه التعديلات غير المحفوظة ومنع الاستعادة أثناء الاستيراد/التصدير الجاري وإغلاق النوافذ العابرة وتحديثها، دمج `WAL Checkpoint` بعد الترحيل، وتراجع ذرّي كامل من نسخة الأمان عند الفشل.
- **إدارة الشكاوى وسجل المشتركين والإنتاجية اليومية:** مصطلحات عربية موحّدة («شكوى / شكاوى / موضوع الشكوى / رقم الشكوى»)، تحقق مضمّن فوري أسفل الحقول، منتقي تاريخ معرّب (`yyyy/MM/dd` / «اختر تاريخاً»)، رقم مشترك قياسي من 7 مجموعات ثنائية (`01/09/15/15/01/01/00`) مع حفظ السجلات القديمة وتحذير غير مانع للتكرار، **«نسخ ملخص الشكوى»** للحافظة، ولوحة **«الشكاوى المرتبطة»** القابلة للطي، إضافةً إلى «سجل المشتركين» و«ملف المشترك».
- **مخرجات Word و Excel القابلة للتعديل وملف الشكوى الشامل:** تصدير **بطاقة شكوى** و **ملخص إداري** بصيغة Word عربية RTL (`.docx` عبر `DocumentFormat.OpenXml`)، **قوالب خطابات `.docx`** قابلة للتعديل داخل `Templates\` (3 قوالب عربية جاهزة و28 متغيراً قياسياً مع تسجيل تلقائي للمراسلات وإرفاق تلقائي)، **ملف الشكوى الشامل بضغطة واحدة (ZIP)** (بطاقة Word + مراسلات Excel + المرفقات + فهرس عربي)، ومصنف **Excel بالمؤشرات والتفاصيل** (`ملخص المؤشرات` + `تفاصيل الشكاوى` — 25 عموداً) مع التصدير المتدفق التلقائي فوق 10,000 صف وحماية `Formula-Injection`، إلى جانب تقارير PDF (`QuestPDF`) والطباعة المباشرة (`WPF FlowDocument`).
- **عمق سير العمل (`Timeline` و `SLA` و «المطلوب مني»):** تبويب **«السجل الزمني للإجراءات»** لتوثيق خطوات المتابعة المؤرّخة مع حفظ النص التاريخي لـ «الإجراءات المتخذة» للقراءة، إعداد **مهلة الاستجابة (`SLA` من `1–365` يوماً)** لكل تصنيف مع شارات مرئية وملخص في لوحة التحكم، وشاشة **«المطلوب مني»** (`Ctrl+Shift+M`) للشكاوى المتأخرة والعاجلة والمراسلات المستحقة.
- **حوكمة المدير (العمليات الجماعية والاستيراد المنضبط من Excel):** تحديد مرئي فقط وتعديلات جماعية ذرّية (الحالة، الموظف المسؤول، التصنيف، الأولوية، أو النقل لسلة المحذوفات) في «جميع الشكاوى»، ونافذة **الاستيراد المنضبط من Excel** بقالب رسمي من ورقتين ومعاينة بدون كتابة وكشف تكرارات (تخطٍ افتراضي قابل للتعديل) ونسخة احتياطية إلزامية (`pre_import_*.db`) قبل الحفظ، مع توثيق كامل في `AuditLogs`.
- **التقارير الإدارية الشهرية:** نافذة **«التقرير الإداري الشهري للشكاوى»** (متاحة للموظف والمدير) بمعاينة حية مطابقة 100% للوحة التحكم ومقارنة الشهر السابق (`MoM`)، مع تصدير **Word (`.docx`)** و **Excel (`.xlsx` من 4 أوراق عمل)** أو الاثنين معاً.
- **إدارة المرفقات المتقدمة وأدوات الصيانة وحزمة الدعم المنقّاة:** سحب وإفلات، لصق الصور من الحافظة (`Ctrl+V`)، تحذير للملفات الأكبر من **25 MB** مع خيار ضغط الصور، نسخ متعدد في الخلفية قابل للإلغاء؛ وتبويب صيانة للمدير يشمل **فحص سلامة المرفقات** وأرشفة الملفات اليتيمة بأمان (`Archived_Orphaned_*`)، وأوامر SQLite اليدوية (`WAL Checkpoint`، `VACUUM`، `PRAGMA optimize`)، وتوليد **حزمة دعم فني منقّاة (ZIP)** خالية تماماً من قاعدة البيانات والمرفقات والبيانات الشخصية.
- **الأمان والأداء المقاس والنسخ الاحتياطي الذرّي:** مصادقة محلية (`PBKDF2` بـ 600,000 تكرار)، قفل تدريجي محفوظ في SQLite بعد 5 محاولات فاشلة، صلاحيات (`مدير النظام` / `موظف`)، نسخ احتياطي ذرّي مفحوص (`PRAGMA integrity_check` و `SHA-256` و `Zip-Slip`) مع سياسة 30 يوماً / 8 أسابيع ومسار نسخ ثاني، وأداء مقاس ومثبت على **20,000 شكوى / 40,000 مراسلة** ([تقرير القياس](docs/performance-benchmark-30c.md)).

### المتطلبات (Requirements)
- **للمستخدم النهائي:** Windows 10 أو Windows 11 (نسخة `64-bit / x64`). **لا يتطلب تثبيت `.NET Runtime`** لأن الحزم منشورة بنمط Self-Contained.
- **للمطوّرين (بناء من المصدر):** Windows 10/11 (`x64`) + `.NET 10 SDK` + (اختيارياً) `Inno Setup 6` مع ملف اللغة `Arabic.isl` لبناء `Setup.exe`.

### أوضاع التشغيل ومسارات البيانات

#### 1. الوضع القياسي — Standard Mode (المثبّت `Setup.exe` — موصى به)
1. شغّل `CustomerIssuesManager-v2.0.0-win-x64-Setup.exe` واتبع معالج التثبيت (عربي / إنجليزي).
2. تُثبّت ملفات البرنامج داخل `C:\Program Files\CustomerIssuesManager\` (آمن للتشغيل من مجلد للقراءة فقط).
3. تُحفظ جميع بيانات المستخدم تلقائياً داخل:
   ```text
   %LocalAppData%\CustomerIssuesManager\
   ├── CustomerIssues.db
   ├── Attachments\
   ├── Templates\
   ├── Backups\
   ├── Logs\
   └── settings.json
   ```
4. **أمان البيانات عند الترقية أو الإزالة:** إلغاء التثبيت أو الترقية الموضعية لا يحذف أبداً مجلد `%LocalAppData%\CustomerIssuesManager\`، كما ينشئ النظام تلقائياً نسخة `pre_migration_*.db` قبل أي ترحيل تلقائي لقاعدة البيانات.

#### 2. الوضع المحمول — Portable Mode (`portable.zip`)
1. فك ضغط `CustomerIssuesManager-v2.0.0-win-x64-portable.zip` في أي مجلد قابل للكتابة (مثلاً `D:\CustomerIssuesManager\` أو قرص USB).
2. وجود ملف `portable.mode` بجانب `CustomerIssuesManager.exe` يجعل البرنامج يحفظ قاعدة البيانات والمرفقات والقوالب (`Templates\`) والنسخ الاحتياطية والسجلات داخل نفس المجلد.

### شفافية تحذير Windows SmartScreen والتحقق عبر `SHA256SUMS.txt`
- لأن المشروع مفتوح المصدر وغير موقّع حالياً بشهادة توقيع رقمي مدفوعة (Authenticode Certificate)، قد يعرض **Windows Defender SmartScreen** تحذيراً عند التشغيل الأول (`Windows protected your PC`).
- تحقّق دائماً من بصمة ملفات الإصدار عبر PowerShell مقارنةً بملف **`SHA256SUMS.txt`** المرفق مع كل إصدار:
  ```powershell
  Get-FileHash .\CustomerIssuesManager-v2.0.0-win-x64-Setup.exe -Algorithm SHA256
  Get-FileHash .\CustomerIssuesManager-v2.0.0-win-x64-portable.zip -Algorithm SHA256
  ```
  وعند تطابق البصمة حرفياً اختر **More info ← Run anyway** بأمان.

---

## English Section

### Overview
**Customer Issues Manager (`cust_c`)** is a local-first Windows desktop application built with **`.NET 10 (LTS)` WPF**, **`EF Core 10`** (`10.0.16`, **23 immutable migrations**), and **SQLite** for managing customer complaints, subscriber records, gas-utility meter technical details & subscriber transfers, chronological action timelines, category SLAs, annual correspondences (with multi-page paper-original attachment links), managed attachments (including editable descriptions), editable Word/Excel outputs, flexible zero-SQL Excel reports, monthly management reports, audit logs, and verified atomic backups with a clean Arabic RTL interface. *(Scope boundary: operational complaint documentation and reporting only — zero financial, billing, fine, or estimated-consumption calculations.)*

- **Official Arabic User Guide (`v2.0.0`, text-only, zero screenshots):** [`docs/user-guide.md`](docs/user-guide.md) · [Editable Word (`.docx`)](docs/CustomerIssuesManager-UserGuide-v2.0.0.docx) · [Printable PDF (`.pdf`)](docs/CustomerIssuesManager-UserGuide-v2.0.0.pdf).
- **Architecture, v2.0 Design Blueprint & Measured Performance:** [`docs/architecture.md`](docs/architecture.md) · [`docs/v2-design-audit.md`](docs/v2-design-audit.md) · [`docs/performance-benchmark-30c.md`](docs/performance-benchmark-30c.md).

### Key Capabilities (`v2.0` on top of published `v1.3.0`)
- **Admin-Managed Reference Lookups (`ManageLookupsWindow`):** Non-destructive CRUD & activate/deactivate management for 4 lookup catalogs (`BusinessActivities`, `MeterCodes`, `MeterFaultTypes`, `TamperingTypes`) while preserving deactivated items as `(غير نشط)` on legacy complaints without breaking edits or saves.
- **Subscriber Type, Business Activity & Meter Data:** Optional `SubscriberType` (Unspecified / Residential / Commercial with conditional required `BusinessActivity`), `MeterNumber` (indexed in `NormalizedSearchText` for fast quick & comprehensive search), and `MeterCode`.
- **Technical Details Tab (`CaseTechnicalDetailsPanel`):**
  - **Meter Faults (`1:N`):** Half-open `[Start, Return)` closed counting, inclusive `(Today - Start) + 1` ongoing («مستمر») counting, non-overlap & max-one-ongoing enforcement, optional billing period, and live total fault days.
  - **Meter Reading Error (`1:0..1`):** Absolute difference, direction («لصالح المشترك (يُرد له)» / «عليه»), exact days & calendar-month breakdown, and handling procedure text.
  - **Meter Tampering (`1:0..1`):** Lookup-driven tampering type, detection date, and details.
  - **Subscriber Number Transfer (`1:0..1` + Chronological Chain `A → B → C`):** Chronological history inside `SubscriberProfileWindow`, guaranteed historical complaint immutability, and safe post-transfer autofill banner on new complaints.
- **Flexible Excel Report Builder (`FlexibleReportBuilderWindow`, Zero SQL):** Field selection, column ordering, RBAC filtering, structured filters, bounded live preview (`200` rows + total count), linked `1:N` child sheets keyed by **رقم الشكوى** (Meter Faults & Action Timeline), automatic SAX streaming above `10,000` rows, and 6-trigger OWASP Formula-Injection protection across all sheets.
- **v2.0 Backup, Restore & Upgrade Safety (`R1`–`R5`):** Forward-schema downgrade rejection for newer-version backups, schema-upgrade preview notice for restoring `v1.0.0`/`v1.0.1`/`v1.3.0` backups into `v2.0.0`, pre-restore active-operation & unsaved-edits guards with complete window quiesce/reload, post-migration `PRAGMA wal_checkpoint(TRUNCATE)`, and atomic `.rollback.tmp` rollback.
- **Editable Office Outputs & Templates:** Arabic RTL Word (`.docx` via `DocumentFormat.OpenXml`) Complaint Cards, Management Summaries, and user-editable Word Letter Templates (`Templates\`, 3 auto-seeded Arabic starters, 28 placeholders, optional auto-correspondence & auto-attachment), 1-click **Complaint Dossier ZIP**, and upgraded **Excel KPI Workbooks** (25 columns, automatic high-speed SAX streaming above 10,000 rows, strict Formula-Injection protection), alongside retained PDF (`QuestPDF`) and WPF `FlowDocument` RTL printing.
- **Daily Productivity & Maintenance:** Drag & Drop + `Ctrl+V` clipboard image attachments, `25 MB` large-attachment warning with lock-free image compression, async batch attachment copy with progress/cancel, 1-click formatted Arabic **Copy Complaint Summary**, collapsible **Related Complaints** panel, plus Admin-gated **Attachments Health Check** (safe `Archived_Orphaned_*` quarantine), manual SQLite maintenance (`WAL Checkpoint` / `VACUUM` / `PRAGMA optimize`), and **Sanitized Support Bundle ZIP** (zero DB/attachments/PII).
- **Workflow Depth (`Timeline`, `SLA` & `My Work`):** Chronological `CaseActions` timeline preserving legacy notes read-only, optional per-category `SLA` targets (`1–365` days) with visual badges & Dashboard summary, and the prioritized **«المطلوب مني»** daily work queue (`Ctrl+Shift+M`).
- **Admin Governance & Monthly Management Reports:** Admin-only visible-selection **Bulk Actions** in `AllCasesWindow`, 3-step **Controlled Excel Import** (2-sheet official `.xlsx` template, open-file-safe zero-write preview, duplicate warnings, mandatory `pre_import_*.db` backup, atomic transaction + full audit trail), and Dashboard-reconciled **Monthly Management Reports** (Word `.docx`, 4-sheet Excel `.xlsx`, or both together) available to both Admin and Employee users.
- **Verified Performance & Backup Safety:** Measured gains on `20,000` complaints / `40,000` correspondences (normalized search indexes, lightweight list projections, streaming exports), atomic `.tmp` backups (`PRAGMA integrity_check`, `SHA-256`, `Zip-Slip` guard, 30-day/8-week retention, secondary external folder), and automatic `pre_migration_*.db` safety backups on upgrade.

### System Requirements
- **End Users:** Windows 10 / 11 (`64-bit / x64`). No separate `.NET Runtime` installation is required (shipped as a self-contained `win-x64` package).
- **Developers:** Windows 10 / 11 (`x64`), `.NET 10 SDK`, and optionally `Inno Setup 6` (with `Languages\Arabic.isl`) to build the installer.

### Deployment Modes & Data Paths

| Mode | Artifact | Program Files Location | Writable Data Root |
| :--- | :--- | :--- | :--- |
| **Standard Mode** *(Recommended)* | `CustomerIssuesManager-v2.0.0-win-x64-Setup.exe` | `C:\Program Files\CustomerIssuesManager\` (read-only safe) | `%LocalAppData%\CustomerIssuesManager\` |
| **Portable Mode** | `CustomerIssuesManager-v2.0.0-win-x64-portable.zip` (contains `portable.mode`) | Any writable folder or USB drive | Same folder as `CustomerIssuesManager.exe` |

The writable data root stores `CustomerIssues.db`, `Attachments\`, `Templates\`, `Backups\`, `Logs\`, and `settings.json`. Uninstalling or upgrading via the installer **never deletes** `%LocalAppData%\CustomerIssuesManager\`.

### Backup, Security & SmartScreen Notice
- Detailed backup, retention, external path, and log-rotation policy: [`docs/decisions/backup-policy.md`](docs/decisions/backup-policy.md).
- Release executables are currently **unsigned** (no commercial Authenticode certificate), so Windows Defender SmartScreen may display an "Unknown publisher" warning on first launch. Verify every downloaded binary against `SHA256SUMS.txt` before running:
  ```powershell
  Get-FileHash .\CustomerIssuesManager-v2.0.0-win-x64-Setup.exe -Algorithm SHA256
  Get-FileHash .\CustomerIssuesManager-v2.0.0-win-x64-portable.zip -Algorithm SHA256
  ```
  If the hash matches verbatim, click **More info → Run anyway**.

### Building & Testing from Source
```powershell
dotnet build CustomerIssuesManager.sln -c Release
dotnet test CustomerIssuesManager.sln -c Release
```

For full release packaging (`portable.zip`, `Setup.exe`, and `SHA256SUMS.txt`), see [`RELEASE_GUIDE.md`](RELEASE_GUIDE.md):
```powershell
pwsh -ExecutionPolicy Bypass -File .\packaging\build-release.ps1 -Version 2.0.0
```

To regenerate the Arabic User Guide (`.docx` and `.pdf`) from `docs/user-guide.md`:
```powershell
pwsh -ExecutionPolicy Bypass -File .\scripts\build-user-guide.ps1 -Version 2.0.0
```

### Repository Structure & Governance
- `CustomerIssuesManager/` — WPF desktop UI (`net10.0-windows`)
- `CustomerIssuesManager.Core/` — WPF-free domain models, EF Core 10 `DbContext`, services, **23 migrations**
- `CustomerIssuesManager.Core.Tests/` — Isolated xUnit automated test suite
- `docs/` — Official Arabic User Guide (`user-guide.md`, `.docx`, `.pdf`), [`architecture.md`](docs/architecture.md), [`v2-design-audit.md`](docs/v2-design-audit.md), [`performance-benchmark-30c.md`](docs/performance-benchmark-30c.md), and Decision Records ([`product-decisions.md`](docs/decisions/product-decisions.md), [`backup-policy.md`](docs/decisions/backup-policy.md), [`ci-policy.md`](docs/decisions/ci-policy.md))
- `scripts/` — Reproducible User Guide build scripts (`build-user-guide.ps1`, `postprocess_docx_rtl.py`)
- `packaging/` — Reproducible `build-release.ps1` pipeline and Inno Setup `installer.iss`
- [`AGENTS.md`](AGENTS.md) · [`PROJECT_STATE.md`](PROJECT_STATE.md) · [`MASTER_IMPROVEMENT_PLAN.md`](MASTER_IMPROVEMENT_PLAN.md) · [`CHANGELOG.md`](CHANGELOG.md)

---

## License & Third-Party Notices

- **License:** Post-`v1.0.0` commits and releases are licensed under the **Apache License, Version 2.0** (see [`LICENSE`](LICENSE) and [`NOTICE`](NOTICE)). Tag **`v1.0.0`** (`d46dfdd`) remains an immutable historical baseline under its original MIT license.
- **Third-Party Compliance Note (`QuestPDF`):** PDF archiving uses `QuestPDF` under the **QuestPDF Community License** (`LicenseType.Community`). Organizations exceeding QuestPDF's Community License revenue threshold must obtain a commercial QuestPDF license or disable/replace PDF generation. See [`NOTICE`](NOTICE) for full attributions (`DocumentFormat.OpenXml`, `ClosedXML`, `.NET`/`EF Core`, `CsvHelper`, and bundled `Cairo` OFL-1.1 font).
