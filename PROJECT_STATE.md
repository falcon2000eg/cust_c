# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

**Last Updated:** 2026-12-31  
**Workspace:** `C:\Projects\cust_c` (Read-only legacy reference: `C:\Projects\cust_test5` — protected, never modify)  
**Target Stack:** `.NET 10` LTS (`net10.0-windows`) · WPF (C#) · SQLite · **EF Core 10**  
**License:** **Apache-2.0** (`LICENSE` + bundled `NOTICE`)  
**Immutable Historical Tag:** **`v1.0.0`** (`d46dfdd`, 328 tests, 16 migrations)  
**Published GitHub Release:** **`v1.0.1`** (361 tests, 17 migrations)  
**Current `main` Baseline (Post-Sprint `29A` + DI Hotfix):**
- `dotnet build CustomerIssuesManager.sln -c Release`: **0 warnings, 0 errors**
- `dotnet test CustomerIssuesManager.sln -c Release`: **`371 / 371` passing** (verified twice consecutively, `%LocalAppData%\CustomerIssuesManager` untouched)
- **EF Core 10 Migrations:** **`17`** (latest: `20261231095806_AddPersistentLoginLockout`, 0 `PendingModelChangesWarning`)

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
- **Sprint `28C` (`release/v1.0.1-packaging`):** Version `1.0.1`, dynamic `BackupManifest.AppVersion`, Apache-2.0 `LICENSE` + `NOTICE`, `CustomerIssuesManager-v1.0.1-win-x64-Setup.exe`, `CustomerIssuesManager-v1.0.1-win-x64-portable.zip`, and `SHA256SUMS.txt` published on GitHub Releases.

### Phase 2 — Official Arabic User Guide (`docs/user-guide-v1.0.1`)
- Authored text-only Arabic User Guide (zero screenshots, grounded 100% in `v1.0.1` code): `docs/user-guide.md`, `docs/CustomerIssuesManager-UserGuide-v1.0.1.docx`, and `docs/CustomerIssuesManager-UserGuide-v1.0.1.pdf` (**11 pages**).
- Built reproducible RTL generator pipeline (`scripts/build-user-guide.ps1` + `scripts/postprocess_docx_rtl.py`, verified on PowerShell 5.1 & PowerShell 7 with 0 orphan `WINWORD.EXE`).
- Refreshed `README.md` to `v1.0.1` with links to MD/DOCX/PDF guides.

### Phase 3 (Part 1) — Sprint `29A` + DI Hotfix (`v1.1` Zero Behavior Change)
- **Sprint `29A` (`refactor/core-services-and-statuses`):**
  - Unified all persisted Arabic complaint status strings into `CaseStatuses` (zero DB value changes).
  - Enforced compiler-level Core isolation: removed `<UseWPF>true</UseWPF>`, all `MessageBox.Show` calls, `OpenFileDialog`, and WPF refs from `CustomerIssuesManager.Core`; introduced `OperationResult` / `OperationResult<T>`; moved `IPrintService` & `PrintService` to `CustomerIssuesManager/Services/`.
  - Fixed all 22 silent `RollbackAsync` catch blocks via `TransactionRollbackHelper` with `ILoggingService` logging.
  - Replaced all 5 `Thread.Sleep` calls in `BackupService` with `await Task.Delay`, added `SettingsService.WriteFileAtomicallyAsync` (documenting the synchronous `lock` setter constraint), and documented the sole exception-only `GC.Collect` in `BackupService.ReleasePendingSqliteHandlesAsync`.
  - Injected `TimeProvider` across Core services (exact Local vs UTC parity) and extracted magic numbers into named constants.
  - Split `CaseService.cs` (6,405 → 3,442 lines) into 5 cohesive services (`CaseService`, `CorrespondenceService`, `CaseExportService`, `CaseStatisticsService`, `RecycleBinService`) sharing `CaseDatabaseLocks`, `CaseSequenceHelper`, and `CaseAuditSerializer`.
- **DI Startup Hotfix (`fix/29a-di-startup-constructors`):**
  - Resolved `CorrespondenceDialog` ambiguous public constructor crash by making the legacy `(ICaseService, IEmployeeService)` overload `internal` and removing redundant `[ActivatorUtilitiesConstructor]`.
  - Extracted `internal static void App.ConfigureServices(IServiceCollection)` and added real WPF `App` DI validation test (`ValidateScopes = true, ValidateOnBuild = true` with isolated temp paths via `DatabasePathResolver.UseTestPathOverrides`) in `Sprint29ACoreRefactorTests.cs`.
  - **Gates Verified:** `T19` (17 migrations untouched), `T20` (`371/371` twice consecutively, `%LocalAppData%` untouched), `T21` (Core isolation & refactoring checks), and `T22` (automated + manual WPF startup/smoke parity).

---

## 2. Locked Guardrails & Constraints

- **Reference Plan:** Strictly follow `MASTER_IMPROVEMENT_PLAN.md` (Section 1 Do-Not-Rebuild list, Section 2 Exclusions, Section 3 Stage order, Section 4 `T1–T31` gates).
- **Arabic Terminology (`ADR-01`):** «شكوى / شكاوى / موضوع الشكوى / رقم الشكوى» across all UI/exports/docs; never «قضية»; reserve «حالة» strictly for workflow/system status.
- **Explicit Exclusions (`ADR-02`, `ADR-03`):** **No Database Encryption (`SQLCipher`)** and **No Dark Mode**.
- **Office Priority (`ADR-05`):** Prioritize editable Word (`.docx`) and Excel (`.xlsx`) in Phase 4 (`30A`); retain existing PDF (`QuestPDF`) and WPF `FlowDocument` printing without PDF-only expansions.
- **Measured Performance Only (`ADR-07`):** No speculative performance optimizations before the 20,000-complaint benchmark in `30C`.
- **Core / App Architecture Facts:** 2-role RBAC (`Admin` / `Employee` only), zero WPF inside `CustomerIssuesManager.Core`, real `App.ConfigureServices` DI validation test must stay green after any Window/Dialog constructor change, `SubscriberNumber` 14-digit convention (never invent meanings for the 7 groups), `packaging/*.iss` UTF-8 BOM + `CRLF`, and strict repo hygiene (no `.db`, logs, or release artifacts).

---

## 3. Next Planned Work (Per `MASTER_IMPROVEMENT_PLAN.md`)

### Next Immediate Sprint — Phase 3 (`v1.1` — Zero Behavior Change)
- **Sprint `29B` (`refactor/mainwindow-decomposition`):**
  - Incrementally decompose `MainWindow.xaml.cs` into testable ViewModels and UserControls with 100% `v1.0.1` behavioral parity (`T22`).
  - Unify `Typography` and `Vector Icons` inside `AppTheme.xaml`.
  - Author `docs/architecture.md` (layers, DI, storage, service boundaries, data lifecycle).
  - Target gates: `T19`, `T20`, `T22`.

### Phase 4 — Editable Office Outputs, Daily UX & Measured Performance (`v1.2`)
- **Sprint `30A` (`feature/word-and-excel-outputs`):** `DocumentFormat.OpenXml` (MIT) RTL `.docx` (complaint card, management summary, user-editable `.docx` templates + optional auto-correspondence logging, 1-Click Complaint Dossier Export), upgraded ClosedXML KPI + details sheets preserving formula-injection protection, PDF/WPF print retained (`T23`–`T25`).
- **Sprint `30B` (`feature/daily-ux-and-maintenance`):** Drag & Drop + `Ctrl+V` attachments, >25 MB warning + image compression, `IProgress`/`CancellationToken` multi-copy, Copy Complaint Summary button, Related Complaints Panel, Settings maintenance tools (Attachments Health Check, SQLite `WAL Checkpoint`/`VACUUM`/`PRAGMA optimize`, Sanitized Support Bundle ZIP) (`T26`–`T27`).
- **Sprint `30C` (`perf/benchmark-and-optimization`):** 20,000-complaint Cold/Warm benchmark (`test-baseline-20k`) first; apply only measurement-proven optimizations (`T28`).

### Phase 5 — Workflow Depth & Optional Extensions (`v1.3+`)
- **Sprint `31`:** `CaseAction Timeline`, per-category `SLA` & aging, «المطلوب مني» daily queue (`T29`).
- **Sprint `32`:** Admin Bulk Actions & controlled Excel import with template, preview, mandatory backup, and audit logs (`T30`).
- **Sprint `33+`:** Monthly management Excel/Word reports matching dashboard KPIs & optional gas utility extensions (`T31`).