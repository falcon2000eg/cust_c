# نظام إدارة شكاوى العملاء — Customer Issues Manager (`cust_c`)

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078D6)](#)
[![Framework](https://img.shields.io/badge/.NET-10%20LTS%20WPF-512BD4)](#)
[![Database](https://img.shields.io/badge/Database-SQLite%20%2B%20EF%20Core%2010-003B57)](#)
[![Release](https://img.shields.io/badge/Baseline%20Release-v1.0.0-brightgreen)](CHANGELOG.md)
[![License](https://img.shields.io/badge/License-Apache--2.0%20(post--v1.0.0)-blue)](LICENSE)

> **العربية أدناه · English follows below**

---

## القسم العربي (Arabic)

### نظرة عامة
**نظام إدارة شكاوى العملاء (`Customer Issues Manager`)** هو تطبيق سطح مكتب لنظام Windows مبني بـ **`.NET 10 (LTS)` WPF** و**`EF Core 10`** مع قاعدة بيانات **SQLite** محلية. صُمّم التطبيق لفرق خدمة العملاء والمكاتب الإدارية (بما في ذلك مرافق الغاز والخدمات) لتسجيل ومتابعة شكاوى العملاء والمراسلات والمرفقات وسجل المشتركين وسجل التدقيق بشكل منظم وآمن دون الحاجة لخادم قواعد بيانات خارجي.

- **الإصدار الأساسي المستقر (`v1.0.0`):** منشور على GitHub Releases بصيغتين جاهزتين للتشغيل (`Setup.exe` و`portable.zip`) مع ملف التحقق `SHA256SUMS.txt`.

### أبرز المزايا في `v1.0.0`
- **إدارة الشكاوى وسجل المشتركين:** رقم مشترك قياسي من 7 مجموعات ثنائية (`01/09/15/15/01/01/00`) مع الحفاظ على السجلات القديمة غير المطابقة وتحذير عربي غير مانع للتكرار، بالإضافة إلى سجل وملف المشترك.
- **المراسلات والمرفقات المدارة:** ترقيم سنوي تسلسلي (`SequenceCounters`)، تتبع المراسلات المنتظرة للرد، نسخ المرفقات بمسارات نسبية آمنة (`Case_{id}/...`).
- **الأمان والصلاحيات وسجل التدقيق:** مصادقة محلية (`PBKDF2` بـ 600,000 تكرار)، صلاحيات (`مدير النظام` / `موظف`)، سلة محذوفات (`Soft-Delete`)، وسجل تدقيق كامل مع عارض فروق.
- **النسخ الاحتياطي والاستعادة:** نسخ احتياطي لقاعدة البيانات عبر SQLite Backup API ونسخ احتياطي كامل بملف ZIP يشمل المرفقات مع فحص سلامة (`PRAGMA integrity_check` و`SHA-256` وحماية `Zip-Slip`) وشاشة مقارنة قبل الاستعادة.
- **التصدير والطباعة:** تصدير Excel (`.xlsx` عبر `ClosedXML` مع حماية من Formula-Injection)، تقارير PDF عربية RTL (`QuestPDF` مع خط `Cairo` المدمج)، وطباعة WPF مباشرة.

### المتطلبات (Requirements)
- **للمستخدم النهائي:** Windows 10 أو Windows 11 (نسخة `64-bit / x64`). **لا يتطلب تثبيت `.NET Runtime`** لأن الحزم منشورة بنمط Self-Contained.
- **للمطوّرين (بناء من المصدر):** Windows 10/11 (`x64`) + `.NET 10 SDK` + (اختيارياً) `Inno Setup 6` مع ملف اللغة `Arabic.isl` لبناء `Setup.exe`.

### أوضاع التشغيل ومسارات البيانات

#### 1. الوضع القياسي — Standard Mode (المثبّت `Setup.exe` — موصى به)
1. شغّل `CustomerIssuesManager-v1.0.0-win-x64-Setup.exe` واتبع معالج التثبيت (عربي / إنجليزي).
2. تُثبّت ملفات البرنامج داخل `C:\Program Files\CustomerIssuesManager\` (آمن للتشغيل من مجلد للقراءة فقط).
3. تُحفظ جميع بيانات المستخدم تلقائياً داخل:
   ```text
   %LocalAppData%\CustomerIssuesManager\
   ├── CustomerIssues.db
   ├── Attachments\
   ├── Backups\
   ├── Logs\
   └── settings.json
   ```
4. **أمان البيانات عند الترقية أو الإزالة:** إلغاء التثبيت أو الترقية الموضعية لا يحذف أبداً مجلد `%LocalAppData%\CustomerIssuesManager\`.

#### 2. الوضع المحمول — Portable Mode (`portable.zip`)
1. فك ضغط `CustomerIssuesManager-v1.0.0-win-x64-portable.zip` في أي مجلد قابل للكتابة (مثلاً `D:\CustomerIssuesManager\` أو قرص USB).
2. وجود ملف `portable.mode` بجانب `CustomerIssuesManager.exe` يجعل البرنامج يحفظ قاعدة البيانات والمرفقات والنسخ الاحتياطية والسجلات داخل نفس المجلد.

### النسخ الاحتياطي وسلامة البيانات
- يعتمد التطبيق على **SQLite Backup API** ونسخ ZIP كاملة تشمل المرفقات، مع نسخة احتياطية إلزامية قبل أي ترحيل تلقائي لقاعدة البيانات (`DatabaseMigrationService`).
- راجع سياسة النسخ الاحتياطي والاحتفاظ والمسار الخارجي وتدوير السجلات في [`docs/decisions/backup-policy.md`](docs/decisions/backup-policy.md) ودليل الإصدار في [`RELEASE_GUIDE.md`](RELEASE_GUIDE.md).

### شفافية تحذير Windows SmartScreen والتحقق عبر `SHA256SUMS.txt`
- لأن هذا المشروع مفتوح المصدر وغير موقّع حالياً بشهادة توقيع رقمي مدفوعة (Authenticode Certificate)، قد يعرض **Windows Defender SmartScreen** تحذيراً عند التشغيل الأول (`Windows protected your PC` / ناشر غير معروف).
- لضمان سلامة الملفات قبل التثبيت، يُرفق مع كل إصدار ملف **`SHA256SUMS.txt`**. يمكنك التحقق من البصمة عبر PowerShell:
  ```powershell
  Get-FileHash .\CustomerIssuesManager-v1.0.0-win-x64-Setup.exe -Algorithm SHA256
  Get-FileHash .\CustomerIssuesManager-v1.0.0-win-x64-portable.zip -Algorithm SHA256
  ```
  ثم مقارنة الناتج مع القيم المنشورة في `SHA256SUMS.txt`. عند تطابق البصمة يمكنك الضغط على **More info → Run anyway** بأمان.

---

## English Section

### Overview
**Customer Issues Manager (`cust_c`)** is a local-first Windows desktop application built with **`.NET 10 (LTS)` WPF**, **`EF Core 10`**, and **SQLite** for managing customer complaints, subscriber records, correspondences, managed file attachments, audit logs, and backups with an Arabic RTL interface.

- **Verified Baseline Release (`v1.0.0`):** Published on GitHub Releases with a Windows Installer (`Setup.exe`), Portable ZIP (`portable.zip`), and `SHA256SUMS.txt`.

### System Requirements
- **End Users:** Windows 10 / 11 (`64-bit / x64`). No separate `.NET Runtime` installation is required (shipped as a self-contained `win-x64` package).
- **Developers:** Windows 10 / 11 (`x64`), `.NET 10 SDK`, and optionally `Inno Setup 6` (with `Languages\Arabic.isl`) to build the installer.

### Deployment Modes & Data Paths

| Mode | Artifact | Program Files Location | Writable Data Root |
| :--- | :--- | :--- | :--- |
| **Standard Mode** *(Recommended)* | `CustomerIssuesManager-v1.0.0-win-x64-Setup.exe` | `C:\Program Files\CustomerIssuesManager\` (read-only safe) | `%LocalAppData%\CustomerIssuesManager\` |
| **Portable Mode** | `CustomerIssuesManager-v1.0.0-win-x64-portable.zip` (contains `portable.mode`) | Any writable folder or USB drive | Same folder as `CustomerIssuesManager.exe` |

The writable data root stores `CustomerIssues.db`, `Attachments\`, `Backups\`, `Logs\`, and `settings.json`. Uninstalling or upgrading via the installer **never deletes** `%LocalAppData%\CustomerIssuesManager\`.

### Backup & Data Safety Overview
- Uses SQLite Backup API for live-safe DB snapshots, automatic pre-migration backups before schema migrations, and full ZIP backup/restore packages containing attachments with pre-restore comparison, `PRAGMA integrity_check`, `SHA-256`, and Zip-Slip checks.
- Detailed post-`v1.0.0` atomic backup, retention, external path, and log-rotation policy: [`docs/decisions/backup-policy.md`](docs/decisions/backup-policy.md).

### Windows SmartScreen & `SHA256SUMS.txt` Verification Notice
Release executables are currently **unsigned** (no commercial Authenticode certificate), so Windows Defender SmartScreen may display an "Unknown publisher" warning on first launch. Before running any downloaded binary, verify its integrity against the release `SHA256SUMS.txt`:

```powershell
Get-FileHash .\CustomerIssuesManager-v1.0.0-win-x64-Setup.exe -Algorithm SHA256
Get-FileHash .\CustomerIssuesManager-v1.0.0-win-x64-portable.zip -Algorithm SHA256
```

If the hash matches `SHA256SUMS.txt` verbatim, click **More info → Run anyway** to proceed.

### Building & Testing from Source
```powershell
dotnet build CustomerIssuesManager.sln -c Release
dotnet test CustomerIssuesManager.sln -c Release
```

For full release packaging (`portable.zip`, `Setup.exe`, and `SHA256SUMS.txt`), see [`RELEASE_GUIDE.md`](RELEASE_GUIDE.md):
```powershell
pwsh -ExecutionPolicy Bypass -File .\packaging\build-release.ps1 -Version 1.0.0
```

### Repository Structure & Governance
- `CustomerIssuesManager/` — WPF desktop UI (`net10.0-windows`)
- `CustomerIssuesManager.Core/` — Domain models, EF Core 10 `DbContext`, services, migrations
- `CustomerIssuesManager.Core.Tests/` — Isolated xUnit automated test suite
- `packaging/` — Reproducible `build-release.ps1` pipeline and Inno Setup `installer.iss`
- `docs/decisions/` — Architecture & Policy Decision Records ([`product-decisions.md`](docs/decisions/product-decisions.md), [`backup-policy.md`](docs/decisions/backup-policy.md), [`ci-policy.md`](docs/decisions/ci-policy.md))
- [`AGENTS.md`](AGENTS.md) · [`PROJECT_STATE.md`](PROJECT_STATE.md) · [`MASTER_IMPROVEMENT_PLAN.md`](MASTER_IMPROVEMENT_PLAN.md) · [`CHANGELOG.md`](CHANGELOG.md)

---

## License & Third-Party Notices

- **License:** Post-`v1.0.0` commits and future releases are licensed under the **Apache License, Version 2.0** (see [`LICENSE`](LICENSE) and [`NOTICE`](NOTICE)). Tag **`v1.0.0`** (`d46dfdd`) remains an immutable historical baseline under its original MIT license.
- **Third-Party Compliance Note (`QuestPDF`):** PDF archiving uses `QuestPDF` under the **QuestPDF Community License** (`LicenseType.Community`). Organizations exceeding QuestPDF's Community License revenue threshold must obtain a commercial QuestPDF license or disable/replace PDF generation. See [`NOTICE`](NOTICE) for full attributions (`ClosedXML`, `.NET`/`EF Core`, `CsvHelper`, bundled `Cairo` OFL-1.1 font, and planned `DocumentFormat.OpenXml`).
