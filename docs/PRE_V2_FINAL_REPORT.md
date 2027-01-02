# التقرير النهائي لجولة الاستقرار قبل الإصدار `v2.0.0` (`docs/PRE_V2_FINAL_REPORT.md`)

- **الفرع:** `stabilize/pre-v2.0-review` (متفرّع من `main` بعد دمج Sprint 39 عند `42856ae` / خط الأساس `f8d9a23`)
- **آخر Commit قبل هذا التقرير:** `f74e837` (`F1.3` — `Phase7FinalStabilizationTests`)
- **التاريخ:** `2027-01-02`
- **الحالة:** **تم إغلاق بوابة الفحص اليدوي على Windows ودمج فرعي الاستقرار والميزات (`G1`–`G3`، `23` Migration، `566/566` اختباراً) في `main` عند `71ec61f`؛ و`Sprint 40` (`release/v2.0.0-packaging`) مُغلّف ومُتحقّق آلياً وبانتظار الفحص اليدوي النهائي للمثبّت والترقية الموضعية والدمج والوسم والنشر على GitHub Releases (لم يُنشر بعد).**
- **القاعدة الحاكمة:** حافظت المراحل 1–8 على `22` Migration مقفولة؛ وبعد ذلك نُفِّذ استثناء صريح قبل `Sprint 40` على الفرع `feature/v2-correspondence-scan-and-nav` (`G1` + `G2` + `G3`) أضاف **`Migration #23`** (`20270102153347_AddCorrespondenceAttachmentLink`، `DeleteBehavior.SetNull`، `HasPendingModelChanges() == false`) وواجهة الأصل الورقي وإعادة ترتيب التنقل/الخروج وتعديل وصف المرفق دون تعديل أي من الـ `22` Migration السابقة أو مكتبات `NuGet`. ثم رُقّي الإصدار في `Sprint 40` (`release/v2.0.0-packaging`) إلى **`2.0.0`** مع توحيد `AppNameArabic` إلى **«نظام إدارة شكاوى العملاء»** وبقاء `23` Migration دون أي تعديل.
- **آخر تحديث (`Sprint 40` — `release/v2.0.0-packaging`):** `dotnet build -c Release --no-incremental` (`0` تحذيرات/`0` أخطاء، `51.57s`)، **`569/569` اختباراً ناجحاً مرتين متتاليتين** (`1m 38s` / `1m 38s`)، `%LocalAppData%\CustomerIssuesManager` مطابق SHA-256 (`33/33` · `8C7D27E0EB2C54A8352E3ED099EC767B88232BEDA71F020F3882C4E381CC8763`)، `UserGuide-v2.0.0.docx` (`OpenXmlValidator == 0`) و`.pdf` (`19` صفحة)، حذف أدلة `v1.3.0` القديمة، تحديث `installer.iss` (`EF BB BF + CRLF`)، و`packaging/build-release.ps1` لإنتاج `Setup.exe` و`portable.zip` و`UserGuide-v2.0.0.pdf` و`SHA256SUMS.txt` و`release-notes-v2.0.0.md`.

---

## 1. ملخص الإنجاز عبر المراحل 1–7

