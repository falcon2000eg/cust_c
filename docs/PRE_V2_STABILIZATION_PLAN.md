# خطة جولة المراجعة والإصلاح قبل الإصدار `v2.0.0` (`cust_c`)

- **الفرع المخصص:** `stabilize/pre-v2.0-review` (مبني على `main` بعد دمج Sprint 39)
- **خط الأساس:** `495/495` اختبار ناجح · `22` Migration مقفولة (EF Core 10) · `.NET 10` · `Apache-2.0`
- **القاعدة الحاكمة:** تجميد كامل للمزايا (Feature Freeze) — لا مزايا جديدة، لا حذف لوظيفة قائمة بدون موافقة، لا تغيير في قاعدة البيانات أو المكتبات بدون موافقة منفصلة، ولا Merge قبل المراجعة النهائية.
- **علاقة هذا الملف بـ `REVIEW_PROGRESS.md`:** هذا الملف يتابع **المستوى العام للدفعات وبوابات الموافقة**، بينما `REVIEW_PROGRESS.md` يسجّل **التقدم التفصيلي ملفاً بملف** للاستئناف الفوري عند انقطاع حصة الاستخدام.

---

## 1. جدول التقدير والمتابعة الشامل (الحجم، المدة، التعقيد، الحالة)

| الدفعة | المراحل المغطاة | الحجم | المدة التقديرية (جلسات / ساعات) | مستوى التعقيد | بوابة التوقف والموافقة | الحالة |
| :--- | :--- | :---: | :---: | :---: | :--- | :---: |
| **الدفعة A** *(A1–A4)* | **المرحلة 1 (الحصر)** + **المرحلة 2 (المراجعة العميقة + صيد الـ Bugs المحتملة)** | **كبير جداً** | **3–5 جلسات** (4–6 ساعات) | **متوسط** *(قراءة فقط، كثافة ملفات عالية)* | اعتماد `PRE_V2_AUDIT_REPORT.md` وتحديد قائمة الإصلاحات | `[x]` مكتملة (`2027-01-02` · `d92e355` · `365/365` ملف · `40` ملاحظة) |
| **الدفعة B** *(B1–B3)* | **المرحلة 3 (إصلاح الأخطاء المعتمدة)** | **متوسط – كبير** *(3 موجات: `B1` ← `B2` ← `B3`)* | **2–4 جلسات** (3–6 ساعات) | **مرتفع** *(إثبات باختبار + Commit لكل إصلاح)* | نجاح كامل الاختبارات (`0` أخطاء، `0` تحذيرات) | `[x]` مكتملة (`2027-01-02` · `B1` `506/506` · `B2` `522/522` · `B3` `539/539` × 2 · `AUD-025` للدفعة `E` · `AUD-005` FK مؤجل لـ `v3.0`) |
| **الدفعة C** | **المرحلة 4 (تنظيف الكود)** | **متوسط – كبير** | **2–3 جلسات** (3–5 ساعات) | **متوسط – مرتفع** *(إعادة هيكلة بدون تغيير سلوك)* | عدم تغير أي سلوك وظيفي + نجاح الاختبارات | `[x]` مكتملة (`2027-01-02` · `2ef8246`..`5af8909` · `539/539` × 2 · `0` تحذيرات · `10` ملفات ضخمة مقسّمة إلى `36` ملف `partial`) |
| **الدفعة D** | **المرحلة 5 (تبسيط الواجهة + قائمة الطباعة والتقارير المستقلة)** | **متوسط** | **2–3 جلسات** (3–5 ساعات + فحص يدوي) | **مرتفع** *(تغييرات XAML/DPI/RTL + موافقة مسبقة)* | **بوابة مزدوجة:** موافقة على التصور أولاً ← ثم التنفيذ | `[x]` مكتملة آلياً (`2027-01-02` · `78f672b`..`c779e84` · `543/543` × 2 · `0` تحذيرات · بانتظار الفحص اليدوي على Windows) |
| **الدفعة E** | **المرحلة 6 (تدقيق الطباعة والتقارير وجدول التغطية)** | **متوسط** | **2–3 جلسات** (3–4 ساعات) | **متوسط – مرتفع** *(تطابق الحقول × 7 مخارج + OOXML/OWASP)* | اعتماد جدول التغطية وإضافة الحقول الناقصة فقط | `[x]` مكتملة آلياً (`2027-01-02` · `408480e`..`f2ed6a3` · `547/547` × 2 · `0` تحذيرات · إغلاق `AUD-025` · بانتظار الفحص البصري في Office/PDF/الطباعة) |
| **الدفعة F** | **المرحلة 7 (اختبار الواجهة)** + **التقرير النهائي** + **المرحلة 8 (`ROADMAP_V3.md`)** | **متوسط** | **1–2 جلسة** (2–3 ساعات + فحص يدوي) | **منخفض – متوسط** *(توثيق واختبارات STA + قائمة فحص يدوي)* | مراجعة التقرير النهائي قبل أي Merge | `[x]` مكتملة آلياً (`2027-01-02` · `F1` `066cae3`..`dbb7066` `550/550` × 2 · `F2` `cf4578b` `ROADMAP_V3.md` · بانتظار الفحص اليدوي على Windows ثم الدمج في `main` و`Sprint 40`) |
| **الاستثناء G (`G1` + `G2` + `G3`)** | **استثناء صريح قبل `Sprint 40`:** ربط مرفقات المراسلات (صور المسح/PDF/الحافظة) + التنقل + تعديل وصف المرفق (`feature/v2-correspondence-scan-and-nav`) | **متوسط** *(3 موجات: `G1` Core + `Migration #23` ← `G2` WPF ← `G3` وصف المرفق)* | **1–2 جلسة** | **متوسط** *(توسيع مخطط آمن `SetNull` في `G1` + واجهة WPF في `G2` + تعديل وصف المرفق بلا Migrations في `G3`)* | إغلاق `G1` ← `G2` ← `G3` ← الفحص اليدوي والدمج | `[x]` **مكتملة آلياً (`G1` + `G2` + `G3`)** (`2027-01-02` · `23` Migration · `566/566` × 2 · `0` تحذيرات · بانتظار الفحص اليدوي على Windows) |

