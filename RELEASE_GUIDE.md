# دليل الإصدار والتثبيت — Release & Installation Guide (`v2.0.0`)

دليل عملي لبناء حزم الإصدار الرسمي **`v2.0.0`** من **نظام إدارة شكاوى العملاء (Customer Issues Manager)**، وتثبيته للمستخدم النهائي، والترقية الموضعية الآمنة من **`v1.0.0`** (`16` ترحيلاً) أو **`v1.0.1`** (`17` ترحيلاً) أو **`v1.3.0`** (`19` ترحيلاً)، والتحقق من بوابات الإطلاق الحرجة قبل النشر.

---

## 1. المتطلبات الأساسية لبناء الإصدار (Prerequisites)

لبناء حزمة الإصدار الكاملة (Portable ZIP + Windows Installer + دليل المستخدم PDF + بصمات التحقق) على جهاز التطوير:

1. **Windows 10 / 11 (64-bit)**
2. **.NET 10 SDK** (للتحقق من الإصدار المثبّت):
   ```powershell
   dotnet --version
   ```
3. **Inno Setup 6** (لتوليد ملف التثبيت `Setup.exe`):
   - يتم اكتشاف `ISCC.exe` تلقائياً في `PATH` أو أحد المسارات القياسية التالية:
     - `C:\Program Files (x86)\Inno Setup 6\ISCC.exe`
     - `C:\Program Files\Inno Setup 6\ISCC.exe`
     - `%LOCALAPPDATA%\Programs\Inno Setup 6\ISCC.exe`
   - يجب توفر ملف اللغة العربية القياسي `Languages\Arabic.isl` داخل تثبيت Inno Setup 6.

> **ملاحظة للمستخدم النهائي:** حزم الإصدار تُبنى بنظام **Self-Contained (`win-x64`)**، وبالتالي المستخدم النهائي **لا يحتاج** لتثبيت `.NET Runtime` على جهازه.

---

## 2. تشغيل سكريبت بناء الإصدار (`packaging/build-release.ps1`)

من المجلد الرئيسي للمشروع، شغّل الأمر التالي لبناء الاختبارات + حزمة Portable ZIP + ملف التثبيت `Setup.exe` + نسخ دليل المستخدم PDF + ملف `SHA256SUMS.txt`:

```powershell
pwsh -ExecutionPolicy Bypass -File .\packaging\build-release.ps1 -Version 2.0.0
```
*(إذا لم يكن `pwsh` مثبّتاً، استخدم `powershell.exe -ExecutionPolicy Bypass -File .\packaging\build-release.ps1 -Version 2.0.0`.)*

### خيارات إضافية مفيدة:
- **تخطّي تشغيل الاختبارات** (إذا كنت شغّلتها للتو يدوياً مرتين متتاليتين):
  ```powershell
  pwsh -ExecutionPolicy Bypass -File .\packaging\build-release.ps1 -Version 2.0.0 -SkipTests
  ```
- **بناء حزمة Portable ZIP فقط** (بدون Inno Setup):
  ```powershell
  pwsh -ExecutionPolicy Bypass -File .\packaging\build-release.ps1 -Version 2.0.0 -SkipInstaller
  ```

### المخرجات المتوقعة داخل مجلد `artifacts/` (مُتجاهَل في Git):
- `artifacts/publish/win-x64/` — مجلد النشر النظيف (`Self-Contained Folder` بدون `PublishSingleFile`).
- `artifacts/CustomerIssuesManager-v2.0.0-win-x64-portable.zip` — النسخة المحمولة (تحتوي في الجذر على `portable.mode` و`LICENSE` برخصة `Apache-2.0` و`NOTICE` و`CustomerIssuesManager-UserGuide-v2.0.0.pdf`).
- `artifacts/CustomerIssuesManager-v2.0.0-win-x64-Setup.exe` — برنامج التثبيت الرسمي لـ Windows (يثبّت `LICENSE` و`NOTICE` و`CustomerIssuesManager-UserGuide-v2.0.0.pdf` داخل `{app}` ويحفظ `AppId` نفسه للترقية الموضعية).
- `artifacts/CustomerIssuesManager-UserGuide-v2.0.0.pdf` — نسخة من دليل المستخدم العربي الرسمي جاهزة للإرفاق المباشر مع صفحة الإصدار على GitHub.
- `artifacts/SHA256SUMS.txt` — بصمات التحقق `SHA-256` لجميع ملفات الإصدار القابلة للتنزيل (`portable.zip`، `Setup.exe`، و`CustomerIssuesManager-UserGuide-v2.0.0.pdf`).
- `artifacts/release-notes-v2.0.0.md` — ملاحظات الإصدار ثنائية اللغة (عربي/إنجليزي) تُنشأ **بعد انتهاء `build-release.ps1` تماماً** لأن السكربت يمسح `artifacts/` في بدايته.

