# PROJECT_STATE.md — cust_c (CustomerIssuesManager)

**Last Updated:** 2026-12-25 (After Sprint 18, `fix/db-maintenance-and-backup-hygiene`, and Read-Only Pre-Release Audits Tracks 1, 2 & 3)  
**Repository:** `C:\Projects\cust_c`  
**Read-Only Legacy Reference:** `C:\Projects\cust_test5` (Windows `attrib +R`, remote removed — NEVER modify)  
**Active Branch:** `main` @ `72328ba`  
**Build Status (`dotnet build -c Release`):** 0 Errors, 2 Warnings (pre-existing `WFAC010` from `<UseWindowsForms>true</UseWindowsForms>` — scheduled for removal in Track 5B `L-13`)  
**Test Status (`dotnet test -c Release`):** **215 / 215 Passed** (0 failed, 0 skipped, 18 test files)

---

## 1. Architecture & Locked Decisions

- **Solution Projects:**
  - `CustomerIssuesManager` — .NET 8 WPF desktop UI (Arabic RTL, `Styles/AppTheme.xaml`, `Segoe UI`, WCAG AA contrast, `PerMonitorV2` DPI + `WindowBoundsHelper`).
  - `CustomerIssuesManager.Core` — Domain models, EF Core `8.0.0` + SQLite, migrations, business/auth/backup/maintenance/export/report services.
  - `CustomerIssuesManager.Core.Tests` — xUnit test suite targeting `net8.0-windows`.
- **Database Lifecycle, Backup Hygiene & Maintenance:**
  - Unified path resolution via `DatabasePathResolver` rooted under `AppContext.BaseDirectory` for Database, `Backups`, and `Attachments`.
  - Short-lived contexts via `IDbContextFactory<AppDbContext>` + `DbContextLease`; `.AsNoTracking()` on all read-only queries; immutable metadata preserved on edit (`CreatedDate`, `CreatedById`, `YearlySequenceNumber`, `PasswordHash`, `MustChangePassword`).
  - Startup runs `DatabaseMigrationService` with mandatory pre-migration atomic backup before `MigrateAsync()`.
  - Atomic temp-file backups (`<target>.<guid>.tmp`, `Pooling = false`, 16-byte `"SQLite format 3\0"` header check, companion cleanup on failure, `File.Move`), `CleanupBackupArtifactsAsync` (prunes `0 bytes`, orphaned `-journal`/`-wal`/`-shm`, stale `.tmp` while protecting active DB), and Admin-only `IDatabaseMaintenanceService` (SQL-only bloated `AuditLogs` sanitization, `DriveInfo` guard, `pre_maintenance_*.db`, WAL checkpoint + `VACUUM`).
- **EF Core Migrations (10 total — NEVER edit existing migrations):**
  - Latest: `20261225202932_AddEmployeeAuthAndRoles` (`PasswordHash` [256, nullable, `[JsonIgnore]`], `Role` [32, default `"Employee"`], `MustChangePassword` [default `false`]).
  - All new migrations & `AppDbContextModelSnapshot.cs` keep `ProductVersion = "8.0.0"` with zero EF9 syntax.
- **Authentication & Locked RBAC Permission Matrix (`Employee` = `موظف`, `Admin` = `مدير النظام`):**
  - Built-in `Pbkdf2PasswordHasher` (`v1$PBKDF2-SHA256$100000$<salt>$<hash>`, 16-byte salt, 32-byte key, `FixedTimeEquals`, 6+ non-whitespace chars without trimming). Zero secrets in `AuditLogs` or logs.
  - **Both `Employee` & `Admin`:** View/search/filter cases, Dashboard, read-only `AuditLogs`; create/edit/delete cases (`Ctrl+Delete`), correspondences, attachments, Move Attachment (`E20`), Case ZIP (`E21`); lookup management (categories/statuses/entities); Print & Export (CSV/Excel/PDF); own password change; read-only backup list.
  - **Strictly `Admin`-ONLY (Core + WPF UI):** Employee/Role/Password-Reset management, manual Backup/Restore & artifact cleanup, `SettingsWindow` & `ISettingsService` writes, `IDatabaseMaintenanceService`, `DiagnosticWindow` (`Ctrl+Shift+D`).
  - **Unblocked Lifecycle Backups:** `CreatePreMigrationBackupAsync`, `CreateAutomaticBackupAsync`, `CleanupOldBackupsOnStartup`.
