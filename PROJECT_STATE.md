# PROJECT_STATE.md — cust_c (CustomerIssuesManager)

**Last Updated:** 2026-12-26 (After Track 5A, Track 5B, Fresh-Eyes Expert Audit, and Expanded Pre-`v1.0.0` Roadmap Sprints 19–24)  
**Repository:** `C:\Projects\cust_c`  
**Read-Only Legacy Reference:** `C:\Projects\cust_test5` (Windows `attrib +R`, remote removed — NEVER modify)  
**Active Branch:** `main` @ `00b37e6` (`Merge branch 'fix/pre-release-ui-dpi-and-polish'`)  
**Build Status (`dotnet build -c Release --no-incremental`):** **0 Error(s), 0 Warning(s)** (`<UseWindowsForms>` removed; `WFAC010` eliminated)  
**Test Status (`dotnet test -c Release --no-build`):** **233 / 233 Passed** (0 failed, 0 skipped; verified across consecutive runs with 0 flakiness)

---

## 1. Architecture & Locked Decisions

- **Solution Projects:**
  - `CustomerIssuesManager` — .NET 8 WPF desktop UI (Arabic RTL, `Styles/AppTheme.xaml`, `Segoe UI`, WCAG AA contrast, `PerMonitorV2` DPI, native .NET 8 `Microsoft.Win32.OpenFolderDialog`, zero WinForms references, zero `U+FE0F` selectors).
  - `CustomerIssuesManager.Core` — Domain models, EF Core `8.0.0` + SQLite, migrations, business/auth/backup/maintenance/export/report services.
  - `CustomerIssuesManager.Core.Tests` — xUnit test suite targeting `net8.0-windows`.
- **Database Lifecycle, Backup Hygiene & Maintenance:**
  - Unified path resolution via `DatabasePathResolver` rooted under `AppContext.BaseDirectory` for Database, `Backups`, and `Attachments`.
  - Short-lived contexts via `IDbContextFactory<AppDbContext>` + `DbContextLease`; `.AsNoTracking()` on all read-only queries; immutable metadata preserved on edit (`CreatedDate`, `CreatedById`, `YearlySequenceNumber`, `PasswordHash`, `MustChangePassword`; plus `CaseNumber` starting Sprint 20).
  - Startup runs `DatabaseMigrationService` with mandatory pre-migration atomic backup before `MigrateAsync()`.
  - Atomic temp-file backups (`<target>.<guid>.tmp`, `Pooling = false`, 16-byte `"SQLite format 3\0"` header check, companion cleanup on failure, `File.Move`), synchronous bounded 15s exit backup in `App.OnExit`, `CleanupBackupArtifactsAsync`, and Admin-only `IDatabaseMaintenanceService` (SQL-only bloated `AuditLogs` sanitization, `DriveInfo` guard, `pre_maintenance_*.db`, WAL checkpoint + `VACUUM`).
- **EF Core 8 Migrations (10 total — NEVER edit existing migrations):**
  - Latest: `20261225202932_AddEmployeeAuthAndRoles` (`PasswordHash` [256, nullable, `[JsonIgnore]`], `Role` [32, default `"Employee"`], `MustChangePassword` [default `false`]).
  - **EF Core 8 Rule:** Global `dotnet-ef` CLI may be 9.x while the solution targets EF Core `8.0.0`. Every new migration `.Designer.cs` and `AppDbContextModelSnapshot.cs` MUST keep `ProductVersion = "8.0.0"` with zero EF9-only syntax.