> **الإجمالي التقديري للجولة كاملة:** **12 إلى 20 جلسة عمل** (نحو **18–29 ساعة فعلية** موزعة على **4–7 أيام**)، مع ملاحظة أن حجم **الدفعة B** و**الدفعة C** يتحدد بدقة فور انتهاء **الدفعة A**.

---

## 2. تفصيل كل دفعة وقائمة التحقق

### الدفعة A — المرحلتان 1 و 2: الحصر والمراجعة العميقة (قراءة فقط)
- **الحجم:** كبير جداً (مسح كامل لكل ملف في `Core` و`WPF` و`packaging/` و`scripts/` + جولة ثانية للأعطال المتشابهة).
- **المدة والتعقيد:** 3–5 جلسات (4–6 ساعات) · تعقيد **متوسط** (لا يوجد تعديل كود، لكن يتطلب انضباطاً عالياً لتجنب التصفح السطحي).
- **التقسيم الداخلي:**
  - `[x]` **A1:** حصر الشاشات والأزرار والخدمات والجداول والمخارج والمكتبات + تشغيل Build وTests كخط أساس → `docs/PRE_V2_INVENTORY.md`.
  - `[x]` **A2:** مراجعة ملف بملف لمشروع `CustomerIssuesManager.Core` (`174/174`) + تسجيل الملاحظات في `REVIEW_PROGRESS.md`.
  - `[x]` **A3:** مراجعة ملف بملف لمشروع `CustomerIssuesManager` (WPF `138/138`) + تسجيل الملاحظات في `REVIEW_PROGRESS.md`.
  - `[x]` **A4:** مراجعة الاختبارات (`49`) و`packaging/` (`2`) و`scripts/` (`2`) + **الجولة الثانية (Second Pass)** → `docs/PRE_V2_AUDIT_REPORT.md` (`365/365` ملف، `40` ملاحظة `AUD-001`–`AUD-040` مع قسم Top 10 والتصنيف الثلاثي، Commit `d92e355`).
  - `[x]` **بوابة التوقف وقرارات الفرز المعتمدة (Pass A Triage):**
    - **`AUD-005`** (4 مفاتيح أجنبية `ON DELETE CASCADE`): إبقاء الـ `22` Migration مقفولة بدون تعديل مخطط وتأجيل تغيير القيود إلى `v3.0` (`ROADMAP_V3.md`)، مع إضافة اختبارات تراجع لحواجز الحذف بالخدمات في الموجة `B2`.
    - **`AUD-025`** (حقول `v2.0` في الطباعة والمخارج القديمة): مؤجلة بالكامل إلى **الدفعة E (المرحلة 6 — تدقيق الطباعة والتقارير)**.
    - **تقسيم الدفعة B إلى 3 موجات:** `B1` (`Critical` + `High` = 7 إصلاحات) ← `B2` (`Core` `Medium`/`Low`) ← `B3` (`WPF` + `scripts/` `Medium`/`Low`).

---

### الدفعة B — المرحلة 3: إصلاح الأخطاء المعتمدة (`B1` ← `B2` ← `B3`)
- **الحجم:** متوسط – كبير (`3` موجات متتابعة مع إبقاء الـ `22` Migration و`NuGet` مقفولة بالكامل).
- **المدة والتعقيد:** 2–4 جلسات (3–6 ساعات) · تعقيد **مرتفع** (إصلاح أعطال منطقية أو تزامن أو حالات فشل مع إثبات كل عطل باختبار قبل إصلاحه).
- **التقسيم الداخلي للموجات:**
  - `[x]` **الموجة B1 (Critical + High — 7 إصلاحات):** مكتملة (`2027-01-02` · `506/506` اختبار ناجح مرتين متتاليتين · `0` تحذيرات · `0` أخطاء · `22` Migration غير ممسوسة): `AUD-009` (`dc767f5`)، `AUD-001` (`7526970`)، `AUD-002` (`51b0771`)، `AUD-010` (`489985a`)، `AUD-011` (`8eb4594`)، `AUD-012` (`4f38346`, `7e8b374`)، `AUD-013` (`bae4305`).
  - `[x]` **الموجة B2 (`Core` Medium/Low + اختبارات حواجز `AUD-005` + عزل `FileManagerServiceTests`):** مكتملة (`2027-01-02` · `522/522` اختبار ناجح مرتين متتاليتين · `0` تحذيرات · `0` أخطاء · `22` Migration غير ممسوسة · `%LocalAppData%` مطابق SHA-256): `AUD-003`/`AUD-004` (`d98aa89`)، `AUD-007`/`AUD-008` (`8d61784`)، `AUD-014` (`ecdd14e`)، `AUD-015` (`80fc403`, `779f495`)، `AUD-016` (`47bb834`)، `AUD-017` (`00ba7f6`)، `AUD-018` (`b34cbfc`)، `AUD-019` (`420ed7a`)، `AUD-020`/`AUD-021` (`f1fed40`)، `AUD-022` (`225178d`)، `AUD-023` (`c566b08`)، `AUD-024` (`352d9f3`)، `AUD-026` (`375929c`)، حراسة `AUD-005` (`26e6ad5`)، وعزل `FileManagerServiceTests` (`1d26980`). *(تم التحقق أن `AUD-013` يفرض `EnsureAdmin()` مسبقاً في `LoadSettingsFromJsonAsync`.)*
  - `[x]` **الموجة B3 (`WPF` + `scripts/` Medium/Low + ذيل `AUD-019`/`AUD-015`/`AUD-021` + `DiagnosticWindow` + `AUD-006`):** مكتملة (`2027-01-02` · `539/539` اختبار ناجح مرتين متتاليتين · `0` تحذيرات · `0` أخطاء · `22` Migration غير ممسوسة · `%LocalAppData%` مطابق SHA-256 `42/42`): `AUD-019` WPF (`762ef59`)، `AUD-015`/`AUD-021` WPF (`3865247`)، `AUD-034` (`eb7480a` — مؤكد من `60c86f8` مع اختبار تراجع)، `AUD-039` (`1805d03`)، `AUD-030` (`b0e491d`)، `AUD-032` (`41f12a5`)، `AUD-031` (`40b6155`)، `AUD-028` (`181b3f5`)، `AUD-029` (`60ebb89`)، `AUD-027` (`6c1f709`)، `AUD-033` (`3a54818`)، `AUD-035` (`0c83650`)، `AUD-036` (`2933718`)، `AUD-037` (`e5cd65e`)، `AUD-038` (`68ceec1`)، `DiagnosticWindow` (`f1d0f28`)، `AUD-006` (`e6ed5e5`, `e24cadf`)، و`AUD-040` (`ba1784e`). *(مؤجلات معتمدة: `AUD-025` للدفعة `E`، و`AUD-005` FK لـ `v3.0`، و`packaging/installer.iss` لـ Sprint 40 مع التحقق البايتي من `UTF-8 BOM + CRLF`.)*