- **Domain Conventions & Approved Packages:**
  - `SubscriberNumber`: Canonical 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits); never invent group labels; legacy rows open verbatim & remain saveable if unmodified; duplicate non-blocking Arabic warning.
  - `YearlySequenceNumber`: `YYYY-NNNN`, collision-safe via per-DB `SemaphoreSlim` + transaction + retry; immutable on edit.
  - `AuditLogs`: Strictly flat compact anonymous/DTO JSON payloads (never EF entities with navigation properties).
  - Approved packages: `ClosedXML` (MIT), `QuestPDF` (Community License + bundled Cairo TTF), xUnit (tests only). Native WPF `FlowDocument` printing, built-in `System.IO.Compression`, built-in `System.Security.Cryptography`.
  - Repo hygiene: Never modify `.github/workflows`, `../cust_test5`, or stage/commit `*.db*`, `Backups/`, `Attachments/`, `settings.json`, or `task-*.log`.

---

## 2. Completed & Merged Sprints (on `main`)

- **Phase 0:** `chore/db-migrate-and-tests` (6 tests)
- **Phase 1:** Sprint 1 `feature/subscriber-number` (74), Sprint 2 `feature/attachment-copy` (95), Sprint 3 `feature/correspondence-edit` (98), Sprint 4 `feature/backup-restore`
- **Phase 2:** Sprint 5 `feature/excel-export`, Sprint 6 `feature/printing`, Sprint 7 `feature/status-bar`, Sprint 8 `feature/pdf-reports` (145)
- **Phase 3:** Sprint 9 `feature/correspondence-reply-fields` (148), Sprint 10 `feature/case-priority` (152), Sprint 11 `feature/responsible-employee` (157)
- **Phase 4:** Sprint 12 `fix/phase4-safety-and-bugs` (163), Sprint 13 `feature/phase4-tier-a-ux` (173), Sprint 14 `feature/phase4-tier-b-ui-polish` (178), Sprint 15 `refactor/phase4-tier-c-architecture` (184), Sprint 16 `feature/phase4-attachment-actions` (195), Sprint 17 `feature/phase4-extra-fields` (199), Sprint 18 `feature/phase4-auth-and-roles` (208), `fix/db-maintenance-and-backup-hygiene` (**215 tests**)
- **Pre-Release Read-Only Audits Completed (2026-12-25):**
  - **Track 1 (Traceability Matrix):** 110 items audited (61 inventory + 28 UI + 21 code review) — **0 regressions**, 70 Done, 33 Partial, 5 Intentional/Deferred, 2 Missing (non-blocking UI items).
  - **Track 2 (Architecture & Deep Bug-Hunt):** 21 findings (`F-01` to `F-21`).
  - **Track 3 (Multi-Resolution, DPI & 19-Window XAML Audit):** 22 findings (`L-01` to `L-22`, stressing `1366x768 @ 125%` = `1092x574 DIPs`).

---

## 3. Pre-Release Audit Findings Backlog (To Fix Tomorrow)

