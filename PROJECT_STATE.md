# PROJECT_STATE.md — cust_c (CustomerIssuesManager)

**Last Updated:** 2026-12-26 (After Sprints 19, 20 & 21 Merged to `main`)  
**Repository:** `C:\Projects\cust_c`  
**Read-Only Legacy Reference:** `C:\Projects\cust_test5` (Windows `attrib +R`, remote removed — NEVER modify)  
**Active Branch:** `main` (includes merged `fix/v1.0.0-final-polish`, `feature/case-numbering-and-monthly-view`, and `feature/productivity-pack`)  
**App Version:** `1.0.0` (`<Version>1.0.0</Version>` via `AppVersionHelper`)  
**Build Status (`dotnet build -c Release --no-incremental`):** **0 Error(s), 0 Warning(s)**  
**Test Status (`dotnet test -c Release --no-build`):** **266 / 266 Passed** (0 failed, 0 skipped; deterministic across consecutive runs)  
**Hygiene Verified:** 0 `<UseWindowsForms>` / `WFAC010`, 0 `U+FE0F` variation selectors across `.xaml`/`.cs`, DI `ValidateScopes = true, ValidateOnBuild = true` passing.

---

## 1. Architecture & Locked Decisions

- **Solution Projects:**
  - `CustomerIssuesManager` — .NET 8 WPF desktop UI (Arabic RTL, `Styles/AppTheme.xaml`, `Segoe UI`, WCAG AA contrast, `PerMonitorV2` DPI, native .NET 8 `Microsoft.Win32.OpenFolderDialog`, zero WinForms references, zero `U+FE0F` selectors).
  - `CustomerIssuesManager.Core` — Domain models, EF Core `8.0.0` + SQLite, migrations, business/auth/backup/maintenance/export/report services.
  - `CustomerIssuesManager.Core.Tests` — xUnit test suite targeting `net8.0-windows`.
- **Database Lifecycle, Backup Hygiene & Maintenance:**
  - Unified path resolution via `DatabasePathResolver` rooted under `AppContext.BaseDirectory` for Database, `Backups`, and `Attachments`.
  - Short-lived contexts via `IDbContextFactory<AppDbContext>` + `DbContextLease`; `.AsNoTracking()` on read-only queries; SQL-side `GetCaseStatisticsAsync()` aggregates & `GetActiveCasesAsync()`; immutable metadata preserved on edit (`CaseNumber`, `CreatedDate`, `CreatedById`, `YearlySequenceNumber`, `SentDate`, `PasswordHash`, `MustChangePassword`).
  - `SolvedDate` / `SolvedById`: auto-stamped on create/update into `"تم حلها"`, preserved when edited while `"تم حلها"` or transitioned to `"مغلقة"`, cleared only when reopened to an active status.
  - Startup runs `DatabaseMigrationService` with mandatory pre-migration atomic backup before `MigrateAsync()`.
  - Atomic temp-file backups (`<target>.<guid>.tmp`, `Pooling = false`, 16-byte `"SQLite format 3\0"` check, companion cleanup on failure, `File.Move`), synchronous bounded 15s exit backup in `App.OnExit`, `BackupService.CleanupOldBackups()` enforcing both `BackupCount` and `BackupRetention` (always preserving the newest valid regular backup + all `pre_migration_*`, `pre_restore_*`, `pre_maintenance_*`), `CleanupBackupArtifactsAsync`, and Admin-only `IDatabaseMaintenanceService`.
- **EF Core 8 Migrations (11 total — NEVER edit existing migrations):**
  - Latest: `20261226113200_AddCaseNumber` (`CaseNumber` [20, nullable, `YYYY-MM-NNNN`], hardened SQLite window-function per-month backfill, filtered unique index `IX_Cases_CaseNumber`).
  - **EF Core 8 Rule:** Global `dotnet-ef` CLI may be 9.x while the solution targets EF Core `8.0.0`. Every new migration `.Designer.cs` and `AppDbContextModelSnapshot.cs` MUST keep `ProductVersion = "8.0.0"` with zero EF9-only syntax.