> السكريبت ينفّذ تلقائياً **فحوصات سلامة إلزامية (Sanity Checks)** قبل إنشاء الحزم وبعد إنشاء الـ ZIP: يتحقق من `FileVersion` (`2.0.0.0`)، وجود `LICENSE` (`Apache-2.0`) و`NOTICE` ودليل المستخدم PDF، وجود خطوط `Cairo` العربية، وجود مكتبات `SQLite` و`QuestPDF` الأصلية، وجود `portable.mode` في جذر الـ ZIP فقط، وخلو المخرجات تماماً من أي ملفات تشغيل أو تطوير (`*.db*`، `*.pdb`، `settings.json`، `Logs/`، `Backups/`، `Attachments/`).

---

## 3. التثبيت للمستخدم النهائي (الوضع القياسي مقابل الوضع المحمول)

### الخيار الأول: الوضع القياسي — Standard Mode (موصى به)
1. شغّل ملف التثبيت: `CustomerIssuesManager-v2.0.0-win-x64-Setup.exe`.
2. اختر لغة التثبيت (**العربية** أو **English**).
3. يمكنك التثبيت لكل مستخدمي الجهاز (بصلاحية مسؤول) أو للمستخدم الحالي فقط إذا لم تتوفر صلاحيات المسؤول.
4. تُثبّت ملفات البرنامج وملفا الترخيص (`LICENSE` و`NOTICE`) في `Program Files\CustomerIssuesManager` (أو مجلد البرامج الخاص بالمستخدم)، بينما تُحفظ بياناتك تلقائياً وبأمان في:
   ```text
   %LocalAppData%\CustomerIssuesManager\
   ├── CustomerIssues.db
   ├── Attachments\
   ├── Templates\
   ├── Backups\
   ├── Logs\
   └── settings.json
   ```