- **قائمة التحقق:**
  - `[x]` ترتيب الإصلاحات من الأخطر (`Critical` → `High` → `Medium` المعتمدة).
  - `[x]` كتابة اختبار يثبت العطل (حيثما أمكن) ثم إصلاحه بـ **Commit صغير ومستقل لكل إصلاح**.
  - `[x]` عدم خلط أي تنظيف كود أو تعديل واجهة داخل Commits الإصلاح.
  - `[x]` تشغيل Release Build (`0` تحذيرات) + كامل الاختبارات مرتين متتاليتين (`539/539` × 2).

---

### الدفعة C — المرحلة 4: تنظيف الكود (بدون تغيير سلوك)
- **الحجم:** متوسط – كبير (تمت معالجة أضخم `5` ملفات `Core` وأضخم `5` ملفات `WPF` + حذف الأصول الميتة وتوحيد التكرار بدون أي تغيير سلوكي).
- **المدة والتعقيد:** مكتملة (`2027-01-02` · `12` Commit برمجياً `2ef8246`..`5af8909` + Commit توثيق الإغلاق · `539/539` اختباراً ناجحاً مرتين متتاليتين بدون تعديل أي اختبار · `0` تحذيرات · `0` أخطاء · `22` Migration غير ممسوسة · `%LocalAppData%` مطابق SHA-256 `43/43`).
- **ملخص الـ Commits المنجزة:**
  - التنظيف والتوحيد: حذف `CustomerIssuesManager/ss.ico` (`2ef8246`)، إنشاء `WpfVisualTreeHelper.cs` لتوحيد `18` نسخة مكررة من `FindParent<T>` وتوحيد `3` مواضع `ClipboardHelper.TrySetText` (`0d13f15`).
  - تقسيم ملفات `Core` (`5` ملفات → `18` ملف `partial`): `BackupService` (`9d53b1a`)، `CaseService` (`f139c91`)، `MonthlyManagementReportService` (`5e32ed3`)، `FileManagerService` (`070ddb2`)، `CaseExportService` (`69a8c32`).
  - تقسيم ملفات `WPF` (`5` ملفات → `18` ملف `partial`): `MainWindow` (`8e015e2`)، `CaseDetailWindow` (`00883e7`)، `SettingsWindow` (`3b30c6a`)، `DashboardWindow` (`29d04e7`)، `App.xaml.cs` (`5af8909`).
- **قائمة التحقق:**
  - `[x]` إزالة الكود الميت والمكرر فقط بعد التأكد من عدم استدعائه.
  - `[x]` تقسيم الدوال والملفات الضخمة وتوحيد التسميات والأنماط (`partial class` مرتّبة حسب المسؤولية مع حفظ جميع قيود Source-Inspection Tests).
  - `[x]` Commits منفصلة وصغيرة لكل وحدة تنظيف (`13` Commit مرتّبة).
  - `[x]` إثبات عدم تغير السلوك عبر نجاح كامل الاختبارات (`539/539` × 2، `0` أخطاء، `0` تحذيرات، `0` تعديل على الاختبارات أو `XAML` أو الـ `22` Migration).

---

