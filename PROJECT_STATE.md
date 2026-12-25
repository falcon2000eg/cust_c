# PROJECT_STATE.md — cust_c (CustomerIssuesManager)

**Last Updated:** 2026-12-25  
**Active Branch:** `main` (clean, all Sprints 0–14 merged)  
**Latest Verified Build:** `dotnet build -c Release` — **0 Errors** (only pre-existing harmless `WFAC010` WinForms DPI manifest warning)  
**Latest Verified Tests:** `dotnet test -c Release` — **178 / 178 passed** (0 failed, 0 skipped)

---

## 1. Workspace & Tech Stack

- **Solution Root:** `C:\Projects\cust_c\CustomerIssuesManager.sln`
- **Projects:**
  - `CustomerIssuesManager` — .NET 8 WPF UI (XAML + code-behind, RTL Egyptian Arabic, unified `Styles/AppTheme.xaml`)
  - `CustomerIssuesManager.Core` — Models, EF Core 8 (`AppDbContext`), Services, Migrations
  - `CustomerIssuesManager.Core.Tests` — xUnit test suite (`net8.0-windows`, **178 tests**)
- **Read-Only Legacy Reference:** `C:\Projects\cust_test5` (strictly read-only, never edited or committed)
- **Approved NuGet Packages:**
  - `Microsoft.EntityFrameworkCore.Sqlite` `8.0.0`
  - `Microsoft.Extensions.DependencyInjection` `8.0.0`
  - `CsvHelper` `30.0.1`
  - `ClosedXML` (MIT) — RTL `.xlsx` export
  - `QuestPDF` (Community License, personal use; `QuestPDF.Settings.License = LicenseType.Community;`) + bundled OFL Arabic TTF font (`Cairo`) in `Assets/Fonts/`
  - xUnit packages (test project only)

---

## 2. Locked Architecture & Repo Rules

- **Database Lifecycle:** Unified DB path via `DatabasePathResolver` (`AppContext.BaseDirectory`). Startup uses `DatabaseMigrationService` with mandatory pre-migration backup (`SqliteConnection.BackupDatabase`) before `MigrateAsync()`.
- **Migrations Policy:** Never edit existing migrations. Every schema change is a new EF Core 8 migration with nullable columns or safe defaults. Verify `ProductVersion` stays `8.0.0` in new migrations and `AppDbContextModelSnapshot.cs` (local global `dotnet-ef` CLI is 9.0.7).
- **Audit Logs:** `AuditLogs.CaseId` is nullable with `DeleteBehavior.SetNull` (preserving audit history on case deletion). `CaseService` writes compact flat scalar JSON snapshots via `SerializeCaseAuditSnapshot` (never serializes raw EF Core entity graphs).
- **SubscriberNumber Convention:** Canonical 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits) via `SubscriberNumberFormatter`. Never invent meanings/labels for the 7 groups. Legacy non-conforming rows open verbatim and remain saveable if untouched. Duplicate subscriber numbers show a non-blocking Egyptian Arabic warning allowing save if confirmed.
- **UI & Git Hygiene:** All user-facing strings in clear Egyptian Arabic using `WpfMessageBox`. Unified `Segoe UI` WCAG AA theme (`Styles/AppTheme.xaml`), `BusyScope` for async work, `DateDisplayFormatter` (`yyyy/MM/dd` / `yyyy/MM/dd HH:mm`), and `WindowBoundsHelper` + `PerMonitorV2` DPI awareness. Never touch `.github/workflows`. Never stage or commit `*.db`, `*.db-wal`, `*.db-shm`, `Backups/`, `Attachments/`, `settings.json`, or stray log files (`task-*.log`).

---

## 3. Completed Roadmap (Merged to `main`)

- **Phase 0 (`chore/db-migrate-and-tests`)** — `DatabasePathResolver`, `DatabaseMigrationService`, initial sync & `AuditLogs.CaseId` `SetNull` migrations, xUnit test project (6 tests).
- **Phase 1 — Sprints 1–4:**
  - **Sprint 1 (`feature/subscriber-number`)** — Masked 7-group `SubscriberNumber`, slash-agnostic search, legacy safety, duplicate warning (74 tests).
  - **Sprint 2 (`feature/attachment-copy`)** — `AttachmentModeDialog`, per-case copy, `FileSize`, managed-only delete (95 tests).
  - **Sprint 3 (`feature/correspondence-edit`)** — `UpdateCorrespondenceAsync` + audit, preserved yearly sequence, `CorrespondenceDialog` clipping fix (98 tests).
  - **Sprint 4 (`feature/backup-restore`)** — Transaction-safe SQLite Backup API, integrity validation, safety backup, `ClearAllPools()`, WAL/SHM cleanup, live reload.
- **Phase 2 — Sprints 5–8:**
  - **Sprint 5 (`feature/excel-export`)** — `ClosedXML` RTL `.xlsx`, 3 missing CSV columns, formula-injection guard.
  - **Sprint 6 (`feature/printing`)** — Native WPF RTL `FlowDocument` + `PrintDialog` & `PrintPreviewWindow`.
  - **Sprint 7 (`feature/status-bar`)** — Live `StatusLabel` & `CasesCountLabel` in `MainWindow`.
  - **Sprint 8 (`feature/pdf-reports`)** — `QuestPDF` + Cairo Arabic font for Single Case, Filtered Summary, and Correspondence PDF reports (145 tests).
