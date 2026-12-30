# PROJECT_STATE.md — CustomerIssuesManager (`cust_c`)

**Last Updated:** 2026-12-30  
**Current Branch:** `main`  
**Build Status:** `dotnet build -c Release` → **0 Errors, 0 Warnings**  
**Test Status:** `dotnet test -c Release` → **278 / 278 Passed** (verified 2x consecutively; `LastAdminGuard` stable 10/10)  
**CI Status:** GitHub Actions (`dotnet-desktop.yml`) active and green  
**EF Core Migrations Count:** **12** (latest: `20261230165117_AddCategoryIsActive`, pinned to `ProductVersion = "8.0.0"`)

---

## 1. Workspace & Workflow Rules

- **Repo Root:** `C:\Projects\cust_c` (`.NET 8` WPF C# / SQLite / EF Core 8)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5` (strictly read-only — never modify or commit)
- **Master Roadmap:** `MASTER_IMPROVEMENT_PLAN.md` (approved & committed — source of truth for Sprint 23+)
- **Agent Guidelines:** `AGENTS.md` (mandatory on every sprint; Antigravity IDE, Neon High, Request Review mode)

### Locked Architecture & Security Decisions
- Single workstation architecture with local SQLite (`DatabasePathResolver` under `AppContext.BaseDirectory`, WAL mode, pre-migration backup via `DatabaseMigrationService`, `DbContextLease` + per-DB `SemaphoreSlim` locks).
- Keep `QuestPDF Community` (`LicenseType.Community`) with bundled OFL Arabic TTF font; native WPF `FlowDocument` for printing; `ClosedXML` for `.xlsx` export.
- Keep current delete permissions (in Sprint 25, standard delete converts to Recycle Bin soft-delete while Restore and Permanent Delete remain Admin-only).
- Explicit DI factory delegates in `App.xaml.cs` (always wire new optional dependencies explicitly in `App.xaml.cs` while keeping test-friendly constructors).
- **Strict Constraints:**
  - ZERO new NuGet packages without explicit approval.
  - ZERO `U+FE0F` variation selector characters in any `.cs` or `.xaml` file.
  - `ProductVersion = "8.0.0"` in all new EF Core migrations and `AppDbContextModelSnapshot.cs` (until the dedicated .NET 10 upgrade sprint); never edit existing migrations.
  - Never modify `.github/workflows/*` without explicit approval; never stage/commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `Logs/`, or `settings.json`.
  - All user-facing UI strings in clear Egyptian Arabic (RTL), styled with `AppTheme.xaml` and using `WpfMessageBox` / `BusyScope`.

---

## 2. Completed & Merged History on `main`

- **Phase 0 – Phase 4 (Sprints 1–18):** Core schema migrations, `SubscriberNumberFormatter`, managed attachment copy/link/move/ZIP backup, correspondence edit & reply tracking, priority & responsible employee, CSV/Excel/PDF exports, native RTL printing, `AppTheme.xaml` (WCAG AA), `DbContextLease` & performance indexes, extra fields (`Case.Title`, `ManualReferenceNumber`), PBKDF2 authentication & RBAC roles.
- **Sprints 19–21:** Case numbering (`AddCaseNumber`) & monthly grouping view (`feature/case-numbering-and-monthly-view`), Productivity Pack (`feature/productivity-pack`: pending-replies correspondence tracking & `PendingCorrespondencesWindow`, multi-file & drag-and-drop attachments with quick open, editable `SentDate` with yearly sequence recalculation, `CaseDetailWindow` parity, draft attachments for new cases).
- **Step 0 (`fix/ci-and-p0-dialog-hang`):** Repaired `dotnet-desktop.yml` (removed duplicate workflow), fixed closing guards in `InitialAdminSetupDialog`, `ChangePasswordDialog`, and `AdminResetPasswordDialog`, and stabilized `LastAdminGuard` tests.
- **Sprint 22 (`feature/categories-and-audit-viewer`) — Merged to `main` (278/278 tests):**
  1. **Categories Management:** Added `IssueCategory.IsActive` + clean `20261230165117_AddCategoryIsActive` migration (`AddColumn` only); `CategorySummary`, `CategoryPickerOption` (active-only for new cases, inactive preserved on edit & filters), Admin-only `ManageCategoriesWindow` with `SessionChanged` auto-close, Last-Active-Category Guard, safe delete blocked when linked to cases, and live cross-window refresh.
  2. **Complete Audit Coverage (Flat DTO JSON, Zero Secrets):** Atomic transaction audit logging for correspondence delete, attachment add/delete (with copy/link mode & file size), employee CRUD + `passwordChanged: true` (zero password/hash/salt leakage), CSV/Excel/PDF/AuditLog CSV exports, manual backup, and post-restore audit entry inside the newly restored DB.
  3. **Arabic Audit Diff Viewer & Global Audit Window:** `AuditLogDiffHelper`, `AuditLogQuery`, `AuditLogDetailsDialog` (wired into `MainWindow`, `CaseDetailWindow`, and `AuditLogWindow`), and Admin-only `AuditLogWindow` with SQL-level filters, 1,000-row cap with truncation banner, and UTF-8 BOM CSV export with OWASP formula-injection guard.
  4. **`LoggingService` Upgrade:** Daily rotating logs under `Logs/app-yyyy-MM-dd.log`, full `exception.ToString()` (stack trace + inner exception chain), safe 30-day startup cleanup, `DiagnosticWindow` integration (`FileShare.ReadWrite`), and `Logs/` added to `.gitignore`.

---

## 3. Next Planned Step

- **Sprint 23:** Start from a clean `main` following the Sprint 23 section in `MASTER_IMPROVEMENT_PLAN.md` (read both `AGENTS.md` and `MASTER_IMPROVEMENT_PLAN.md` before planning).