### الدفعة D — المرحلة 5: تبسيط الواجهة
- **الحجم:** متوسط (`7` Commits برمجية `78f672b`..`c779e84` + Commit توثيق الإغلاق · `60` ملفاً `+2300/-1065` · `0` تعديل في `Core` أو الـ `22` Migration أو `NuGet` أو `installer.iss`).
- **المدة والتعقيد:** مكتملة آلياً (`2027-01-02` · Release Build `--no-incremental`: `0` تحذيرات / `0` أخطاء (`49.79s`) · `543/543` اختباراً ناجحاً مرتين متتاليتين (`1m 54s` / `1m 51s`) · `%LocalAppData%` مطابق SHA-256 `41/41`).
- **ملخص الـ Commits المنجزة:**
  - `D2.1` (`78f672b`) — `AppTheme.xaml`: إضافة 8 أيقونات متجهية `24×24 StreamGeometry` + `FontSizeKpiCompact` (`21`) + `HeaderDropdownMenuItemStyle` و`ToolbarDropdownMenuItemStyle` (RTL + WCAG AA) + إزالة `FontSize` الرقمي.
  - `D2.2` (`c6af108`) — `MainWindow`: إضافة `MainReportsPrintMenuItem` (`12` أمراً في `3` مجموعات مع `ToolTipService.ShowOnDisabled="True"`)، إزالة التكرار من `المزيد ▾`، وتقليص شريط إجراءات الشكوى إلى `3` أزرار صافية (`حفظ التغييرات`، `نسخ ملخص الشكوى`، `إعادة تحميل`).
  - `D2.3` (`c654015`) — `DashboardWindow`: إضافة `DashboardReportsPrintMenuItem` (`10` أوامر في `4` مجموعات)، ربط `ExportSelectedCasePdfMenuItem` بالتحديد مع Tooltip عند التعطيل، تنظيف `29` إيموجي و`46` `FontSize` رقمي، وإضافة `internal` STA ctor.
  - `D2.4` (`ec2aaa8`) — `AllCasesWindow` + `CaseDetailWindow`: إضافة `AllCasesReportsPrintMenuItem` (`4` أوامر) و`CaseDetailExportMenuItem` (`4` أوامر مع تعطيل قبل الحفظ)، وتنظيف جميع الإيموجي و`FontSize` الرقمي.
  - `D2.5` (`5ef44bf`) — `SettingsWindow`: تنظيف `22` إيموجي (بما فيها التبويبات الـ `4` وبادئات الرسائل)، طي أوامر صيانة SQLite اليدوية الثلاثة داخل `AdvancedSqliteCommandsExpander` (`IsExpanded="False"`)، وإضافة `internal` STA ctor.
  - `D2.6` (`ae943ea`) — الاتساق البصري وبقية النوافذ (`40` ملفاً): `ManageCategoriesWindow.xaml:261` (`ColorCodeToBrushConverter`)، إزالة الأحمر من `LoginWindow.xaml` (`CloseHeaderButton`)، توحيد `RecycleBinWindow` (`EmptyRecycleBinButton` → `DangerButtonStyle`)، ضبط `SubscriberProfileWindow` و`FlexibleReportBuilderWindow`، تفريغ نص الإصدار الثابت في `SplashScreen.xaml:33`، وتنظيف الإيموجي و`FontSize` الرقمي في بقية النوافذ الـ `19` و`ArabicConfirmDialog`/`LoadingService`/`NotificationService`/`DiagnosticWindow.xaml.cs` (`39` سطراً بوسوم عربية فصحى)، وإضافة `internal` STA ctors.
  - `D2.7` (`c779e84`) — تحديث الـ assertionـين المعتمدَين فقط (`Sprint28BUiTerminologyAndFormattingTests.cs:454` و`Sprint33MonthlyManagementReportsTests.cs:917-919`)، وإضافة `Phase5BatchDUiTests.cs` (`0` إيموجي خام، `0` `FontSize` رقمي، منع الأحمر عن الإغلاق/الإلغاء، كونستركتور `public` وحيد، واختبارات STA لـ `8` نوافذ)، مع حارس `WpfApplication.Current?.Shutdown()` في `LoginWindow.xaml.cs`.
- **قائمة التحقق:**
  - `[x]` **خطوة 1 (تصور فقط):** تقديم تصور تبسيط الواجهة وفصل كل وظائف الطباعة والتقارير والتصدير في قائمة مستقلة ← تمت الموافقة (`D1` / قرارات `D2`).
  - `[x]` **خطوة 2 (التنفيذ):** تقليل الزحام والأزرار المكررة، وتوحيد التصميم والألوان والمصطلحات (`ADR-01`) والتواريخ والرسائل، واجتياز `Phase5BatchDUiTests` و`543/543` × 2.
  - `[ ]` فحص يدوي على Windows على دقات `1366×768` و`1920×1080` ومقاييس `100%/125%/150%` DPI وسلامة RTL *(موثّق للمشغّل البشري — لم يُنفّذ بصرياً في جلسة آلية)*.

---