5. **أمان البيانات عند إلغاء التثبيت:** إلغاء تثبيت البرنامج يحذف ملفات التشغيل فقط ولا يلمس أبداً مجلد `%LocalAppData%\CustomerIssuesManager\` أو قاعدة البيانات أو المرفقات أو القوالب.

### الخيار الثاني: الوضع المحمول — Portable Mode (فلاشة أو مجلد مستقل)
1. فك ضغط الملف `CustomerIssuesManager-v2.0.0-win-x64-portable.zip` في أي مجلد قابل للكتابة (مثلاً `D:\CustomerIssuesManager\` أو وحدة USB — يُفضّل تجنّب `Program Files`).
2. ستجد ملف `portable.mode` وملفي `LICENSE` و`NOTICE` بجانب `CustomerIssuesManager.exe`.
3. شغّل `CustomerIssuesManager.exe` مباشرة؛ سيحفظ البرنامج قاعدة البيانات والمرفقات والقوالب (`Templates\`) والنسخ الاحتياطية والسجلات داخل نفس المجلد تلقائياً.
4. يمكنك التحقق من وضع التخزين ومسارات الملفات النشطة في أي وقت من داخل البرنامج عبر **الإعدادات** أو **نافذة التشخيص**.

---

## 4. شفافية Windows SmartScreen (مهم للمستخدم النهائي)

حزم الإصدار مفتوحة المصدر تحت رخصة **Apache-2.0** وغير موقّعة حالياً بشهادة توقيع رقمي تجارية (EV Code Signing Certificate)، لذلك قد يعرض **Windows Defender SmartScreen** رسالة تحذير عند التشغيل الأول لملف `Setup.exe` أو `CustomerIssuesManager.exe`:

1. **تحقّق أولاً من البصمة الرقمية (`SHA-256`)** للملف الذي نزّلته مقارنةً بملف `SHA256SUMS.txt` المرفق في صفحة الإصدار الرسمية على GitHub (انظر القسم 7).
2. بعد تطابق البصمة 100%، اضغط **معلومات إضافية (More info)** ← ثم **التشغيل على أي حال (Run anyway)**.

---

## 5. فحص الترقية الموضعية الإلزامي — In-Place Upgrade Check (`v1.0.0` / `v1.0.1` / `v1.3.0` → `v2.0.0`)

هذا الفحص **إلزامي قبل وسم أو نشر `v2.0.0`** للتحقق من سلامة الترقية فوق تثبيت وبيانات `v1.0.0` (`16` ترحيلاً) أو `v1.0.1` (`17` ترحيلاً) أو `v1.3.0` (`19` ترحيلاً):

### أ) الوضع القياسي (Standard Installer Over `v1.0.0` / `v1.0.1` / `v1.3.0`)
1. جهّز بيئة مثبّت عليها **`v1.0.0`** أو **`v1.0.1`** أو **`v1.3.0`** وتحتوي على بيانات واقعية (`CustomerIssues.db`، `settings.json`، `Backups/`، `Attachments/`) داخل `%LocalAppData%\CustomerIssuesManager\`.
2. أنشئ نسخة احتياطية احترازية قبل الترقية وسجّل أعداد الشكاوى والمشتركين والمراسلات والمرفقات والمستخدمين.
3. أغلق الإصدار السابق بالكامل ثم شغّل `CustomerIssuesManager-v2.0.0-win-x64-Setup.exe` مباشرة فوق التثبيت الحالي (دون إلغاء التثبيت).
4. تحقّق من الآتي بعد التشغيل الأول لـ `v2.0.0`:
   - بقاء `AppId` نفسه وتحديث اختصارات القائمة وسطح المكتب بنظافة دون تكرار، ووجود `LICENSE` و`NOTICE` ودليل المستخدم PDF في مجلد التثبيت.
   - عدم حذف أو تعديل `settings.json` أو `Backups/` أو `Attachments/` في `%LocalAppData%\CustomerIssuesManager\`.
   - إنشاء نسخة احتياطية تلقائية (`pre_migration_*.db`) قبل الترحيل، وتطبيق الترحيلات المعلّقة حتى **الترحيل رقم 23** بنجاح:
     - الترحيل رقم **17** (`AddPersistentLoginLockout` — عند الترقية من `v1.0.0`).
     - الترحيل رقم **18** (`AddNormalizedSearchColumnsAndIndexes` — مع تعبئة `NormalizedSearchText` و`NormalizedSubscriberDigits` تلقائياً).
     - الترحيل رقم **19** (`AddCaseActionsAndCategorySla` — إنشاء جدول `CaseActions` وحقل `SlaTargetDays` الاختياري مع الحفاظ الحرفي على `Case.ActionsTaken`).
     - الترحيلات **`#20`–`#22`** (القوائم المرجعية وحقول المشترك والعداد، أعطال العداد وأخطاء القراءة، العبث بالعداد ونقل رقم المشترك).
     - الترحيل رقم **23** (`AddCorrespondenceAttachmentLink` — ربط مرفقات الأصل الورقي بالمراسلات).
   - تطابق 100% في عدادات السجلات قبل/بعد الترقية وسلامة `SequenceCounters` و`AuditLogs`.
   - عرض الإصدار **`2.0.0`** في شاشة البداية والشاشة الرئيسية ولوحة التحكم ونافذة التشخيص.

