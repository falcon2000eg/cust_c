# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

**Last Updated:** 2026-12-30  
**Current Branch:** `main`  
**Build Status:** `dotnet build -c Release` → **0 Errors, 0 Warnings**  
**Test Status:** `dotnet test -c Release` → **306 / 306 Passed** (verified 2x consecutively; `LastAdminGuard` stable 10/10)  
**CI Status:** GitHub Actions (`dotnet-desktop.yml`) active and green  
**EF Core Migrations Count:** **15** (latest: `20261230181712_AddSoftDeleteAndSequenceCounters`, pinned to `ProductVersion = "8.0.0"`)

---

## 1. Workspace & Workflow Rules

- **Repo Root:** `C:\Projects\cust_c` (`.NET 8` WPF C# / SQLite / EF Core 8)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5` (strictly read-only — never modify or commit)
- **Master Roadmap:** `MASTER_IMPROVEMENT_PLAN.md` (approved & committed — source of truth for Sprint 26+)
- **Agent Guidelines:** `AGENTS.md` (mandatory on every sprint; Antigravity IDE, Neon High, Request Review mode)

### Locked Architecture & Security Decisions
- Single workstation architecture with local SQLite (`DatabasePathResolver` under `AppContext.BaseDirectory`, WAL mode, pre-migration backup via `DatabaseMigrationService`, `DbContextLease` + per-DB `SemaphoreSlim` locks).
- Keep `QuestPDF Community` (`LicenseType.Community`) with bundled OFL Arabic TTF font; native WPF `FlowDocument` for printing; `ClosedXML` for `.xlsx` export.
- Delete & Recycle Bin Policy: Standard delete (`Employee` & `Admin`) soft-deletes Cases and Correspondences into the Recycle Bin (preserving managed files on disk), while **Restore**, **Permanent Delete**, and **Empty Recycle Bin** are strictly **Admin-only**.
- Explicit DI factory delegates in `App.xaml.cs` (always wire new optional dependencies explicitly in `App.xaml.cs` while keeping test-friendly constructors).
- **Strict Constraints:**
  - ZERO new NuGet packages without explicit approval.
  - ZERO `U+FE0F` variation selector characters in any `.cs` or `.xaml` file.
  - `ProductVersion = "8.0.0"` in all new EF Core migrations and `AppDbContextModelSnapshot.cs` (until the dedicated .NET 10 upgrade sprint); never edit existing migrations.
  - Never modify `.github/workflows/*` without explicit approval; never stage/commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `Logs/`, or `settings.json`.
  - All user-facing UI strings in clear Egyptian Arabic (RTL), styled with `AppTheme.xaml` and using `WpfMessageBox` / `ArabicConfirmDialog` / `BusyScope`.

---

## 2. Completed & Merged History on `main`

- **Phase 0 – Phase 4 (Sprints 1–18):** Core schema migrations, `SubscriberNumberFormatter`, managed attachment copy/link/move/ZIP backup, correspondence edit & reply tracking, priority & responsible employee, CSV/Excel/PDF exports, native RTL printing, `AppTheme.xaml` (WCAG AA), `DbContextLease` & performance indexes, extra fields (`Case.Title`, `ManualReferenceNumber`), PBKDF2 authentication & RBAC roles.
- **Sprints 19–21:** Case numbering (`AddCaseNumber`) & monthly grouping view (`feature/case-numbering-and-monthly-view`), Productivity Pack (`feature/productivity-pack`: pending-replies correspondence tracking & `PendingCorrespondencesWindow`, multi-file & drag-and-drop attachments with quick open, editable `SentDate` with yearly sequence recalculation, `CaseDetailWindow` parity, draft attachments for new cases).
- **Step 0 (`fix/ci-and-p0-dialog-hang`):** Repaired `dotnet-desktop.yml` (removed duplicate workflow), fixed closing guards in `InitialAdminSetupDialog`, `ChangePasswordDialog`, and `AdminResetPasswordDialog`, and stabilized `LastAdminGuard` tests.
- **Sprint 22 (`feature/categories-and-audit-viewer`) — Merged to `main` (278/278 tests):**
  1. **Categories Management:** `IssueCategory.IsActive` + clean `20261230165117_AddCategoryIsActive` migration (#12); `CategorySummary`, `CategoryPickerOption` (active-only for new cases, inactive preserved on edit & filters), Admin-only `ManageCategoriesWindow` with `SessionChanged` auto-close, Last-Active-Category Guard, safe delete guard, and cross-window refresh.
  2. **Complete Audit Coverage (Flat DTO JSON, Zero Secrets):** Atomic transaction audit logging for correspondence delete, attachment add/delete, employee CRUD + `passwordChanged: true`, CSV/Excel/PDF/AuditLog CSV exports, manual backup, and post-restore audit entry inside the restored DB.
  3. **Arabic Audit Diff Viewer & Global Audit Window:** `AuditLogDiffHelper`, `AuditLogQuery`, `AuditLogDetailsDialog` (wired into `MainWindow`, `CaseDetailWindow`, and `AuditLogWindow`), and Admin-only `AuditLogWindow` with SQL-level filters, 1,000-row cap, and UTF-8 BOM CSV export with OWASP formula-injection guard.
  4. **`LoggingService` Upgrade:** Daily rotating logs under `Logs/app-yyyy-MM-dd.log`, full `exception.ToString()`, 30-day startup cleanup, `DiagnosticWindow` integration (`FileShare.ReadWrite`), and `Logs/` in `.gitignore`.
- **Sprint 23 (`fix/backup-paths-and-portability`) — Merged to `main` (293/293 tests):**
  1. **Full Backup & Restore (ZIP: DB + Managed Attachments), Smart Integrity, GFS Rotation & Secondary Backup:** `CreateFullBackupAsync` packaging `SqliteConnection.BackupDatabase` snapshot + managed `Attachments/` tree + `manifest.json` (SHA-256 checksums + missing-attachment scan); pre-acceptance `PRAGMA integrity_check` / `quick_check`; unified `.zip` and legacy `.db` validation & restore with strict Zip Slip guard, `-wal`/`-shm`/`-journal` cleanup, staged swap with full DB + Attachments rollback, post-restore `MigrateAsync()`, and non-fatal `"استعادة نسخة احتياطية"` audit entry; GFS rotation (30d daily + 12w weekly across `.db` and `.zip` pools preserving newest backup, `pre_*`, and user files); best-effort atomic secondary backup replication + `GetBackupHealthStatus()` & Dashboard `BackupHealthWarningBanner`.
  2. **Relative Attachment Paths, Portability & Copy-Only Default:** Migration #13 (`20261230172355_MigrateAttachmentPathsToRelative`, idempotent SQL converting managed paths to canonical relative `Case_<id>/<file>` while leaving external links untouched); centralized `IFileManagerService.ResolveAttachmentPath` and `ToStoredManagedPath` across all Core/UI callers; `DatabasePathResolver.ToPortableRelativePathIfUnderBase`; Copy-only `AttachmentModeDialog` for new attachments; Admin-only `MigrateLinkedAttachmentsAsync` and `MigrateManagedAttachmentsDirectoryAsync` in `SettingsWindow`.
  3. **Atomic `settings.json`, Startup Write-Permission Probe & Single-Instance Guard:** Atomic `WriteThrough` + `Flush(true)` + `File.Replace`/`File.Move` saves in `SettingsService` with corrupt-file preservation (`settings.json.corrupt-*`) & default fallback (`CopyToFolder`, 30d/12w); `StartupEnvironmentValidator` & deterministic per-directory `SingleInstanceGuard` (`Mutex`) wired in `App.xaml.cs` before any disk write, auto-backup, or migration.
- **Sprint 24 (`fix/auth-ui-concurrency-hardening`) — Merged to `main` (299/299 tests):**
  1. **Authentication Security Hardening:** Upgraded `Pbkdf2PasswordHasher` to `600,000` SHA-256 iterations with `NeedsRehash` and transparent re-hash of legacy `100,000`-iteration hashes on login; progressive failed-login lockout (`30s → 1m → 2m → 5m → 15m` starting at attempt 5, `TimeProvider`-backed singleton `AuthService`, non-sensitive audit logs, immediate unlock via `AdminResetPasswordAsync`); mandatory temporary password + `MustChangePassword = true` in `EmployeeService.CreateEmployeeAsync` and `ManageEmployeesWindow`; closed open login self-setup in `LoginWindow` while preserving `InitialAdminSetupDialog`; core `ResolveAuthenticatedActorId` active-session enforcement in `CaseService`.
  2. **Optimistic Concurrency (`RowVersion`) & Fresh Selection:** Added `Case.RowVersion` (`default = 1`) + clean Migration #14 (`20261230174936_AddCaseConcurrencyVersion`, `AddColumn` only, `ProductVersion = "8.0.0"`); `CaseConcurrencyConflictException` with dual pre-save + SQLite `WHERE RowVersion = @orig` check and post-commit `RowVersion` sync; `MainWindow` fresh DB read on case selection and Arabic conflict-reload prompts in `MainWindow` and `CaseDetailWindow`.
  3. **`CaseDetailWindow` Close Guard & Rapid Sequential Entry:** `_isLoading`-guarded dirty tracking across all inputs and draft attachments with 3-button Arabic close prompt (`حفظ التعديلات` / `تجاهل والإغلاق` / `رجوع`) using synchronous `e.Cancel = true` before async save; added `➕ حفظ وإضافة جديدة` in Add mode with auto-open in `MainWindow`.
  4. **Future-Date Validation, Unified Arabic Confirmations, Toast & Control States:** `CaseDateValidator` (local `DateTime.Today` comparison preserving untouched legacy stored dates) wired across Core and UI; reusable RTL `ArabicConfirmDialog` (safe `Owner`, `Esc`/`X` → `Cancel`, no `IsDefault` on destructive actions); compact bottom-corner click-to-dismiss toast in `NotificationService`; disabled unavailable controls/buttons with `ToolTipService.ShowOnDisabled="True"`; `RefreshCasesPreservingFiltersAsync` preserving active filters and `_advancedSearchResults`.
- **Sprint 25 (`feature/recycle-bin-and-sequence-safety`) — Merged to `main` (306/306 tests):**
  1. **Soft-Delete, Global Query Filters & Migration #15 (`20261230181712_AddSoftDeleteAndSequenceCounters`):** Added `IsDeleted`, `DeletedAt`, `DeletedById` (`ON DELETE SET NULL`) to `Case` and `Correspondence` with Global Query Filters on `Case`, `Correspondence` (`!co.IsDeleted && !co.Case!.IsDeleted`), and `Attachment` (`!a.Case!.IsDeleted`), leaving `AuditLog` always readable; converted `DeleteCaseAsync` / `DeleteCorrespondenceAsync` to transactional soft-delete keeping managed files on disk; updated `DeleteCategoryAsync` and `MigrateLinkedAttachmentsAsync` with `IgnoreQueryFilters()`.
  2. **Monotonic `SequenceCounters` & Filtered `UNIQUE` Index:** Created `SequenceCounters` table (`CASE:YYYY-MM`, `CORR:YYYY`, `CASE_CORR:<CaseId>`) backfilled via SQL; deduplicated legacy duplicate `YearlySequenceNumber` rows (`-DUP-<Id>`) and recreated `IX_Correspondences_YearlySequenceNumber` as a filtered `UNIQUE` index; switched Case & Correspondence sequence allocation to atomic transactional `SequenceCounters` with `IgnoreQueryFilters()` max check so deleted numbers are never reused.
  3. **Admin-Only Recycle Bin (`RecycleBinWindow`):** Built RTL `RecycleBinWindow` (`AppTheme.xaml`, `ArabicConfirmDialog`, `BusyScope`, `SessionChanged` auto-close, disabled selection buttons with tooltips) wired into `DashboardWindow`, `MainWindow`, and `App.xaml.cs` with Admin-only Restore (blocking orphan correspondence restore while parent case is deleted), Permanent Delete (commits DB first preserving `AuditLogs` via `ON DELETE SET NULL`, then deletes managed files & `Case_{id}` folder via `FileManagerService.DeleteManagedCaseFolder`), and Empty Recycle Bin.
  4. **Backup Restore Preview & Unmatched Folder Archiving:** Added `IBackupService.InspectRestoreImpactAsync` (`BackupRestorePreview`) and pre-restore `ArabicConfirmDialog` comparison in `SettingsWindow`; during `.db` and `.zip` restores, unmatched `Case_{id}` folders are safely archived into `<AttachmentsRoot>/Archived_Restore_<timestamp>/` (preserving Recycle Bin folders via `IgnoreQueryFilters()` and excluding `Archived_Restore_*` from future ZIP backups).

---

## 3. Next Planned Step

- **Sprint 26:** Start from a clean `main` following the Sprint 26 section in `MASTER_IMPROVEMENT_PLAN.md` (read both `AGENTS.md` and `MASTER_IMPROVEMENT_PLAN.md` verbatim before planning).