### الدفعة E — المرحلة 6: تدقيق الطباعة والتقارير وإغلاق `AUD-025`
- **الحجم:** متوسط (`6` Commits برمجية `408480e`..`f2ed6a3` + Commit توثيق الإغلاق · `0` تعديل في الـ `22` Migration أو `NuGet` أو `XAML` أو `packaging/installer.iss`).
- **المدة والتعقيد:** مكتملة آلياً (`2027-01-02` · Release Build `--no-incremental`: `0` تحذيرات / `0` أخطاء (`43.50s`) · `547/547` اختباراً ناجحاً مرتين متتاليتين (`1m 39s` / `1m 49s`) · `%LocalAppData%\CustomerIssuesManager` مطابق SHA-256 `39/39` · إغلاق `AUD-025` إلى `Fixed in E`).
- **ملخص الـ Commits المنجزة:**
  - `E1` (`408480e`) — توسيع `CaseService.GetCaseByIdAsync` (`.AsNoTracking().AsSplitQuery()` + `CaseActions`/`MeterFaults`/`MeterReadingError`/`MeterTampering`/`SubscriberTransfer`) و`CaseExportService.GetCasesForExportAsync` (`BusinessActivity`/`MeterCode`)، إضافة `CaseMeterFaultCalculator.ComputeFaultDaysSafe` (`AUD-011`)، وإنشاء `internal static CaseV2ExportFormatter`.
  - `E2` (`93a0cda`) — تغطية حقول `v2.0` و`CaseActions` شرطياً (مع `!IsDeleted` والحفاظ على بساطة سجلات `v1.x`) في `WordExportService`، إضافة `8` placeholders جديدة (`20 → 28`) في `WordTemplateService`، إضافة صف `"غير محدد التاريخ"` لشرائح العمر في `WordExportService` و`MonthlyManagementReportService` (Word/Excel)، وتحديث ملخص `CaseDossierExportService`.
  - `E3` (`6bd576b`, `f2ed6a3`) — توسيع Excel القياسي وKPI وSAX Streaming وCSV من `21` إلى `25` عموداً (`V..Y`: `نوع المشترك`، `النشاط التجاري`، `رقم العداد`، `كود العداد`) مع حماية OWASP 6-trigger وصف `"غير محدد التاريخ"` في KPI، وتحديث التقرير النصي و`ComplaintSummaryFormatter`، وتوحيد أسماء أوراق تقرير العمر مع `ADR-01`.
  - `E4` (`2706632`) — تغطية حقول `v2.0` و`CaseActions` شرطياً في `PrintService.BuildCaseReportDocument` و`PdfReportService.BuildSingleCaseDocument` (التزاماً بـ `ADR-05` دون تقارير PDF جديدة ودون `ShowEntire` على الجداول متعددة الصفحات)، وتوحيد بقايا مصطلحات `ADR-01` في الطباعة وPDF.
  - `E5` (`5be7bbd`) — إضافة `Phase6BatchEReportsCoverageTests.cs` (`4` اختبارات شاملة تغطي سجلات `v1.x` و`v2.0`، `!IsDeleted`، انحراف الساعة، `OpenXmlValidator == 0`، OWASP 6-trigger، تعدد صفحات PDF، وSTA RTL `FlowDocument`).
  - `E6` — إغلاق `AUD-025` وتحديث `docs/PRE_V2_AUDIT_REPORT.md` و`REVIEW_PROGRESS.md` و`docs/PRE_V2_STABILIZATION_PLAN.md`.
- **جدول تغطية الطباعة والتقارير المعتمد (بعد إغلاق `AUD-025`):**

| المخرج / الخدمة | نوع المشترك والنشاط | المديونية | رقم وكود العداد | آخر قراءة وتاريخها | أعطال العداد (`1:N`) | خطأ القراءة (`1:0..1`) | العبث بالعداد (`1:0..1`) | نقل المشترك (`1:0..1`) | `CaseActions` (`!IsDeleted`) | OOXML / OWASP / RTL |
| :--- | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: | :---: |
| **بطاقة الشكوى Word (`.docx`)** | ✅ شرطي | ✅ | ✅ شرطي | ✅ | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ `OpenXmlValidator == 0` + RTL |
| **قوالب خطابات Word (`.docx`)** | ✅ (`28` متغيراً) | ✅ | ✅ | ✅ | ✅ ملخص | ✅ ملخص | ✅ ملخص | ✅ ملخص | ➖ غير مطلوب للخطابات | ✅ `OpenXmlValidator == 0` + RTL |
| **ملف الشكوى الشامل (Dossier `.zip`)** | ✅ Word + Manifest | ✅ | ✅ Word + Manifest | ✅ | ✅ عبر Word | ✅ عبر Word | ✅ عبر Word | ✅ عبر Word | ✅ Word + عداد Manifest | ✅ حجب ملفات حساسة + OWASP |
| **Excel القياسي + KPI + SAX + CSV** | ✅ (`V..W`) | ✅ | ✅ (`X..Y`) | ✅ | ➖ بالتقرير المرن | ➖ بالتقرير المرن | ➖ بالتقرير المرن | ➖ بالتقرير المرن | ➖ بالتقرير المرن | ✅ 25 عموداً + OWASP 6-trigger + SAX `0` أخطاء |
| **تقرير Excel المرن (`.xlsx` + SAX)** | ✅ كامل | ✅ | ✅ كامل | ✅ | ✅ ملخص + ورقة | ✅ كامل | ✅ كامل | ✅ كامل | ✅ ورقة مستقلة | ✅ OWASP 6-trigger + SAX `0` أخطاء |
| **الملخص الإداري Word والتقرير الشهري** | ➖ مجمّع | ✅ | ➖ مجمّع | ➖ مجمّع | ➖ مجمّع | ➖ مجمّع | ➖ مجمّع | ➖ مجمّع | ✅ عداد شهري | ✅ صف `غير محدد التاريخ` + `OpenXmlValidator == 0` |
| **الطباعة المباشرة (`PrintService`)** | ✅ شرطي | ✅ | ✅ شرطي | ✅ | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ RTL `FlowDocument` + `ADR-01` |
| **بطاقة الشكوى PDF (`PdfReportService`)** | ✅ شرطي | ✅ | ✅ شرطي | ✅ | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ خط `Cairo` + تعدد صفحات بدون `ShowEntire` |
| **التقرير النصي وملخص النسخ السريع** | ✅ شرطي | ✅ | ✅ شرطي | ✅ (النصي) | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ شرطي | ✅ `yyyy/MM/dd` + توافق `v1.x` |
| **سجل التدقيق CSV (`AuditLogDiffHelper`)** | ✅ فروق JSON | ✅ | ✅ فروق JSON | ✅ | ✅ فروق JSON | ✅ فروق JSON | ✅ فروق JSON | ✅ فروق JSON | ✅ فروق JSON | ✅ OWASP 6-trigger + حجب كلمات المرور |

  *(مستبعد كلياً من كل المخارج لأسباب أمنية/داخلية: `PasswordHash`، `MustChangePassword`، `FailedLoginAttempts`، `LockoutEndUtc`، `RowVersion`، `NormalizedSearchText`، `NormalizedSubscriberDigits`، المحذوف مؤقتاً `IsDeleted = true`، وملفات `settings.json` / `portable.mode` / `*.db*`.)*