- **Authentication, Session & Locked RBAC Matrix (`Employee` = `موظف`, `Admin` = `مدير النظام`):**
  - `Pbkdf2PasswordHasher` (`v1$PBKDF2-SHA256$100000$<salt>$<hash>`, `FixedTimeEquals`, 6+ non-whitespace chars without trimming). Zero secrets in `AuditLogs` or logs.
  - Case-insensitive `PerformanceNumber` uniqueness (`"emp01"` vs `"EMP01"`).
  - Serialized Last-Admin Guard via shared per-DB `AdminGuardLock` across `AuthService` and `EmployeeService`.
  - Pre-restore SHA-256 `PreRestoreAuthFingerprint` in `App.xaml.cs`, live `SessionChanged` auto-close on demotion (`SettingsWindow`, `DiagnosticWindow`, `ManageEmployeesWindow`), and zombie-free forced logout to `LoginWindow` on self-deactivation.
  - **Both `Employee` & `Admin`:** View/search/filter cases, Dashboard, Pending-Replies tracker, read-only `AuditLogs`; create/edit/delete cases (`Ctrl+Delete`), correspondences, attachments (batch/Drag-and-Drop/Quick-Open), Move Attachment (`E20`), Case ZIP (`E21`); lookup/categories management (Sprint 22); Customers registry view/add/edit (Sprint 24); Print & Export (15-column CSV/Excel, PDF); own password change; read-only backup list.
  - **Strictly `Admin`-ONLY (Core + WPF UI):** Employee/Role/Password-Reset management, manual Backup/Restore & artifact/retention cleanup, `SettingsWindow` & `ISettingsService` writes (`ResetToDefaults()` preserves DB path), `IDatabaseMaintenanceService`, `DiagnosticWindow` (`Ctrl+Shift+D`), Recycle Bin restore & permanent purge (Sprint 23), and Customer deletion (Sprint 24).
- **UI, Search, Numbering & Reporting Conventions:**
  - `CaseNumber`: Official year-month format `YYYY-MM-NNNN` (e.g., `2026-12-0001`), resetting to `0001` each month, generated via per-DB `CaseNumberSequenceLocks` (`int.TryParse` numeric suffix parsing safe past `9999`), immutable on edit.
  - `SubscriberNumber`: Canonical 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits); never invent group labels; legacy non-conforming rows open verbatim & remain saveable if unmodified; duplicate non-blocking Arabic warning.
  - `YearlySequenceNumber`: `YYYY-NNNN` for correspondences, generated for `SentDate.Year` inside per-DB lock/transaction; `SentDate` editable on create (with live async preview) and locked on edit.
  - `ArabicTextNormalizer`: Normalizes `أ/إ/آ/ٱ -> ا`, `ة -> ه`, `ى -> ي`, strips tashkeel/tatweel, converts Arabic-Indic/Persian digits (`٠-٩`, `۰-۹ -> 0-9`) + `٫ -> .` across search and decimal validation without mutating stored text.
  - `MainWindow` 500+ Cases UX: Quick Filter Chips (`النشطة`/`عاجلة`/`الشهر الحالي`/`الكل`), `MonthComboBox` + `YearComboBox`, collapsible monthly grouping (`تجميع شهري`) with `VirtualizingPanel.IsVirtualizingWhenGrouping="True"` + `Recycling`, 200ms debounced instant search with unsaved-changes-safe `Enter` quick-open, filter-preserving in-place `Ctrl+S` save, `"🧹 مسح الفلاتر"` + active filter badge.
  - `WindowBoundsHelper`: Win32 `MonitorFromWindow` + `GetMonitorInfoW` + `GetDpiForMonitor` + `TransformFromDevice` + `StateChanged` (`Maximized -> Normal`) and `DpiChanged` clamping for `1366×768 @ 125%` (`1092×574 DIPs`) and multi-monitor setups.
  - `ValidationHelper`: `ConditionalWeakTable`, WCAG AA `#B91C1C` on `#FDEEEC`, `ClearValue(...)` style restoration, original `ToolTip` preservation, unified `TryParseNonNegativeDecimal`.
  - `LoadingService` (`IsLoading` shortcut busy guard) & `NotificationService` (`ShowNotifications` respected for `Info`/`Success`, always shows `Warning`/`Error`).
  - Exports & Reports: 15-column CSV & Excel (`ClosedXML`, formula-injection guarded), native WPF `FlowDocument` printing (11-column landscape cases list + portrait single case/stats + explicit A4 `PageWidth`), `QuestPDF` (Community License, lazy bundled Cairo TTF, atomic `.tmp` writes).
  - Repo hygiene: Never modify `.github/workflows`, `../cust_test5`, or stage/commit `*.db*`, `Backups/`, `Attachments/`, `settings.json`, `output.txt`, or `task-*.log`.

