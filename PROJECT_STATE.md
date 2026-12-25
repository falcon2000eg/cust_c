# PROJECT_STATE.md — cust_c (CustomerIssuesManager)

**Last Updated:** 2026-12-25 (After Sprint 15 merge to `main`)  
**Repository:** `C:\Projects\cust_c`  
**Read-Only Legacy Reference:** `C:\Projects\cust_test5` (Windows `attrib +R`, remote removed — NEVER modify)  
**Active Branch:** `main`  
**Build Status (`dotnet build -c Release`):** 0 Errors (only pre-existing `WFAC010` WinForms DPI manifest warning)  
**Test Status (`dotnet test -c Release`):** **184 / 184 Passed** (0 failed, 0 skipped)

---

## 1. Architecture & Locked Decisions

- **Solution Projects:**
  - `CustomerIssuesManager` — .NET 8 WPF desktop UI (Arabic RTL, `Styles/AppTheme.xaml`, `Segoe UI`, WCAG AA contrast, `PerMonitorV2` DPI + `WindowBoundsHelper`).
  - `CustomerIssuesManager.Core` — Domain models, EF Core `8.0.0` + SQLite, migrations, business/export/report services.
  - `CustomerIssuesManager.Core.Tests` — xUnit test suite targeting `net8.0-windows`.
- **Database Lifecycle & Concurrency:**
  - Unified path resolution via `DatabasePathResolver` rooted under `AppContext.BaseDirectory` for Database, `Backups`, and `Attachments`.
  - Short-lived contexts via `IDbContextFactory<AppDbContext>` registered in `App.xaml.cs` with explicit DI factory delegates for `CaseService`, `EmployeeService`, `AuthService`, and `DatabaseMigrationService` (plus internal `DbContextLease` preserving legacy `AppDbContext` constructors for in-memory tests).
  - All read-only queries use `.AsNoTracking()`; write operations explicitly copy editable fields and preserve immutable metadata (`CreatedDate`, `CreatedById`, `YearlySequenceNumber`).
  - Startup runs `DatabaseMigrationService` with mandatory pre-migration backup (`SqliteConnection.BackupDatabase`) before `MigrateAsync()`.
  - Restore flow uses SQLite Backup API + `SqliteConnection.ClearAllPools()` + live UI refresh.
  - `SettingsWindow` displays the active resolved DB path as read-only with a `"📂 فتح مجلد قاعدة البيانات"` button and directs users to Restore Backup for switching data.
- **EF Core Migrations (8 total — NEVER edit existing migrations):**
  - Latest migration: `20261225163747_AddPerformanceIndexes` (6 net-new non-unique indexes + idempotent `CREATE INDEX IF NOT EXISTS` for 5 pre-existing FK indexes; `Down()` drops only the 6 new indexes).
  - **EF Core 8 Rule:** Global `dotnet-ef` on this machine may be 9.x; always verify new migration `.Designer.cs` files and `AppDbContextModelSnapshot.cs` keep `ProductVersion = "8.0.0"` with zero EF9-only syntax.
- **Domain Conventions:**
  - `SubscriberNumber`: Canonical 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits) via `SubscriberNumberFormatter`. Never invent labels for the 7 groups. Legacy non-conforming rows open verbatim and remain saveable if unmodified; duplicates show a non-blocking Egyptian Arabic warning.
  - `YearlySequenceNumber`: Format `YYYY-NNNN` (e.g., `2026-0001`), collision-safe via per-DB `SemaphoreSlim` + max-sequence transaction + retry; immutable on edit.
  - `AuditLogs.CaseId` and `Cases.ResponsibleEmployeeId`: nullable with `DeleteBehavior.SetNull`.
- **Approved Packages:** `ClosedXML` (MIT, `.xlsx` export with CSV formula-injection guard), `QuestPDF` (Community License, bundled OFL Arabic TTF font), xUnit packages (test project only). Printing uses native WPF `FlowDocument` + `PrintDialog` (zero external packages).
- **UI & Repo Hygiene:** All user-facing text in clear Egyptian Arabic. Never modify `.github/workflows`. Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `settings.json`, or stray log files.

---

## 2. Completed & Merged Sprints (on `main`)

### Phase 0 — Foundation
- **`chore/db-migrate-and-tests`**: `DatabasePathResolver`, `DatabaseMigrationService`, `SyncExistingSchema`, `PreserveAuditLogsOnCaseDelete`, and xUnit test project bootstrap (6 tests).

