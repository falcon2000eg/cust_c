# PROJECT_STATE.md — cust_c (CustomerIssuesManager)

**Last Updated:** 2026-12-25  
**Active Branch:** `main` (clean, all Sprints 0–12 merged)  
**Latest Verified Build:** `dotnet build -c Release` — **0 Errors** (4 minor/pre-existing warnings incl. harmless `WFAC010` WinForms DPI analyzer notice)  
**Latest Verified Tests:** `dotnet test -c Release` — **163 / 163 passed** (0 failed, 0 skipped)

---

## 1. Workspace & Tech Stack

- **Solution Root:** `C:\Projects\cust_c\CustomerIssuesManager.sln`
- **Projects:**
  - `CustomerIssuesManager` — .NET 8 WPF UI (XAML + code-behind, RTL Egyptian Arabic)
  - `CustomerIssuesManager.Core` — Models, EF Core 8 (`AppDbContext`), Services, Migrations
  - `CustomerIssuesManager.Core.Tests` — xUnit test suite (`net8.0-windows`, **163 tests**)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5` (strictly read-only, never edited or committed)
- **Approved NuGet Packages:**
  - `Microsoft.EntityFrameworkCore.Sqlite` `8.0.0`
  - `Microsoft.Extensions.DependencyInjection` `8.0.0`
  - `CsvHelper` `30.0.1`
  - `ClosedXML` (MIT) — RTL `.xlsx` export
  - `QuestPDF` (Community License, personal use; `QuestPDF.Settings.License = LicenseType.Community;`) + bundled OFL Arabic TTF font in `Assets/Fonts/`
  - xUnit packages (test project only)

---

## 2. Locked Architecture & Repo Rules

- **Database Lifecycle:** Unified DB path via `DatabasePathResolver` (`AppContext.BaseDirectory`). Startup uses `DatabaseMigrationService` with mandatory pre-migration backup (`SqliteConnection.BackupDatabase`) before `MigrateAsync()`.
- **Migrations Policy:** Never edit existing migrations. Every schema change is a new EF Core 8 migration with nullable columns or safe defaults. Verify `ProductVersion` stays `8.0.0` in new migrations and `AppDbContextModelSnapshot.cs` (local global `dotnet-ef` CLI is 9.0.7).
- **Audit Logs:** `AuditLogs.CaseId` is nullable with `DeleteBehavior.SetNull` (preserving audit history on case deletion). `CaseService` writes compact flat scalar JSON snapshots via `SerializeCaseAuditSnapshot` (never serializes raw EF Core entity graphs with navigation properties).
- **SubscriberNumber Convention:** Canonical 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits) via `SubscriberNumberFormatter`. Never invent meanings/labels for the 7 groups. Legacy non-conforming rows open verbatim and remain saveable if untouched. Duplicate subscriber numbers show a non-blocking Egyptian Arabic warning allowing save if confirmed.
- **UI & Git Hygiene:** All user-facing strings in clear Egyptian Arabic. Never touch `.github/workflows`. Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `settings.json`, or stray log files.

---

## 3. Completed Roadmap (Merged to `main`)

### Phase 0 — Foundation & Migration Safety
- **Sprint 0 (`chore/db-migrate-and-tests`)** — Added `DatabasePathResolver`, `DatabaseMigrationService`, migrations `20261225094941_SyncExistingSchema` and `20261225095138_PreserveAuditLogsOnCaseDelete` (`AuditLogs.CaseId` nullable + `SetNull`), and `CustomerIssuesManager.Core.Tests` (6 tests). Closed Code Review #2 & #4.

### Phase 1 — Core Workflow Restorations
- **Sprint 1 (`feature/subscriber-number`)** — `SubscriberNumberFormatter`, `SubscriberNumberInputHelper`, `SubscriberNumberDisplayConverter`, masked input, slash-agnostic search, legacy safety, non-blocking duplicate warning (74 tests). Closed Inventory #28.
- **Sprint 2 (`feature/attachment-copy`)** — `AttachmentModeDialog`, per-case copy via `IFileManagerService`, `Attachment.FileSize` persistence, safe managed-folder-only deletion (95 tests). Closed Code Review #1 & Inventory #1, #15.
- **Sprint 3 (`feature/correspondence-edit`)** — `UpdateCorrespondenceAsync` with same-transaction `AuditLog`, preserved yearly sequence number, fixed `CorrespondenceDialog` clipping (UI P0 #1), standardized to `WpfMessageBox` (UI P2 #19) (98 tests). Closed Inventory #2.
- **Sprint 4 (`feature/backup-restore`)** — Transaction-safe `SqliteConnection.BackupDatabase`, `RestoreBackupAsync` with SQLite integrity/schema validation, automatic safety backup, `SqliteConnection.ClearAllPools()`, WAL/SHM cleanup, and live reload without app restart. Closed Code Review #3 & Inventory #3.

### Phase 2 — Exports, Printing, Status Bar & PDF Reports
- **Sprint 5 (`feature/excel-export`)** — `ClosedXML` RTL Arabic `.xlsx` export, 3 missing CSV columns (`رقم الهاتف`, `تاريخ الاستلام`, `تاريخ الحل`), CSV/Excel formula-injection protection. Closed Code Review #15 & Inventory #4, #16.
- **Sprint 6 (`feature/printing`)** — Replaced fragile temp-file `Process.Start("print")` with native WPF `FlowDocument` + `PrintDialog` RTL printing and `FlowDocumentScrollViewer` preview. Closed Code Review #16, UI P1 #12 & Inventory #19.
- **Sprint 7 (`feature/status-bar`)** — Wired `StatusLabel` and `CasesCountLabel` in `MainWindow` using displayed collection counts and Egyptian Arabic states. Closed UI P1 #15 & Inventory #18.
- **Sprint 8 (`feature/pdf-reports`)** — `IPdfReportService` / `PdfReportService` with `QuestPDF` + bundled Arabic font for 3 RTL PDF reports (Single Case, Filtered Issues Summary, Correspondence Report) (145 tests). Closed Inventory #12.

### Phase 3 — Schema Extensions
- **Sprint 9 (`feature/correspondence-reply-fields`)** — Added 5 nullable reply/tracking fields on `Correspondence` (`Receiver`, `Subject`, `DateReceived`, `ResponseContent`, `ResponseDate`), EF Core 8 migration, service/audit/UI/print/PDF integration (148 tests). Closed Inventory #11.
- **Sprint 10 (`feature/case-priority`)** — Added `Priority` (`عادية`, `متوسطة`, `عاجلة`, default `متوسطة`), EF Core 8 migration, badges, quick filter, CSV/Excel/PDF exports, audit logging (152 tests). Closed Inventory #9.
- **Sprint 11 (`feature/responsible-employee`)** — Added nullable `ResponsibleEmployeeId` FK with `DeleteBehavior.SetNull`, EF Core 8 migration, active-employee pickers, grid/filter/exports, audit logging (157 tests). Closed Inventory #10.

### Phase 4 — Safety, Bug Fixes & UI/DPI Hardening
- **Sprint 12 (`fix/phase4-safety-and-bugs`)** — Zero schema changes, zero new packages (**163 / 163** tests):
  - **Code Review #5 (P0):** Full `CaseDetailWindow` validation + `ValidationHelper.ValidatePhoneNumber` + untouched legacy field preservation + `SaveButton` `finally` guard.
  - **Code Review #8 (P1):** Fixed `EmployeeService.UpdateEmployeeAsync` to preserve `IsActive` & original `CreatedDate` + added explicit `"حساب نشط"` toggle in `ManageEmployeesWindow` + 5 `EmployeeServiceTests`.
  - **Code Review #12 (P2):** Safe async save-on-close (`Task<bool> SaveChangesAsync`, `_hasUnsavedChanges` incl. `Priority` & `ResponsibleEmployee`, `_isClosingInProgress` / `_allowClose` guards).
  - **Code Review #21 (P3) & Critical Audit JSON Bug Fix:** Fixed 253 MB `System.Text.Json` graph explosion caused by serializing raw EF Core `Case` entities with `ReferenceHandler.Preserve`; replaced with flat scalar `SerializeCaseAuditSnapshot` in `CaseService`, stopped assigning bloated navigation graphs on create in `CaseDetailWindow`, and added a graph-explosion regression test in `CaseServiceAuditLogTests`.
  - **UI #2 (P0):** `LoginWindow` draggable header, `×` close button, `IsDefault`, `Esc` exit via `PreviewKeyDown`, auto-focus on load.
  - **UI #3 (P0):** Replaced bare `Key.Delete` with `Ctrl+Delete` + `IsTextInputFocused()` guard + permanent-deletion warning defaulting to `No`.
  - **UI #5 (P0):** Added `app.manifest` (`PerMonitorV2` DPI awareness), `WindowBoundsHelper` (`WorkArea` clamping), narrower resizable sidebar, and `WrapPanel` action bars for `1366×768` at 100%/125%/150% scaling.
  - **UI #7 (P1):** Added `FlowDirection="RightToLeft"` to `LoginWindow`, `SplashScreen`, and `DiagnosticWindow` (`"نافذة التشخيص"`).
  - **UI #21 (P2):** Isolated red bold `"🗑️ حذف الحالة (Ctrl+Delete)"` between `<Separator/>` tags and removed duplicate Print menu item.

---

## 4. Remaining Optional Backlog (Phase 4 — Sprint 13+)

### Tier A — High-Value UX & Existing Unwired Features (Recommended Next)
- **Inventory E25:** `DashboardWindow` grid double-click opens the selected case.
- **Inventory E23:** Wire `FileManagerService.OpenCaseFolder` button in `MainWindow` / `CaseDetailWindow`.
- **Inventory E22:** Add `AttachmentDetailsWindow` wired to `FileManagerService.GetAttachmentInfo`.
- **Inventory E24:** Upgrade `AllCasesWindow` (search, status/year filters, double-click open, export, print).
- **Inventory E13 + UI #14 / #24:** Add `ShortcutsWindow` listing real keybindings + `InputGestureText` on menu items + proper `TabIndex`/`IsDefault`/`Esc` polish.
- **Inventory E14:** Printable/PDF Dashboard statistics report using `GetCaseStatisticsAsync`.

### Tier B — Visual Polish & Design Consistency
- **UI #4 + #6 + #16 + #17:** Unify the 3 parallel style/color systems, standardize font family & sizes, and raise button/badge contrast to WCAG 4.5:1.
- **UI #8 + #9 + #25 + #27 + #28:** Consistent wait cursors during async ops, empty-state placeholders for tables, `ToolTip`s, unified date formatting, and clearer `GridSplitter`.
- **UI #22 + #23 + Inventory E26 / E27:** Remove dead `SettingsTestWindow` and dev leftovers (`ResponsiveDesignTest.cs`, `"النسخة المحسنة"` title), wire hidden entry for `DiagnosticWindow`, and either implement or remove the non-functional Dark Mode checkbox.

### Tier C — Architecture, Reliability & Code Quality
- **Code Review #9:** Prevent race/duplicate yearly correspondence sequence numbers.
- **Code Review #10:** Avoid full-column overwrite on case updates.
- **Code Review #11:** Migrate from a single long-lived `AppDbContext` to `IDbContextFactory<AppDbContext>` / scoped contexts per operation (eliminates cross-window ChangeTracker coupling).
- **Code Review #13 + #20:** Unify settings/DB path configuration and audit `SettingsWindow` DI wiring.
- **Code Review #14:** Add SQLite indexes and paging for large case counts.
- **Code Review #18 + #19:** Remove dead/duplicate code (`FileManager.cs`, duplicate `NotificationService`, `SettingsManager`) and harden `IValueConverter.ConvertBack`.
- **Minor Build Cleanup:** Silence or review harmless `WFAC010` analyzer warning in `CustomerIssuesManager.csproj`.

### Tier D — Optional Feature Extensions (Schema / Product Decisions)
- **Inventory E5:** Separate `Case.Title` column.
- **Inventory E6:** Optional manual `Correspondence.CorrespondenceNumber` beside yearly sequence.
- **Inventory E8:** Employee writer picker in `CorrespondenceDialog`.
- **Inventory E20 / E21:** Wire `MoveFileToCase` and per-case zip backup (`CreateBackup(int caseId)`).
- **Code Review #6 / #7:** Password authentication and role-based permissions (only if desired for the deployment environment).
- **Inventory E7 / E17:** Standalone `Customer` entity (large model change) and Web version (separate product, out of scope).