---

## 2. Completed & Merged Milestones (on `main`)

- **Phases 0–3:** `chore/db-migrate-and-tests` (6), Sprints 1–11 (157 tests).
- **Phase 4:** Sprints 12–18 + `fix/db-maintenance-and-backup-hygiene` (215 tests).
- **Pre-Release Audits & Hardening:**
  - Read-Only Audits Tracks 1–3, **Track 5A (`fix/pre-release-core-and-safety`, 233 tests)**, **Track 5B (`fix/pre-release-ui-dpi-and-polish`, 0 Errors/0 Warnings, 233 tests)**, Fresh-Eyes Expert Audit (`9.1 / 10`).
- **Sprint 19 — `fix/v1.0.0-final-polish` (merged, 258/258 tests):**
  - Bucket A (`B-01`, `B-02`, `B-03`, `B-07`, `B-11`, `U-01`), P2 fixes (`B-04`, `B-05`, `B-06`, `B-09`, `B-13`), Arabic Smart Search Normalization (`B-1` `ArabicTextNormalizer`), Filter-Preserving In-Place Save & SQL/Virtualization Scaling (`B-2` / `B-10` / `U-02` / `U-03`).
- **Sprint 20 — `feature/case-numbering-and-monthly-view` (merged, 263/263 tests):**
  - EF8 Migration `20261226113200_AddCaseNumber` (`YYYY-MM-NNNN` per-month reset + backfill), `CaseNumberHelper`, collision-safe generation & immutability, Quick Filter Chips, `MonthComboBox`, collapsible virtualized monthly grouping (`تجميع شهري`), compact case cards, 200ms debounced search + `Enter` quick-open, clickable copyable `CaseNumber` badge, 15-column CSV/Excel & 11-column Print/PDF parity.
- **Sprint 21 — `feature/productivity-pack` (merged, 266/266 tests):**
  - Pending-Replies Tracker (`B-5` — `PendingCorrespondenceItem`, `GetPendingReplyCorrespondencesAsync`, `PendingCorrespondencesWindow`, live header buttons in `DashboardWindow` & `MainWindow`, inline reply & filter-resetting jump-to-case).
  - Multi-File & Drag-and-Drop Attachments + Quick Open (`B-4` / `U-07` — batch `AttachmentModeDialog`, `AttachmentQuickActionHelper`, `Multiselect = true`, busy-guarded Drag-and-Drop, `Enter`/toolbar/context-menu quick open & Explorer reveal).
  - Editable Correspondence `SentDate` (`B-7` / `U-08` — `SentDatePicker` driving `SentDate.Year` sequence generation & live preview, locked on edit), `CaseDetailWindow` reply-columns parity, and New-Case Draft Attachments.

---

## 3. Remaining Pre-`v1.0.0` Execution Roadmap (Sprints 22–24 + Release)

> **Rule:** Strict sequential branching and merging on `main`. Every sprint runs `dotnet build -c Release --no-incremental` (0 Errors, 0 Warnings), `dotnet test -c Release --no-build` twice consecutively (100% pass), 0 `U+FE0F` sweep, and manual UI check before merging to `main`.