### Track 5A — Branch `fix/pre-release-core-and-safety` (Core, Security, Lifecycle & `async void`)
- **F-01 (P0 — Auth/Restore):** Remove `e.Id == CurrentUser.Id` fallback in `App.RefreshCurrentUserFromRestoredDatabaseAsync` (match strictly on `PerformanceNumber`); force re-login if `Role` changed, `MustChangePassword` became `true`, or `PasswordHash` is null/changed; close `SettingsWindow` & `DiagnosticWindow` on demotion (`SessionChanged` + `ReloadOpenWindowsAfterRestoreAsync`); enforce `EnsureAdmin()` in `FileManagerService.CleanupOldBackups` and `SettingsWindow.CleanupFiles_Click`.
- **F-02 (P1 — Auth):** Delete passwordless `LoginByPerformanceNumberAsync` from `IAuthService`/`AuthService` and update the 2 tests in `ArchitectureAndConcurrencyTests.cs` to use `AuthenticateAsync`.
- **F-03 (P1 — PDF Startup):** Make `PdfReportService` font loading lazy (`EnsureInitialized()` inside `Generate*PdfAsync` instead of ctor) so a missing font never crashes login/`DashboardWindow`.
- **F-04 (P1 — Lifecycle):** Fix `async void OnExit` in `App.xaml.cs` so exit automatic backup runs synchronously/bounded before `base.OnExit(e)` without process-exit truncation.
- **F-05 (P1 — Lifecycle):** Restore `ShutdownMode = OnLastWindowClose` in `catch`/`finally` inside `DashboardWindow.OpenCasesManagement_Click` to prevent zombie process if `MainWindow` fails to open.
- **F-06 (P1 — `async void` Crashes):** Convert `MainWindow.SelectCase` to `Task SelectCaseAsync` with monotonic selection token + `try/catch` + null check; add `catch` to `CaseDetailWindow_Loaded` and `DashboardWindow.RefreshStatistics_Click`; block `Closing` while `_isMoving`/`_isSubmitting` is active in `MoveAttachmentDialog` and auth dialogs, guarding `DialogResult` with `IsLoaded`.
- **F-07 (P1 — Re-entrancy):** Add `_isDeleting` guard to `MainWindow.DeleteButton_Click` and `Ctrl+Delete`, and pass the Delete `MenuItem` to `BusyScope.Enter`.
- **F-08 (P1 — Settings Validation):** Fix `SettingsWindow.SaveSettings_Click` to parse & validate inputs (positive ranges) *before* calling setters, reject non-numeric/invalid inputs with Arabic errors, and fix `ResetSettings_Click` to actually reset to defaults (or rename clearly).
- **F-09 (P1 — DI Validation):** Remove unresolvable `AddTransient<PrintPreviewWindow>()` from `App.xaml.cs`; validate full service graph with `ValidateScopes = true, ValidateOnBuild = true` in tests.
- **F-10 (P2 — Data Integrity):** Fix `EmployeeService.PerformanceNumberExistsAsync` (remove `&& e.IsActive` filter) so reusing a soft-deleted employee's performance number shows a clear Arabic error instead of crashing on global `UNIQUE` index `IX_Employees_PerformanceNumber`.
- **F-11 (P2 — Auth Concurrency):** Serialize Last-Admin Guard check + mutation with lock/transaction and case-insensitive `Role` check in `AuthService` & `EmployeeService`.
- **F-14 (P2 — Export/PDF Safety):** Check leading `'\t'`/`'\r'` before `TrimStart()` in `StartsWithFormulaTrigger`; strip XML-invalid control chars before ClosedXML cell assignment; write PDFs atomically via `<filePath>.<guid>.tmp` + `File.Move(..., overwrite: true)`.
- **F-15 (P2 — Printing):** Add `bool preferLandscape` to `WpfDocumentPrinter.PrintDocument` (use `PageOrientation.Landscape` for 10-column `PrintCasesListAsync`) and tune column weights.
- **F-16 (P2 — Search):** Fix `YearlyNumberSearchBox` submitting literal `"مثال: 2024-0001"` placeholder; handle Arabic-Indic digits (`٠-٩`) in legacy `SubscriberNumber` search/duplicate matching.
- **F-17 (P2 — Form State & Validation):** Stop mutating `_selectedCase` in `_allCases` before `SaveChangesAsync`; prompt on case-switch when `_hasUnsavedChanges`; handle in-flight `_isSaving` in `MainWindow_Closing`; remove silent `App.CurrentUser?.Id ?? 1` fallback; unify `MainWindow` & `CaseDetailWindow` validation rules.
- **F-20 (Core part — Dead Code):** Delete dead Core files (`FileManager.cs`, `IFileManager.cs`, `ConfigurationService.cs`, `IConfigurationService.cs`), dead `FileManagerService.DeleteFile`, and residual `ISettingsService.GetDarkMode`/`SetDarkMode`.
- **F-21 (Core minor edge cases):** Guard post-VACUUM `WriteMaintenanceAuditLog` in `try/catch`; guard `RollbackAsync` in `AddCorrespondenceAsync`; filter `Year > 1` in `GetAvailableYearsAsync` & `FormatExportDate`; retry `UnauthorizedAccessException` in `TryRollbackFromSafetyBackup`; localize `"KeepOriginal"`/`"MoveToFolder"` toast; update `"التاريخ: 2024"` in `DashboardWindow`; update `App.SetCurrentUser` after `SelfChange`; move `MainWindow` initial load to `Loaded`.