| المرحلة / الدفعة | النطاق المنجز | نطاق الـ Commits | تطور الاختبارات (`Release`) | الحالة |
| :--- | :--- | :--- | :---: | :---: |
| **خط الأساس** | ما بعد Sprint 39 (مقرّر من `main`) | `f8d9a23` | `495/495` *(وظهر فشل متقطع في Run 2/3 موثّق بـ `AUD-001`/`AUD-002`)* | مرجعي |
| **الدفعة A** *(المرحلتان 1 و2)* | حصر `365/365` ملفاً (`152,712` سطراً) + مراجعة عميقة ملفاً بملف + جولة ثانية + تقرير `docs/PRE_V2_AUDIT_REPORT.md` (`40` ملاحظة `AUD-001`–`AUD-040`) | `fef3928`..`d92e355` *(وفرز `3f7f6a2`)* | `495` | `[x]` مكتملة |
| **الدفعة B — الموجة `B1`** *(المرحلة 3)* | إصلاح جميع الملاحظات الحرجة والعالية (`1 Critical + 6 High`: `AUD-009`, `AUD-001`, `AUD-002`, `AUD-010`, `AUD-011`, `AUD-012`, `AUD-013`) | `dc767f5`..`7e8b374` *(وتحديث `e935d0e`)* | `495 → 506` (`× 2`) | `[x]` مكتملة |
| **الدفعة B — الموجة `B2`** *(المرحلة 3)* | إصلاح `Core` المتوسط/المنخفض + حراسة `AUD-005` + عزل `FileManagerServiceTests` (`13` كاملة + `3` Core) | `d98aa89`..`779f495` *(وتحديث `f166c5c`)* | `506 → 522` (`× 2`) | `[x]` مكتملة |
| **الدفعة B — الموجة `B3`** *(المرحلة 3)* | إصلاح `WPF` و`scripts/` المتوسط/المنخفض + ذيول `AUD-015`/`AUD-019`/`AUD-021` + `DiagnosticWindow` + `AUD-006` (`ADR-01`) + `AUD-040` | `762ef59`..`e24cadf` *(وتحديث `af8db00`)* | `522 → 539` (`× 2`) | `[x]` مكتملة |
| **الدفعة C** *(المرحلة 4)* | تنظيف وإعادة هيكلة بدون تغيير سلوك: حذف `ss.ico`، توحيد `FindParent<T>` و`ClipboardHelper`، وتقسيم أضخم `10` ملفات (`5 Core + 5 WPF`) إلى `36` ملف `partial` | `2ef8246`..`5af8909` *(وتحديث `b3441ae`)* | `539 → 539` (`× 2`) | `[x]` مكتملة |
| **الدفعة D** *(المرحلة 5)* | تبسيط الواجهة + فصل قوائم الطباعة والتقارير المستقلة (`MainWindow`/`DashboardWindow`/`AllCasesWindow`/`CaseDetailWindow`) + تنظيف الإيموجي و`FontSize` الرقمي + طي أوامر SQLite + `Phase5BatchDUiTests` | `78f672b`..`c779e84` *(وتحديث `a262a82`)* | `539 → 543` (`× 2`) | `[x]` مكتملة آلياً* |
| **الدفعة E** *(المرحلة 6)* | تدقيق الطباعة والتقارير وجدول التغطية (`10` مخارج) + إغلاق `AUD-025` (حقول `v2.0` و`CaseActions` شرطياً، `28` متغير Word، `25` عمود Excel/SAX/CSV، `OWASP 6-trigger`، `OpenXmlValidator == 0`) + `Phase6BatchEReportsCoverageTests` | `408480e`..`f2ed6a3` *(وتحديث `df90d5b`)* | `543 → 547` (`× 2`) | `[x]` مكتملة آلياً* |
| **الدفعة F — الموجة `F1`** *(المرحلة 7)* | تغطية STA كاملة لكل نوافذ/حوارات ولوحات WPF (`+25` نافذة/حوار و`+3` لوحات مستقلة → **`38/38` نافذة/حوار و`11/11` لوحة**) + بوابات الجاهزية الآلية + هذا التقرير | `066cae3`..`f74e837` *(+ `F1.4`–`F1.5`)* | `547 → 550` (`× 2`) | `[x]` مكتملة آلياً* |

*\* بانتظار الفحص اليدوي البصري/الطباعي الموحّد على Windows (القسم 4 أدناه).*

---

## 2. مصفوفة إغلاق الملاحظات الـ `40` (`AUD-001`–`AUD-040`)

**التوزيع النهائي (الإجمالي = `40` دون أي تكرار عدّ):**
- **`Fixed in B1`:** **`7`** (`1 Critical` + `6 High`)
- **`Fixed in B2`:** **`13`** (`Core` Medium/Low)
- **`Fixed in B2 (Core) + B3 (WPF)`:** **`3`** (`AUD-015`, `AUD-019`, `AUD-021`)
- **`Fixed in B3`:** **`15`** *(منها `AUD-034` مؤكدة ومحمية باختبار تراجع)*
- **`Fixed in E`:** **`1`** (`AUD-025`)
- **`Service-Guarded in B2` (تصلّب قيود FK في المخطط مؤجل لـ `v3.0`):** **`1`** (`AUD-005`)