- **Authentication, Session & Locked RBAC Matrix (`Employee` = `موظف`, `Admin` = `مدير النظام`):**
  - Built-in `Pbkdf2PasswordHasher` (`v1$PBKDF2-SHA256$100000$<salt>$<hash>`, `FixedTimeEquals`, 6+ non-whitespace chars without trimming). Passwordless login removed. Zero secrets in `AuditLogs` or logs.
  - Serialized Last-Admin Guard via shared per-DB `AdminGuardLock` (`SemaphoreSlim` + transaction + case-insensitive `Role` queries) across `AuthService` and `EmployeeService`.
  - Pre-restore in-memory SHA-256 `PreRestoreAuthFingerprint` in `App.xaml.cs` (strict `PerformanceNumber` match, forced re-auth on role/password/`MustChangePassword` change, live `SessionChanged` window closure on demotion).
  - **Both `Employee` & `Admin`:** View/search/filter cases, Dashboard, read-only `AuditLogs`; create/edit/delete cases (`Ctrl+Delete`), correspondences, attachments, Move Attachment (`E20`), Case ZIP (`E21`); lookup/categories management; Customers registry add/edit (Sprint 24); Print & Export (CSV/Excel/PDF); own password change; read-only backup list.
  - **Strictly `Admin`-ONLY (Core + WPF UI):** Employee/Role/Password-Reset management, manual Backup/Restore & artifact cleanup, `SettingsWindow` & `ISettingsService` writes (`ResetToDefaults()` preserves DB path), `IDatabaseMaintenanceService`, `DiagnosticWindow` (`Ctrl+Shift+D`), Recycle Bin restore & permanent purge (Sprint 23), and Customer deletion (Sprint 24).
- **UI, DPI & Domain Conventions:**
  - `WindowBoundsHelper`: Win32 `MonitorFromWindow` + `GetMonitorInfoW` + `GetDpiForMonitor` + `TransformFromDevice` for multi-monitor mixed-DPI clamping; all dialogs use resilient 3-row `Grid` (`Auto` header, `*` `ScrollViewer` body, `Auto` sticky footer) tested for `1366×768 @ 125%` (`1092×574 DIPs`).
  - `ValidationHelper`: `ConditionalWeakTable` state tracking, WCAG AA `#B91C1C` on `#FDEEEC`, `ClearValue(...)` style restoration, original `ToolTip` preservation.
  - `LoadingService` & `NotificationService`: full Grid RowSpan/ColumnSpan overlays, ref-counted loading, local-capture toast removal, `Closed` cleanup.
  - `SubscriberNumber`: Canonical 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits); never invent group labels; legacy non-conforming rows open verbatim & remain saveable if unmodified; duplicate non-blocking Arabic warning.
  - `YearlySequenceNumber`: `YYYY-NNNN` for correspondences, collision-safe via per-DB `SemaphoreSlim` + transaction + retry; immutable on edit.
  - `AuditLogs`: Strictly flat compact anonymous/DTO JSON payloads (never EF entities with navigation properties).
  - Approved packages: `ClosedXML` (MIT), `QuestPDF` (Community License + lazy-loaded bundled Cairo TTF + atomic `.tmp` PDF writes), xUnit (tests only). Native WPF `FlowDocument` printing (with `PageOrientation.Landscape` for cases list + explicit A4 `PageWidth` in `PrintPreviewWindow`).
  - Repo hygiene: Never modify `.github/workflows`, `../cust_test5`, or stage/commit `*.db*`, `Backups/`, `Attachments/`, `settings.json`, `output.txt`, or `task-*.log`.

---

## 2. Completed & Merged Milestones (on `main`)

