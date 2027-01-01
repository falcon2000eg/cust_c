# Architecture Reference — CustomerIssuesManager (`cust_c`)

**Target Stack:** `.NET 10` LTS (`net10.0-windows`) · WPF (C#) · `EF Core 10` (`10.0.16`) · `SQLite` (`Microsoft.Data.Sqlite`)  
**License:** Apache License, Version 2.0 (`LICENSE` + bundled `NOTICE`, post-`v1.0.0`)  
**Architecture Baseline:** `v2.0` (Phases 0–5 + `v1.3.0` Published Release + Sprints `34`–`39`: Lookups, Subscriber/Meter Fields, Technical Details & Transfers, Flexible Zero-SQL Excel Reports, and `R1`–`R5` Restore/Upgrade Hardening)

---

## 1. Solution & Layer Architecture

The solution (`CustomerIssuesManager.sln`) is organized into three projects with a strict, compiler-enforced boundary between domain/data logic and WPF presentation:

```mermaid
flowchart TD
    UI["CustomerIssuesManager (WPF UI)\nWindows · Dialogs · ViewModels · UserControls\nManageLookupsWindow · FlexibleReportBuilderWindow\nCaseTechnicalDetailsPanel · AppTheme.xaml · PrintService"]
    CORE["CustomerIssuesManager.Core (WPF-Free Library)\nModels · AppDbContext · 22 EF Core 10 Migrations\nDomain, Lookup, Technical, Flexible Excel, Word/PDF & Backup Services"]
    TESTS["CustomerIssuesManager.Core.Tests (xUnit)\nCore + Migration/Restore Upgrades + ViewModel + STA XAML + Real App DI"]
    DB[("Local SQLite Database\n+ Attachments/ + Templates/ + Backups/ + Logs/")]

    UI --> CORE
    TESTS --> CORE
    TESTS --> UI
    CORE --> DB
```

### Project Responsibilities & Enforced Boundaries

| Project | Target / UI | Responsibilities | Strict Constraints |
| :--- | :--- | :--- | :--- |
| **`CustomerIssuesManager.Core`** | `net10.0-windows`, **WPF disabled** (no `<UseWPF>`) | Domain entities (`Case`, `Customer`, `Correspondence`, `Attachment`, `CaseAction`, `Employee`, `IssueCategory`, `AuditLog`, `SequenceCounter`, 4 v2.0 lookup tables: `BusinessActivity`, `MeterCode`, `MeterFaultType`, `TamperingType`, and 4 v2.0 complaint child tables: `CaseMeterFault`, `CaseMeterReadingError`, `CaseMeterTampering`, `CaseSubscriberTransfer`), `AppDbContext`, **22 EF Core 10 migrations**, `DatabasePathResolver`, cohesive domain/storage/office/reporting/backup services, formatters, calculators, and `OperationResult` / `OperationResult<T>`. | **100% WPF-free**: zero `System.Windows.*` references, zero `MessageBox.Show`, zero `OpenFileDialog`. Communicates outcomes via structured return values/exceptions; all UI presentation belongs to `CustomerIssuesManager`. |
| **`CustomerIssuesManager`** | `net10.0-windows`, `<UseWPF>true</UseWPF>` | WPF `App` composition root, `MainWindow` thin shell, focused ViewModels & coordinators (`ViewModels/`), self-contained tab `UserControls` (`Controls/` including `CaseTechnicalDetailsPanel` and `CaseActionsTimelinePanel`), operational windows/dialogs (`ManageLookupsWindow`, `FlexibleReportBuilderWindow`, `MyWorkWindow`, `ExcelImportWindow`, `MonthlyReportDialog`, etc.), `Styles/AppTheme.xaml`, `Converters/`, `ValidationHelper`, `LookupPickerOption`, `SubscriberNumberInputHelper`, `DatePickerArabicBehavior`, and native WPF `FlowDocument` `PrintService`. | Single high-contrast light Arabic RTL theme (**no Dark Mode**, `ADR-03`), locked formal Arabic **«شكوى»** terminology (`ADR-01`), semantic colors (red strictly destructive). |
| **`CustomerIssuesManager.Core.Tests`** | `net10.0-windows`, xUnit | Automated regression suite covering Core services, migrations & restore-upgrades from isolated `v1.0.0` (#16), `v1.0.1` (#17), and `v1.3.0` (#19) DB/ZIP copies to `v2.0.0` (#22), forward-schema downgrade rejection, backup/restore atomicity, RBAC & lockout, Office `OpenXmlValidator == 0` checks, WPF ViewModels, STA window/theme loading, and real `App.ConfigureServices` DI validation. | Strictly isolated from `%LocalAppData%\CustomerIssuesManager\` via `TestPathIsolationInitializer` and `DatabasePathResolver.UseTestPathOverrides(...)`. |

---

## 2. Dependency Injection Graph & Startup Pipeline

### Composition Root (`App.ConfigureServices`)
`CustomerIssuesManager/App.xaml.cs` exposes `internal static void ConfigureServices(IServiceCollection services)` and builds the service provider with strict startup validation:

```csharp
_serviceProvider = services.BuildServiceProvider(new ServiceProviderOptions
{
    ValidateScopes = true,
    ValidateOnBuild = true
});
```

- **Single Public Constructor Rule:** Every type-registered Window, Dialog, ViewModel, and Coordinator exposes a **single unambiguous `public` constructor**, continuously verified by the real `App.ConfigureServices` DI validation test (`[Collection("RealAppDiValidation")]`).
- **Deterministic Time & Diagnostics:** `TimeProvider.System` is registered as a singleton and injected across Core services and WPF ViewModels/coordinators so time-sensitive workflows (lockout windows, backup retention, aging, monthly filter chips, export filenames, audit timestamps) are deterministically testable via custom `TimeProvider` fakes. `ILoggingService` (`LoggingService`) is registered before `IDbContextFactory<AppDbContext>` and writes exclusively under `DatabasePathResolver.LogsPath` with automatic 30/60-day rotation.

### Registered Service Lifetimes

| Category | Registered Types | Lifetime | Notes |
| :--- | :--- | :--- | :--- |
| **Security, Session & Time** | `TimeProvider`, `IPasswordHasher` (`Pbkdf2PasswordHasher`), `ICurrentUserSession` (`CurrentUserSession`) | `Singleton` | Single active authenticated session; raises `SessionChanged` on login/logout/forced deactivation. |
| **Infrastructure & Data** | `ILoggingService`, `ISettingsService`, `IDbContextFactory<AppDbContext>`, `IFileManagerService` | `Singleton` | `ISettingsService` registered before `AddDbContextFactory` to avoid captive-dependency cycles. |
| **Cohesive Domain Services** | `ICorrespondenceService`, `ICaseExportService`, `ICaseStatisticsService`, `IRecycleBinService`, `ICaseService`, `ICaseActionService`, `IMyWorkQueueService`, `IBulkCaseOperationsService`, `IExcelCaseImportService`, `ILookupManagementService`, `ICaseMeterFaultService`, `ICaseTechnicalDetailsService`, `IAuthService`, `IEmployeeService` | `Singleton` | Stateless, `IDbContextFactory<AppDbContext>`-backed services creating short-lived contexts per operation. |
| **Backup, Migration, Diagnostics & Output** | `IBackupService`, `IDatabaseMigrationService`, `IDatabaseMaintenanceService`, `IAttachmentsHealthService`, `ISupportBundleService`, `IWordExportService`, `IWordTemplateService`, `ICaseDossierExportService`, `IMonthlyManagementReportService`, `IFlexibleExcelReportService`, `IPdfReportService`, `IPrintService` | `Singleton` | `IPrintService` (`PrintService`) lives in `CustomerIssuesManager/Services/` (WPF `FlowDocument` RTL printing). Word/Excel/Dossier/Flexible Report services live in WPF-free `Core`. |
| **MainWindow ViewModels & Coordinators** | `CaseListFilterViewModel`, `CaseEditorViewModel`, `CaseAttachmentsViewModel`, `CaseCorrespondencesViewModel`, `CaseExportPrintCoordinator` | `Transient` | Directly inject `ICaseService`, `ICorrespondenceService`, `ICaseExportService`, `IWordExportService`, `IWordTemplateService`, `ICaseDossierExportService`, `IEmployeeService`, `IFileManagerService`, `ISettingsService`, `IPdfReportService`, `IPrintService`, `ICurrentUserSession`, and `TimeProvider`. |
| **WPF Windows & Dialogs** | `MainWindow`, `LoginWindow`, `InitialAdminSetupDialog`, `CaseDetailWindow`, `DashboardWindow`, `AllCasesWindow`, `MyWorkWindow`, `ExcelImportWindow`, `MonthlyReportDialog`, `ManageLookupsWindow`, `FlexibleReportBuilderWindow`, `ManageEmployeesWindow`, `ManageCategoriesWindow`, `AuditLogWindow`, `RecycleBinWindow`, `CustomersWindow`, `SubscriberProfileWindow`, `SettingsWindow`, `AdvancedSearchWindow`, `PendingCorrespondencesWindow`, `CorrespondenceDialog`, `GenerateWordLetterDialog`, `SplashScreen`, `DiagnosticWindow` | `Transient` | Resolved fresh per window open; modal dialogs always attach `Owner = this`. |

### Ordered Startup Safety Sequence (`App.OnStartup`)
1. **Single-Instance Guard (`SingleInstanceGuard`):** Acquires a named OS mutex scoped to `DatabasePathResolver.DataRootPath` *before* any disk write or SQLite open; activates existing window if already running.
2. **User Data Root Creation:** Ensures `%LocalAppData%\CustomerIssuesManager\` exists in Standard Mode.
3. **First-Run Legacy Migration (`LegacyDataMigrationService`):** Non-destructively migrates legacy `AppBase` data into `%LocalAppData%` in Standard Mode before reading `settings.json` or opening SQLite.
4. **Environment Write-Permission & Path Probe (`StartupEnvironmentValidator`):** Validates writable paths on the active data root (never probes read-only `Program Files` in Standard Mode).
5. **Startup Automatic Backup (`IBackupService.CreateStartupBackupIfNeededAsync`):** Creates an atomic verified backup if auto-backup is enabled and no valid backup exists within the last **6 hours**.
6. **Pre-Migration Safety Backup & EF Core Migrations (`IDatabaseMigrationService.InitializeDatabaseAsync`):** Applies pending migrations safely after taking a SQLite pre-migration backup.
7. **Authentication Flow (`ShowAuthFlowAsync`):** Runs `InitialAdminSetupDialog` if no active Admin exists, then opens `LoginWindow` → `DashboardWindow`.

---

## 3. Storage Modes, Database Lifecycle & Concurrency Model

### Storage Resolution (`DatabasePathResolver`)
`DatabasePathResolver` resolves all runtime directories deterministically based on deployment mode:

| Mode | Trigger | Active Data Root (`DataRootPath`) | Subdirectories & Files |
| :--- | :--- | :--- | :--- |
| **Standard Mode (Default)** | No `portable.mode` marker | `%LocalAppData%\CustomerIssuesManager\` | `customer_issues.db`, `settings.json`, `Attachments/`, `Backups/`, `Logs/` |
| **Portable Mode** | `portable.mode` present beside executable | Application base directory (`AppBaseDirectory`) | All data, settings, attachments, backups, and logs remain self-contained beside the executable. |
| **Custom External Database Path** | Configured `DatabasePath` in `settings.json` | Offline-configured SQLite file path | Resolved via `DatabasePathResolver.ResolveDatabasePath(...)`; directories created safely on demand. |

- **No Database Encryption (`ADR-02`):** Standard unencrypted SQLite is used intentionally; data-at-rest security relies on dedicated Windows user accounts, NTFS permissions on `%LocalAppData%`, and **BitLocker**.

### Schema & Migrations (`EF Core 10`)
- **22 Immutable Migrations** in `CustomerIssuesManager.Core/Migrations/` (latest: `20270101120342_AddCaseTamperingAndSubscriberTransfers`; zero `PendingModelChangesWarning`). Existing migrations and historical snapshot metadata are never modified; all schema evolution is forward-only with nullable columns or safe defaults:
  - `#1`–`#16`: `v1.0.0` immutable baseline.
  - `#17`: `AddPersistentLoginLockout` (`v1.0.1`).
  - `#18`: `AddNormalizedSearchColumnsAndIndexes` (`v1.2` / Sprint 30C — batched search backfill + `AppDbContext.SynchronizeNormalizedSearchColumns()`, schema-aware `MeterNumber` inclusion).
  - `#19`: `AddCaseActionsAndCategorySla` (`v1.3` / Sprint 31 — `CaseActions` timeline + `IssueCategories.SlaTargetDays`).
  - `#20`: `AddV2LookupsAndCaseSubscriberMeterFields` (`v2.0` / Sprint 35 — 4 lookup tables + 4 nullable columns on `Cases`).
  - `#21`: `AddCaseMeterFaultsAndReadingErrors` (`v2.0` / Sprint 36 — `CaseMeterFaults` with partial unique ongoing-fault index + `CaseMeterReadingErrors`).
  - `#22`: `AddCaseTamperingAndSubscriberTransfers` (`v2.0` / Sprint 37 — `CaseMeterTamperings` + `CaseSubscriberTransfers` with chronological index `(NormalizedSubscriberDigits, TransferDate, Id)`).
- **Pre-Migration Safety Backup & Post-Migration WAL Hygiene (`DatabaseMigrationService`):** Before executing `Database.MigrateAsync()` on an existing database with pending migrations, the service takes a hot SQLite backup (`pre_migration_*.db`) via `SqliteConnection.BackupDatabase` and verifies integrity. After migrations and batched normalized-search backfill complete, `DatabaseMigrationService` runs `PRAGMA wal_checkpoint(TRUNCATE);`, closes the connection, and clears SQLite pools (`R4`) so immediate read-only inspections never hit uncheckpointed WAL frames.

### Concurrency & Transaction Safety
- **Short-Lived Contexts (`IDbContextFactory<AppDbContext>` + `DbContextLease`):** Every service method leases a short-lived `AppDbContext` instead of holding a long-lived session context, preventing stale change-tracker graphs and cross-window state bleed.
- **Write Serialization (`CaseDatabaseLocks`):** Coordinates multi-step write/sequence transactions (such as yearly correspondence numbering and case numbering) across the cohesive Case domain services, alongside `AdminGuardLock` for admin-count invariants.
- **Optimistic Concurrency (`RowVersion`):** `Case` records carry a concurrency token; editing builds a detached payload carrying the loaded `RowVersion` so in-memory UI objects are never mutated before persistence succeeds, raising `CaseConcurrencyConflictException` on concurrent modification.
- **Non-Swallowing Rollback (`TransactionRollbackHelper`):** Every transaction rollback logs rollback errors via `ILoggingService` and propagates cleanly instead of swallowing exceptions.

---

## 4. Cohesive Service Boundaries (Post-Sprint `29A`)

Sprint `29A` decomposed the monolithic `CaseService` into five cohesive domain services sharing internal helpers (`CaseDatabaseLocks`, `CaseSequenceHelper`, `CaseAuditSerializer`, `CaseStatuses`), alongside dedicated system services:

| Service Interface & Class | Primary Responsibility |
| :--- | :--- |
| **`ICaseService` / `CaseService`** | Core complaint CRUD, case numbering (`CaseNumber`), category CRUD & archiving, subscriber lookup/profile queries, attachment metadata CRUD & cross-case move, system audit logging, and backward-compatible delegation facades. |
| **`ICorrespondenceService` / `CorrespondenceService`** | Correspondence add/edit/soft-delete, atomic yearly sequence allocation (`SequenceCounters` / `YearlySequenceNumber`), yearly-number search, and pending-reply tracking (`PendingCorrespondenceItem`). |
| **`ICaseExportService` / `CaseExportService`** | Excel (`.xlsx` via ClosedXML) and CSV exports with `IProgress<ExportProgressInfo>`, `CancellationToken`, aging Excel reports, and strict formula-injection sanitization (`=`, `+`, `-`, `@`). |
| **`ICaseStatisticsService` / `CaseStatisticsService`** | SQL-level dashboard counts, monthly/yearly trends, category summaries, aging buckets, and active/solved KPIs without loading entire tables into memory. |
| **`IRecycleBinService` / `RecycleBinService`** | Admin-only listing, restoration, and permanent purge of soft-deleted complaints and correspondences (with managed-attachment cleanup on permanent delete). |
| **`IAuthService` / `AuthService`** | 2-role RBAC authentication (`Admin` / `Employee` only), PBKDF2 password verification/change, initial admin bootstrap, and persistent SQLite progressive login lockout inside atomic transactions with `AuditLogs` recording. |
| **`IEmployeeService` / `EmployeeService`** | Admin-only employee lifecycle, role management, password resets, and last-active-admin protection (`AdminGuardLock`). |
| **`IBackupService` / `BackupService`** | Atomic `.tmp` DB-only and Full ZIP backups (`IProgress`/`CancellationToken`), `PRAGMA integrity_check`, Manifest + `SHA-256` verification, Zip-Slip protection, age-based retention (30 days daily / 8 weeks weekly, 6h startup skip), optional secondary backup path with 7-day staleness warning, and safe restore with `SqliteConnection.ClearAllPools()` and `Archived_Restore_*` archival. |
| **`IFileManagerService` / `FileManagerService`** | Managed `Attachments/Case_{id}/` copy vs linked-file attachment modes, safe filename/path normalization, managed-file deletion, and Windows Explorer folder opening. |
| **`ISettingsService` / `SettingsService`** | Atomic `settings.json` persistence (`WriteFileAtomicallyAsync`), storage/backup/attachment preferences, and corrupted-file recovery warnings. |
| **`IDatabaseMigrationService` / `IDatabaseMaintenanceService`** | Startup migration + pre-migration backup (`DatabaseMigrationService`) and Admin database maintenance operations (`DatabaseMaintenanceService`). |
| **`ILookupManagementService` / `LookupManagementService`** | Admin-gated CRUD & non-destructive activate/deactivate for the 4 v2.0 lookup tables (`BusinessActivities`, `MeterCodes`, `MeterFaultTypes`, `TamperingTypes`), preserving deactivated items on legacy complaints (`(غير نشط)`). |
| **`ICaseMeterFaultService` / `CaseMeterFaultService`** | `1:N` meter fault lifecycle per complaint with `CaseMeterFaultCalculator` dynamic day counts (closed `[Start, Return)` and inclusive ongoing «مستمر»), non-overlap & max-one-ongoing enforcement, optional billing periods, and soft-delete alignment. |
| **`ICaseTechnicalDetailsService` / `CaseTechnicalDetailsService`** | `1:0..1` CRUD and calculations for `CaseMeterReadingError` (`MeterReadingErrorCalculator`: absolute diff, direction, days & calendar months), `CaseMeterTampering`, and `CaseSubscriberTransfer` plus chronological `A → B → C` subscriber transfer history queries without mutating historical complaints or `Customers`. |
| **`IFlexibleExcelReportService` / `FlexibleExcelReportService`** | Zero-SQL structured flexible Excel report catalog, RBAC field filtering, parameterized EF Core query compilation, bounded preview (`200` rows + total count), batched `1:N` child sheets keyed by **رقم الشكوى** (zero Cartesian explosion), ClosedXML (`<= 10,000` rows) / `OpenXmlWriter` SAX streaming (`> 10,000` rows) with algorithmic column letters and 6-trigger OWASP Formula-Injection protection across all sheets. |
| **`IWordExportService` / `IWordTemplateService` / `ICaseDossierExportService`** | Editable Arabic RTL `.docx` exports via `DocumentFormat.OpenXml` (`OpenXmlValidator == 0`), user-editable `Templates\` letter generation with 20 placeholders + optional auto-correspondence/attachment, and atomic 1-Click Complaint Dossier ZIP packaging. |
| **`ICaseActionService` / `IMyWorkQueueService` / `IBulkCaseOperationsService` / `IExcelCaseImportService` / `IMonthlyManagementReportService`** | Chronological `CaseActions` timeline, category SLA & daily prioritized «المطلوب مني» queue, Admin atomic bulk mutations, 3-step controlled Excel import with mandatory `pre_import_*.db` backup, and Dashboard-reconciled Monthly Management Reports (Word + 4-sheet Excel). |
| **`IAttachmentsHealthService` / `ISupportBundleService`** | Admin-gated missing/orphaned attachment scan with non-destructive `Archived_Orphaned_*` quarantine, and strict-allowlist sanitized Support Bundle ZIP (zero DB/attachments/PII/secrets). |
| **`IPdfReportService` / `PdfReportService`** | `QuestPDF` (Community License) Arabic RTL PDF reports using single-loaded bundled OFL Cairo TTF fonts (`Cairo-Regular.ttf`, `Cairo-Bold.ttf`). |
| **`IPrintService` / `PrintService`** | Lives in `CustomerIssuesManager/Services/`; builds native WPF `FlowDocument` RTL print previews and direct printing. |

---

## 5. WPF Presentation Architecture (Post-Sprint `29B`)

### `MainWindow` Decomposition
`MainWindow.xaml.cs` has been decomposed into focused, unit-testable ViewModels/coordinators and self-contained tab `UserControls` while keeping `MainWindow.xaml.cs` focused on thin window lifecycle, `Owner = this` modal dialog hosting, focus/inline-validation wiring, and keyboard shortcuts:

- **`ViewModels/ViewModelBase.cs`:** Lightweight `INotifyPropertyChanged` base with zero third-party MVVM package dependencies.
- **`ViewModels/CaseListFilterViewModel.cs`:** Owns complaint collection state, quick search + full-text toggle, collapsible advanced filters, quick filter chips (`All`/`Active`/`Urgent`/`CurrentMonth`) with bidirectional dropdown sync, dynamic Arabic search placeholders, sorting + monthly grouping ordering, empty-state messaging, PDF active-filter summary, `MainWindowInitialFilter` application, and yearly correspondence search (via `ICorrespondenceService`).
- **`ViewModels/CaseEditorViewModel.cs`:** Owns `SelectedCase`, dirty-flag (`HasUnsavedChanges`) state, legacy-safe field preservation (untouched legacy `SubscriberNumber`, `Phone`, and null `ReceivedDate`), unified pure form validation (`ValidateForm`), detached `RowVersion` payload construction, duplicate subscriber check, save/delete operations, and computed `CaseActionControlState` enablement/tooltips.
- **`ViewModels/CaseAttachmentsViewModel.cs`:** Owns materialized `Attachments` snapshot, empty-state state, managed-vs-linked delete confirmation and managed-file deletion warning, default copy mode, and case-folder opening.
- **`ViewModels/CaseCorrespondencesViewModel.cs`:** Directly injects `ICorrespondenceService`; owns materialized `Correspondences` (ordered by `YearlySequenceNumber`) & `AuditLogs` (ordered descending by `Timestamp`) snapshots, pending-reply counter/label, and correspondence CRUD delegation.
- **`ViewModels/CaseExportPrintCoordinator.cs`:** Directly injects `ICaseExportService`, `ICorrespondenceService`, `IPdfReportService`, and `IPrintService`; coordinates Excel/CSV exports, deterministic export filenames via `TimeProvider`, single-case/filtered/correspondence PDF generation with `LogSystemAuditAsync`, and print case loading.
- **`Controls/CaseAttachmentsPanel.xaml(.cs)`**, **`Controls/CaseCorrespondencesPanel.xaml(.cs)`**, **`Controls/CaseAuditLogPanel.xaml(.cs)`**, **`Controls/CaseActionsTimelinePanel.xaml(.cs)`**, **`Controls/CaseTechnicalDetailsPanel.xaml(.cs)`**: Self-contained RTL `UserControls` encapsulating each child tab's toolbar, forms/sub-tabs, `DataGrid` (`ContextMenu`, `AllowDrop`/`PreviewDragOver`/`Drop`, `RowDetailsTemplate`, double-click, `Enter` open without swallowing `MainWindow` shortcuts), dirty-state propagation (`HasUnsavedChanges`), and empty-state overlays.
- **v2.0 Operational Windows:**
  - **`ManageLookupsWindow`** (`LookupListEditorControl`): Admin-only 4-tab lookup management window with `SessionChanged` demotion auto-close and `App.RefreshLookupsAcrossOpenWindowsAsync()` broadcast.
  - **`FlexibleReportBuilderWindow`**: 3-zone responsive zero-SQL Excel report builder (RBAC-filtered field picker & column order, structured filter panel, bounded `200`-row live preview with stale-request cancellation, linked `1:N` child sheet toggles, and `ExportProgressDialog` export).

### Unified Theme, Typography & Vector Icons (`Styles/AppTheme.xaml`)
- **Typography Scale:** Centralized `sys:Double` scale tokens (`FontSizeDisplayKpi` = `24`, `FontSizePageTitle` = `19`, `FontSizeSectionHeader` = `15.5`, `FontSizeCardTitle` = `13.5`, `FontSizeBody` = `13`, `FontSizeBodyCompact` = `12.5`, `FontSizeCaption` = `12`, `FontSizeMicro` = `11.5`, `FontSizeBadge` = `10.5`) paired with semantic text/label styles (`PageHeaderTextStyle`, `SectionHeaderTextStyle`, `CardTitleTextStyle`, `CardSubtitleTextStyle`, `KpiNumberTextStyle`, `BodyTextStyle`, `CompactBodyTextStyle`, `CaptionTextStyle`, `MonospaceCodeTextStyle`, `FieldLabelStyle`, `CompactFieldLabelStyle`, `CompactBadgeTextStyle`, `StatusBarTextStyle`) preserving exact visual parity across `1024×768`, `1366×768`, and `1920×1080` at `100%` / `125%` / `150%` DPI.
- **Vector Icons:** Centralized 24×24 DPI-independent `StreamGeometry` resources (`Icon*Geometry`) and reusable `Path` styles (`AppIconPathStyle`, `AppCompactIconPathStyle`, `AppMenuIconPathStyle`, `AppDangerMenuIconPathStyle`, `AppEmptyStateIconPathStyle`) replacing scattered emoji glyphs across `MainWindow` and its extracted panels.
- **Preserved Stability Primitives:** `VirtualizingStackPanel` (`VirtualizationMode="Recycling"`) in `MainWindow.CasesListBox`, `WindowBoundsHelper` + `PerMonitorV2` DPI awareness, `ArabicConfirmDialog` single-shot modal guards, localized `DatePicker` (`yyyy/MM/dd` / «اختر تاريخاً»), `ValidationHelper` inline errors, and `NotificationService` non-blocking accessible toasts.

---

## 6. Data Lifecycle, Safety Guarantees & ADR Alignment

### Core Data Integrity Guarantees
1. **Soft Delete & Immutable Numbering:** Deleting a complaint or correspondence moves it to the Recycle Bin (`IsDeleted = true`) without reusing `CaseNumber` or `YearlySequenceNumber` (`SequenceCounters` remain monotonic). Managed attachment files remain intact on disk until an Admin performs permanent purge.
2. **Audit Log Preservation:** `AuditLogs.CaseId` is nullable with `DeleteBehavior.SetNull`, ensuring audit history survives permanent complaint deletion and records before/after JSON diffs rendered in Arabic via `AuditLogDiffHelper`.
3. **Atomic Backup, Safe Restore & v2.0 Upgrade Hardening (`R1`–`R5`):**
   - Write to `.tmp` → flush & close all streams/SQLite handles → verify (`PRAGMA integrity_check` for SQLite; Manifest + `SHA-256` + Zip-Slip validation for Full ZIP) → atomic move/replace to final path.
   - **Forward-Schema Downgrade Guard (`R1`):** `BackupService.ValidateSqliteFileInternal` compares `__EFMigrationsHistory` against compiled `AppDbContext` migrations using exact case-insensitive set difference (`applied.Except(known)`) and rejects newer-version backups before touching the live DB.
   - **Schema-Upgrade Preview (`R2`):** `BackupRestorePreview` exposes `BackupAppliedMigrationsCount`, `PendingMigrationsAfterRestoreCount`, and `RequiresSchemaUpgrade`, surfacing a formal Arabic upgrade notice when restoring `v1.0.0`/`v1.0.1`/`v1.3.0` backups into `v2.0.0`.
   - **Active-Operation Guard, Dirty-Edit Prompt, Quiesce & Reload (`R3`):** `App.RestoreDatabaseAndRefreshAsync` blocks restore during active imports/exports, confirms before discarding unsaved edits in `MainWindow`/`CaseDetailWindow`, quiesces/closes transient operational windows (`CaseDetailWindow`, `MyWorkWindow`, `ExcelImportWindow`, `MonthlyReportDialog`, `ManageLookupsWindow`, `FlexibleReportBuilderWindow`) prior to `SqliteConnection.ClearAllPools()`, and reloads/closes remaining open windows post-restore.
   - **Post-Migration WAL Hygiene (`R4`) & Atomic Rollback (`R5`):** `DatabaseMigrationService` checkpoints WAL (`PRAGMA wal_checkpoint(TRUNCATE);`) and clears pools after migrations; `BackupService.TryRollbackFromSafetyBackupAsync` restores safety backups atomically via same-directory `.rollback.*.tmp` + flush + retryable move with guaranteed temp cleanup and explicit error logging.
   - Restore archives unmatched `Case_{id}` attachment folders under `Archived_Restore_*` and preserves `pre_restore_*` + `pre_migration_*.db` safety copies.
4. **Historical Customer Immutability & Subscriber Number Convention (`رقم المشترك`):** Canonical format via `SubscriberNumberFormatter` is 7 two-digit groups joined by slashes (`01/09/15/15/01/01/00`, 14 digits total) stored in a single column without inventing business meanings for the groups. Untouched legacy non-conforming rows save cleanly without corruption; duplicate subscriber numbers show a non-blocking Arabic confirmation warning. Every `Case` stores its own immutable-per-complaint customer snapshot (`CustomerName`, `SubscriberNumber`, `Phone`, `Address`); `CaseSubscriberTransfer` records chronological `A → B → C` ownership transfers without ever mutating `Customers` or historical complaints, and `CaseDetailWindow` surfaces a non-blocking autofill notice when creating new complaints for a previously transferred subscriber number.
5. **Operational Scope Boundary:** `v2.0` documents operational complaint and gas-meter technical metadata only — strictly **zero financial, billing, fine, settlement, or estimated-consumption calculations**.
6. **2-Role RBAC & Persistent Login Lockout:** Only `Admin` and `Employee` roles exist. Admin-only operations (employees, categories, reference lookups, bulk actions, Excel import, audit log, Recycle Bin, backups, settings, diagnostics) are enforced both in UI visibility and inside Core service authorization guards. Failed login counts and lockout expiration persist in SQLite across restarts.

### Alignment with Product & Architecture Decision Records (`docs/decisions/product-decisions.md`)

| ADR | Decision | Architectural Enforcement |
| :--- | :--- | :--- |
| **`ADR-01`** | Locked formal Arabic **«شكوى»** terminology, `yyyy/MM/dd` display dates, semantic colors (red strictly destructive). | Enforced in `AppTheme.xaml`, `DateDisplayFormatter`, `DatePickerArabicBehavior`, `AuditLogDiffHelper`, and automated XAML terminology/color tests. |
| **`ADR-02`** | **No Database Encryption (`SQLCipher`)**. | Standard `Microsoft.Data.Sqlite`; OS-level Windows user isolation, NTFS ACLs, and BitLocker documented operationally. |
| **`ADR-03`** | **No Dark Mode**. | Single high-contrast light `AppTheme.xaml`; verified free of Dark Mode keys/controls in automated tests. |
| **`ADR-04`** | **Apache-2.0** license + `NOTICE` (post-`v1.0.0`), strict NuGet package gate. | Root `LICENSE` + `NOTICE`; zero unapproved dependencies; `QuestPDF` Community License disclosed. |
| **`ADR-05`** | Editable Word (`.docx`) & Excel (`.xlsx`) priority in `v1.2`; PDF & WPF Print retained. | `CaseExportService` (ClosedXML + formula-injection protection), `PdfReportService`, and `PrintService` cleanly separated for Phase 4 (`30A`) `.docx` addition. |
| **`ADR-06`** | Atomic backups, age-based retention (30d/8w, 6h skip), graceful shutdown, secondary path (7-day alert), `Logs/` rotation. | Implemented in `BackupService`, `LoggingService`, `App.xaml.cs`, and `MainWindow` status-bar reminder. |
| **`ADR-07`** | Benchmark-first performance optimization (20,000-complaint baseline before query/index changes). | Zero speculative query rewrites in Phase 3; prepares clean service & ViewModel boundaries for Sprint `30C` benchmarks. |
