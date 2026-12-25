# PROJECT_STATE.md — cust_c (CustomerIssuesManager)

**Last Updated:** 2026-12-25 (After Sprint 17 merge to `main`)  
**Repository:** `C:\Projects\cust_c`  
**Read-Only Legacy Reference:** `C:\Projects\cust_test5` (Windows `attrib +R`, remote removed — NEVER modify)  
**Active Branch:** `main`  
**Build Status (`dotnet build -c Release`):** 0 Errors (only pre-existing `WFAC010` WinForms DPI manifest warning)  
**Test Status (`dotnet test -c Release`):** **199 / 199 Passed** (0 failed, 0 skipped)

---

## 1. Architecture & Locked Decisions

- **Solution Projects:**
  - `CustomerIssuesManager` — .NET 8 WPF desktop UI (Arabic RTL, `Styles/AppTheme.xaml`, `Segoe UI`, WCAG AA contrast, `PerMonitorV2` DPI + `WindowBoundsHelper`).
  - `CustomerIssuesManager.Core` — Domain models, EF Core `8.0.0` + SQLite, migrations, business/export/report services.
  - `CustomerIssuesManager.Core.Tests` — xUnit test suite targeting `net8.0-windows`.
- **Database Lifecycle & Concurrency:**
  - Unified path resolution via `DatabasePathResolver` rooted under `AppContext.BaseDirectory` for Database, `Backups`, and `Attachments`.
  - Short-lived contexts via `IDbContextFactory<AppDbContext>` registered in `App.xaml.cs` with explicit DI factory delegates (`ValidateScopes = true, ValidateOnBuild = true` tested) plus internal `DbContextLease` preserving legacy `AppDbContext` constructors for in-memory tests.
  - All read-only queries use `.AsNoTracking()`; write operations explicitly copy editable fields and preserve immutable metadata (`CreatedDate`, `CreatedById`, `YearlySequenceNumber`).
  - Startup runs `DatabaseMigrationService` with mandatory pre-migration backup (`SqliteConnection.BackupDatabase`) before `MigrateAsync()`.
  - Restore flow uses SQLite Backup API + `SqliteConnection.ClearAllPools()` + live UI refresh.
  - `SettingsWindow` displays the active resolved DB path as read-only with a `"📂 فتح مجلد قاعدة البيانات"` button.
- **EF Core Migrations (9 total — NEVER edit existing migrations):**
  - Latest migration: `20261225173653_AddCaseTitleAndCorrespondenceRef` (adds nullable `Cases.Title` [200], nullable `Correspondences.ManualReferenceNumber` [100], and non-unique `IX_Correspondences_ManualReferenceNumber`).
  - **EF Core 8 Rule:** Global `dotnet-ef` on this machine may be 9.x; always verify new migration `.Designer.cs` files and `AppDbContextModelSnapshot.cs` keep `ProductVersion = "8.0.0"` with zero EF9-only syntax.
- **Domain Conventions:**
  - `SubscriberNumber`: Canonical 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits) via `SubscriberNumberFormatter`. Never invent labels for the 7 groups. Legacy non-conforming rows open verbatim and remain saveable if unmodified; duplicates show a non-blocking Egyptian Arabic warning.
  - `YearlySequenceNumber`: Format `YYYY-NNNN` (e.g., `2026-0001`), collision-safe via per-DB `SemaphoreSlim` + max-sequence transaction + retry; immutable on edit.
  - `AuditLogs`: Strictly compact flat anonymous/DTO JSON payloads (never EF entities with navigation properties). `AuditLogs.CaseId` and `Cases.ResponsibleEmployeeId` are nullable with `DeleteBehavior.SetNull`.
- **Approved Packages:** `ClosedXML` (MIT, `.xlsx` export with CSV/Excel formula-injection guard), `QuestPDF` (Community License, bundled OFL Arabic TTF font), xUnit packages (test project only). Printing uses native WPF `FlowDocument` + `PrintDialog`. ZIP backup uses built-in `System.IO.Compression`. Auth hashing (Sprint 18) will use built-in `System.Security.Cryptography` (`PBKDF2-SHA256`).
- **UI & Repo Hygiene:** All user-facing text in clear Egyptian Arabic. Never modify `.github/workflows`. Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `settings.json`, or stray log files (`task-*.log`).