- **Phase 0:** `chore/db-migrate-and-tests` (6 tests)
- **Phase 1:** Sprint 1 `feature/subscriber-number` (74), Sprint 2 `feature/attachment-copy` (95), Sprint 3 `feature/correspondence-edit` (98), Sprint 4 `feature/backup-restore`
- **Phase 2:** Sprint 5 `feature/excel-export`, Sprint 6 `feature/printing`, Sprint 7 `feature/status-bar`, Sprint 8 `feature/pdf-reports` (145)
- **Phase 3:** Sprint 9 `feature/correspondence-reply-fields` (148), Sprint 10 `feature/case-priority` (152), Sprint 11 `feature/responsible-employee` (157)
- **Phase 4:** Sprint 12 `fix/phase4-safety-and-bugs` (163), Sprint 13 `feature/phase4-tier-a-ux` (173), Sprint 14 `feature/phase4-tier-b-ui-polish` (178), Sprint 15 `refactor/phase4-tier-c-architecture` (184), Sprint 16 `feature/phase4-attachment-actions` (195), Sprint 17 `feature/phase4-extra-fields` (199), Sprint 18 `feature/phase4-auth-and-roles` (208), `fix/db-maintenance-and-backup-hygiene` (215)
- **Pre-Release Audits & Hardening:**
  - Read-Only Audits Tracks 1, 2 & 3 (110 traceability items, 21 Core/safety findings, 22 XAML/DPI findings).
  - **Track 5A (`fix/pre-release-core-and-safety`)** — merged to `main` (`46f82b2`, 233/233 tests).
  - **Track 5B (`fix/pre-release-ui-dpi-and-polish`)** — merged to `main` (`00b37e6`, 0 Errors, 0 Warnings, 233/233 tests; included `ValidationHelper` `ConditionalWeakTable` fix).
  - **Fresh-Eyes Expert Audit (2026-12-26):** Scored `9.1 / 10` (`0 P0`, `2 P1` `B-01`/`B-02`, P2 edge cases, and high-impact UX/product roadmap).

---

## 3. Expanded Pre-`v1.0.0` Execution Roadmap (Sprints 19–24 + Release)

> **Rule:** Strict sequential branching and merging on `main`. Every sprint runs `dotnet build -c Release --no-incremental` (0 Errors, 0 Warnings) + `dotnet test -c Release --no-build` (100% pass) + manual UI check before merging to `main`.

### Sprint 19 — `fix/v1.0.0-final-polish` *(NEXT — Prompt Ready, No Migration)*
- **Bucket A (`B-01`, `B-02`, `B-03`, `B-07`, `B-11`, `U-01`):**
  - Auto-stamp `SolvedDate`/`SolvedById` when transitioning into `"تم حلها"` (clear when reopened, preserve untouched legacy solved metadata); make `MainWindow` audit ComboBoxes read-only (`IsEnabled="False"`).
  - Subscribe `ManageEmployeesWindow` to `SessionChanged` (auto-close on self-demotion) and handle self-deactivation (`CurrentUser == null`) cleanly in `App.xaml.cs` returning to `LoginWindow`.
  - Fix post-restore `_isRestoringDatabase` filter-summary ordering (`B-03`) and add `LoadingService.IsLoading` keyboard shortcut busy guard (`B-07`).
  - Set `<Version>1.0.0</Version>` dynamically across `SplashScreen` and `About` dialogs (`B-11`); align required-field `*` asterisks in `MainWindow.xaml` (`U-01`).
- **Selected P2 Fixes (`B-04`, `B-05`, `B-06`, `B-09`, `B-13`):**
  - Wire `DashboardWindow` Advanced Search results & row double-click (`SelectedCase`) to `MainWindow`/`CaseDetailWindow`.
  - Unify Arabic-Indic (`٠-٩`, `۰-۹`) & decimal-culture parsing in `ValidationHelper.TryParseNonNegativeDecimal`.
  - Clamp `WindowBoundsHelper` on `Maximized -> Normal` `StateChanged` + fix mixed-DPI `PresentationSource.FromVisual(window)` origin transform.
  - Wire `ShowNotifications` in `NotificationService`, enforce `BackupRetention` + `BackupCount` in `BackupService.CleanupOldBackups` (routing `SettingsWindow.CleanupFiles_Click` to it), and remove unused `OrganizeByDate` UI toggle.
  - Make `PerformanceNumber` uniqueness checks case-insensitive (`"emp01"` vs `"EMP01"`).