- **قائمة التحقق:**
  - `[x]` إعداد جدول التغطية الكامل (كل حقل × كل مخرج) مع توضيح سبب أي استبعاد وحظر البيانات السرية.
  - `[x]` إضافة الحقول الناقصة المعتمدة (`AUD-025`) وتطابق المسميات والقيم مع الواجهة (`ADR-01` و`ADR-05`).
  - `[x]` التحقق من تطابق أرقام التقارير والإحصائيات وشرائح العمر (بما فيها `غير محدد التاريخ`).
  - `[x]` اختبار آلي شامل بسجلات قديمة وجديدة، حقول فارغة، نصوص طويلة، أعداد كبيرة (SAX)، وصفحات متعددة (`OpenXmlValidator == 0` + حماية OWASP 6-trigger + `547/547` × 2).
  - `[ ]` فحص بصري يدوي في Microsoft Word وMicrosoft Excel وعارض PDF والطباعة الفعلية على Windows *(موثّق للمشغّل البشري — لم يُنفّذ بصرياً في جلسة آلية)*.

---

### الدفعة F — المرحلة 7 (اختبار الواجهة) + التقرير النهائي + المرحلة 8 (`ROADMAP_V3.md`)
- **الحجم:** متوسط.
- **المدة والتعقيد:** 1–2 جلسة (2–3 ساعات + فحص يدوي) · تعقيد **منخفض – متوسط**.
- **قائمة التحقق:**
  - `[x]` **المرحلة 7 (الموجة `F1` — مكتملة آلياً `2027-01-02`):** تغطية STA كاملة (`38/38` نافذة/حوار و`11/11` لوحة بدون `Application.Current`)، تحقق DI (`24/24` نافذة مسجّلة بكونستركتور `public` وحيد)، `0` ثغرات NuGet، `22` Migration بدون فروق أو `PendingModelChanges`، عزل `Core` (`0 System.Windows.*` و`0 Thread.Sleep` في `BackupService*.cs`)، سلامة `packaging/installer.iss` بايتياً، نظافة مساحة العمل، **`550/550`** اختبار `Release` ناجح مرتين متتاليتين (`0` تحذيرات / `0` أخطاء)، و`%LocalAppData%\CustomerIssuesManager` مطابق SHA-256 (`37/37`). *(الـ Commits: `066cae3`, `cb072a5`, `f74e837`, `dd22054`.)*
  - `[x]` **التقرير النهائي:** [docs/PRE_V2_FINAL_REPORT.md](file:///c:/Projects/cust_c/docs/PRE_V2_FINAL_REPORT.md) (ملخص المراحل 1–7 ونطاقات الـ Commits وتطور الاختبارات `495 → 550`، مصفوفة إغلاق الملاحظات الـ `40`، نتائج كل البوابات الآلية، وقائمة الفحص اليدوي الموحّدة على Windows).
  - `[x]` **الفحص اليدوي على Windows للمشغّل البشري:** مكتمل ومغلق قبل دمج `stabilize/pre-v2.0-review` و`feature/v2-correspondence-scan-and-nav` في `main` (`71ec61f`) وبدء `Sprint 40`.
  - `[x]` **المرحلة 8 (الموجة `F2` — مكتملة `2027-01-02` · توثيق فقط):** إنشاء [docs/ROADMAP_V3.md](file:///c:/Projects/cust_c/docs/ROADMAP_V3.md) (`cf4578b`) شاملاً مرشّحات `v2.x`، مرشّحات `v3.0` (`AUD-005` بخطة فحص اليتامى والرجوع الآمن، وتوسعات قطاع الغاز الاختيارية، وترقيات الأداء المشروطة بـ `ADR-07`)، البنود المؤجّلة دائماً (`Locked Out-of-Scope`)، وقائمة انتقال `Sprint 40` المستقلة — **بدون أي تنفيذ برمجي** (`0` تعديلات على الكود أو الـ `22` Migration أو `packaging/installer.iss`؛ خط أساس الاختبارات الموثّق من `dbb7066`: `550/550` × 2).
  - `[x]` **بوابة الإغلاق والدمج في `main` (`71ec61f`):** مكتملة قبل تفريع `release/v2.0.0-packaging` (`Sprint 40` — **`23` Migration**، **`566/566` اختباراً**).
  - `[x]` **`Sprint 40` (`release/v2.0.0-packaging` — تغليف `v2.0.0` مُتحقّق آلياً):** ترقية الإصدار `2.0.0`، توحيد `AppNameArabic` إلى «نظام إدارة شكاوى العملاء» بـ `EF BB BF + CRLF`، إعادة توليد دليل المستخدم `19` صفحة (`OpenXmlValidator == 0`)، حذف أدلة `v1.3.0` القديمة، تحديث اختبارات التغليف + `Sprint40ReleaseV200PackagingTests` (**`569/569` اختباراً × 2**، `0` تحذيرات/أخطاء، `%LocalAppData%` مطابق SHA-256 `33/33` · `8C7D27E0EB2C54A8352E3ED099EC767B88232BEDA71F020F3882C4E381CC8763`)، وبناء `Setup.exe` و`portable.zip` و`SHA256SUMS.txt` و`release-notes-v2.0.0.md`. **معلّق على:** فحص المثبّت/الترقية الموضعية اليدوي على Windows، المراجعة النهائية والدمج في `main`، وسم `v2.0.0`، والنشر على GitHub Releases.

---

### الاستثناء الصريح ما قبل `Sprint 40` — الفرع `feature/v2-correspondence-scan-and-nav` (مبني على `stabilize/pre-v2.0-review` عند `2b082da`)
- **النطاق المعتمد:** تعديلان محددان قبل الانتقال إلى `Sprint 40` عبر موجتين منفصلتين (`G1` Core + `Migration #23` ← `G2` WPF فقط) مع إبقاء `stabilize/pre-v2.0-review` و`main` غير ممسوسين والـ `22` Migration السابقة غير ممسوسة.
- **قائمة التحقق:**
  - `[x]` **الموجة `G1` (`Core` + `Migration #23` + الاختبارات — مكتملة `2027-01-02`):**
    - `G1.1` (`c8233e3`): إضافة `Attachment.CorrespondenceId` (`int?`) وخاصيتي التنقل (`Attachment.Correspondence` و`Correspondence.Attachments`) ومساعدات العرض الدفاعية (`!Correspondence.IsDeleted`) مع `DeleteBehavior.SetNull` وفهرس `IX_Attachments_CorrespondenceId` وتوليد **`Migration #23`** (`20270102153347_AddCorrespondenceAttachmentLink` بإصدار `EF Core 10.0.16`، `HasPendingModelChanges() == false`، وبقاء الـ `22` Migration السابقة دون أي تعديل، بدون إضافة `IsDeleted` إلى `Attachments`).
    - `G1.2` (`dbe6e30`): توسيع `FileManagerService` (`.tif`/`.tiff` كـ `"صورة"` + `IsSupportedCorrespondenceScanExtension` + `SaveBytesToCaseFolderAsync` الذري في نفس `Case_<id>` مع منع Path Traversal وتنظيف `.tmp`)، وتوسيع `CaseService` (`GetCaseByIdAsync` بـ `AsNoTrackingWithIdentityResolution().AsSplitQuery()`، التحقق الصارم من نفس الشكوى وعدم الحذف المؤقت في `AddAttachmentAsync`، `LinkAttachmentToCorrespondenceAsync`، `UnlinkAttachmentFromCorrespondenceAsync`، `AddCorrespondenceAttachmentFromBytesAsync` مع تنظيف الملف اليتيم، فك الارتباط الآلي في `MoveAttachmentToCaseAsync`)، وتوسيع `CorrespondenceService` (`Include(Attachments)` + `GetCorrespondenceByIdAsync` + `GetCorrespondenceAttachmentsAsync` + تعبئة `PendingCorrespondenceItem.AttachmentsCount`/`HasAttachments` استعداداً لـ `G2`)، وإضافة تسميات عربية في `AuditLogDiffHelper`.
    - `G1.3` (`f60c662`): ربط الخطاب المولّد في `WordTemplateService` آلياً بالمراسلة المسجّلة دون كسر `AUD-018`، وتصفير `CorrespondenceId` للمرفقات المتتبَّعة في `RecycleBinService` (`PermanentDeleteCorrespondenceAsync`/`EmptyRecycleBinAsync`) بالتوازي مع `ON DELETE SET NULL`، وإضافة العمود 15 (`O`: `"المرفقات المرتبطة"`) بحماية OWASP و`AutoFilter` في `CaseDossierExportService`.
    - `G1.4` (`090b7a4`): إضافة `CorrespondenceAttachmentLinkTests.cs` (`7` اختبارات شاملة) وتحديث تأكيدات عدد الـ Migrations (`22 → 23`) في الـ `18` ملف اختبار المتأثرة فقط (مع حراسة إثبات سلامة الـ `22` Migration السابقة في `Phase7FinalStabilizationTests`).
    - `G1.5`: توثيق الإغلاق وبوابة التحقق النهائية — Release Build `--no-incremental`: **`0` تحذيرات / `0` أخطاء** (`1m 10s`) · الاختبارات: **`557/557` ناجح مرتين متتاليتين** (`2m 03s` / `1m 40s`) · `%LocalAppData%\CustomerIssuesManager` مطابق SHA-256 (`37/37`) · `0` تعديلات على WPF أو `installer.iss` أو الـ `22` Migration السابقة.
  - `[x]` **الموجة `G2` (واجهة WPF فقط للتعديلين 1 و2 + خيار ب في `DashboardWindow` — مكتملة آلياً `2027-01-02`):**
    - `G2.1` (`e11d502`): إضافة `AttachmentImageHelper.EncodeBitmapSourceToPngBytes` و`CorrespondenceAttachmentSyncHelper` (نسخ مباشر للملفات المختارة من القرص عبر `CopyFileToCaseFolderAsync` + `AddAttachmentAsync` مع تنظيف الملف المنسوخ عند فشل DB، واستخدام بايتات PNG للصور الملصقة عبر `AddCorrespondenceAttachmentFromBytesAsync`، وفتح موحّد لصفحة واحدة أو قائمة متعددة الصفحات).
    - `G2.2` (`f5d2781`): قسم **«الأصل الورقي للمراسلة (صور / PDF)»** في `CorrespondenceDialog` (إرفاق متعدد الصفحات، لصق صورة `Ctrl+V` الذكي، ربط مرفق قائم، فك ارتباط دون حذف، معاينة قبل الحفظ مع تنظيف `StagingRootDirectory` في `OnClosed`، مسودة بالذاكرة وحارس `ArabicConfirmDialog` عند الإلغاء، وتعطيل واضح عند `caseId == null`) دون تغيير الكونستركتور العام لـ DI.
    - `G2.3` (`02e0573`): عمود **«الأصل الورقي»** (أيقونة متجهية `IconAttachGeometry` + عداد) وزر فتح سريع في `CaseCorrespondencesPanel`، وعمود **«المراسلة المرتبطة»** (`LinkedCorrespondenceDisplay`) وبندا قائمة سياقية (**«ربط بمراسلة»** و**«فك ارتباط عن المراسلة»** بتأكيد `ArabicConfirmDialog`) في `CaseAttachmentsPanel`، وتحديث فوري للوحتين في `MainWindow`.
    - `G2.4` (`97f55de`): مطابقة بصرية ووظيفية كاملة في `CaseDetailWindow` (مع ضبط `HasChildChanges = true` وتحديث اللوحتين فوراً — `AUD-035`) وعمود مضغوط + زر فتح الأصل الورقي في `PendingCorrespondencesWindow` (بحل آمن لـ `IFileManagerService` دون كسر اختبارات STA).
    - `G2.5` (`48a8624`): استبدال زر الخروج في الشريط العلوي لـ `MainWindow` بزر **«العودة للوحة التحكم»** (إزالة التكرار من `المزيد ▾` وإعادة تنشيط `DashboardWindow` المفتوحة مع تعيين `app.MainWindow = dashboard` قبل إغلاق `MainWindow`)، نقل `ExitMenuItem` المحايد إلى أسفل `المزيد ▾` خلف `<Separator/>`، وإضافة `DashboardExitMenuItem` المحايد في أسفل `المزيد ▾` في `DashboardWindow` (**الخيار ب**).
    - `G2.6` (`217c1f1`, `08084e1`): إضافة `WaveG2WpfTests.cs` (`4` اختبارات STA/سلوكية تغطي المسودة، `null caseId`، النسخ المباشر واللصق والربط وفك الربط وتنظيف الفشل، جميع اللوحات/النوافذ، وتكافؤ التنقل والخروج بلا تكرار وبلا أحمر) وتحديث تأكيد عدد عناصر القائمة السياقية في `Sprint29BMainWindowRefactorTests.cs` (`5 → 7`).
    - `G2.7`: تحديث الوثائق وبوابة التحقق النهائية — Release Build `--no-incremental`: **`0` تحذيرات / `0` أخطاء** (`42.91s`) · الاختبارات: **`561/561` ناجح مرتين متتاليتين** (`2m 06s` / `1m 39s`) · `%LocalAppData%\CustomerIssuesManager` مطابق SHA-256 (`37/37` · `461FDAF8667BECD8D03DA92D692AFCDDFC2BAE6FE7FA92A5AA7D3621027D134D`) · **`0` تعديلات على `Core/` أو الـ `23` Migration أو `NuGet` أو `installer.iss`** · بانتظار الفحص اليدوي على Windows قبل أي Merge.
  - `[x]` **الموجة `G3` (تعديل وصف المرفق — صفر Migrations · `Core` + `WPF` + اختبارات — مكتملة آلياً `2027-01-02`):**
    - `G3.1` (`b87cac8`): إضافة `ICaseService.UpdateAttachmentDescriptionAsync` و`CaseService.MaxAttachmentDescriptionLength = 500` وقفل `CaseDatabaseLocks.AttachmentOperationLocks` مع التنظيف (`Trim()` وتوحيد الفارغ إلى `null`) وتجاهل الكتابة عند التطابق (`0` قيد `AuditLog` زائد) ورفض المرفق غير الموجود أو التابع لشكوى محذوفة مؤقتاً وتسجيل `AuditLog` (`ActionType = "تعديل وصف مرفق"`) مع تسميات `AuditLogDiffHelper` وتحديث `NormalizedSearchText` تلقائياً + اختبارات `Core` في `WaveG3AttachmentDescriptionTests.cs`.
    - `G3.2` (`e2b7c53`): تحويل وصف المرفق في `AttachmentDetailsWindow` إلى حقل قابل للتعديل مع زر **«حفظ الوصف»** (`IconSaveGeometry`، `Ctrl+S`، تفعيل فقط عند التغيير الفعلي، حارس إغلاق `ArabicConfirmDialog`، وضع العرض فقط عند غياب `ICaseService`، وبقاء كونستركتور `public` وحيد)، وإضافة خيار **«تعديل الوصف»** في القائمة السياقية لـ `CaseAttachmentsPanel` و`CaseDetailWindow` وتحديث الجدول فوراً مع `HasChildChanges = true` (`AUD-035`) من جميع نقاط الدخول.
    - `G3.3` (`37621cb`): إضافة اختبارات STA/WPF في `WaveG3AttachmentDescriptionTests.cs` وتحديث تأكيد عدد عناصر `ContextMenu` في `Sprint29BMainWindowRefactorTests.cs` (`7 → 8`).
    - `G3.4`: تحديث الوثائق وبوابة التحقق النهائية — Release Build `--no-incremental`: **`0` تحذيرات / `0` أخطاء** (`55.48s`) · الاختبارات: **`566/566` ناجح مرتين متتاليتين** (`2m 21s` / `1m 51s`) · `%LocalAppData%\CustomerIssuesManager` مطابق SHA-256 (`35/35` · `A037F703DB9D634FAEBA0EA7EEA1E54D467624B75DF8CA28B9916D3AB77DE282`) · **`0` تعديلات على الـ `23` Migration أو `NuGet` أو `installer.iss` أو `DashboardWindow`** · توقف كامل عند بوابة نهاية `G3` بانتظار الفحص اليدوي على Windows قبل أي Merge.

---

## 3. قواعد تحديث هذا الملف
- عند بدء أي دفعة، غيّر حالتها من `[ ]` إلى `[~]` (قيد التنفيذ).
- عند إغلاق بوابة التحقق الخاصة بالدفعة، غيّر حالتها إلى `[x]` مع تسجيل التاريخ وعدد الاختبارات الناجحة.