### Phase 1 — Core Functional Parity
- **Sprint 1 (`feature/subscriber-number`)**: Canonical `SubscriberNumber` formatting, input helper, duplicate warning, legacy compatibility (74 tests).
- **Sprint 2 (`feature/attachment-copy`)**: Managed vs. linked attachment mode (`AttachmentModeDialog`), collision-safe copy, `FileSize` display, safe `DeleteManagedFile` (95 tests).
- **Sprint 3 (`feature/correspondence-edit`)**: `UpdateCorrespondenceAsync` with `YearlySequenceNumber` preservation, `AuditLog`, `CorrespondenceDialog` clipping fix (98 tests).
- **Sprint 4 (`feature/backup-restore`)**: SQLite Backup API backup/restore + `ClearAllPools()` + live UI refresh.

### Phase 2 — Reports, Printing & Status UI
- **Sprint 5 (`feature/excel-export`)**: `ClosedXML` `.xlsx` export, 3 missing CSV columns, formula-injection guard.
- **Sprint 6 (`feature/printing`)**: Native WPF `FlowDocument` RTL Arabic printing replacing `Process.Start("print")`.
- **Sprint 7 (`feature/status-bar`)**: Main window status bar and live counters.
- **Sprint 8 (`feature/pdf-reports`)**: `QuestPDF` Arabic PDF case & summary reports with bundled TTF font (145 tests).

### Phase 3 — Schema Extensions
- **Sprint 9 (`feature/correspondence-reply-fields`)**: 5 nullable correspondence reply/tracking fields + migration + UI/Print/PDF (148 tests).
- **Sprint 10 (`feature/case-priority`)**: Case `Priority` field (default Medium) + migration + badges/filters/exports (152 tests).
- **Sprint 11 (`feature/responsible-employee`)**: `ResponsibleEmployeeId` (`ON DELETE SET NULL`) + migration + pickers/filters/exports (157 tests).

### Phase 4 — Stabilization, UX, UI Polish & Architecture
- **Sprint 12 (`fix/phase4-safety-and-bugs`)**: Full validation, inactive employee preservation, safe save on close, AuditLog JSON overflow fix, `LoginWindow`, `Ctrl+Delete`, `PerMonitorV2` DPI & `WindowBoundsHelper`, RTL fixes, separated delete button (163 tests).
- **Sprint 13 (`feature/phase4-tier-a-ux`)**: Dashboard row double-click (`E25`), open case folder (`E23`), `AttachmentDetailsWindow` (`E22`), upgraded `AllCasesWindow` filtering & empty states (`E24`), `ShortcutsWindow` (`E13`), dashboard statistics print & PDF reports (`E14`) (173 tests).
- **Sprint 14 (`feature/phase4-tier-b-ui-polish`)**: Unified `Styles/AppTheme.xaml` (WCAG AA + `Segoe UI`), `BusyScope`, empty states & advanced search results grid, `ToolTip`s, `DateDisplayFormatter` (`yyyy/MM/dd`), 8px `GridSplitter`, 5 dead files & fake Dark Mode removed, `Ctrl+Shift+D` wired to `DiagnosticWindow` (178 tests).
- **Sprint 15 (`refactor/phase4-tier-c-architecture`)**: Replaced shared `AppDbContext` with `IDbContextFactory<AppDbContext>` + `DbContextLease` (`#11`), collision-safe yearly correspondence numbering (`#9`), `AddPerformanceIndexes` migration with 11 SQLite indexes (`#14`), unified `DatabasePathResolver` paths & read-only DB path in `SettingsWindow` (`#13`, `#20`), safe `UpdateCaseAsync` field copying (`#10`), and `Binding.DoNothing` converter hardening (`#19`) (**184 tests**).

---

## 3. Remaining Roadmap

1. **Sprint 16 (`feature/phase4-attachment-actions`) — NEXT:**
   - `E20`: Move attachment to another case (`MoveAttachmentToCaseAsync`, disk+DB rollback safety, external-link preservation, dual-case `AuditLog`, `MoveAttachmentDialog`).
   - `E21`: Single-case attachments ZIP backup (`System.IO.Compression`, collision-safe entry names, missing-file resilience, `SaveFileDialog` + `BusyScope`).
2. **Sprint 17 (`feature/phase4-extra-fields`):**
   - `E5`: Dedicated Case Title field.
   - `E6`: Manual/paper correspondence reference number.
   - `E8`: Selectable correspondence author employee.
3. **Sprint 18 (`feature/phase4-auth-and-roles`) — Pending User Decision:**
   - Code Review `#6` & `#7`: Employee passwords (hashed) and Admin/Employee role permissions.
4. **Comprehensive Audit & Release `v1.0`:**
   - Full functional, architectural, and roadmap audit (61-item inventory, 28 UI items, 21 code review items).
   - Release packaging (`dotnet publish`), `CHANGELOG.md` (`E29`), `RELEASE_GUIDE.md` (`E31`), and UAT on a copy of real data.