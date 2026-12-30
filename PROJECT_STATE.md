# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

**Last Updated:** 2026-12-30  
**Current Branch:** `main`  
**Build Status:** `dotnet build -c Release` → **0 Errors, 0 Warnings**  
**Test Status:** `dotnet test -c Release` → **313 / 313 Passed** (verified 2x consecutively; `LastAdminGuard` stable 10/10)  
**CI Status:** GitHub Actions (`dotnet-desktop.yml`) active and green  
**EF Core Migrations Count:** **16** (latest: `20261230183955_AddCustomersRegistryAndReplyTracking`, pinned to `ProductVersion = "8.0.0"`)  
**Local Dev Environment:** `.NET 10 SDK (LTS)` installed alongside `.NET 11.0.101`, `dotnet-ef` global tool updated to `10.x` (ready for Sprint 27A)

---

## 1. Workspace & Workflow Rules

- **Repo Root:** `C:\Projects\cust_c` (currently `.NET 8` WPF C# / SQLite / EF Core 8 — upgrading to `.NET 10 (LTS)` / `EF Core 10` in Sprint 27A)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5` (strictly read-only — never modify or commit)
- **Master Roadmap:** `MASTER_IMPROVEMENT_PLAN.md` (approved & committed — updated with Sprint 27A/27B/27C & 28A/28B gates)
- **Agent Guidelines:** `AGENTS.md` (mandatory on every sprint; Antigravity IDE, Neon High, Request Review mode)

### Locked Architecture, Security & Release Decisions
- **Database & Concurrency:** Single workstation architecture with local SQLite (`DatabasePathResolver`, WAL mode, pre-migration backup via `DatabaseMigrationService`, `DbContextLease` + per-DB `SemaphoreSlim` locks).
- **Platform Target (Sprint 27A):** Upgrade to **`.NET 10 (LTS)`** (`net10.0-windows`) and **`EF Core 10`** (explicitly chosen over `.NET 11 STS` for 3-year LTS stability and mature package compatibility). Remove unused `CsvHelper`.
- **Data Directory Separation (Sprint 27B — Option A):**
  - Default runtime data directory: **`%LocalAppData%\CustomerIssuesManager\`** (DB, `Attachments/`, `Backups/`, `Logs/`, `settings.json`, drafts) so future `v1.0 → v1.1 → v1.2` app folder replacements never touch user data.
  - Automatic **Portable Mode**: presence of a `portable.mode` marker file next to `CustomerIssuesManager.exe` keeps all data inside the executable directory.
  - First-run legacy migration copies existing data with `PRAGMA integrity_check;` verification and a completion marker — **never auto-deletes** original legacy files.
- **Publishing Format (`v1.0.0` — Sprint 27C):** `dotnet publish` as **`win-x64` Self-Contained Folder** (NOT `PublishSingleFile`) to avoid native DLL (`e_sqlite3`, `SkiaSharp`/`QuestPDF`) and bundled Arabic font issues.
- **Reporting & Printing:** Keep `QuestPDF Community` (`LicenseType.Community`) with bundled OFL Arabic TTF font; native WPF `FlowDocument` for printing; `ClosedXML` for `.xlsx` export.
- **Delete & Recycle Bin Policy:** Standard delete (`Employee` & `Admin`) soft-deletes Cases and Correspondences into the Recycle Bin (preserving managed files on disk), while **Restore**, **Permanent Delete**, and **Empty Recycle Bin** are strictly **Admin-only**.
- **DI Pattern:** Explicit DI factory delegates in `App.xaml.cs` (always wire new optional dependencies explicitly while keeping test-friendly constructors).
- **Strict Constraints:**
  - ZERO new NuGet packages without explicit approval.
  - ZERO `U+FE0F` variation selector characters in any `.cs` or `.xaml` file.
  - Never edit existing migrations (1–16). Keep `ProductVersion = "8.0.0"` until Sprint 27A upgrades the platform to EF Core 10.
  - Never modify `.github/workflows/*` without explicit approval (explicitly approved ONLY in Sprint 27A to update `setup-dotnet` to `10.0.x`).
  - Never stage/commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `Logs/`, or `settings.json`.
  - All user-facing UI strings in clear Egyptian Arabic (RTL), styled with `AppTheme.xaml` and using `WpfMessageBox` / `ArabicConfirmDialog` / `BusyScope`.

---

## 2. Completed & Merged History on `main` (Clean `.NET 8` Baseline)

- **Phase 0 – Phase 4 (Sprints 1–18):** Core schema migrations, `SubscriberNumberFormatter`, managed attachment copy/link/move/ZIP backup, correspondence edit & reply tracking, priority & responsible employee, CSV/Excel/PDF exports, native RTL printing, `AppTheme.xaml` (WCAG AA), `DbContextLease` & performance indexes, extra fields (`Case.Title`, `ManualReferenceNumber`), PBKDF2 authentication & RBAC roles.
- **Sprints 19–21:** Case numbering (`AddCaseNumber`) & monthly grouping view (`feature/case-numbering-and-monthly-view`), Productivity Pack (`feature/productivity-pack`: pending-replies correspondence tracking & `PendingCorrespondencesWindow`, multi-file & drag-and-drop attachments with quick open, editable `SentDate` with yearly sequence recalculation, `CaseDetailWindow` parity, draft attachments for new cases).
- **Step 0 (`fix/ci-and-p0-dialog-hang`):** Repaired `dotnet-desktop.yml`, fixed closing guards in password dialogs, stabilized `LastAdminGuard` tests.
- **Sprint 22 (`feature/categories-and-audit-viewer`) — Merged (278/278 tests):** Migration #12 (`AddCategoryIsActive`), Admin-only `ManageCategoriesWindow`, full flat-JSON audit coverage (zero secrets), Arabic `AuditLogDiffHelper` + `AuditLogDetailsDialog` + Admin-only `AuditLogWindow` with CSV export, `LoggingService` daily rotation in `Logs/` with full `exception.ToString()`.
- **Sprint 23 (`fix/backup-paths-and-portability`) — Merged (293/293 tests):** Migration #13 (`MigrateAttachmentPathsToRelative`), Full ZIP Backup & Restore (DB + Attachments + `manifest.json` SHA-256 + Zip Slip guard + `-wal`/`-shm` cleanup + full rollback), smart `PRAGMA integrity_check`, GFS rotation (30d daily / 12w weekly), secondary backup folder + Dashboard warning banner, relative `Case_<id>/<file>` paths + copy-only default, atomic `settings.json` with corrupt-file recovery, `StartupEnvironmentValidator`, and `SingleInstanceGuard` (`Mutex`).
- **Sprint 24 (`fix/auth-ui-concurrency-hardening`) — Merged (299/299 tests):** Migration #14 (`AddCaseConcurrencyVersion`), PBKDF2 600,000 iterations + transparent re-hash, progressive failed-login lockout + Admin unlock, mandatory temporary passwords for new employees, closed open login self-setup, core active-session actor check, `Case.RowVersion` optimistic concurrency, `CaseDetailWindow` unsaved-changes close guard + rapid sequential entry, `CaseDateValidator`, `ArabicConfirmDialog`, bottom-corner toast, disabled controls with tooltips, and filter-preserving refreshes.
- **Sprint 25 (`feature/recycle-bin-and-sequence-safety`) — Merged (306/306 tests):** Migration #15 (`AddSoftDeleteAndSequenceCounters`), Soft-delete & Global Query Filters (`Case`, `Correspondence`, `Attachment`; `AuditLog` unfiltered), Admin-only `RecycleBinWindow` (Restore, Permanent Delete with post-commit file cleanup, Empty), monotonic `SequenceCounters` + filtered `UNIQUE` index on `Correspondences.YearlySequenceNumber`, and pre-restore impact preview + unmatched `Case_*` folder archiving (`Archived_Restore_*`).
- **Sprint 26 (`feature/customers-search-and-exports`) — Merged (313/313 tests):** Migration #16 (`AddCustomersRegistryAndReplyTracking`, exact SQL ↔ C# `NormalizedSubscriberNumber` backfill parity + `Correspondences.RequiresReply` / `ExpectedReplyDate`), standalone `CustomersWindow` & `SubscriberProfileWindow` (with Add-mode auto-fill and Admin-only delete preserving cases), `CaseAgingHelper` (4 active-case aging buckets), phone & «بحث شامل» search, expected-reply presets & overdue chip in `PendingCorrespondencesWindow`, SQL-aggregated Dashboard analytics (`ReceivedDate ?? CreatedDate`, clickable drill-down cards, Aging PDF/Print/Excel reports), and off-UI-thread cancellable 21-column Excel/CSV export via `ExportProgressDialog` with atomic temp-file cleanup.

---

## 3. Next Planned Roadmap (Gated Releases)

1. **Sprint 27A (`chore/upgrade-net10-ef10`):** Pure platform upgrade to `net10.0-windows` + `EF Core 10`, remove unused `CsvHelper`, update `dotnet-desktop.yml` to `10.0.x`, verify EF10 `PendingModelChangesWarning` & legacy DB migrations (0 behavior/UI changes).
2. **Sprint 27B (`feature/stability-lock-and-data-dir`):** Audit/harden all `async void` handlers, Auto-Save Draft & recovery, Quick Session Lock (`Ctrl+L`) + Idle Auto-Lock with password & safe user switch, and Option A Data Directory separation (`%LocalAppData%\CustomerIssuesManager\` + `portable.mode` + safe non-destructive legacy migration).
3. **Sprint 27C (`release/v1.0.0-a11y-and-publish`):** Terminology unification (`UI-UX-7`), `AutomationProperties` / `TabIndex` / `125%`–`150%` DPI at `1366×768` (`UI-UX-8`), `win-x64` Self-Contained Folder publish profile, `CHANGELOG.md` + `RELEASE_GUIDE.md`, clean-folder Smoke Test, and Tag **`v1.0.0`**.
4. **Sprint 28A (`refactor/shared-case-editor-control`):** Extract shared `CaseEditorViewModel` + `CaseEditorControl` (`UserControl`) across `CaseDetailWindow` and `MainWindow` with unit tests.
5. **Sprint 28B (`refactor/mainwindow-mvvm-split`):** Split remaining `MainWindow.xaml.cs` into focused ViewModels (`CaseListViewModel`, `CaseCorrespondencesViewModel`, `CaseAttachmentsViewModel`, `CaseAuditTabViewModel`) with unit tests, full regression, and **`v1.1` Foundation** release/tag before Sprints 29–32.