### Track 5B — Branch `fix/pre-release-ui-dpi-and-polish` (Track 3 XAML/DPI + UI Fixes)
- **L-01, L-02, L-03, L-14 (P0/P2 — Dialog Clipping at `1092x574`):** Convert `InitialAdminSetupDialog`, `ChangePasswordDialog`, `AttachmentModeDialog`, and `AdminResetPasswordDialog` to 3-row `Grid` (`Row 1 Height="*"` + `ScrollViewer` body + sticky `Row 2` footer + `ResizeMode="CanResize"` + explicit `MinWidth`/`MinHeight`); wrap `AttachmentModeDialog` `RadioButton` captions & hook `SourceInitialized`; re-clamp `InitialAdminSetupDialog` after async panel swap.
- **L-04 (P0 — Multi-Monitor DPI `WindowBoundsHelper`):** Replace `SystemParameters.WorkArea` with Win32 `MonitorFromWindow` (preferring `Owner` HWND) + `GetMonitorInfoW` converted via `VisualTreeHelper.GetDpi(window)`; preserve `CenterOwner` on Monitor 2; clamp restore bounds even when `Maximized`; remove duplicate `OnSourceInitialized` clamp in `MainWindow.xaml.cs:3958`; enforce `MaxWidth`/`MaxHeight` for `SizeToContent`.
- **L-08 / F-12 / F-13 (P1/P2 — Overlays & Toast Leak):** Fix `LoadingService` & `NotificationService` to set `Grid.SetRowSpan`/`ColumnSpan` + `Panel.SetZIndex` (preventing Row 0 header stretch); add overlay ref-count and spinner `RenderTransformOrigin=(0.5,0.5)`; fix `NotificationService` overlapping-toast local capture & stop `_hideTimer` on `_parentWindow.Closed`.
- **L-05, L-06, L-17 (P1/P2 — DataGrid Column Math):** Add `MinWidth` to all 6 collapsing `*` columns (`MainWindow.AttachmentsDataGrid`, `CaseDetailWindow.AttachmentsDataGrid` + widen default to `680`, `ManageEmployeesWindow.EmployeesDataGrid`, `MoveAttachmentDialog.TargetCasesDataGrid`, both `AuditLogDataGrid`s); convert `DashboardWindow.ActiveCasesDataGrid` to proportional `*` with `MinWidth`; rebalance `AllCasesWindow.CasesDataGrid` to fit `~1060-1092 DIPs`.
- **L-07, L-09, L-10, L-11, L-12 (P1 — Responsive Layouts):** Wrap `MainWindow` sidebar `Expander` in `ScrollViewer MaxHeight="210"` & fix 3-col filter row; fix `AdvancedSearchWindow` `MinHeight` math (`130`/`120`) + add horizontal `GridSplitter`; constrain `ManageEmployeesWindow` `EmployeeFormPanel` (`ScrollViewer MaxHeight="190"`) & narrow `SearchTextBox` (`180`); fix `WrapPanel`-in-`Auto`-column anti-pattern in `DashboardWindow` (`L113`, `L281`) & `AllCasesWindow` (`L25`); make `MainWindow` top header a `WrapPanel` in `*` col + cap `CurrentUserNameLabel` with `TextTrimming`.
- **L-13 (P2 — Remove WinForms / Zero Warnings):** Replace `FolderBrowserDialog` in `SettingsWindow.xaml.cs` with .NET 8 WPF `Microsoft.Win32.OpenFolderDialog` (`ShowDialog(this)`), remove `<UseWindowsForms>true</UseWindowsForms>` from `CustomerIssuesManager.csproj` (eliminates `WFAC010`).
- **L-15, L-16, L-18, L-19, L-20, L-21, L-22 (P2/P3 — Preview, Wrapping, BiDi, File Dialog Owners):** Set `PageWidth = DefaultPageWidth` on `FlowDocument` for `PrintPreviewWindow`; set `LineHeight="19" LineStackingStrategy="BlockLineHeight" MaxHeight="38"` on `MainWindow` `ProblemDescription`; wrap `<Label>` captions in `CorrespondenceDialog` & `AdvancedSearchWindow`; pass `this` to all 12 `OpenFileDialog`/`SaveFileDialog` calls; clamp `SplashScreen` + wrap `StatusText` + localize English subtitle; add `LtrDataGridCellTextStyle` in `AppTheme.xaml` & apply LTR to subscriber/code/phone/date fields; wrap remaining subtitles/stat titles & align `ShortcutsWindow` keycaps.
- **F-19 & F-20 (WPF part — Polish & Dead Code):** Fix `ValidationHelper` contrast (`DangerBrush` `#B91C1C`, `ClearValue`, preserve original `ToolTip`), strip 49 `U+FE0F` variation selectors across 13 files, delete 6 dead WPF `.cs` files (`KeyboardNavigationService.cs`, `ResponsiveDesignService.cs`, `ResponsiveLayoutManager.cs`, `ResponsiveWindowManager.cs`, `ResponsiveLayoutConverter.cs`, `TextBoxPlaceholderHelper.cs`), dead `MainWindow.ShowPrintPreview_Click`, and 4 stale `.md` files in `CustomerIssuesManager/`.