### Sprint 22 — `feature/categories-and-audit-viewer` *(NEXT — Prompt Ready, EF8 Migration `AddCategoryIsActive`)*
- **Issue Categories Management (`B-3`):** Add `IssueCategory.IsActive` (default `true`) + EF8 migration `AddCategoryIsActive`; CRUD service methods with Arabic-normalized duplicate guard, `#RRGGBB` validation, last-active-category protection, hard-delete blocked when referenced by any case, and legacy-inactive category retention in Edit/Filter dropdowns; new `ManageCategoriesWindow` (WCAG AA swatches, live preview, accessible to both `Employee` & `Admin`).
- **Complete Audit Trail & Arabic Diff Viewer (`B-8` / `B-6` / `U-10`):** Add flat-DTO `AuditLogs` to `DeleteCorrespondenceAsync` (burning `YearlySequenceNumber`), `AddAttachmentAsync`/`DeleteAttachmentAsync`, and `EmployeeService` create/update/deactivate (zero password leakage); add pure `AuditLogDiffHelper` + shared 3-row RTL `AuditLogDetailsDialog` (`الحقل` | `القيمة السابقة` | `القيمة الجديدة`) wired to double-click & toolbar in both `MainWindow` and `CaseDetailWindow`.

### Sprint 23 — `feature/recycle-bin-soft-delete` *(EF8 Migration `AddSoftDeleteSupport`)*
- **Soft-Delete & Recycle Bin (`C-5`):**
  - Add `IsDeleted`, `DeletedDate`, `DeletedById` to `Case` and `Correspondence` with EF Core global query filters (preserving `CaseNumber` & `YearlySequenceNumber` uniqueness across soft-deleted rows so deleted numbers are never reused).
  - Soft-deleting a case preserves managed attachment files on disk so Restore recovers everything intact; **Admin-only `RecycleBinWindow`** provides Restore and Permanent Purge (hard-deleting DB rows and cleaning up managed disk files `B-12` on purge).

### Sprint 24 — `feature/customers-registry` *(EF8 Migration `AddCustomersRegistry`)*
- **Dedicated Customers Master Registry (`C-1` / `E7`):**
  - Add `Customers` table (`Id`, `Name`, `SubscriberNumber`, `Phone`, `Address`, `Notes`, `CreatedDate`, `ModifiedDate`) + nullable `Cases.CustomerId` FK (`DeleteBehavior.SetNull`) + non-destructive migration Backfill grouping existing non-deleted cases by canonical `SubscriberNumber`.
  - New `CustomersWindow` displaying full subscriber profile and historical timeline of non-deleted cases & correspondences; typing/selecting a known `SubscriberNumber` in `CaseDetailWindow`/`MainWindow` offers auto-fill of customer details.
  - RBAC: `Employee` & `Admin` can view/add/edit customers; customer deletion is `Admin`-only.

### Track 4 & Track 5C — `release/v1.0.0` *(Final UAT & Packaging)*
- Full end-to-end human UAT on an isolated copy of the real/legacy DB across `1366×768 @ 125%`, `1920×1080`, and multi-monitor DPI.
- Portable `dotnet publish` (`E29`) verified cleanly on Release with 0 Errors / 0 Warnings.
- Write `CHANGELOG.md` and `RELEASE_GUIDE.md` (`E31`), optionally remove unused `CsvHelper` package (`B-14`), finalize `PROJECT_STATE.md`, merge to `main`, and tag **`v1.0.0`**.

---

## 4. Deferred Beyond `v1.0.0` (`v2.0` / Out of Scope)

- **v2.0 Strategic:** SLA deadlines & overdue escalation (`C-2`), printable official outgoing Arabic letter templates (`C-3`), multi-user LAN backend option with optimistic concurrency (`C-4`), full `AutomationProperties`/`TabIndex` accessibility sweep.
- **Out of Scope / Forbidden:** Web version (`E17`), touching `.github/workflows`.

---

## 5. Immediate Next Action

1. Commit this updated `PROJECT_STATE.md` to `main`.
2. Start **Sprint 22 (`feature/categories-and-audit-viewer`)** in a fresh Antigravity chat using the prepared Sprint 22 prompt.