- **Phase 3 — Sprints 9–11:**
  - **Sprint 9 (`feature/correspondence-reply-fields`)** — 5 nullable reply/tracking fields on `Correspondence` + migration (148 tests).
  - **Sprint 10 (`feature/case-priority`)** — `Priority` (`عادية`, `متوسطة`, `عاجلة`) + migration, badges, filters, exports (152 tests).
  - **Sprint 11 (`feature/responsible-employee`)** — Nullable `ResponsibleEmployeeId` FK (`SetNull`) + migration, pickers, filters, exports (157 tests).
- **Phase 4 — Sprints 12–14:**
  - **Sprint 12 (`fix/phase4-safety-and-bugs`)** — Complete `CaseDetailWindow` validation (CR #5), preserve `IsActive`/`CreatedDate` on employee edit (CR #8), safe async close (CR #12), flat scalar audit JSON snapshot fixing 253 MB graph explosion, `LoginWindow` chrome/usability (UI #2), `Ctrl+Delete` guard (UI #3), `PerMonitorV2` DPI + `WindowBoundsHelper` (UI #5), RTL on 3 windows (UI #7), separated red Delete & deduplicated Print (UI #21) (163 tests).
  - **Sprint 13 (`feature/phase4-tier-a-ux`)** — Dashboard row double-click opens `CaseDetailWindow` + refreshes (E25), `"📂 فتح مجلد القضية"` in `MainWindow` & `CaseDetailWindow` via `TryOpenCaseFolder` (E23), `AttachmentDetailsWindow` wired to `GetAttachmentInfo` + double-click/button + missing-file banner (E22), upgraded `AllCasesWindow` with search/Status/Year/Priority filters, empty state (UI #9), double-click edit, and filtered-only Excel/CSV/Print (E24), `ShortcutsWindow` listing only real active bindings + `InputGestureText` + `Esc` polish (E13, UI #14/#24), Dashboard Printable (`FlowDocument`) & PDF (`QuestPDF`) statistics reports sharing `GetCaseStatisticsAsync()` with `CasesByCategory` & `CasesByYear` breakdowns (E14) (173 tests).
  - **Sprint 14 (`feature/phase4-tier-b-ui-polish`)** — Unified WCAG 2.1 AA theme (`Styles/AppTheme.xaml`) + `Segoe UI` typography scale + dynamic `ColorCodeToBrushConverter` contrast darkening (UI #4, #6, #16, #17), nestable `BusyScope` wait cursors across `LoadingService` & 8 windows (UI #8), remaining empty-state overlays & inline results grid in `AdvancedSearchWindow` (UI #9), Egyptian Arabic `ToolTip`s, culture-invariant `DateDisplayFormatter` + `SafeDateDisplayConverter` (`yyyy/MM/dd` & `yyyy/MM/dd HH:mm`), and upgraded 8px `GridSplitter` (UI #25, #27, #28), deleted 5 dead files (`SettingsTestWindow.xaml`/`.cs`, `ResponsiveDesignTest.cs`, `MainWindow.xaml.backup`, `SettingsManager.cs`), removed `"النسخة المحسنة"` & non-functional `DarkModeCheckBox` (keeping `settings.json` backward-compatible), fully Arabized `DiagnosticWindow` + wired hidden `Ctrl+Shift+D` shortcut (UI #22, #23, E26, E27) (**178 / 178 tests**).

---

## 4. Remaining Optional Backlog (Phase 4 — Sprint 15+)

### Tier C — Architecture, Reliability & Code Quality
- **Code Review #9:** Prevent race/duplicate yearly correspondence sequence numbers.
- **Code Review #10:** Avoid full-column overwrite on case updates.
- **Code Review #11:** Migrate from a single long-lived `AppDbContext` to `IDbContextFactory<AppDbContext>` / scoped contexts per operation.
- **Code Review #13 + #20:** Unify settings/DB path configuration and audit `SettingsWindow` DI wiring.
- **Code Review #14:** Add SQLite indexes and paging for large case counts.
- **Code Review #18 + #19:** Remove remaining dead/duplicate code (`FileManager.cs`, duplicate `NotificationService`, unwired `KeyboardNavigationService` if unused) and harden `IValueConverter.ConvertBack`.
- **Minor Build Cleanup:** Silence or review harmless `WFAC010` analyzer warning in `CustomerIssuesManager.csproj`.

### Tier D — Optional Feature Extensions (Schema / Product Decisions)
- **Inventory E5:** Separate `Case.Title` column.
- **Inventory E6:** Optional manual `Correspondence.CorrespondenceNumber` beside yearly sequence.
- **Inventory E8:** Employee writer picker in `CorrespondenceDialog`.
- **Inventory E20 / E21:** Wire `MoveFileToCase` and per-case zip backup (`CreateBackup(int caseId)`).
- **Code Review #6 / #7:** Password authentication and role-based permissions.
- **Inventory E7 / E17:** Standalone `Customer` entity and Web version (out of scope).