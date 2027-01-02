# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

**Last Updated:** 2027-01-02  
**Workspace:** `C:\Projects\cust_c` (Read-only legacy reference: `C:\Projects\cust_test5` — protected, never modify)  
**Target Stack:** `.NET 10` LTS (`net10.0-windows`) · WPF (C#) · SQLite · **EF Core 10** (`10.0.16`)  
**License:** **Apache-2.0** (`LICENSE` + bundled `NOTICE`, including `DocumentFormat.OpenXml 3.1.1` MIT)  
**Immutable Historical Tags:** **`v1.0.0`** (`d46dfdd`, 328 tests, 16 migrations) · **`v1.0.1`** (361 tests, 17 migrations)  
**Latest Published GitHub Release:** **`v1.3.0`** (Latest — published 2027-01-01; `433/433` tests, `19` migrations; `Setup.exe`, `portable.zip`, `UserGuide-v1.3.0.pdf`, `SHA256SUMS.txt`)  
**Current `main` Baseline (Post-Sprint 39, Pre-`v2.0.0` Feature Freeze):**
- `dotnet build CustomerIssuesManager.sln -c Release --no-incremental`: **0 warnings, 0 errors**
- `dotnet test CustomerIssuesManager.sln -c Release --no-build`: **`495 / 495` passing** (pre-stabilization baseline; `433/433` at published `v1.3.0`)
- **Opt-in `T28` 20k Benchmark:** `CUST_C_RUN_BENCHMARKS=1` + `--filter "Category=Benchmark"` verified Cold & Warm on `test-baseline-20k` (20,000 complaints / 40,000 correspondences; full report in `docs/performance-benchmark-30c.md`)
- **EF Core 10 Migrations:** **`22` immutable migrations** (`#20`–`#22` added in Sprints 35–37; latest: `20270101120342_AddCaseTamperingAndSubscriberTransfers`, `0` `PendingModelChangesWarning`)

**Active Pre-`v2.0.0` Stabilization Branch (`stabilize/pre-v2.0-review` — Automated Phases 1–8 Complete; Pending Human Manual Gate & Merge):**
- **Verified Build & Test Gate (at `dbb7066`, unchanged by docs-only Wave `F2`):** `dotnet build -c Release --no-incremental` (**0 warnings, 0 errors**) · **`550 / 550` passing Release tests × 2 consecutive runs** (`38/38` WPF windows/dialogs + `11/11` panels STA-covered, `24/24` DI-verified, `0` NuGet vulnerabilities, `22/22` migrations untouched with `HasPendingModelChanges() == false`, `%LocalAppData%\CustomerIssuesManager` untouched `37/37` SHA-256).
- **Pre-`Sprint 40` Explicit Exception Branch (`feature/v2-correspondence-scan-and-nav` — Waves `G1` + `G2` + `G3` Automated Complete; Stopped Before Merge):**
  - **`G1` (`c8233e3`..`090b7a4`):** Nullable `Attachment.CorrespondenceId` (`DeleteBehavior.SetNull`, `IX_Attachments_CorrespondenceId`) + EF Core 10 **`Migration #23`** (`20270102153347_AddCorrespondenceAttachmentLink`, prior 22 migrations verified untouched, `HasPendingModelChanges() == false`), `Core` services & Dossier column 15 (`557/557` × 2).
  - **`G2` (`e11d502`..`08084e1`):** WPF-only Paper Original UI (`CorrespondenceDialog` draft/deferred save + disk stream-copy vs clipboard PNG bytes + preview cleanup, `CaseCorrespondencesPanel`, `CaseAttachmentsPanel`, `CaseDetailWindow`, `PendingCorrespondencesWindow`) + `MainWindow` top-bar `BackToDashboardButton` (safe pre-close activation, no duplicate) & neutral `ExitMenuItem` at bottom of `المزيد ▾` + neutral `DashboardExitMenuItem` in `DashboardWindow` `المزيد ▾` (Option B) (`561/561` × 2).
  - **`G3` (`b87cac8`..`37621cb`):** Editable attachment description (`0` Migrations) via `ICaseService.UpdateAttachmentDescriptionAsync` (`MaxAttachmentDescriptionLength = 500`, `AttachmentOperationLocks`, no-op/soft-delete/missing guards, Arabic `AuditLog` `"تعديل وصف مرفق"` + `NormalizedSearchText` sync), `AttachmentDetailsWindow` editable `DescriptionTextBox` + `IconSaveGeometry` «حفظ الوصف» (`Ctrl+S`, dirty-only enable, `ArabicConfirmDialog` close guard, read-only fallback, single `public` ctor preserved), and «تعديل الوصف» ContextMenu item + live refresh (`HasChildChanges = true` per `AUD-035`) in `MainWindow` & `CaseDetailWindow`. Verified **`566 / 566` passing Release tests × 2 consecutive runs** (`2m 21s` / `1m 51s`), **`0` warnings, `0` errors** (`55.48s`), `0` `Migrations/`/`NuGet`/`installer.iss`/`DashboardWindow` edits, `%LocalAppData%\CustomerIssuesManager` untouched (`35/35` · `A037F703DB9D634FAEBA0EA7EEA1E54D467624B75DF8CA28B9916D3AB77DE282`).
- **Stabilization Reports & Roadmap:** [docs/PRE_V2_STABILIZATION_PLAN.md](docs/PRE_V2_STABILIZATION_PLAN.md) · [REVIEW_PROGRESS.md](REVIEW_PROGRESS.md) · [docs/PRE_V2_FINAL_REPORT.md](docs/PRE_V2_FINAL_REPORT.md) · [docs/ROADMAP_V3.md](docs/ROADMAP_V3.md)
- **Pending Human Operator Gates (Explicitly Unchecked — NOT Complete Yet):**
  - `[ ]` Consolidated manual Windows verification (`docs/PRE_V2_FINAL_REPORT.md` Section 4: `1366×768` & `1920×1080` at `100%/125%/150%` DPI, RTL, Print/Reports dropdowns & RBAC, Microsoft Word/Excel/PDF/physical printing, and backup/restore smoke checks).
  - `[ ]` Final human review & `--no-ff` merge of `stabilize/pre-v2.0-review` into `main`.
  - `[ ]` Independent **`Sprint 40`** (`v2.0.0` version bump `1.3.0 → 2.0.0`, `AppVersionHelper.cs` fallback alignment, `packaging/installer.iss` `AppVersion`/`AppNameArabic` with verified `UTF-8 BOM + CRLF` & permanent `AppId`, `packaging/build-release.ps1`, post-script `artifacts/release-notes-v2.0.0.md`, In-Place Upgrade check, and GitHub Release).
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

### Phase 5 — Workflow Depth, Admin Governance & Monthly Management Reports (`v1.3`)
- **Sprint `31` (`feature/timeline-sla-and-my-work` — Gates `T19`, `T20`, `T22`, `T29`):**
  - Added **EF Core 10 Migration #19** (`20261231203156_AddCaseActionsAndCategorySla`): `CaseActions` table (`Cascade` on `Cases`, `SetNull` on `Employees`, global soft-delete filter `!IsDeleted && !Case.IsDeleted`, composite index `(CaseId, IsDeleted, ActionDate)`) and nullable `IssueCategories.SlaTargetDays` (`1..365` days), verified via real isolated `#18 → #19` upgrade & Recycle Bin cascade tests while preserving legacy `Case.ActionsTaken` verbatim.
  - Built `ICaseActionService` / `CaseActionService`, pure `TimeProvider`-driven `CaseSlaHelper`, and `IMyWorkQueueService` / `MyWorkQueueService` (SQL-translatable `ExpectedReplyDate` range check, Overdue SLA / Urgent & Due-Soon without duplicate overlap / Due & Overdue pending correspondences, «المُسندة إليّ» vs «جميع المهام النشطة»).
  - Populated `CategorySlaTargetDays` inside `CaseService.ProjectCaseListItemsAsync` from the existing in-memory category lookup (**zero extra SQL joins**, protecting Sprint `30C` 20k speed) and added SQL SLA counts to `CaseStatisticsService` & `DashboardWindow`.
  - Built reusable `CaseActionsTimelinePanel` (in `MainWindow` and `CaseDetailWindow`, with legacy `ActionsTaken` banner and `ArabicConfirmDialog` delete), `ManageCategoriesWindow` SLA input & column, `CaseSlaBadgeConverter` high-contrast non-button `Border` pills, and `MyWorkWindow` (`Ctrl+Shift+M` + `DashboardWindow`/`MainWindow` buttons honoring the Dirty Flag Guard).
  - Resolved field smoke-test issue where `AddActionButton` stayed disabled in `MainWindow` (always loading `CaseActionsPanel.LoadForCaseAsync` regardless of `reloadRelatedCollections`) and hardened `CaseDetailWindow` DI/post-save reload with STA regression coverage (**412/412**).
- **Sprint `32` (`feature/bulk-actions-and-excel-import` — Gates `T19`, `T20`, `T22`, `T30`):**
  - Added Admin-gated `IBulkCaseOperationsService` / `BulkCaseOperationsService` (5 atomic transactional mutations: `BulkUpdateStatusAsync` with unified `Solved`/`Closed` `SolvedDate`/`SolvedById` rules, `BulkAssignEmployeeAsync`, `BulkUpdateCategoryAsync`, `BulkUpdatePriorityAsync`, and non-destructive `BulkSoftDeleteAsync` preserving `CaseNumber` & Recycle Bin restore; batched `>500` IDs, `NormalizedSearchText` auto-sync, per-case + batch summary `AuditLogs`).
  - Integrated visible-only multi-select (`SelectableCaseListRow`) and compact Admin-only Bulk Actions bar in `AllCasesWindow` with `ArabicConfirmDialog` confirmations and red styling restricted to Soft-Delete.
  - Added Admin-gated `IExcelCaseImportService` / `ExcelCaseImportService` and 3-step `ExcelImportWindow` (official 2-sheet RTL `.xlsx` template with atomic `.tmp` write & Formula-Injection hygiene, open-file-safe `FileShare.ReadWrite` zero-write preview, row validation, in-file & DB duplicate detection with skip-by-default vs opt-in, mandatory retention-safe `pre_import_*.db` backup via `IBackupService.CreatePreImportBackupAsync` aborting with 0 rows on failure, and single-transaction commit using `CaseSequenceBatchAllocator` + per-transaction `Customers` deduplication).
  - Fixed WPF `InitializeComponent()` event-ordering NRE on `SkipDuplicatesCheckBox` (`IsChecked="True"` firing before footer controls existed), added `ILoggingService` + `InnerException` diagnostics across all 3 entry points (`MainWindow`, `DashboardWindow`, `AllCasesWindow`), and added real STA instantiation + 53-key resource regression tests (**420/420**).
- **Sprint `33` (`feature/monthly-management-reports` — Gates `T19`, `T20`, `T22`, `T31`):**
  - Added `IMonthlyManagementReportService` / `MonthlyManagementReportService` reconciled 1:1 with `CaseStatisticsService` Dashboard KPIs (`ReceivedDate ?? CreatedDate`, MoM deltas, monthly resolution rate & avg days, `CaseActions` count, Category & SLA compliance, Employee performance, Correspondences & Aging summaries, active Urgent/Overdue focus list, and 0-case empty-month safety).
  - Added editable RTL Word (`.docx`) export via `WordRtlDocumentBuilder` — fixing OOXML element ordering (`BiDi`, `BiDiVisual`, `TableGrid`, `TableBorders`, `TableCellMarginDefault`) so all generated `.docx` documents pass **`OpenXmlValidator` with 0 schema errors** — and 4-sheet RTL Excel (`.xlsx`) export (`الملخص التنفيذي`, `التصنيفات وSLA`, `أداء الموظفين`, `شكاوى الشهر`) with live canonical English formulas (0 errors on populated & empty months) and 6-trigger OWASP Formula-Injection protection across all 4 sheets.
  - Built `MonthlyReportDialog` (Year/Month pickers, «الشهر الحالي» / «الشهر السابق» presets, async live KPI preview with stale-request cancellation, Word / Excel / Word+Excel export via `ExportProgressDialog` & `OpenFolderDialog`, locked-file `IOException` handling, «فتح مجلد التصدير»), accessible from `DashboardWindow` and `MainWindow` for all authenticated users, verified via STA instantiation & real DI tests (**427/427**).
### Release Closure — `v1.3.0` Docs Refresh & Official GitHub Release
- **`docs/user-guide-v1.3.0`:** Parameterized `scripts/build-user-guide.ps1` (`-Version`) and `scripts/postprocess_docx_rtl.py` (`--version`, plus `<w:keepNext/>` on table headers), refreshed `docs/user-guide.md` and `README.md` for all `v1.1`–`v1.3` features, regenerated the 16-page text-only Arabic `docs/CustomerIssuesManager-UserGuide-v1.3.0.docx` & `.pdf`, and retired the superseded `v1.0.1` binaries.
- **`release/v1.3.0-packaging` (Gate `T31` Closed — Published on GitHub Releases as `v1.3.0`):**
  - Bumped version metadata (`1.3.0` / `1.3.0.0`) across both `.csproj` files, `app.manifest`, `packaging/installer.iss` (byte-verified **UTF-8 BOM + `CRLF`**), and `packaging/build-release.ps1` (hashing all 3 downloadable assets in `SHA256SUMS.txt`), and refreshed `CHANGELOG.md` & `RELEASE_GUIDE.md`.
  - Added `Sprint33ReleaseV130PackagingTests.cs` (+6 tests → **`433 / 433`**) verifying isolated automated in-place upgrades from both `v1.0.0` (#16 → #19) and `v1.0.1` (#17 → #19) with mandatory `pre_migration_*.db`, Migration #18 `NormalizedSearchText` backfill, Migration #19 `CaseActions`/`SlaTargetDays`, and verbatim `Case.ActionsTaken`.
  - Completed manual Windows smoke verification of `Setup.exe` (`55.88 MB`), `portable.zip` (`77.58 MB`), and `UserGuide-v1.3.0.pdf`, then tagged and published **`v1.3.0`** as Latest on GitHub Releases.

---

## 2. Locked Guardrails & Constraints

- **Reference Plan:** Strictly follow `MASTER_IMPROVEMENT_PLAN.md` (Section 1 Do-Not-Rebuild list, Section 2 Exclusions, Section 3 Stage order, Section 4 `T1–T31` gates, Section 5 `test-baseline`).
- **Arabic Terminology (`ADR-01`):** Formal Arabic **«شكوى / شكاوى / موضوع الشكوى / رقم الشكوى»** everywhere; zero «قضية»/«مشكلة»; reserve «حالة» strictly for workflow/system status.
- **Explicit Exclusions (`ADR-02`, `ADR-03`):** **No Database Encryption (`SQLCipher`)** and **No Dark Mode**.
- **Office Priority (`ADR-05`):** Editable Word (`.docx`, validated with `OpenXmlValidator == 0` errors) and Excel (`.xlsx`, strict Formula-Injection protection across all sheets) are primary; retain `QuestPDF` & WPF `FlowDocument` printing without PDF-only expansions.
- **Measured Performance Only (`ADR-07`):** No speculative performance rewrites without Cold/Warm before-and-after measurements.
- **Core / App Architecture Facts:** 2-role RBAC (`Admin` / `Employee` only), compiler-enforced WPF-free `CustomerIssuesManager.Core`, single unambiguous `public` constructor on every DI-registered service/ViewModel/dialog, real `App.ConfigureServices` DI validation test (`ValidateScopes = true, ValidateOnBuild = true`) + STA instantiation & `InitializeComponent()` event-ordering safety tests on WPF windows/dialogs (`38/38` windows + `11/11` panels on `stabilize/pre-v2.0-review`), **22 immutable EF Core 10 migrations** on current `main` / pre-`v2.0.0` (`19` on published `v1.3.0`; never edit existing migrations), `SubscriberNumber` 14-digit convention (never invent meanings for the 7 groups), `packaging/*.iss` UTF-8 BOM + `CRLF`, and strict repo hygiene (no `.db`, `output.txt`, `scratch/`, logs, or release artifacts).

---

## 3. Pre-`v2.0.0` Milestones (Sprints 34–39 & Stabilization) & Post-`v2.0.0` Roadmap

### Completed on `main` (Sprints 34–39 — Pre-`v2.0.0` Feature Set, `495/495` Tests, `22` Migrations)
- **Sprint `34` (`docs/v2-gap-audit`):** Read-only `v2.0` design blueprint (`docs/v2-design-audit.md`).
- **Sprints `35–37` (Migrations `#20`–`#22`):** Admin-managed lookup lists (`BusinessActivities`, `MeterCodes`, `MeterFaultTypes`, `TamperingTypes`), complaint subscriber/meter fields, meter faults (`1:N`), reading errors (`1:0..1`), meter tampering (`1:0..1`), and chronological subscriber-number transfers (`1:0..1`).
- **Sprint `38`:** Flexible Excel Report Builder (`FlexibleExcelReportService`, `FlexibleReportFieldCatalog`, ClosedXML + SAX streaming, `FlexibleReportBuilderWindow`).
- **Sprint `39`:** Restore/upgrade safety hardening (`R1`–`R5`), `WordRtlDocumentBuilder` border-order fix, and refreshed `v2.0.0` 19-page Arabic User Guide (`docs/CustomerIssuesManager-UserGuide-v2.0.0.docx` / `.pdf`).

### Completed Automated Stabilization on `stabilize/pre-v2.0-review` (Phases 1–8 — `550/550` Tests)
- **Batches `A`–`F2`:** Full 365-file audit (`40` findings `AUD-001`–`AUD-040`), Waves `B1`–`B3` fixes (`39` closed + `AUD-005` service-guarded & schema deferred to `v3.0`), Batch `C` pure refactoring (`10` oversized files split into `36` partials), Batch `D` UI simplification & dedicated Print/Reports dropdown menus, Batch `E` 10-channel output coverage parity (`AUD-025` closed, `OpenXmlValidator == 0`, OWASP 6-trigger), Wave `F1` complete STA/DI/gates coverage (`38/38` windows, `11/11` panels, `550/550` × 2) + `docs/PRE_V2_FINAL_REPORT.md`, and Wave `F2` `docs/ROADMAP_V3.md`.

### Next Planned Work
- **`[ ]` Manual Windows Verification, Final Review & `--no-ff` Merge → `main`:** Complete `docs/PRE_V2_FINAL_REPORT.md` Section 4 on Windows before merging `stabilize/pre-v2.0-review`.
- **`[ ]` Independent `Sprint 40` (`v2.0.0` Release Packaging & Publication):** Execute the `Sprint 40` checklist documented in `docs/ROADMAP_V3.md` Section 4 on a dedicated release branch after merging to `main`.
- **Post-`v2.0.0` Future Backlog (`v2.x` / `v3.0` / `Locked Out-of-Scope`):** Maintained exclusively in [`docs/ROADMAP_V3.md`](docs/ROADMAP_V3.md) (zero implementation before `v2.0.0` release).