### Deferred Beyond `v1.0.0` (Intentionally Out of Track 5)
- **v1.1 (Quick Wins):** Full `AutomationProperties` / `Label Target` / `TabIndex` sweep across all 19 windows, unifying remaining `MessageBox.Show` vs `NotificationService`, secondary input `MaxLength` sweep.
- **v2.0 (Strategic):** Dedicated `Customers` entity & screen (`E7`), multi-user/shared DB options if needed.
- **Out of Scope / Forbidden:** Web version (`E17`), touching `.github/workflows` (`#17`).

---

## 4. Tomorrow's Execution Order (Path to `v1.0.0`)

1. **Track 5A (`fix/pre-release-core-and-safety`):** Implement Core/Auth/Lifecycle/`async void`/Export/Print fixes (`F-01`–`F-17`, `F-20` Core, `F-21`) + new xUnit tests -> verify `dotnet build -c Release` & `dotnet test -c Release` -> merge to `main`.
2. **Track 5B (`fix/pre-release-ui-dpi-and-polish`):** Implement Track 3 XAML/DPI/WindowBoundsHelper/Overlays/Cleanup fixes (`L-01`–`L-22`, `F-12`, `F-13`, `F-19`, `F-20` WPF) -> verify **0 Errors, 0 Warnings** -> merge to `main`.
3. **Track 4 (Human UAT + Multi-Resolution/DPI Matrix):** Full end-to-end UAT on a copy of the real/legacy DB + visual check across `1366x768 @ 125%`, `1920x1080`, and multi-monitor DPI + finalize `v1.1` / `v2.0` roadmap notes.
4. **Track 5C (`release/v1.0.0`):** Portable `dotnet publish` (`E29`), write `CHANGELOG.md` & `RELEASE_GUIDE.md` (`E31`), final `PROJECT_STATE.md`, merge to `main`, and tag `v1.0.0`.