---

## 2. Completed & Merged Sprints (on `main`)

### Phase 0 — Foundation
- **`chore/db-migrate-and-tests`**: `DatabasePathResolver`, `DatabaseMigrationService`, `SyncExistingSchema`, `PreserveAuditLogsOnCaseDelete`, xUnit test project (6 tests).

### Phase 1 — Core Functional Parity
- **Sprint 1 (`feature/subscriber-number`)**: Canonical `SubscriberNumber` formatting, input helper, duplicate warning, legacy compatibility (74 tests).
- **Sprint 2 (`feature/attachment-copy`)**: Managed vs. linked attachment mode (`AttachmentModeDialog`), collision-safe copy, `FileSize`, safe `DeleteManagedFile` (95 tests).
- **Sprint 3 (`feature/correspondence-edit`)**: `UpdateCorrespondenceAsync` with `YearlySequenceNumber` preservation, `AuditLog`, `CorrespondenceDialog` clipping fix (98 tests).
- **Sprint 4 (`feature/backup-restore`)**: SQLite Backup API backup/restore + `ClearAllPools()` + live UI refresh.

### Phase 2 — Reports, Printing & Status UI
- **Sprint 5 (`feature/excel-export`)**: `ClosedXML` `.xlsx` export, 3 missing CSV columns, formula-injection guard.
- **Sprint 6 (`feature/printing`)**: Native WPF `FlowDocument` RTL Arabic printing.
- **Sprint 7 (`feature/status-bar`)**: Main window status bar and live counters.
- **Sprint 8 (`feature/pdf-reports`)**: `QuestPDF` Arabic PDF case & summary reports with bundled TTF font (145 tests).

### Phase 3 — Schema Extensions
- **Sprint 9 (`feature/correspondence-reply-fields`)**: 5 nullable correspondence reply/tracking fields + migration + UI/Print/PDF (148 tests).
- **Sprint 10 (`feature/case-priority`)**: Case `Priority` field (default Medium) + migration + badges/filters/exports (152 tests).
- **Sprint 11 (`feature/responsible-employee`)**: `ResponsibleEmployeeId` (`ON DELETE SET NULL`) + migration + pickers/filters/exports (157 tests).

### Phase 4 — Stabilization, UX, UI Polish, Architecture & Features
- **Sprint 12 (`fix/phase4-safety-and-bugs`)**: Full validation, inactive employee preservation, safe save on close, AuditLog JSON overflow fix, `LoginWindow`, `Ctrl+Delete`, `PerMonitorV2` DPI & `WindowBoundsHelper`, RTL fixes, separated delete button (163 tests).
- **Sprint 13 (`feature/phase4-tier-a-ux`)**: Dashboard row double-click (`E25`), open case folder (`E23`), `AttachmentDetailsWindow` (`E22`), upgraded `AllCasesWindow` (`E24`), `ShortcutsWindow` (`E13`), dashboard statistics print & PDF reports (`E14`) (173 tests).
- **Sprint 14 (`feature/phase4-tier-b-ui-polish`)**: Unified `Styles/AppTheme.xaml` (WCAG AA + `Segoe UI`), `BusyScope`, empty states & advanced search results grid, `ToolTip`s, `DateDisplayFormatter` (`yyyy/MM/dd`), 8px `GridSplitter`, 5 dead files & fake Dark Mode removed, `Ctrl+Shift+D` wired to `DiagnosticWindow` (178 tests).
- **Sprint 15 (`refactor/phase4-tier-c-architecture`)**: `IDbContextFactory<AppDbContext>` + `DbContextLease` (`#11`), collision-safe yearly correspondence numbering (`#9`), `AddPerformanceIndexes` migration (`#14`), unified `DatabasePathResolver` paths & read-only DB path (`#13`, `#20`), safe `UpdateCaseAsync` (`#10`), `Binding.DoNothing` converters (`#19`) (184 tests).
- **Sprint 16 (`feature/phase4-attachment-actions`)**: `E20` Move attachment to another case (`MoveAttachmentToCaseAsync`, disk+DB rollback safety, Windows lock handling, external-link preservation, dual flat-JSON `AuditLog`, `MoveAttachmentDialog`), `E21` Single-case attachments ZIP backup (`CreateCaseAttachmentsZipAsync`, `AttachmentZipBackupHelper`, `CaseDetailWindow` attachments tab) (195 tests).
- **Sprint 17 (`feature/phase4-extra-fields`)**: `E5` nullable `Case.Title` (search, 14th CSV/Excel column, Print, PDF, UI), `E6` nullable `Correspondence.ManualReferenceNumber` (index, search, audit, Print, PDF, UI), `E8` selectable correspondence author reusing `CreatedById` with inactive-author preservation on edit and separate modifier audit attribution; migration `20261225173653_AddCaseTitleAndCorrespondenceRef` (**199 tests**).