### ب) الوضع المحمول (Portable Mode Over `v1.0.0` / `v1.0.1` / `v1.3.0`)
1. احتفظ بملف `portable.mode` و`CustomerIssues.db` و`settings.json` ومجلدات `Attachments/` و`Backups/` و`Logs/` من مجلد الإصدار السابق.
2. استبدل ملفات التشغيل من `CustomerIssuesManager-v2.0.0-win-x64-portable.zip` فقط (دون الكتابة فوق بياناتك).
3. شغّل `CustomerIssuesManager.exe` وتحقّق من بقاء وضع التخزين المحمول (`Portable Mode`)، نجاح الترحيلات حتى `#23`، إنشاء مجلد `Templates\` عند الحاجة، وسلامة البيانات والمرفقات.

---

## 6. بوابات الإطلاق الحرجة (`Critical Release Gates`)

لا يُسمح بوسم الإصدار أو نشره على GitHub إلا بعد اجتياز جميع البوابات الحرجة التالية (وفق [`MASTER_IMPROVEMENT_PLAN.md`](MASTER_IMPROVEMENT_PLAN.md)):

| البوابة | الوصف ومعيار القبول الإلزامي |
| :---: | :--- |
| **`T1`** | النسخ الاحتياطي الذري (`.tmp` → إغلاق Streams → `PRAGMA integrity_check` / Manifest + `SHA-256` → نقل ذري) وحذف `.tmp` عند الفشل دون إتلاف آخر نسخة صالحة. |
| **`T6`** | قفل محاولات الدخول الدائم في SQLite داخل `Transaction` وتوثيقه في `AuditLogs` واستمراره بعد إغلاق التطبيق وإعادة تشغيله. |
| **`T16`** | عمل حوارات التأكيد الحساسة (حذف المرفق، سلة المحذوفات، إعادة تعيين الإعدادات) كـ Modal مرتبطة بـ `Owner`، إغلاقها بنظافة، ومنع التنفيذ المزدوج. |
| **`T19`** | تشغيل الترحيلات على نسخ معزولة من قواعد `v1.0.0` (`#16 → #19`) و`v1.0.1` (`#17 → #19`) بتطابق 100% في عدادات الصفوف قبل/بعد الترحيل، ونسخة `pre_migration_*.db` صالحة، وتعبئة البحث المطبّع، وصفر `PendingModelChangesWarning`. |
| **`T20`** | اجتياز `dotnet build CustomerIssuesManager.sln -c Release --no-incremental` (0 أخطاء، 0 تحذيرات) + `dotnet test CustomerIssuesManager.sln -c Release --no-build` بنجاح 100% مرتين متتاليتين دون أي أثر على `%LocalAppData%`، ونجاح تحقق `App.ConfigureServices` الحقيقي. |
| **`T22`** | التطابق السلوكي الكامل بعد إعادة الهيكلة في الإنشاء، التعديل، البحث، الفلترة، التصدير، الطباعة، الترقيم السنوي، وسلة المحذوفات. |
| **`T31`** | مطابقة التقارير الإدارية الشهرية (`Word` بـ `OpenXmlValidator = 0` + `Excel` من 4 أوراق مع حماية `Formula-Injection`) للوحة التحكم، واجتياز `packaging/build-release.ps1` (`Setup.exe` + `portable.zip` + `UserGuide-v2.0.0.pdf` + `SHA256SUMS.txt`). |
| **`In-Place Upgrade`** | اجتياز اختبار الترقية الموضعية فوق `v1.0.0` و`v1.0.1` و`v1.3.0` (الوضع القياسي + الوضع المحمول) + تشغيل موظف غير مدير + إطلاق Release بدون نافذة Console خلفية. |

---

## 7. التحقق من `SHA256SUMS.txt` (محلياً وبعد الرفع) ووسم الإصدار في Git

### أ) التحقق المحلي قبل الرفع إلى GitHub
```powershell
Get-Content .\artifacts\SHA256SUMS.txt
Get-FileHash .\artifacts\CustomerIssuesManager-v2.0.0-win-x64-Setup.exe -Algorithm SHA256
Get-FileHash .\artifacts\CustomerIssuesManager-v2.0.0-win-x64-portable.zip -Algorithm SHA256
Get-FileHash .\artifacts\CustomerIssuesManager-UserGuide-v2.0.0.pdf -Algorithm SHA256
```

### ب) التحقق الإلزامي بعد الرفع إلى GitHub Release (Post-Upload Verification)
بعد رفع الملفات الأربعة (`Setup.exe`، `portable.zip`، `CustomerIssuesManager-UserGuide-v2.0.0.pdf`، و`SHA256SUMS.txt`) إلى مسودة/صفحة الإصدار على GitHub:
1. نزّل الملفات الأربعة في مجلد مؤقت نظيف.
2. قارن بصمات الملفات المنزَّلة فعلياً مع `SHA256SUMS.txt` المنزَّل للتأكد من عدم حدوث أي تلف أثناء الرفع:
   ```powershell
   Get-Content .\SHA256SUMS.txt
   Get-FileHash .\CustomerIssuesManager-v2.0.0-win-x64-Setup.exe -Algorithm SHA256
   Get-FileHash .\CustomerIssuesManager-v2.0.0-win-x64-portable.zip -Algorithm SHA256
   Get-FileHash .\CustomerIssuesManager-UserGuide-v2.0.0.pdf -Algorithm SHA256
   ```

### ج) إنشاء وسم الإصدار (Git Tag) — حصراً بعد الدمج واجتياز فحوصات Windows اليدوية
> **تحذير ثابت:** الوسوم `v1.0.0` (`d46dfdd`) و`v1.0.1` و`v1.3.0` نقاط أساس تاريخية غير قابلة للتعديل — **ممنوع** تحريكها أو تعديلها أو حذفها أبداً.

بعد دمج فرع `release/v2.0.0-packaging` في `main` واجتياز فحص الترقية الموضعية اليدوي على Windows:

```powershell
git checkout main
git pull origin main
git tag -a v2.0.0 -m "Release v2.0.0 - Lookups, Meter Technical Details & Transfers, Flexible Excel Builder, Restore/Upgrade Safety, Stabilization & Paper-Original Links"
git push origin v2.0.0
```