- **Arabic Smart Search Normalization (`B-1`):**
  - Add `ArabicTextNormalizer` (`أ/إ/آ/ٱ -> ا`, `ة -> ه`, `ى -> ي`, strip tashkeel/tatweel, `٠-٩`/`۰-۹ -> 0-9`) across in-memory filtering and `CaseService` database search without altering stored text.
- **Filter-Preserving In-Place Save & Scaling (`B-2` / `B-10` / `U-02` / `U-03`):**
  - Stop calling `LoadInitialDataAsync` on `Ctrl+S` in `MainWindow` (update `_selectedCase` in-place, preserve all filters/sort/`_advancedSearchResults`, single success toast).
  - Add `"🧹 مسح الفلاتر"` button and active-filter count badge (`فلاتر متقدمة (نشط: N)`).
  - Push `GetCaseStatisticsAsync` aggregates and `GetActiveCasesAsync` into SQLite SQL; drop unnecessary `.Include(Correspondences/Attachments)` on list searches; enable `VirtualizationMode="Recycling"` and remove per-card `DropShadowEffect`.

### Sprint 20 — `feature/case-numbering-and-monthly-view` *(Prompt Ready — EF8 Migration `AddCaseNumber`)*
- **Official Year-Month Case Numbering (`YYYY-MM-NNNN`, e.g., `2026-12-0001`):**
  - Add nullable `CaseNumber` (`MaxLength(20)`) on `Case` + EF Core 8 migration `AddCaseNumber` with SQLite window-function per-month backfill (`PARTITION BY YYYY-MM ORDER BY CreatedDate ASC, Id ASC`, resetting to `0001` each month) + unique filtered index `IX_Cases_CaseNumber`.
  - Collision-safe generation in `CreateCaseAsync` (`SemaphoreSlim` + transaction + retry), immutable in `UpdateCaseAsync`, logged in `AuditLogs`.
- **500+ Cases Navigation & Monthly Grouping:**
  - Quick Filter Chips above `CasesListBox` (`النشطة (N)` | `عاجلة (N)` | `الشهر الحالي (N)` | `الكل (N)`).
  - `MonthComboBox` alongside `YearComboBox` across `MainWindow`, `AllCasesWindow`, and `AdvancedSearchWindow`.
  - Collapsible monthly grouping (`تجميع شهري`, e.g., `"ديسمبر 2026 (48)"`) with `VirtualizingPanel.IsVirtualizingWhenGrouping="True"` + `Recycling`.
  - Compact scannable case cards highlighting LTR `CaseNumber` (`2026-12-0142`) and `SubscriberNumber`; 200ms debounced instant search matching full/partial `CaseNumber` (`2026-12-0142`, `2026-12`, `12-0142`, `142`), partial/last-digits/Arabic-Indic `SubscriberNumber`, and `Enter` quick-open.
  - Display `CaseNumber` across all windows (rebalanced 12-char `Width="112"` `LtrDataGridCellTextStyle`), 15-column CSV/Excel exports, Print (`FlowDocument`), and PDF reports.

### Sprint 21 — `feature/productivity-pack` *(No Migration)*
- **Pending-Replies Correspondence Tracker (`B-5`):** 1-click view/filter of all outgoing correspondences with no reply (`ResponseDate == null && ResponseContent == null`), sorted by oldest waiting days, with jump-to-case support from `DashboardWindow` / `MainWindow`.
- **Multi-File & Drag-and-Drop Attachments + Quick Open (`B-4` / `U-07`):** `Multiselect = true` and Explorer drag-and-drop onto `AttachmentsDataGrid` (batching `AttachmentModeDialog`), plus 1-click / `Enter` `"📄 فتح الملف"` and `"📂 فتح موقع الملف"` in toolbar and context menu.
- **Editable Correspondence `SentDate` & New-Case Draft Attachments (`B-7` / `U-08`):** `SentDatePicker` in `CorrespondenceDialog` (editable on create, read-only on edit to preserve `YearlySequenceNumber`), reply columns parity in `CaseDetailWindow`, and queuing attachments while creating a new case in `CaseDetailWindow`.

