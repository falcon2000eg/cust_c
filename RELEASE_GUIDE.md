# دليل الإصدار والتثبيت — Release & Installation Guide (v1.0.0)

دليل عملي لبناء حزم الإصدار الرسمي **v1.0.0** من **نظام إدارة مشاكل العملاء**، وتثبيته للمستخدم النهائي، والترقية الآمنة بين الإصدارات.

---

## 1. المتطلبات الأساسية لبناء الإصدار (Prerequisites)

لبناء حزمة الإصدار الكاملة (Portable ZIP + Windows Installer) على جهاز التطوير:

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

من المجلد الرئيسي للمشروع، شغّل الأمر التالي لبناء الاختبارات + حزمة Portable ZIP + ملف التثبيت `Setup.exe` + ملف `SHA256SUMS.txt`:

```powershell
pwsh -ExecutionPolicy Bypass -File .\packaging\build-release.ps1 -Version 1.0.0
```

### خيارات إضافية مفيدة:
- **تخطّي تشغيل الاختبارات** (إذا كنت شغّلتها للتو يدوياً):
  ```powershell
  pwsh -ExecutionPolicy Bypass -File .\packaging\build-release.ps1 -Version 1.0.0 -SkipTests
  ```
- **بناء حزمة Portable ZIP فقط** (بدون Inno Setup):
  ```powershell
  pwsh -ExecutionPolicy Bypass -File .\packaging\build-release.ps1 -Version 1.0.0 -SkipInstaller
  ```

### المخرجات المتوقعة داخل مجلد `artifacts/` (مُتجاهَل في Git):
- `artifacts/publish/win-x64/` — مجلد النشر النظيف (`Self-Contained Folder` بدون `PublishSingleFile`).
- `artifacts/CustomerIssuesManager-v1.0.0-win-x64-portable.zip` — النسخة المحمولة (تحتوي على `portable.mode` في الجذر).
- `artifacts/CustomerIssuesManager-v1.0.0-win-x64-Setup.exe` — برنامج التثبيت الرسمي لـ Windows.
- `artifacts/SHA256SUMS.txt` — بصمات التحقق `SHA-256` للملفات الناتجة.

> السكريبت ينفّذ تلقائياً **فحوصات سلامة إلزامية (Sanity Checks)** قبل إنشاء أي حزمة: يتحقق من `FileVersion`، وجود خطوط `Cairo` العربية، وجود مكتبات `SQLite` و `QuestPDF` الأصلية، وعدم تسرّب أي ملفات تشغيل أو تطوير (`*.db*`، `*.pdb`، `settings.json`، `portable.mode`، `Logs/`، `Backups/`، `Attachments/`).

---

## 3. التثبيت للمستخدم النهائي (الوضع القياسي مقابل الوضع المحمول)

### الخيار الأول: الوضع القياسي — Standard Mode (موصى به)
1. شغّل ملف التثبيت: `CustomerIssuesManager-v1.0.0-win-x64-Setup.exe`.
2. اختر لغة التثبيت (**العربية** أو **English**).
3. يمكنك التثبيت لكل مستخدمي الجهاز (بصلاحية مسؤول) أو للمستخدم الحالي فقط إذا لم تتوفر صلاحيات المسؤول.
4. تُثبّت ملفات البرنامج في `Program Files\CustomerIssuesManager` (أو مجلد البرامج الخاص بالمستخدم)، بينما تُحفظ بياناتك تلقائياً وبأمان في:
   ```text
   %LocalAppData%\CustomerIssuesManager\
   ├── CustomerIssues.db
   ├── Attachments\
   ├── Backups\
   ├── Logs\
   └── settings.json
   ```
5. **أمان البيانات عند إلغاء التثبيت:** إلغاء تثبيت البرنامج يحذف ملفات التشغيل فقط ولا يلمس أبداً مجلد `%LocalAppData%\CustomerIssuesManager\` أو قاعدة البيانات أو المرفقات.

### الخيار الثاني: الوضع المحمول — Portable Mode (فلاشة أو مجلد مستقل)
1. فك ضغط الملف `CustomerIssuesManager-v1.0.0-win-x64-portable.zip` في أي مجلد قابل للكتابة (مثلاً `D:\CustomerIssuesManager\` أو وحدة USB — يُفضّل تجنّب `Program Files`).
2. ستجد ملف `portable.mode` بجانب `CustomerIssuesManager.exe`.
3. شغّل `CustomerIssuesManager.exe` مباشرة؛ سيحفظ البرنامج قاعدة البيانات والمرفقات والنسخ الاحتياطية والسجلات داخل نفس المجلد تلقائياً.
4. يمكنك التحقق من وضع التخزين ومسارات الملفات النشطة في أي وقت من داخل البرنامج عبر **الإعدادات** أو **نافذة التشخيص**.

---

## 4. خطوات الترقية الآمنة والنسخ الاحتياطي قبل التحديث

قبل الترقية إلى أي إصدار جديد (مثلاً من `v1.0.0` إلى `v1.1.0`):

1. **اعمل نسخة احتياطية كاملة من داخل البرنامج:**
   - افتح **الإعدادات → النسخ الاحتياطي** واضغط **إنشاء نسخة احتياطية الآن**، واحفظ نسخة إضافية على قرص خارجي أو مسار آمن.
2. **أغلق البرنامج بالكامل** وتأكد من عدم وجود نوافذ مفتوحة.
3. **نفّذ التحديث حسب وضعك:**
   - **في الوضع القياسي (Installer):** شغّل ملف `Setup.exe` الجديد مباشرة. بفضل تثبيت `AppId` الدائم سيتم التحديث فوق النسخة الحالية تلقائياً مع الحفاظ الكامل على بياناتك في `%LocalAppData%\CustomerIssuesManager\`.
   - **في الوضع المحمول (Portable):** استبدل ملفات البرنامج فقط من الأرشيف الجديد مع الاحتفاظ بملف `portable.mode` وقاعدة البيانات `CustomerIssues.db` ومجلدات `Attachments/` و `Backups/` و `settings.json`.
4. **افتح البرنامج بعد التحديث:** سيطبّق النظام تلقائياً أي ترحيلات قاعدة بيانات (Migrations) جديدة بأمان، ثم تأكد من سلامة البيانات عبر **نافذة التشخيص**.

---

## 5. التحقق من بصمة الملفات (`SHA256SUMS.txt`) ووسم الإصدار في Git

### التحقق من سلامة الملفات قبل النشر أو التثبيت
قارن القيم المعروضة مع محتوى `artifacts/SHA256SUMS.txt`:

```powershell
Get-Content .\artifacts\SHA256SUMS.txt
Get-FileHash .\artifacts\CustomerIssuesManager-v1.0.0-win-x64-Setup.exe -Algorithm SHA256
Get-FileHash .\artifacts\CustomerIssuesManager-v1.0.0-win-x64-portable.zip -Algorithm SHA256
```

### إنشاء وسم الإصدار (Git Tag) بعد الدمج في `main`
بعد مراجعة ودمج فرع الإصدار في `main` والتأكد من نظافة `git status`:

```powershell
git checkout main
git pull origin main
git tag -a v1.0.0 -m "Release v1.0.0 - Customer Issues Manager"
git push origin v1.0.0
```