| المعرّف | الخطورة | الحالة النهائية | الـ Commit / المرجع | ملخص المعالجة |
| :---: | :---: | :--- | :--- | :--- |
| `AUD-001` | High | **`Fixed in B1`** | `7526970` | إضافة `busy_timeout` وretry وحياد تجمّعات SQLite في `BackupService`/`LegacyDataMigrationService` |
| `AUD-002` | High | **`Fixed in B1`** | `51b0771` | إزالة سباق `Progress<T>` مع `cts.Dispose()` في اختبارات التصدير |
| `AUD-003` | Medium | **`Fixed in B2`** | `d98aa89` | الحفاظ على جذور الأقراص (`E:\`) ومسارات UNC في `DatabasePathResolver.NormalizeDirectory` |
| `AUD-004` | Medium | **`Fixed in B2`** | `d98aa89` | استخدام `Path.IsPathFullyQualified` وحراس `:memory:` والمسارات التالفة |
| `AUD-005` | Medium | **`Service-Guarded in B2` (مؤجل لـ `v3.0`)** | `26e6ad5` | اختبارات حواجز الخدمة لمنع الحذف المتسلسل؛ تأجيل تحويل الـ 4 FKs إلى `Restrict` لـ `v3.0` (بقاء الـ 22 Migration مقفولة) |
| `AUD-006` | Medium | **`Fixed in B3` (+ ملاحظة `Sprint 40`)** | `e6ed5e5`, `e24cadf` | توحيد `ADR-01` بالعربية الفصحى (`yyyy/MM/dd`، `«إعادة تحميل»`)؛ `packaging/installer.iss:29` متروك لقرار Sprint 40 |
| `AUD-007` | Medium | **`Fixed in B2`** | `8d61784` | `ValueConverter` دفاعي لعمود `LastMeterReading` (`0` تغييرات نموذج معلّقة) |
| `AUD-008` | Low | **`Fixed in B2`** | `8d61784` | إصلاح دوال الوقت في النماذج لتكون حتمية وآمنة مع `Utc`/`Local` |
| `AUD-009` | Critical | **`Fixed in B1`** | `dc767f5` | منع تداخل `CustomAttachmentsFolder` مع `DataRootPath` وفشل الاستعادة عبر الأقراص |
| `AUD-010` | High | **`Fixed in B1`** | `489985a` | تغليف `CaseService.UpdateCaseAsync` وحل المشترك داخل معاملة ذرية واحدة |
| `AUD-011` | High | **`Fixed in B1`** | `8eb4594` | حماية `CaseMeterFaultService.MapToDto` من انحراف ساعة النظام (0 أيام بدلاً من استثناء) |
| `AUD-012` | High | **`Fixed in B1`** | `4f38346`, `7e8b374` | `PRAGMA journal_mode=DELETE` للنسخ الاحتياطية وتحقق آمن على المجلدات للقراءة فقط |
| `AUD-013` | High | **`Fixed in B1`** | `bae4305` | فرض صلاحية `Admin` على التصدير والتحقق الصارم عند الاستيراد وأقفال الخيوط في `SettingsService` |
| `AUD-014` | Medium | **`Fixed in B2`** | `ecdd14e` | تنقيح `v1$PBKDF2-SHA256$` وحجب `portable.mode` وإضافة الجداول التسعة في حزمة الدعم |
| `AUD-015` | Medium | **`Fixed in B2 + B3`** | `80fc403`, `779f495`, `3865247` | توحيد عدّاد «الشهر الحالي» وفلتر السنة على التاريخ الفعلي `ReceivedDate ?? CreatedDate` |
| `AUD-016` | Medium | **`Fixed in B2`** | `47bb834` | إتاحة إلغاء إسناد منفّذ الإجراء وحفظ `originalStoredValue` للتواريخ القديمة |
| `AUD-017` | Medium | **`Fixed in B2`** | `00ba7f6` | إضافة `DebtAmount` لكتالوج التقرير المرن ومعالجة `0001-01-01` وبحث النقل |
| `AUD-018` | Medium | **`Fixed in B2`** | `b34cbfc` | تنظيف الملفات اليتيمة وإرجاع تحذير جزئي عند فشل إرفاق خطاب Word |
| `AUD-019` | Medium | **`Fixed in B2 + B3`** | `420ed7a`, `762ef59` | تصفية المراسلات المحذوفة مؤقتاً (`!IsDeleted`) في Word وPDF وDossier و`PrintService` |
| `AUD-020` | Medium | **`Fixed in B2`** | `f1fed40` | استبدال `COUNTIF` بـ `SUMPRODUCT` لضبط التسميات التي تحوي `*`/`?`/`~`/`<`/`>` |
| `AUD-021` | Medium | **`Fixed in B2 + B3`** | `f1fed40`, `3865247` | إضافة صف/راية `"غير محدد التاريخ"` لشرائح العمر في Excel وPDF والطباعة ولوحة التحكم |
| `AUD-022` | Medium | **`Fixed in B2`** | `225178d` | زيادة `Case.RowVersion` عند ربط/فصل المشترك وأقفال التحقق في `Customer` |
| `AUD-023` | Medium | **`Fixed in B2`** | `c566b08` | ثوابت التحقق وتكافؤ البحث وإسناد تدقيق `"النظام"` في خدمات `Core` |
| `AUD-024` | Medium | **`Fixed in B2`** | `352d9f3` | كتابة ذرية عبر `.tmp` لترحيل المرفقات وCSV التدقيق وحراسة المجلدات المتداخلة |
| `AUD-025` | Medium | **`Fixed in E`** | `408480e`..`f2ed6a3` | تغطية حقول `v2.0` و`CaseActions` عبر كل المخارج العشرة (`OpenXmlValidator == 0`، `OWASP 6-trigger`) |
| `AUD-026` | Medium | **`Fixed in B2`** | `375929c` | حارس `Admin` وتسجيل تدقيق وتفادي deadlock في `AuthService.ClearLoginLockout` |
| `AUD-027` | Medium | **`Fixed in B3`** | `6c1f709` | تحصين `SwitchUserAsync` والخروج القسري واستعادة `ShutdownMode` وحارس الاستعادة |
| `AUD-028` | Medium | **`Fixed in B3`** | `181b3f5` | تحميل وتنظيف `RelatedCasesPanel` عند التحديد الطبيعي في `MainWindow` |
| `AUD-029` | Medium | **`Fixed in B3`** | `60ebb89` | حماية معالجات `async void` وفك اشتراك `_timer.Tick` والتخلص الآمن من `_caseDataLoadLock` |
| `AUD-030` | Medium | **`Fixed in B3`** | `b0e491d` | حفظ تبويب `6` قبل الإغلاق/التنقل في `CaseDetailWindow` و`MainWindow` وتصفية `Ctrl+Up/Down` |
| `AUD-031` | Medium | **`Fixed in B3`** | `40b6155` | حراسة `async void` وتمرير `originalStoredValue` وحالة التعديل غير المحفوظ في اللوحات الـ 5 |
| `AUD-032` | Medium | **`Fixed in B3`** | `41f12a5` | حماية `RefreshCategoriesAsync` بحارس `_isLoading` وفحص `DataGridRow` في النقر المزدوج |
| `AUD-033` | Medium | **`Fixed in B3`** | `3a54818` | إبقاء مسار المرفقات الافتراضي فارغاً (الوضع المحمول) والتحقق قبل الحفظ مع rollback |
| `AUD-034` | Low | **`Verified / Guarded in B3`** | `eb7480a` | التأكد من وجود `InProgressProgressBar.Value = 0;` (من `60c86f8`) وتثبيتها باختبار تراجع |
| `AUD-035` | Medium | **`Fixed in B3`** | `0c83650` | تحديث `AllCasesWindow` عند `HasChildChanges`، اشتراك `SessionChanged`، وتنظيف `CTS` |
| `AUD-036` | Low | **`Fixed in B3`** | `2933718` | حراسة إغلاق النوافذ أثناء العمل وحفظ بحث الموظفين والتحقق من هاتف المشترك |
| `AUD-037` | Medium | **`Fixed in B3`** | `e5cd65e` | نشر تحديثات التصنيفات والقوائم والموظفين عبر جميع النوافذ المفتوحة |
| `AUD-038` | Medium | **`Fixed in B3`** | `68ceec1` | توحيد `ExportIoErrorFormatter` عبر 13 موضع تصدير وحارس إغلاق `GenerateWordLetterDialog` |
| `AUD-039` | Low | **`Fixed in B3`** | `1805d03` | فحص `Visual`/`Visual3D` و`LogicalTreeHelper` وحماية `async void` في `MoveAttachmentDialog` |
| `AUD-040` | Low | **`Fixed in B3`** | `ba1784e` | حل مسار `OutputPdf` واستخدام `os.replace` الذري وترتيب `rPrDefault < pPrDefault` في سكربتات الدليل |

**مهام `Sprint 40` (التغليف والإصدار — خارج نطاق التجميد الحالي):**
- رفع رقم الإصدار `1.3.0 → 2.0.0` في ملفات `.csproj` و`AppVersionHelper.cs:31`.
- مراجعة قرار `AppNameArabic` في `packaging/installer.iss:29` وإعادة بناء المثبت `Inno Setup 6` (مع الحفاظ على `UTF-8 BOM + CRLF`).
- إعادة توليد دليل المستخدم المعتمد (`scripts/build-user-guide.ps1` + `postprocess_docx_rtl.py`) إذا طرأ أي تعديل على شاشات أو قوائم الإصدار النهائي بعد الفحص اليدوي.

---

## 3. نتائج بوابات الجاهزية الآلية (Automated Release-Readiness Gates)

| البوابة | الأداة / الفحص | النتيجة الفعلية الموثّقة |
| :--- | :--- | :--- |
| **البناء النظيف (`Release`)** | `dotnet build CustomerIssuesManager.sln -c Release --no-incremental` | **`0 Warning(s), 0 Error(s)`** (`35.64s`) |
| **الاختبارات الآلية — جولة 1** | `dotnet test CustomerIssuesManager.sln -c Release --no-build` | **`550 / 550` ناجح** (`0` فشل، `0` متخطّى، `1m 23s`) |
| **الاختبارات الآلية — جولة 2** | `dotnet test CustomerIssuesManager.sln -c Release --no-build` | **`550 / 550` ناجح** (`0` فشل، `0` متخطّى، `1m 26s`) |
| **عزل `%LocalAppData%\CustomerIssuesManager`** | مقارنة `SHA-256` وعدد الملفات قبل/بعد الجولتين | **مطابق 100%** (`37/37` ملف · `676E73B32C8D15A858036FBFF91A97F169EA95025CC707783E03F8E5A21B8D31`) |
| **تغطية STA لجميع واجهات WPF** | `Phase5BatchDUiTests` + `Sprint29B`–`Sprint38` + `Phase7FinalStabilizationTests` (`Application.Current == null`) | **`38 / 38` نافذة وحوار (`Window`) + `11 / 11` لوحة (`UserControl`)** اجتازت `InitializeComponent()` وربط `StaticResource` والإغلاق بدون استثناءات |
| **التحقق من DI (`RealAppDiValidation`)** | `App.ConfigureServices` مع `ValidateScopes = true, ValidateOnBuild = true` | **`24 / 24` نافذة وحوار مسجّلة في DI** تملك كونستركتور `public` وحيداً لا لبس فيه وتُبنى بدون أخطاء |
| **الـ `22` Migration ونموذج EF Core** | `git diff main -- CustomerIssuesManager.Core/Migrations/` + `GetMigrations().Count()` + `HasPendingModelChanges()` | **`22` Migration** · **`0` فروق عن `main`** · **`HasPendingModelChanges() == false`** |
| **ثغرات `NuGet` (مباشرة ومتعدية)** | `dotnet list CustomerIssuesManager.sln package --vulnerable --include-transitive` (`api.nuget.org`) | **`0` ثغرات** في المشاريع الثلاثة |
| **عزل `Core` والـ `Thread.Sleep` (`T21`)** | فحص آلي في `Phase7FinalStabilizationTests` + `Sprint29ACoreRefactorTests` | **`0` مراجع `System.Windows.*`** · **`0` `Thread.Sleep` في `BackupService*.cs`** · الموضع الوحيد في `Core`: `SettingsService.WriteFileAtomically` (`L1132`, `L1137`) تحت `lock (_fileLock)` (موثق ومسموح في `T21`) |
| **سلامة `packaging/installer.iss` (قراءة فقط)** | فحص بايتي في `Phase7FinalStabilizationTests` | **`UTF-8 BOM (EF BB BF) = True`** · **`CRLF` فقط (`0` lone LF)** · **`AppId={{A7F3C91E-4B28-4D6A-9E12-8C5F1B3D7A04}`** · **`0` أقسام `[UninstallDelete]` أو `{localappdata}` فعّالة** |
| **نظافة مساحة العمل وقفل النطاق** | `git diff df90d5b` على `Core/` و`packaging/` و`.xaml` و`.csproj` + مسح الأنماط المحظورة | **`0` تعديلات خارج النطاق** · **`0` ملفات محظورة أو مؤقتة** (`*.db*`, `settings.json`, `task-*.log`, `output.txt`, `portable.mode`) |

---

## 4. قائمة الفحص اليدوي النهائية الموحّدة على Windows (للمشغّل البشري)

> **إقرار صريح بالصدق:** لم تُنفَّذ هذه الفحوص البصرية أو الفيزيائية في الجلسات الآلية (لا نقر فعلي بالماوس على نوافذ WPF حية، ولا قياس DPI بصري على شاشات حقيقية، ولا فتح ملفات داخل Microsoft Office، ولا طباعة ورقية فعلية). جميع البنود التالية بانتظار تحقق المشغّل البشري على بيئة Windows:

### أ. العرض والدقات ومقياس DPI وسلامة RTL
- [ ] فتح التطبيق على دقة **`1366×768`** ثم **`1920×1080`** بمقاييس DPI **`100%` و`125%` و`150%`** والتحقق من عدم قصّ أي نص أو زر أو تمرير أفقي مزعج في: `MainWindow`, `DashboardWindow`, `AllCasesWindow`, `CaseDetailWindow`, `SettingsWindow`, `FlexibleReportBuilderWindow`.
- [ ] التحقق من وضوح الأيقونات المتجهية الجديدة (`AppTheme.xaml`) وتناسق الألوان (وعدم ظهور الأحمر إلا على أزرار الحذف/التفريغ النهائي فقط) واختفاء جميع الإيموجي الخام.
- [ ] التحقق من صحة اتجاه **RTL** ومحاذاة التواريخ بصيغة `yyyy/MM/dd` ومنتقي التاريخ «اختر تاريخاً» في كل النوافذ والتبويبات.

### ب. القوائم المنسدلة والصلاحيات (`Admin` / `Employee`) وحالات الحماية
- [ ] فتح وتجربة قوائم **«الطباعة والتقارير»** المستقلة في `MainWindow` (`12` أمراً)، `DashboardWindow` (`10` أوامر)، `AllCasesWindow` (`4` أوامر)، و`CaseDetailWindow` (`4` أوامر)، والتأكد من ظهور التلميح (`ToolTip`) على الأوامر المعطّلة قبل اختيار أو حفظ شكوى.
- [ ] تجربة الدخول بدور **`Employee`** مقابل **`Admin`** والتحقق من حجب شاشات الإعدادات/الموظفين/سلة المهملات/التصنيفات/سجل التدقيق/التقارير المحجوبة، وتجربة سحب صلاحية `Admin` من جلسة مفتوحة.
- [ ] تجربة الضغط المزدوج على أزرار الحفظ/التصدير، والضغط على `Esc` أو زر الإغلاق أثناء تعديل بيانات فنية/تبويب `6` (التحقق من حفظ التغييرات أو التحذير الصحيح)، وإدخال بيانات خاطئة وتنسيق رقم المشترك (تحذير التكرار غير الحاجب).
- [ ] التحقق من فتح وطيّ `AdvancedSqliteCommandsExpander` في `SettingsWindow` ومن بقاء مسار المرفقات الافتراضي فارغاً (الوضع المحمول).

### ج. الفحص البصري في Microsoft Word وMicrosoft Excel وعارض PDF والطباعة
- [ ] فتح بطاقة الشكوى **Word (`.docx`)** وخطاب قالب **Word** والملخص الشهري في **Microsoft Word** (التحقق من RTL، حدود الجداول، عدم تقطّع الكلمات العربية، وظهور أقسام `v2.0` للشكاوى الحديثة وبساطة شكاوى `v1.x`).
- [ ] فتح **Excel القياسي (25 عموداً)** و**KPI** و**التقرير الشهري** و**التقرير المرن** (بما فيها ملف SAX كبير) في **Microsoft Excel** والتحقق من سلامة الصيغ والأعمدة (`V..Y`) وصف «غير محدد التاريخ» وعدم وجود رسائل تلف أو إصلاح.
- [ ] فتح بطاقة الشكوى **PDF** في Edge/Adobe Reader (التحقق من خط `Cairo` وتشكيل الحروف العربية وتعدد الصفحات دون تداخل).
- [ ] تجربة **معاينة الطباعة** والطباعة الفعلية على طابعة Windows (أو `Microsoft Print to PDF`) والتحقق من الهوامش والألوان وتعدد الصفحات RTL.

### د. النسخ الاحتياطي والاستعادة والترقية
- [ ] إنشاء نسخة احتياطية `.db` وأخرى `.zip` شاملة والتحقق من عدم تشكّل ملفات `.db-wal`/`.db-shm` جانبية داخل `Backups/`.
- [ ] استعادة نسخة احتياطية قديمة على **نسخة معزولة من قاعدة البيانات** والتحقق من رسائل الحماية والترقية وعدم فقدان المرفقات.
- [ ] التحقق السريع من استجابة شاشة `DiagnosticWindow` (عدّاد الشكاوى وملف السجل `app_yyyy-MM-dd.log`).

### هـ. فحوص الاستثناء قبل `Sprint 40` (الموجات `G1` و`G2` و`G3` — الأصل الورقي والتنقل وتعديل وصف المرفق)
- [ ] فتح حوار **إضافة/تعديل مراسلة** (`CorrespondenceDialog`)، وتجربة: إرفاق ملفات `.jpg/.png/.tif/.pdf` متعددة الصفحات، لصق صورة عبر `Ctrl+V` (مع التأكد من استمرار اللصق النصي العادي داخل حقول النص عندما لا تحوي الحافظة صورة)، ربط مرفق قائم من نفس الشكوى، معاينة الصفحات، فك الارتباط، وتجربة الضغط على **«إلغاء»** للتأكد من ظهور تحذير `ArabicConfirmDialog` وعدم ترك أي ملفات يتيمة أو روابط ناقصة.
- [ ] التحقق من تحديث عمود **«الأصل الورقي»** (في `MainWindow` و`CaseDetailWindow` و`PendingCorrespondencesWindow`) وعمود **«المراسلة المرتبطة»** في جدول المرفقات فوراً بعد الحفظ أو بعد **«ربط بمراسلة / فك ارتباط عن المراسلة»** من القائمة السياقية، ومن عدم قص الأعمدة على `1366×768` بمقياسي `125%/150%` DPI، ومن فتح مرفق واحد مباشرة أو ظهور قائمة اختيار الصفحات عند تعددها.
- [ ] التحقق من زر **«العودة للوحة التحكم»** في الشريط العلوي لـ `MainWindow`: يعيد تنشيط `DashboardWindow` المفتوحة (بما في ذلك إرجاعها من `Minimized`) دون فتح نسخة مكررة أو إغلاق التطبيق مبكراً، ومن وجود بند **«خروج»** المحايد (بلا أحمر وبلا تكرار) في أسفل قائمة **`المزيد ▾`** لكل من `MainWindow` و`DashboardWindow` مع تشغيل فحص التعديلات غير المحفوظة والنسخ الاحتياطي عند الخروج.
- [ ] تجربة **تعديل وصف المرفق** (من القائمة السياقية **«تعديل الوصف»** ومن زر **«تفاصيل المرفق»** في `MainWindow` و`CaseDetailWindow`): التحقق من التركيز المباشر على حقل الوصف، وبقاء زر **«حفظ الوصف»** معطّلاً حتى حدوث تغيير فعلي، وظهور تحذير `ArabicConfirmDialog` عند الإغلاق أو الضغط على `Esc` مع وجود تعديل غير محفوظ، وتحديث عمود «الوصف» فوراً في جدول المرفقات (وضبط `HasChildChanges` في `CaseDetailWindow`) وتسجيل قيد `تعديل وصف مرفق` بوضوح في سجل التدقيق.
