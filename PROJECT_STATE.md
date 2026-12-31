# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

**Last Updated:** 2026-12-31  
**Workspace:** `C:\Projects\cust_c` (Read-only legacy reference: `C:\Projects\cust_test5` — protected, never modify)  
**Target Stack:** `.NET 10` LTS (`net10.0-windows`) · WPF (C#) · SQLite · **EF Core 10** (`10.0.16`)  
**License:** **Apache-2.0** (`LICENSE` + bundled `NOTICE`, including `DocumentFormat.OpenXml 3.1.1` MIT)  
**Immutable Historical Tag:** **`v1.0.0`** (`d46dfdd`, 328 tests, 16 migrations)  
**Latest Published GitHub Release:** **`v1.0.1`** (361 tests, 17 migrations)  
**Current `main` Baseline (Phases 0–4 Completed — Ready for `v1.2.0` Release Packaging):**
- `dotnet build CustomerIssuesManager.sln -c Release`: **0 warnings, 0 errors**
- `dotnet test CustomerIssuesManager.sln -c Release`: **`404 / 404` passing** (verified twice consecutively, `%LocalAppData%\CustomerIssuesManager` untouched)
- **Opt-in `T28` 20k Benchmark:** `CUST_C_RUN_BENCHMARKS=1` + `--filter "Category=Benchmark"` verified Cold & Warm on `test-baseline-20k` (20,000 complaints / 40,000 correspondences; full report in `docs/performance-benchmark-30c.md`)
- **EF Core 10 Migrations:** **`18`** (latest: `20261231194832_AddNormalizedSearchColumnsAndIndexes`, 0 `PendingModelChangesWarning`)

---

## 1. Completed Milestones (Merged on `main`)

### Phase 0 — Governance, Licensing & Repo Hygiene
- `chore/post-v1-governance` + `chore/update-agents-and-gitattributes`:
  - Established `AGENTS.md`, `PROJECT_STATE.md`, `MASTER_IMPROVEMENT_PLAN.md`, and `docs/decisions/` (`product-decisions.md` `ADR-01`–`ADR-07`, `backup-policy.md`, `ci-policy.md`).
  - Migrated post-`v1.0.0` licensing to **Apache-2.0** (`LICENSE` + `NOTICE`).
  - Protected `packaging/installer.iss` **UTF-8 BOM (`EF BB BF`) + `CRLF`** via `.gitattributes` (`*.iss text eol=crlf`) and `.editorconfig` (`[*.iss] charset = utf-8-bom`, `end_of_line = crlf`).

### Phase 1 — Stability & UI Standardization (`v1.0.1` Published)
- **Sprint `28A` (`fix/backup-safety-and-lockout`):** Atomic `.tmp` backups with `PRAGMA integrity_check` & `SHA-256`, age-based retention (30 days / 8 weeks, 6h startup skip), graceful shutdown without 15s cutoff, separated DB-only vs Full ZIP backup with `IProgress`/`CancellationToken`, optional secondary backup path with 7-day stale warning, `Logs/` 30/60-day rotation, and persistent SQLite progressive login lockout (Migration #17).
- **Sprint `28B` (`fix/ui-terminology-and-usability`):** Unified formal Arabic **«شكوى»** terminology, `ArabicConfirmDialog`, localized `DatePicker` (`yyyy/MM/dd` / «اختر تاريخاً»), `ValidationHelper` inline validation, fixed table clipping & `SubscriberProfileWindow` stat cards, 4-tab `SettingsWindow` with isolated reset, semantic colors (red strictly destructive), modal guards, and non-blocking toasts.
- **Sprint `28C` (`release/v1.0.1-packaging`):** Version `1.0.1`, dynamic `BackupManifest.AppVersion`, Apache-2.0 `LICENSE` + `NOTICE`, `Setup.exe`, `portable.zip`, and `SHA256SUMS.txt` published on GitHub Releases.

### Phase 2 — Official Arabic User Guide (`docs/user-guide-v1.0.1`)
- Authored text-only Arabic User Guide (zero screenshots, grounded 100% in `v1.0.1` code): `docs/user-guide.md`, `docs/CustomerIssuesManager-UserGuide-v1.0.1.docx`, and `docs/CustomerIssuesManager-UserGuide-v1.0.1.pdf` (**11 pages**), reproducible via `scripts/build-user-guide.ps1` + `scripts/postprocess_docx_rtl.py`, plus refreshed `README.md`.

### Phase 3 — Architectural Refactoring (`v1.1` — Zero Behavior Change)
- **Sprint `29A` (`refactor/core-services-and-statuses`) + DI Hotfix (`fix/29a-di-startup-constructors`):**
  - Unified all persisted Arabic status strings into `CaseStatuses` (zero DB value changes).
  - Enforced compiler-level WPF-free `CustomerIssuesManager.Core` (removed `<UseWPF>true</UseWPF>`, `MessageBox.Show`, `OpenFileDialog`; added `OperationResult`; moved `IPrintService` / `PrintService` to `CustomerIssuesManager/Services/`).
  - Fixed all 22 silent `RollbackAsync` catches via `TransactionRollbackHelper`, converted `BackupService` `Thread.Sleep` calls to `Task.Delay`, documented the sole exception-only `GC.Collect`, injected `TimeProvider` across Core services, and extracted magic numbers into named constants.
  - Split `CaseService.cs` (6,405 → 3,442 lines) into 5 cohesive services (`CaseService`, `CorrespondenceService`, `CaseExportService`, `CaseStatisticsService`, `RecycleBinService`) sharing `CaseDatabaseLocks`, `CaseSequenceHelper`, and `CaseAuditSerializer`.
  - Resolved `CorrespondenceDialog` constructor ambiguity and added real WPF `App.ConfigureServices` DI validation (`ValidateScopes = true, ValidateOnBuild = true` in `[Collection(RealAppDiValidationCollection.Name)]`).
- **Sprint `29B` (`refactor/mainwindow-decomposition`):**
  - Decomposed `MainWindow.xaml.cs` (6,248 → 4,569 lines) into 5 testable ViewModels/coordinators (`CaseListFilterViewModel`, `CaseEditorViewModel`, `CaseAttachmentsViewModel`, `CaseCorrespondencesViewModel`, `CaseExportPrintCoordinator`) and 3 extracted tab `UserControl`s (`CaseAttachmentsPanel`, `CaseCorrespondencesPanel`, `CaseAuditLogPanel`) while preserving `QuickSearchBox`, `CasesListBox` (`Recycling`), Dirty Flag, and shortcuts.
  - Unified `AppTheme.xaml` Typography (`FontSize*` tokens & semantic styles) and centralized 24×24 `StreamGeometry` Vector Icons (verified via STA runtime load tests).
  - Authored `docs/architecture.md`.

### Phase 4 — Editable Office Outputs, Daily UX & Measured Performance (`v1.2`)
- **Sprint `30A` (`feature/word-and-excel-outputs` — Gates `T23`–`T25`):**
  - Added `DocumentFormat.OpenXml` `3.1.1` (MIT, pinned to match `ClosedXML 0.105.1`; `NOTICE` updated) in `Core` with full Arabic RTL OOXML (`BiDi`, `RightToLeftText`, `BiDiVisual`, `TableHeader`, `CantSplit`, `Segoe UI` `w:cs`, `PAGE`/`NUMPAGES`, LTR isolation for dates/codes/`SubscriberNumber`).
  - Built `WordExportService` (editable Complaint Card & Management Summary), `WordTemplateService` + `GenerateWordLetterDialog` (user-editable `.docx` templates under `DatabasePathResolver.TemplatesPath` in Standard & Portable modes, 3 auto-seeded Arabic starter templates, split-run placeholder replacement across body/tables/headers/footers, optional auto-correspondence logging & auto-attachment), and `CaseDossierExportService` (atomic 1-Click Complaint Dossier ZIP with Word card + correspondences Excel + sanitized `Attachments/` + Arabic manifest).
  - Upgraded `CaseExportService` with `ExportCasesWorkbookWithKpiAsync` (Sheet 1 `ملخص المؤشرات` with live Excel formulas + empty-dataset safety + Sheet 2 `تفاصيل الشكاوى` with strict Formula-Injection protection across both sheets), retaining `QuestPDF` & WPF printing untouched (`ADR-05`).
- **Sprint `30B` (`feature/daily-ux-and-maintenance` — Gates `T26`–`T27`):**
  - Enhanced attachments workflow: Drag & Drop visual highlight, safe `Ctrl+V` clipboard image paste + explicit button, `25 MB` warning dialog (`LargeAttachmentWarningDialog`) with lock-free WPF image compression (`AttachmentImageHelper`, `BitmapCacheOption.OnLoad` + temp cleanup), and async batch copy (`CopyFilesToCaseFolderAsync` + `AttachmentCopyProgressDialog`) with `IProgress`, `CancellationToken`, and atomic `.tmp` rollback.
  - Added `ComplaintSummaryFormatter` + **«نسخ ملخص الشكوى»** button (`ClipboardHelper` lock retry) in `MainWindow` and `CaseDetailWindow`.
  - Added `GetRelatedCasesAsync` (normalized `SubscriberNumber` + `Phone`) and collapsible `RelatedCasesPanel` honoring the Dirty Flag Guard.
  - Expanded Admin-gated Tab 4 (`🛠 الصيانة والمتقدمة`) in `SettingsWindow` with `AttachmentsHealthService` (`.IgnoreQueryFilters()`, missing & orphaned detection ignoring `Archived_Restore_*`, re-verified non-destructive `Archived_Orphaned_*` quarantine), standalone SQLite `WAL Checkpoint` / `VACUUM` / `PRAGMA optimize`, and `SupportBundleService` (strict allowlist sanitized ZIP excluding `*.db`/WAL/SHM/`Attachments/`/`Backups/`/raw `settings.json`/PII/secrets).
- **Sprint `30C` (`perf/benchmark-and-optimization` — Gates `T19`, `T20`, `T22`, `T28`, per `ADR-07`):**
  - Built deterministic `test-baseline-20k` generator (20,000 complaints / 40,000 correspondences) and opt-in Cold/Warm benchmark suite (`docs/performance-benchmark-30c.md`).
  - Added **EF Core 10 Migration #18** (`20261231194832_AddNormalizedSearchColumnsAndIndexes`, nullable `NormalizedSearchText` + `NormalizedSubscriberDigits` + indexes) with batched idempotent C# backfill gated on pending migrations and `AppDbContext` `SaveChanges` auto-sync (`FTS5` intentionally skipped per `ADR-07` to preserve 100% Arabic mid-word & 1–2 char substring parity with zero trigger risk).
  - Implemented `CaseListItem` lightweight projections + SQL quick filter chip counts, SQL `EXISTS` semi-join search across 40k correspondences, `OpenXmlWriter` SAX streaming `.xlsx` above `10,000` rows (`StreamingExcelExporter`, `OpenXmlValidator` 0 errors + ClosedXML verified) + low-alloc CSV streaming, and removed the artificial `1,200 ms` startup sleep in `App.xaml.cs`.
  - **Measured `test-baseline-20k` Gains (Cold / Warm):**
    - `MainWindow` list load + chips: `2,298.7 → 816.7 ms` Cold (`-64.5%`, `2.8×`), `1,115.3 → 475.5 ms` Warm (`-57.4%`), alloc `-74.5%`.
    - Comprehensive Arabic + 40k correspondences search: `977.4 → 294.3 ms` Cold (`-69.9%`, `3.3×`), alloc `195.80 → 1.29 MB` (`-99.3%`, `-99.7%` Warm).
    - Sidebar quick search + full-text (20k rows): `220.1 → 46.7 ms` Cold (`-78.8%`, `4.7×`), `200.9 → 33.4 ms` Warm (`-83.4%`, `6.0×`).
    - Multi-criteria filter + monthly grouping sort: `22.3 → 3.9 ms` Cold (`-82.5%`), `21.9 → 1.7 ms` Warm (`-92.2%`, `12.9×`), alloc `-99.1%`.
    - 20,000-row Excel KPI workbook export: `7,886.5 → 1,495.6 ms` Cold (`-81.0%`, `5.3×`), `7,262.2 → 1,024.1 ms` Warm (`-85.9%`, `7.1×`), alloc `1,232.94 → 127.51 MB` (`-89.7%`).
    - Startup total (Core DB/Auth + Splash): `1,365.1 → 107.2 ms` Cold (`-92.1%`, `12.7×`).

---

## 2. Locked Guardrails & Constraints

- **Reference Plan:** Strictly follow `MASTER_IMPROVEMENT_PLAN.md` (Section 1 Do-Not-Rebuild list, Section 2 Exclusions, Section 3 Stage order, Section 4 `T1–T31` gates, Section 5 `test-baseline`).
- **Arabic Terminology (`ADR-01`):** Formal Arabic **«شكوى / شكاوى / موضوع الشكوى / رقم الشكوى»** everywhere; zero «قضية»/«مشكلة»; reserve «حالة» strictly for workflow/system status.
- **Explicit Exclusions (`ADR-02`, `ADR-03`):** **No Database Encryption (`SQLCipher`)** and **No Dark Mode**.
- **Office Priority (`ADR-05`):** Editable Word (`.docx`) and Excel (`.xlsx`) are primary; retain `QuestPDF` & WPF `FlowDocument` printing without PDF-only expansions.
- **Measured Performance Only (`ADR-07`):** No speculative performance rewrites without Cold/Warm before-and-after measurements.
- **Core / App Architecture Facts:** 2-role RBAC (`Admin` / `Employee` only), compiler-enforced WPF-free `CustomerIssuesManager.Core`, single unambiguous `public` constructor on every DI-registered service/ViewModel/dialog, real `App.ConfigureServices` DI validation test (`ValidateScopes = true, ValidateOnBuild = true`) must stay green, 18 immutable EF Core 10 migrations (never edit existing migrations), `SubscriberNumber` 14-digit convention (never invent meanings for the 7 groups), `packaging/*.iss` UTF-8 BOM + `CRLF`, and strict repo hygiene (no `.db`, logs, or release artifacts).

---

## 3. Next Planned Work (Per `MASTER_IMPROVEMENT_PLAN.md`)

### Immediate Milestone — `v1.2.0` Release Packaging & Upgrade Gate (`release/v1.2.0-packaging`)
- Bump app/installer metadata to **`1.2.0`**, update `CHANGELOG.md` (and optionally refresh `docs/user-guide.md`/`.docx`/`.pdf` + `README.md` for `v1.2.0` Word/Excel, clipboard/maintenance, and performance capabilities).
- Run `packaging/build-release.ps1` to produce `CustomerIssuesManager-v1.2.0-win-x64-Setup.exe`, `CustomerIssuesManager-v1.2.0-win-x64-portable.zip`, and `SHA256SUMS.txt` (`T31`).
- Execute the critical **In-Place Upgrade Gate** over `v1.0.0` / `v1.0.1` (Standard & Portable modes) verifying automatic pre-migration backup, Migration #18 + normalized search backfill, exact row counts, and clean Windows desktop smoke test before tagging and publishing **`v1.2.0`** on GitHub Releases.

### Phase 5 — Workflow Depth, Management Reports & Optional Extensions (`v1.3+`)
- **Sprint `31` (`T29`):** `CaseAction Timeline` (preserving legacy read fields), per-category `SLA` & overdue/aging indicators, and **«المطلوب مني»** daily work queue.
- **Sprint `32` (`T30`):** Admin-only Bulk Actions (fully logged in `AuditLogs`) & controlled Excel import (downloadable `.xlsx` template, preview/validation/duplicate detection, mandatory pre-import backup, audit logging).
- **Sprint `33+` (`T31`):** Monthly management Excel & Word reports matching dashboard KPIs, plus optional gas-utility extensions (meter reading history, mandatory closing reason, per-category required documents checklist — geographic parsing of the 7 `SubscriberNumber` groups remains deferred unless officially documented).