---

## 3. Known Operational Issue to Address Before Release (Observed 2026-12-25)

1. **Legacy DB Bloat (~667 MB for 8 cases):** Residual rows in `AuditLogs` created *before* the Sprint 12 JSON-cycle fix (~253 MB single-row payloads) still occupy SQLite pages until purged and compacted via `VACUUM`.
2. **`BackupService` Failed-Backup & Journal Hygiene Bug:** Interrupted/failed backups left `0 bytes` `.db` files alongside `.db-journal` files, and `CleanupOldBackups()` deletes old `.db` files without removing companion `-journal`/`-wal`/`-shm` files.
   - **Planned fix (in Pre-Release Fix sprint or alongside Sprint 18):**
     - Write SQLite backups to a temp file first, move atomically on success, clean up temp/companion files on failure, and delete companion `-journal`/`-wal`/`-shm` files during `CleanupOldBackups()`.
     - Add an Admin-only maintenance action in `SettingsWindow`: compact database (`VACUUM`) + optional cleanup of oversized pre-Sprint-12 bloated `AuditLogs` payloads (with pre-maintenance backup).

---

## 4. Remaining Roadmap (Approved Order)

1. **Sprint 18 (`feature/phase4-auth-and-roles`) — NEXT:**
   - Code Review `#6` & `#7`: Full local authentication with built-in `PBKDF2-SHA256` salted password hashing + two roles (`Employee` & `Admin`), `AddEmployeeAuthAndRoles` EF Core 8 migration, one-time `InitialAdminSetupDialog` (zero lockout risk on legacy DBs), first-login password setup, `MustChangePassword` + Admin reset, Last-Admin Guard, two-layer RBAC enforcement (Core services + WPF UI).
2. **5-Track Comprehensive Pre-Release Audit (Read-Only Audit + Human Testing):**
   - **Track 1 — Plan Traceability Matrix:** Verify all 61 inventory items, 28 UI observations, and 21 code review items against `main`.
   - **Track 2 — Architecture & Deep Bug-Hunt:** Line-by-line audit for `async void` / re-entrancy, null/legacy edge cases, event/stream/lock leaks, threading/binding safety, EF8 migration integrity, and `BackupService` hygiene.
   - **Track 3 — Multi-Resolution & DPI Matrix:** XAML fixed-size/clipping audit + human testing across `1366×768` (100% & 125%), `1920×1080` (100%/125%/150%), `2560×1440` (150%–200%), and multi-monitor DPI switching.
   - **Track 4 — End-to-End Functional UAT & Next-Version Proposals:** Full UAT on a copy of real/legacy DB + curated roadmap proposals for `v1.1` (Quick Wins) and `v2.0` (Strategic).
   - **Track 5 — Pre-Release Fix (`fix/pre-release-audit`) & `v1.0.0` Release:** Fix all audit findings + `BackupService` & DB `VACUUM`/bloat maintenance tool, package portable `dotnet publish` (`E29`), write `CHANGELOG.md` & `RELEASE_GUIDE.md` (`E31`), and tag `v1.0.0`.