### Sprint 22 — `feature/categories-and-audit-viewer` *(Optional `IsActive` Migration on `IssueCategories`)*
- **Issue Categories Management (`B-3`):** New `ManageCategoriesWindow` (add, rename, WCAG-safe badge color picker, soft-archive/deactivate preventing deletion of in-use categories; accessible per RBAC lookup policy).
- **Complete Audit Trail & Arabic Diff Viewer (`B-8` / `B-6` / `U-10`):** Add flat-DTO `AuditLogs` for attachment add/delete, correspondence delete, and employee CRUD; build shared read-only `AuditLogDetailsDialog` rendering `OldValues` vs `NewValues` in a 3-column Arabic table (`الحقل` | `القيمة السابقة` | `القيمة الجديدة`) on double-click in both `MainWindow` and `CaseDetailWindow`.

### Sprint 23 — `feature/recycle-bin-soft-delete` *(EF8 Migration `AddSoftDeleteSupport`)*
- **Soft-Delete & Recycle Bin (`C-5`):**
  - Add `IsDeleted`, `DeletedDate`, `DeletedById` to `Case` and `Correspondence` with EF Core global query filters (preserving `CaseNumber` & `YearlySequenceNumber` uniqueness across soft-deleted rows so deleted numbers are never reused).
  - Soft-deleting a case keeps managed attachment files on disk so Restore recovers everything cleanly; **Admin-only `RecycleBinWindow`** provides Restore and Permanent Purge (hard-deleting DB rows and cleaning up managed disk files `B-12` on purge).

### Sprint 24 — `feature/customers-registry` *(EF8 Migration `AddCustomersRegistry`)*
- **Dedicated Customers Master Registry (`C-1` / `E7`):**
  - Add `Customers` table (`Id`, `Name`, `SubscriberNumber`, `Phone`, `Address`, `Notes`, `CreatedDate`, `ModifiedDate`) + nullable `Cases.CustomerId` FK (`DeleteBehavior.SetNull`) + non-destructive migration Backfill grouping existing cases by canonical `SubscriberNumber`.
  - New `CustomersWindow` displaying full subscriber profile and historical timeline of non-deleted cases & correspondences; typing/selecting a known `SubscriberNumber` in `CaseDetailWindow`/`MainWindow` offers auto-fill of customer info.
  - RBAC: `Employee` & `Admin` can view/add/edit customers; customer deletion is `Admin`-only.

### Track 4 & Track 5C — `release/v1.0.0` *(Final UAT & Packaging)*
- Full end-to-end human UAT on an isolated copy of the real/legacy DB across `1366×768 @ 125%`, `1920×1080`, and multi-monitor DPI.
- Portable `dotnet publish` (`E29`) verified cleanly on Release with 0 Errors / 0 Warnings.
- Write `CHANGELOG.md` and `RELEASE_GUIDE.md` (`E31`), remove unused `CsvHelper` package (`B-14` if desired), finalize `PROJECT_STATE.md`, merge to `main`, and tag **`v1.0.0`**.

---

## 4. Deferred Beyond `v1.0.0` (`v2.0` / Out of Scope)

- **v2.0 Strategic:** SLA deadlines & overdue escalation (`C-2`), printable official outgoing Arabic letter templates (`C-3`), multi-user LAN backend option with optimistic concurrency (`C-4`), full `AutomationProperties`/`TabIndex` accessibility sweep.
- **Out of Scope / Forbidden:** Web version (`E17`), touching `.github/workflows`.

---

## 5. Immediate Next Action

1. Commit this updated `PROJECT_STATE.md` to `main`.
2. Start **Sprint 19 (`fix/v1.0.0-final-polish`)** in a fresh Antigravity chat using the prepared Sprint 19 prompt.