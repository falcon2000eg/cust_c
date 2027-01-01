# v2.0 Read-Only Gap Audit & Design Blueprint (`cust_c`)

**Document Version:** 1.0 (Sprint 34 — Design Audit & Blueprint Only)  
**Branch:** `docs/v2-gap-audit` (branched from clean `main` @ `042cc0b`)  
**Audited Baseline:** **`v1.3.0`** (`.NET 10` LTS `net10.0-windows` · WPF · SQLite · EF Core `10.0.16` · **433/433** passing Release tests · **19 immutable EF Core 10 migrations** · **Apache-2.0** + `NOTICE`)  
**Audit Mode:** Strictly Read-Only Codebase Inspection (zero `.cs`, `.xaml`, `.csproj`, `.iss`, or `Migrations/` files modified in Sprint 34)

---

## Executive Summary & Locked Guardrails

This document audits the published `v1.3.0` codebase against the approved `v2.0` gas-utility complaint & flexible reporting scope, delivering a code-grounded blueprint for Sprints 35–38.

### Non-Negotiable Constraints Carried Forward into v2.0
- **`ADR-01` (Arabic Terminology & UX):** Standardize 100% of new UI labels, dialogs, audit diff labels, and Excel headers on **«شكوى / شكاوى / رقم الشكوى / موضوع الشكوى»** (zero «قضية» or «مشكلة»). Reserve **«حالة»** strictly for workflow status, distinguish **«عنوان السكن»** from **«موضوع الشكوى»**, format dates as `yyyy/MM/dd` via UI/export formatters only, and reserve red (`DangerBrush`) strictly for destructive actions.
- **`ADR-02` / `ADR-03` (Locked Exclusions):** **No database encryption (`SQLCipher`)** and **No Dark Mode**.
- **`ADR-05` (Office Outputs & Zero New NuGet Packages):** Use already-installed **`ClosedXML 0.105.1`** (MIT) and **`DocumentFormat.OpenXml 3.1.1`** (MIT — `OpenXmlWriter` SAX streaming above `10,000` rows) with **6-trigger OWASP Formula-Injection protection** (`=`, `+`, `-`, `@`, `\t`, `\r`) across all worksheets. **Zero new NuGet packages** are required for v2.0.
- **`ADR-07` (Measured Performance Only):** Preserve Sprint 30C `test-baseline-20k` latency/memory gains (`CaseListItem` lean projections, zero extra SQL JOINs on sidebar loads, `AsNoTracking`, batched child queries, streaming export `> 10,000` rows).
- **Architecture & Governance Invariants:**
  - `CustomerIssuesManager.Core` remains **100% WPF-free** (`net10.0-windows` without `<UseWPF>`).
  - **2-role RBAC** (`Admin` / `Employee` only via `ICurrentUserSession`).
  - **Single unambiguous `public` constructor** on every DI-registered service, ViewModel, window, and dialog (validated by `App.ConfigureServices` with `ValidateScopes = true, ValidateOnBuild = true`).
  - **All 19 existing EF Core 10 migrations remain immutable** (latest: `20261231203156_AddCaseActionsAndCategorySla`).
  - **Explicit Scope Exclusions:** Legacy `Customers` and `Cases` remain intact (no customer/subscription redesign), no independent meter asset management system, no meter capacity/separate meter type/install-operation-removal dates, and **zero financial, billing, fine, settlement, or estimated-consumption calculations**.

---

## Section 1 — Gap Inventory Table (v1.3.0 vs. Approved v2.0 Scope)

| # | v2.0 Functional Area | (a) Already Exists in `v1.3.0` (Exact Files / Classes / Properties) | (b) Missing for `v2.0` | (c) Minimal Adjustment Without Duplication |
| :-: | :--- | :--- | :--- | :--- |
| **1** | **Subscriber Type & Business Activity** | • `CustomerIssuesManager.Core/Models/Case.cs`: `CustomerName`, `SubscriberNumber`, `CustomerId`, `Phone`, `Address`.<br>• `CustomerIssuesManager.Core/Data/AppDbContext.cs`: `IssueCategory` seed ID `5` («تغيير نشاط» — complaint category only).<br>• `CustomerIssuesManager/ViewModels/CaseEditorViewModel.cs`, `ValidationHelper.cs`, `MainWindow.xaml`, `CaseDetailWindow.xaml`: inline validation & Dirty Flag.<br>• `CategoryPickerOption.cs` / `EmployeePickerOption.cs`: deactivated-item preservation pattern. | • `SubscriberTypes` constants/enum (`null` = «غير محدد», `1` = منزلي, `2` = تجاري).<br>• Nullable columns on `Case`: `SubscriberType` (`int?`), `BusinessActivityId` (`int?` FK → `BusinessActivities`).<br>• `BusinessActivity` entity & `BusinessActivities` Admin-managed lookup table.<br>• Conditional validation: `BusinessActivityId` required iff `SubscriberType == Commercial (2)`; cleared/ignored when `Residential (1)` or `null`. | • Add 2 fields directly inside the existing Customer Data `GroupBox`/Grid in `MainWindow.xaml` and `CaseDetailWindow.xaml`, wired through `CaseEditorViewModel` and `CaseService.CreateCaseAsync`/`UpdateCaseAsync`.<br>• **Do NOT** add `SubscriberType`/`BusinessActivityId` to `Customers` (keeps `Customers` schema unchanged and preserves per-complaint historical accuracy if a premise later changes activity). |
| **2** | **Meter Data (`MeterNumber` & `MeterCodeId`)** | • `Case.cs`: `LastMeterReading` (`decimal?`), `LastReadingDate` (`DateTime?`).<br>• `AppDbContext.cs`: `SynchronizeNormalizedSearchColumns()` auto-updates `Case.NormalizedSearchText` & `NormalizedSubscriberDigits` on `SaveChanges`; seed ID `6` («تصحيح رقم عداد»).<br>• `SearchNormalizationHelper.cs`: `BuildCaseNormalizedSearchText(...)`.<br>• `DatabaseMigrationService.cs`: `BackfillCasesNormalizedSearchAsync(...)`.<br>• `CaseFilterHelper.cs` & `CaseService.cs`: `SearchCasesAsync`, `SearchCasesComprehensiveAsync`, `ProjectCaseListItemsAsync`. | • Nullable columns on `Case`: `MeterNumber` (`string?`, `MaxLength(64)`), `MeterCodeId` (`int?` FK → `MeterCodes`).<br>• `MeterCode` entity & `MeterCodes` Admin-managed lookup table.<br>• Inclusion of normalized `MeterNumber` (raw normalized + stripped digits/alphanumerics) inside `SearchNormalizationHelper.BuildCaseNormalizedSearchText`, `CaseService` search parity checks, `CaseFilterHelper`, and `BackfillCasesNormalizedSearchAsync`. | • Place `MeterNumber` (`TextBox`, LTR) and `MeterCodeId` (`ComboBox` with `LookupPickerOption`) alongside existing `LastMeterReading`/`LastReadingDate` in `MainWindow.xaml` & `CaseDetailWindow.xaml`.<br>• Keep `LastMeterReading`/`LastReadingDate` untouched (no duplication).<br>• Strictly **omit** separate meter type, capacity, install/operation/removal dates, or specs. |
| **3** | **Meter Faults (`1:N` — `CaseMeterFaults`)** | • Proven `1:N` child blueprint: `Models/CaseAction.cs`, `Services/CaseActionService.cs`, `Controls/CaseActionsTimelinePanel.xaml(.cs)`, `CaseDatabaseLocks.CaseActionOperationLocks`, and `AppDbContext` global soft-delete filter (`!IsDeleted && !Case!.IsDeleted`).<br>• `CaseDateValidator.cs` & injected `TimeProvider` across Core.<br>• `IssueCategories` seed ID `9` («عطل عداد»). | • `CaseMeterFault` entity & `CaseMeterFaults` table (`CaseId`, `FaultTypeId`, `FaultStartDate`, `MeterReturnDate?`, `BillingPeriodFrom?`, `BillingPeriodTo?`, `Notes?`, `CreatedDate`, `ModifiedDate?`, `IsDeleted`).<br>• `MeterFaultType` lookup entity (`MeterFaultTypes`).<br>• Pure Core `CaseMeterFaultCalculator` (dynamic day counts: closed `[Start, Return)` = `(Return.Date - Start.Date).Days`; ongoing `Return == null` → «مستمر», `(Today.Date - Start.Date).Days + 1`; reject `Return < Start`, `BillingTo < BillingFrom`, overlapping intervals, >1 ongoing fault; per-period & total fault days).<br>• `ICaseMeterFaultService` / `CaseMeterFaultService` + reusable `CaseMeterFaultsPanel` UserControl. | • Embed `CaseMeterFaultsPanel` inside a consolidated technical tab in `MainWindow` & `CaseDetailWindow` (reusing `CaseActionsTimelinePanel` UX & `ArabicConfirmDialog` delete flow).<br>• Compute days dynamically on read/export — never persist static day counts.<br>• Zero consumption or financial calculations. |
| **4** | **Meter Reading Error (`1:0..1` per complaint)** | • `Case.cs`: `LastMeterReading` / `LastReadingDate` (general complaint snapshot — separate concept).<br>• `ArabicTextNormalizer.TryParseNonNegativeDecimal(...)`, `CaseDateValidator.cs`, `TimeProvider`.<br>• `IssueCategories` seed ID `3` («خطأ قراءة»). | • `CaseMeterReadingError` entity & `CaseMeterReadingErrors` table (`CaseId` unique FK, `WrongReading` `decimal`, `CorrectReading` `decimal`, `CausedBy?`, `ErrorStartDate`, `CorrectReadingDate`, `ConsumptionDifferenceHandling`, `CreatedDate`, `ModifiedDate?`).<br>• Pure Core `MeterReadingErrorCalculator`: duration in days & calendar months (`ErrorStartDate` → `CorrectReadingDate`), `Math.Abs(WrongReading - CorrectReading)`, direction (`Wrong > Correct` → «لصالح المشترك (يُرد له)», `Wrong < Correct` → «عليه», equal → «لا يوجد فرق»).<br>• Service CRUD + audit logging + reusable UI panel with live read-only computed summary. | • Keep `Case.LastMeterReading` / `Case.LastReadingDate` completely separate and unmodified.<br>• Host inside the consolidated complaint technical tab in `MainWindow` & `CaseDetailWindow` (unlocks once complaint is saved).<br>• Zero financial/settlement math. |
| **5** | **Meter Tampering (`1:0..1` per complaint)** | • `IssueCategories` seed ID `1` («عبث بالعداد») & ID `8` («كسر بالشاشة»).<br>• `CaseDateValidator.cs`, `AuditLogs`, `CaseAuditSerializer.cs`. | • `CaseMeterTampering` entity & `CaseMeterTamperings` table (`CaseId` unique FK, `TamperingTypeId` FK → `TamperingTypes`, `DetectedDate`, `Details?`, `CreatedDate`, `ModifiedDate?`).<br>• `TamperingType` lookup entity (`TamperingTypes`).<br>• Service CRUD + audit logging + reusable UI panel. | • Host inside the consolidated complaint technical tab in `MainWindow` & `CaseDetailWindow` alongside Faults, Reading Error, and Transfer.<br>• Zero fines, consumption, or financial math. |
| **6** | **Subscriber Number Transfer (`1:0..1` + Chronological History)** | • **Verified Historical Immutability Foundation:** `Case` stores its own snapshot columns (`CustomerName`, `SubscriberNumber`, `Phone`, `Address`, `NormalizedSubscriberDigits`) + nullable `CustomerId` (`SetNull`). Repo-wide audit confirmed **0 references to `Case.Customer.*`** anywhere in Core or WPF.<br>• `Customers` (`Customer.cs`) has a UNIQUE filtered index on `NormalizedSubscriberNumber`; `ResolveOrCreateCustomerForCaseAsync` (`CaseService.cs:3316`) never overwrites existing `Customers`; `UpdateCustomerAsync` (`CaseService.cs:3558`) never modifies `Cases`.<br>• `SubscriberNumberFormatter.cs`, `SearchNormalizationHelper.BuildNormalizedSubscriberDigits`, `SubscriberProfileWindow.xaml(.cs)` (`KnownCustomerNames`, `SubscriberCaseTimelineItem.CustomerName`). | • `CaseSubscriberTransfer` entity & `CaseSubscriberTransfers` table (`CaseId` unique FK, `SubscriberNumber`, `NormalizedSubscriberDigits`, `PreviousCustomerName`, `PreviousContractDate?`, `NewCustomerName`, `NewContractDate?`, `TransferDate`, `ActualGasConsumptionStartDate?`, `Notes?`, `CreatedDate`, `ModifiedDate?`) indexed on `(NormalizedSubscriberDigits, TransferDate, Id)`.<br>• Service CRUD + `GetTransferHistoryBySubscriberNumberAsync` returning chronological `A → B → C` transfers across non-deleted complaints.<br>• Transfer entry UI in `MainWindow`/`CaseDetailWindow` + read-only chronological transfer history section in `SubscriberProfileWindow`. | • Transfer save **MUST NOT** modify `Customers` or any historical `Case` row.<br>• Adjust `CaseDetailWindow.TryAutoFillCustomerBySubscriberAsync` (`CaseDetailWindow.xaml.cs:281-342`) to check latest transfer record first (or surface a non-blocking transfer hint) so new complaints after transfer don't silently autofill the *previous* subscriber's name.<br>• Surface `CustomerName` on `SubscriberProfileWindow` timeline rows/details so per-complaint historical owner names are clearly visible. |
| **7** | **4 Admin-Managed Lookups** | • Proven Admin lookup blueprint: `IssueCategory` (`IsActive`, unique index), `CategorySummary`, `CaseService` (`CreateCategoryAsync`, `UpdateCategoryAsync`, `ToggleCategoryActiveAsync`, `DeleteCategoryAsync` with `IgnoreQueryFilters()` reference checks, `CaseDatabaseLocks.CategoryOperationLocks`, `AuditLog`, `_currentUserSession.EnsureAdmin()`).<br>• Proven UI blueprint: `ManageCategoriesWindow.xaml(.cs)` (Admin guard, `SessionChanged` demotion auto-close, search, inline form, `ArabicConfirmDialog`, `BusyScope`), `CategoryPickerOption.cs`, `EmployeePickerOption.cs`, `App.RefreshCategoriesAcrossOpenWindowsAsync()`. | • 4 lookup entities/tables: `BusinessActivities`, `MeterCodes`, `MeterFaultTypes`, `TamperingTypes` (`Id`, `Name` unique, `IsActive = true`, `CreatedDate`, `ModifiedDate?`).<br>• Shared `LookupItemSummary` DTO & `LookupPickerOption` (exact `CategoryPickerOption`/`EmployeePickerOption` deactivated-item pattern).<br>• `ILookupManagementService` / `LookupManagementService` (Admin-only Add / Rename / Activate / Deactivate; `DeleteBehavior.Restrict`).<br>• Dedicated Admin `ManageLookupsWindow` (4 tabs) + `App.RefreshLookupsAcrossOpenWindowsAsync()`. | • Keep `ManageCategoriesWindow` and `SettingsWindow`'s 4-tab structure & isolated reset completely untouched.<br>• Expose «إدارة القوائم المرجعية» in `DashboardWindow` & `MainWindow` «المزيد» Admin menu alongside «إدارة التصنيفات».<br>• Unlike `IssueCategories` (required FK with last-active guard), allow deactivating any lookup item safely without blocking historical complaints. |
| **8** | **Flexible Excel Reports (Zero SQL)** | • `CaseExportService.cs`: `ClosedXML 0.105.1`, `StreamingExportThresholdRows = 10_000`, 6-trigger OWASP `StartsWithFormulaTrigger` (`=`, `+`, `-`, `@`, `\t`, `\r`), `SanitizeXmlString`, `WriteSafeTextCell`, atomic `.tmp` + `File.Move`, `ExportProgressInfo`, `CancellationToken`.<br>• `StreamingExcelExporter.cs`: `OpenXmlWriter` SAX streaming (`DocumentFormat.OpenXml 3.1.1`), ECMA-376 valid, RTL, frozen header, AutoFilter, `quotePrefix="1"` + `@`.<br>• `MonthlyReportDialog.xaml.cs`: live async preview with stale-request cancellation, `_isUiReady` guard, `ExportProgressDialog`.<br>• `CurrentUserSession`: 2-role RBAC (`Admin` / `Employee`). | • `FlexibleReportFieldCatalog` (strongly-typed system fields with `ADR-01` Arabic headers, entity source, data type, RBAC flag).<br>• Structured filter model (`FlexibleReportQuery`, `FlexibleReportFilter`) compiled to parameterized EF Core LINQ (zero raw SQL).<br>• `IFlexibleExcelReportService` / `FlexibleExcelReportService`: `AsNoTracking`, batched child queries (`IdQueryBatchSize = 500`, zero Cartesian explosion), bounded preview (e.g., 200 rows + total count), multi-sheet export (main sheet with `Case` + `1:0..1` columns; linked child sheets for `1:N` `CaseMeterFaults` & optional `CaseActions` keyed by **رقم الشكوى**), ClosedXML `<= 10k` / SAX streaming `> 10k` with dynamic column letters (`A..ZZ`) & 6-trigger sanitization on all sheets.<br>• `FlexibleReportBuilderWindow` (field picker, column ordering, filter builder, preview grid, export). | • Reuse `CaseExportService.StartsWithFormulaTrigger` and `SanitizeXmlString` directly.<br>• Generalize `StreamingExcelExporter` column-letter mapping beyond hardcoded 21-column `ColumnLetters` (`A..U`) to algorithmic `ToExcelColumnName(int)` and multi-sheet streaming.<br>• Add launch buttons/menu items in `DashboardWindow`, `MainWindow`, and `AllCasesWindow`. |
| **9** | **Backup, Restore & Upgrade Safety** | • `DatabaseMigrationService.cs`: mandatory `CreatePreMigrationBackupAsync`, `MigrateAsync`, `BackfillNormalizedSearchColumnsIfNeededAsync` (batched 1,000 rows).<br>• `BackupService.cs`: atomic `.tmp` + `PRAGMA integrity_check` (`.db`) & Manifest/SHA-256/Zip-Slip (`.zip`), `RestoreBackupAsync` with `releaseConnectionsAsync`, `runPostRestoreMigrationsAsync` / `RunStandalonePostRestoreMigrationsAsync`, `SqliteConnection.ClearAllPools()`, `Archived_Restore_*`, rollback on failure.<br>• `App.xaml.cs`: `RestoreDatabaseAndRefreshAsync` (`PreRestoreAuthFingerprint`, `MainWindow.PrepareForDatabaseRestoreAsync`, post-restore `migrationService.InitializeDatabaseAsync()`, auth verification / re-login, `ReloadOpenWindowsAfterRestoreAsync`). | • Forward-schema downgrade guard in `BackupService.ValidateSqliteFileInternal` (reject backups with unknown future migration IDs).<br>• Schema-upgrade disclosure in `BackupRestorePreview` (show backup migration state / pending upgrade count).<br>• Full open-window quiesce & reload coverage (add `MyWorkWindow`, `ExcelImportWindow`, `MonthlyReportDialog`, plus new v2.0 windows; warn/resolve unsaved `MainWindow` edits before restore).<br>• `BackfillCasesNormalizedSearchAsync` conditional `MeterNumber` column support.<br>• Atomic `.tmp` rollback & post-migration `PRAGMA wal_checkpoint(TRUNCATE)` hygiene.<br>• Automated `v1.0.0`/`v1.0.1`/`v1.3.0` → `v2.0.0` restore-and-upgrade xUnit tests (`.db` + `.zip`). | • Enhance existing `BackupService` / `DatabaseMigrationService` / `App.RestoreDatabaseAndRefreshAsync` in place — do NOT rebuild the verified atomic backup/restore pipeline (`MASTER_IMPROVEMENT_PLAN.md` §1). |

---

## Section 2 — Database Schema & Migration Blueprint

### 2.1 Existing Table Extension — `Cases` (4 Nullable Columns Only)

All additions to `Cases` are strictly **nullable** with zero table rebuilds (`ALTER TABLE "Cases" ADD COLUMN ...`). Legacy rows remain `NULL` and render as **«غير محدد»** in UI and reports.

| Column | C# Type | SQLite Type / Constraints | Default | FK / Index / Notes |
| :--- | :--- | :--- | :---: | :--- |
| `SubscriberType` | `int?` | `INTEGER NULL` | `NULL` | `null` = «غير محدد», `1` = منزلي (`Residential`), `2` = تجاري (`Commercial`). Indexed (`IX_Cases_SubscriberType`). |
| `BusinessActivityId` | `int?` | `INTEGER NULL` | `NULL` | FK → `BusinessActivities(Id)`, `DeleteBehavior.Restrict`. Required in service/UI validation **only** when `SubscriberType == 2` (تجاري); normalized to `null` otherwise. Indexed (`IX_Cases_BusinessActivityId`). |
| `MeterNumber` | `string?` | `TEXT NULL`, `MaxLength(64)` | `NULL` | Optional meter identifier. Indexed (`IX_Cases_MeterNumber`) and appended to `Case.NormalizedSearchText`. |
| `MeterCodeId` | `int?` | `INTEGER NULL` | `NULL` | FK → `MeterCodes(Id)`, `DeleteBehavior.Restrict`. Indexed (`IX_Cases_MeterCodeId`). |

> **Locked Non-Changes on `Cases` & `Customers`:**
> - `Cases.LastMeterReading`, `Cases.LastReadingDate`, `Cases.DebtAmount`, `Cases.ActionsTaken`, `Cases.CustomerName`, `Cases.SubscriberNumber`, `Cases.CustomerId`, `Cases.Phone`, `Cases.Address`, and `Cases.RowVersion` remain **100% untouched**.
> - `Customers` table schema and its unique index on `NormalizedSubscriberNumber` remain **100% untouched**.

---

### 2.2 New Admin-Managed Lookup Tables (4 Tables)

All 4 tables follow a uniform schema and `DeleteBehavior.Restrict` integrity policy (mirroring `IssueCategory.IsActive` without needing color/SLA columns):

1. **`BusinessActivities`** (`BusinessActivity`) — الأنشطة التجارية
2. **`MeterCodes`** (`MeterCode`) — أكواد العدادات
3. **`MeterFaultTypes`** (`MeterFaultType`) — أنواع أعطال العدادات
4. **`TamperingTypes`** (`TamperingType`) — أنواع العبث بالعدادات

| Column | C# Type | Constraints | Default | Index / Rules |
| :--- | :--- | :--- | :---: | :--- |
| `Id` | `int` | `[Key]` PK, Identity | Auto | PK |
| `Name` | `string` | `[Required]`, `MaxLength(150)` | — | `UNIQUE` index on `Name`; service enforces trimmed case-insensitive + Arabic-trimmed duplicate check (mirroring `CaseService.EnsureCategoryNameUniqueAsync`). |
| `IsActive` | `bool` | `NOT NULL` | `true` | Indexed (`IX_<Table>_IsActive`). Deactivated items remain readable & saveable on legacy records, hidden for new selections. |
| `CreatedDate` | `DateTime` | `NOT NULL` | `TimeProvider` local now | Audit metadata |
| `ModifiedDate` | `DateTime?` | `NULL` | `NULL` | Updated on rename / toggle |

> **Seeding Policy:** Do **not** hardcode mandatory business-activity or meter-code lists in code logic (Admin-managed per requirements). Tables may start empty (or with optional Admin-editable seed only if explicitly approved during Sprint 35 planning); the UI must gracefully handle empty lookup lists with a clear Arabic hint pointing Admin to «إدارة القوائم المرجعية».

---

### 2.3 New Complaint Child Tables (4 Tables)

#### A. `CaseMeterFaults` (`CaseMeterFault` — `1:N` per Complaint)

| Column | C# Type | Constraints | Default | FK / Index / Business Rules |
| :--- | :--- | :--- | :---: | :--- |
| `Id` | `int` | `[Key]` PK | Auto | PK |
| `CaseId` | `int` | `[Required]` | — | FK → `Cases(Id)`, **`DeleteBehavior.Cascade`**. |
| `FaultTypeId` | `int` | `[Required]` | — | FK → `MeterFaultTypes(Id)`, **`DeleteBehavior.Restrict`**. |
| `FaultStartDate` | `DateTime` | `[Required]` | — | Date-only semantics (`.Date`); cannot be future (`CaseDateValidator`). |
| `MeterReturnDate` | `DateTime?` | `NULL` | `NULL` | `NULL` = **«مستمر»** (ongoing). Must satisfy `MeterReturnDate.Date >= FaultStartDate.Date` and not future. At most **one** non-deleted ongoing fault per `CaseId`. |
| `BillingPeriodFrom` | `DateTime?` | `NULL` | `NULL` | Optional billing period start date (`.Date`). |
| `BillingPeriodTo` | `DateTime?` | `NULL` | `NULL` | Optional billing period end date (`.Date`). If both provided, `BillingPeriodTo.Date >= BillingPeriodFrom.Date`. |
| `Notes` | `string?` | `MaxLength(1000)` | `NULL` | Optional technical notes (no financial/consumption math). |
| `CreatedDate` | `DateTime` | `[Required]` | — | `TimeProvider` local now |
| `ModifiedDate` | `DateTime?` | `NULL` | `NULL` | Updated on edit/soft-delete |
| `IsDeleted` | `bool` | `NOT NULL` | `false` | Matches `CaseActions` soft-delete pattern. |

- **Global Query Filter:** `HasQueryFilter(f => !f.IsDeleted && !f.Case!.IsDeleted)` (exact match with `CaseAction` in `AppDbContext.cs:190`).
- **Indexes:**
  - Composite performance index: `HasIndex(f => new { f.CaseId, f.IsDeleted, f.FaultStartDate })`.
  - Lookup FK index: `HasIndex(f => f.FaultTypeId)`.
  - **Partial Unique Index enforcing at most 1 ongoing fault per complaint at DB level:**
    `HasIndex(f => f.CaseId).IsUnique().HasFilter("\"IsDeleted\" = 0 AND \"MeterReturnDate\" IS NULL")` (belt-and-suspenders alongside service-level validation + `SemaphoreSlim` lock!).
- **Dynamic Core Computation (`CaseMeterFaultCalculator` — never stored in DB):**
  - Closed fault (`MeterReturnDate != null`): `(MeterReturnDate.Value.Date - FaultStartDate.Date).Days` (half-open `[Start, Return)`; start day counted, return day NOT counted; `Next.Start == Prev.Return` is valid and non-overlapping).
  - Ongoing fault (`MeterReturnDate == null`): displayed as **«مستمر»**, days = `(today.Date - FaultStartDate.Date).Days + 1` (today IS counted; requires `FaultStartDate.Date <= today.Date`).
  - Overlap check for two intervals $I_1, I_2$ on the same `CaseId` (excluding self on edit, active `!IsDeleted` rows only): treat closed as $[S, E)$ and ongoing as $[S, +\infty)$; intervals overlap iff $S_1 < E_2 \land S_2 < E_1$ (with special case for zero-day closed faults where $S = E$: a zero-day fault at $D$ overlaps an existing interval $[S, E)$ iff $S \le D < E$, or coincides with another zero-day fault at $D$).

#### B. `CaseMeterReadingErrors` (`CaseMeterReadingError` — `1:0..1` per Complaint)

| Column | C# Type | Constraints | Default | FK / Index / Business Rules |
| :--- | :--- | :--- | :---: | :--- |
| `Id` | `int` | `[Key]` PK | Auto | PK |
| `CaseId` | `int` | `[Required]` | — | FK → `Cases(Id)`, **`DeleteBehavior.Cascade`**, **`UNIQUE` index** (`IX_CaseMeterReadingErrors_CaseId`). |
| `WrongReading` | `decimal` | `[Required]`, non-negative | — | Recorded incorrect reading. |
| `CorrectReading` | `decimal` | `[Required]`, non-negative | — | Recorded corrected reading. |
| `CausedBy` | `string?` | `MaxLength(200)` | `NULL` | Optional free-text attribution (المتسبب في الخطأ). |
| `ErrorStartDate` | `DateTime` | `[Required]` | — | Start date of reading error (`.Date`); not future. |
| `CorrectReadingDate` | `DateTime` | `[Required]` | — | Date corrected reading taken (`.Date`); must satisfy `CorrectReadingDate.Date >= ErrorStartDate.Date` and not future. |
| `ConsumptionDifferenceHandling` | `string` | `[Required]`, `MaxLength(1000)` | `""` | Text/action describing how consumption difference is handled for reports (zero financial math). |
| `CreatedDate` | `DateTime` | `[Required]` | — | `TimeProvider` local now |
| `ModifiedDate` | `DateTime?` | `NULL` | `NULL` | Updated on edit |

- **Global Query Filter:** `HasQueryFilter(e => !e.Case!.IsDeleted)`.
- **Dynamic Core Computation (`MeterReadingErrorCalculator` — never stored in DB):**
  - Exact days: `(CorrectReadingDate.Date - ErrorStartDate.Date).Days`.
  - Calendar months + remaining days breakdown (deterministic month-step algorithm from `ErrorStartDate.Date` to `CorrectReadingDate.Date`, formatted cleanly in Arabic e.g. `«3 أشهر و12 يوماً (104 يوماً)»` or `«15 يوماً»`).
  - Absolute difference: `Math.Abs(WrongReading - CorrectReading)`.
  - Direction: `WrongReading > CorrectReading` → **«لصالح المشترك (يُرد له)»**; `WrongReading < CorrectReading` → **«عليه»**; equal → **«لا يوجد فرق»**.

#### C. `CaseMeterTamperings` (`CaseMeterTampering` — `1:0..1` per Complaint)

| Column | C# Type | Constraints | Default | FK / Index / Business Rules |
| :--- | :--- | :--- | :---: | :--- |
| `Id` | `int` | `[Key]` PK | Auto | PK |
| `CaseId` | `int` | `[Required]` | — | FK → `Cases(Id)`, **`DeleteBehavior.Cascade`**, **`UNIQUE` index** (`IX_CaseMeterTamperings_CaseId`). |
| `TamperingTypeId` | `int` | `[Required]` | — | FK → `TamperingTypes(Id)`, **`DeleteBehavior.Restrict`**. Indexed (`IX_CaseMeterTamperings_TamperingTypeId`). |
| `DetectedDate` | `DateTime` | `[Required]` | — | تاريخ ضبط العبث (`.Date`); not future. |
| `Details` | `string?` | `MaxLength(2000)` | `NULL` | Incident details & notes (zero fines/consumption/financial math). |
| `CreatedDate` | `DateTime` | `[Required]` | — | `TimeProvider` local now |
| `ModifiedDate` | `DateTime?` | `NULL` | `NULL` | Updated on edit |

- **Global Query Filter:** `HasQueryFilter(t => !t.Case!.IsDeleted)`.

#### D. `CaseSubscriberTransfers` (`CaseSubscriberTransfer` — `1:0..1` per Complaint, Chronological History Across Complaints)

| Column | C# Type | Constraints | Default | FK / Index / Business Rules |
| :--- | :--- | :--- | :---: | :--- |
| `Id` | `int` | `[Key]` PK | Auto | PK |
| `CaseId` | `int` | `[Required]` | — | FK → `Cases(Id)`, **`DeleteBehavior.Cascade`**, **`UNIQUE` index** (`IX_CaseSubscriberTransfers_CaseId`). |
| `SubscriberNumber` | `string` | `[Required]`, `MaxLength(64)` | — | Formatted via `SubscriberNumberFormatter.TryFormat` (or preserved verbatim if referencing a legacy non-conforming number). |
| `NormalizedSubscriberDigits` | `string` | `[Required]`, `MaxLength(64)` | — | Auto-synced via `SearchNormalizationHelper.BuildNormalizedSubscriberDigits(SubscriberNumber)` inside `AppDbContext.SynchronizeNormalizedSearchColumns()`. |
| `PreviousCustomerName` | `string` | `[Required]`, `MaxLength(200)` | — | Snapshot of transferring/previous customer name. |
| `PreviousContractDate` | `DateTime?` | `NULL` | `NULL` | Optional contract date of previous customer (`.Date`). |
| `NewCustomerName` | `string` | `[Required]`, `MaxLength(200)` | — | Snapshot of receiving/new customer name. |
| `NewContractDate` | `DateTime?` | `NULL` | `NULL` | Optional contract date of new customer (`.Date`). |
| `TransferDate` | `DateTime` | `[Required]` | — | Official transfer date (`.Date`); not future. |
| `ActualGasConsumptionStartDate` | `DateTime?` | `NULL` | `NULL` | Optional date new customer started actual gas consumption (`.Date`). |
| `Notes` | `string?` | `MaxLength(1000)` | `NULL` | Optional transfer notes. |
| `CreatedDate` | `DateTime` | `[Required]` | — | `TimeProvider` local now |
| `ModifiedDate` | `DateTime?` | `NULL` | `NULL` | Updated on edit |

- **Global Query Filter:** `HasQueryFilter(tr => !tr.Case!.IsDeleted)`.
- **Chronological History Index:** `HasIndex(tr => new { tr.NormalizedSubscriberDigits, tr.TransferDate, tr.Id })` — allows O(log N) chronological chain retrieval (`A → B → C`) across all non-deleted complaints sharing the same subscriber number.

#### Historical Customer Immutability Proof (Guardrail #1)
1. **Verified `v1.3.0` Snapshot Architecture:** Every `Case` row stores its own immutable-per-complaint customer snapshot (`Case.CustomerName`, `Case.SubscriberNumber`, `Case.Phone`, `Case.Address`). Repo-wide static scan confirmed **zero** `.Customer.<Property>` dereferences anywhere in `CustomerIssuesManager` or `CustomerIssuesManager.Core`.
2. **`Customers` Table Isolation:** `Customers` has a unique filtered index on `NormalizedSubscriberNumber` (`AppDbContext.cs:135-138`). `ResolveOrCreateCustomerForCaseAsync` (`CaseService.cs:3316-3361`) links `Case.CustomerId` to an existing `Customers` row **without modifying** any column of `Customers`, and `UpdateCustomerAsync` (`CaseService.cs:3558-3657`) never updates `Cases`.
3. **Transfer Guarantee:** Recording a `CaseSubscriberTransfer` on Complaint #2 (`A → B`) and later on Complaint #4 (`B → C`) writes **only** to `CaseSubscriberTransfers` (plus `AuditLogs`). It **never** overwrites `Customers`, Complaint #1 (`CustomerName = "A"`), or Complaint #3 (`CustomerName = "B"`). Every historical complaint permanently displays the customer snapshot recorded at complaint time, while `CaseSubscriberTransfers` ordered by `(TransferDate, Id)` reconstructs the exact legal chain `A → B → C`.

---

### 2.4 `NormalizedSearchText` & `AppDbContext` Updates

1. **`SearchNormalizationHelper.BuildCaseNormalizedSearchText`:**
   - Add optional `string? meterNumber = null` parameter (preserving overload compatibility).
   - Append `ArabicTextNormalizer.Normalize(meterNumber)` AND a stripped alphanumeric/digit token (removing `/`, `-`, spaces, normalizing Arabic-Indic digits) so searching a meter number with or without separators matches in SQLite via `Case.NormalizedSearchText.Contains(...)` and in sidebar quick search with zero extra SQL JOINs.
2. **`AppDbContext.SynchronizeNormalizedSearchColumns()` (`AppDbContext.cs:37-59`):**
   - `Case`: passes `c.MeterNumber` into `BuildCaseNormalizedSearchText(c)`.
   - `CaseSubscriberTransfer`: automatically sets `tr.NormalizedSubscriberDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(tr.SubscriberNumber)` on `EntityState.Added` / `Modified`.
3. **`DatabaseMigrationService.BackfillCasesNormalizedSearchAsync` (`DatabaseMigrationService.cs:206-288`):**
   - Check `await ColumnExistsAsync(sqliteConnection, "Cases", "MeterNumber", cancellationToken)` before selecting `"MeterNumber"` in the batched SQL query, passing `meterNumber` into `BuildCaseNormalizedSearchText(...)`.
   - **Upgrade Backfill Cost:** On `v1.3.0 → v2.0.0`, existing rows already have non-null `NormalizedSearchText` and `MeterNumber == NULL`, so **0 rows require re-backfill** (0 ms upgrade overhead). On `v1.0.0/v1.0.1 → v2.0.0`, Migration #18 adds `NormalizedSearchText` as `NULL` and the post-migration backfill populates every row in batches of `1,000` with the updated helper.

---

### 2.5 Regression & Compatibility Impact on Existing Core Modules (Scope-Locked)

Per strict scope discipline, **no out-of-scope feature expansions** are proposed for the following existing services — only mandatory regression/compatibility safeguards:

| Existing Module | Regression / Compatibility Impact in v2.0 | Required Compatibility Action Only |
| :--- | :--- | :--- |
| **`RecycleBinService`** (`RecycleBinService.cs`) | Soft-delete (`Case.IsDeleted = true`) and `RestoreCaseAsync` rely on global query filters; `PermanentDeleteCaseAsync` & `EmptyRecycleBinAsync` call `context.Cases.Remove(caseEntity)`. | Apply `HasQueryFilter` (`!Case!.IsDeleted`, plus `!IsDeleted` on `CaseMeterFault`) to all 4 new child tables so soft-deleted complaints hide & restore child records automatically. `DeleteBehavior.Cascade` ensures permanent delete removes all 4 child tables cleanly without FK violations. Verify in `T19`/RecycleBin tests. |
| **`CaseAuditSerializer` & `AuditLogDiffHelper`** | `SerializeCaseAuditSnapshot` (`CaseAuditSerializer.cs:147`) serializes `Case` fields for Create/Update/Delete diffs; `AuditLogDiffHelper.FieldLabels` (`AuditLogDiffHelper.cs:96`) translates JSON keys to Arabic in `AuditLogDetailsDialog`. | Add `SubscriberType`, `BusinessActivityId`, `MeterNumber`, `MeterCodeId` to `SerializeCaseAuditSnapshot` and add Arabic labels for all new Case/Lookup/Child audit keys to `AuditLogDiffHelper.FieldLabels`. |
| **`BulkCaseOperationsService`** (`BulkCaseOperationsService.cs`) | 5 Admin bulk operations mutate tracked `Case` entities (`Status`, `ResponsibleEmployeeId`, `CategoryId`, `Priority`, `IsDeleted`). | **Zero code changes required** beyond verifying `BulkSoftDeleteAsync` hides all 4 new child tables via global query filters and leaves the 4 new nullable `Case` columns intact. |
| **`ExcelCaseImportService`** (`ExcelCaseImportService.cs`) | Imports rows into `Cases` using the existing 15-column template. | **Zero template expansion.** Newly imported `Case` rows safely default to `null` for `SubscriberType`, `BusinessActivityId`, `MeterNumber`, and `MeterCodeId` («غير محدد»). Verify existing import tests remain 100% green. |
| **`WordExportService` & `CaseDossierExportService`** | Consumes `Case` from `GetCaseByIdAsync` (`AsSplitQuery`). | **Zero feature expansion.** Ensure `GetCaseByIdAsync` continues returning valid `Case` graphs without breaking existing `WordExportService` / `CaseDossierExportService` / `OpenXmlValidator` tests. |

---

### 2.6 Migration Strategy Comparison & Recommendation (`#20/#21/#22` Split vs. Single `#20`)

| Criterion | Option A: Split Migrations `#20`, `#21`, `#22` (Sprints 35–37) | Option B: Single Consolidated Migration `#20` (Sprint 35) |
| :--- | :--- | :--- |
| **Migration Breakdown** | • `#20` (Sprint 35): 4 lookup tables + 4 nullable columns/FKs/indexes on `Cases`.<br>• `#21` (Sprint 36): `CaseMeterFaults` + `CaseMeterReadingErrors` + `CaseMeterTamperings`.<br>• `#22` (Sprint 37): `CaseSubscriberTransfers` + chronological index. | • `#20` (Sprint 35): All 8 new tables + 4 columns on `Cases` upfront before Sprint 36–37 services/UI exist. |
| **PR & Branch Governance (`AGENTS.md` §2–3)** | **Strong fit:** Each PR merged to `main` owns strictly the schema + services + UI + `T19` tests for its sprint (zero unused/dormant tables on `main`). | Introduces 4 unused tables on `main` during Sprint 35; if Sprint 36/37 requirements tweak a column length or index, forces an extra corrective `#21` anyway (cannot edit `#20` once merged). |
| **Rollback & Blast Radius** | Clean per-sprint rollback/revert; minimal diff per PR. | Larger initial PR and higher risk of premature schema lock-in before implementing Sprints 36–37. |
| **Upgrade & Restore Runtime Cost** | Applying 3 additive SQLite DDL migrations (`CREATE TABLE` / `ALTER TABLE ADD COLUMN`) takes `< 15 ms` total; `DatabaseMigrationService` creates **one** `pre_migration_*.db` per `InitializeDatabaseAsync()` run (not per migration!). | Applying 1 migration takes `< 10 ms`; identical single `pre_migration_*.db` backup. |
| **Test Maintenance (`T19`)** | Each sprint adds a focused isolated upgrade test (`#19 → #20`, `#20 → #21`, `#21 → #22`), plus final `v1.0.0/v1.0.1/v1.3.0 → v2.0.0` end-to-end upgrade/restore suite in Sprint 38. | One upfront upgrade test, but must still re-verify end-to-end in Sprint 38. |

**Recommendation: Adopt Option A — Split Migrations `#20`, `#21`, and `#22` across Sprints 35–37.**  
Because `DatabaseMigrationService.InitializeDatabaseAsync` creates only **one** `pre_migration_*.db` safety backup regardless of how many pending migrations are applied in a single upgrade, splitting `#20 / #21 / #22` has zero operational overhead for end users upgrading directly from `v1.3.0 → v2.0.0`, while completely eliminating premature schema lock-in and keeping every PR compliant with `AGENTS.md` scope discipline.

---

## Section 3 — Restore & Upgrade Compatibility Audit

### 3.1 Current `v1.3.0` Code Trace (`SettingsWindow` → `App` → `BackupService` → `DatabaseMigrationService`)

1. **Startup Flow (`App.xaml.cs:696-740`):**
   - Optional startup backup (`CreateStartupBackupIfNeededAsync`, skipped if valid backup `< 6h`) runs **before** migrations.
   - `IDatabaseMigrationService.InitializeDatabaseAsync()` (`DatabaseMigrationService.cs:57-146`) inspects DB state → if pending migrations exist, closes connection, calls `SqliteConnection.ClearAllPools()`, creates mandatory `pre_migration_*.db` via `IBackupService.CreatePreMigrationBackupAsync` (aborting startup on failure) → runs `context.Database.MigrateAsync()` → runs batched `BackfillNormalizedSearchColumnsIfNeededAsync(context)` whenever `pendingMigrations.Count > 0 || needsLegacyBootstrap`.
2. **UI Restore Flow (`SettingsWindow.xaml.cs:881-1015` → `App.xaml.cs:971-1044`):**
   - `SettingsWindow.RestoreBackup_Click` runs `InspectRestoreImpactAsync` → shows `ArabicConfirmDialog` warning → calls `currentApp.RestoreDatabaseAndRefreshAsync(selectedFilePath)`.
   - `App.RestoreDatabaseAndRefreshAsync`:
     1. Captures `PreRestoreAuthFingerprint` (`PerformanceNumber`, normalized `Role`, SHA-256 of `PasswordHash`).
     2. Calls `backupService.RestoreBackupAsync(backupFilePath, releaseConnectionsAsync, runPostRestoreMigrationsAsync)`:
        - `ValidateBackupFileAsync`: checks SQLite magic header + `PRAGMA integrity_check == "ok"` + required core tables (`Cases`, `Employees`, `IssueCategories`); for `.zip`, checks Zip-Slip + `manifest.json` + SHA-256 of DB & every attachment (`BackupService.cs:2747-2940`).
        - Pre-restore safety backup: `pre_restore_*.db` (legacy `.db` restore) or `pre_restore_*.zip` + staging `.restore_db_rollback_*.db` (Full ZIP restore) (`BackupService.cs:1440-1456, 1581-1607`).
        - `releaseConnectionsAsync`: calls `mainWindow.PrepareForDatabaseRestoreAsync()` on open `MainWindow`s + `SqliteConnection.ClearAllPools()`.
        - Swaps DB file (deleting `-wal`/`-shm`/`-journal` before & after) and swaps `Attachments/` (for ZIP).
        - Runs `runPostRestoreMigrationsAsync()` → `migrationService.InitializeDatabaseAsync()` + `SqliteConnection.ClearAllPools()` (or falls back to `RunStandalonePostRestoreMigrationsAsync` if called directly without callback, `BackupService.cs:1491-1499, 1678-1686, 2962-2974`).
        - Archives unmatched `Case_{id}` folders into `Archived_Restore_*`, writes post-restore `AuditLog`, and rolls back DB (+ `Attachments/` for ZIP) from safety backup on any exception (`BackupService.cs:1537-1565, 1732-1765`).
     3. Runs `RefreshCurrentUserFromRestoredDatabaseAsync(preRestoreFingerprint)` (forces re-login via `TransitionToReLoginAfterRestoreAsync` if user/role/password changed), otherwise calls `ReloadOpenWindowsAfterRestoreAsync()`.

### 3.2 Compatibility Matrix — Restoring Older & Future Backups Inside `v2.0.0` (Migrations `#20–#22`)

| Restored Backup Source | What Happens with Current `v1.3.0` Code inside `v2.0.0` | Verdict & Identified Gaps |
| :--- | :--- | :--- |
| **`v1.0.0` (#16, `.db` or `.zip`)** | Passes validation → creates `pre_restore_*` → swaps DB → `InitializeDatabaseAsync()` detects pending `#17..#22` → creates `pre_migration_*.db` → applies `#17..#22` → runs `BackfillNormalizedSearchColumnsIfNeededAsync` → archives unmatched folders → writes audit → refreshes user/windows. | **Core migration works**, BUT hits **Gaps R1–R6** below (`BackfillCasesNormalizedSearchAsync` SQL must include `MeterNumber`; `BackupRestorePreview` gives no schema-upgrade notice; non-`MainWindow` windows aren't quiesced/reloaded; dirty `MainWindow` edits silently discarded). |
| **`v1.0.1` (#17, `.db` or `.zip`)** | Same as `v1.0.0`, applies pending `#18..#22` + runs Migration #18 `NormalizedSearchText` backfill. | Same as above (**Gaps R1–R6**). |
| **`v1.3.0` (#19, `.db` or `.zip`)** | Passes validation → creates `pre_restore_*` → swaps DB → `InitializeDatabaseAsync()` detects pending `#20..#22` → creates `pre_migration_*.db` → applies `#20..#22` → backfill scans `WHERE NormalizedSearchText IS NULL` (0 rows updated; `MeterNumber` is `NULL` so existing blobs remain valid) → finishes cleanly. | **Core migration works**, BUT hits **Gaps R2–R6** below (no preview upgrade notice, stale open windows, rollback atomicity, WAL checkpoint hygiene). |
| **Future backup (`v2.1+`, unknown migration IDs)** | `ValidateSqliteFileInternal` checks only `{ "Cases", "Employees", "IssueCategories" }` → **ACCEPTS** the newer DB! `MigrateAsync()` sees 0 pending migrations → live `AppDbContext` queries can fail or silently misbehave against a future schema. | **CRITICAL GAP (R1):** Must reject unknown future migrations during validation **before** touching live DB! |

### 3.3 Exact Safe-Restore Design Changes Required for `v2.0`

1. **`R1` — Forward-Schema Downgrade Guard (`BackupService.ValidateSqliteFileInternal`):**
   - Inspect `__EFMigrationsHistory` (when present) inside the read-only validation connection and compare against known migrations compiled in `AppDbContext` (`knownMigrationIds`).
   - If the backup contains any migration ID **not** known to the current app assembly, return `BackupValidationResult.Invalid(...)` with a clear formal Arabic error instructing the user to upgrade the application before restoring a newer backup.
2. **`R2` — Schema-Upgrade Preview Notice (`BackupService.InspectRestoreImpactInternal` & `BackupRestorePreview`):**
   - Add `BackupAppliedMigrationsCount` and `PendingMigrationsAfterRestoreCount` to `BackupRestorePreview`.
   - When restoring an older schema (`v1.0.0`/`v1.0.1`/`v1.3.0` into `v2.0.0`), append a clear Arabic note to `FormattedArabicWarning` informing the Admin that the backup is from an older schema and will be upgraded automatically after creating a safety backup.
3. **`R3` — Complete Open-Window Quiesce, Dirty-Edit Guard & Reload (`App.xaml.cs`):**
   - **Pre-restore dirty guard (`RestoreDatabaseAndRefreshAsync`):** Before calling `backupService.RestoreBackupAsync`, check all open `MainWindow`s (and `CaseDetailWindow`s) for unsaved changes; prompt or require confirmation before proceeding so unsaved work is never silently wiped by `PrepareForDatabaseRestoreAsync()`.
   - **Quiesce all DB-touching windows (`releaseConnectionsAsync`):** Close or pause transient operational dialogs (`CaseDetailWindow`, `MyWorkWindow`, `ExcelImportWindow`, `MonthlyReportDialog`, and new v2.0 `FlexibleReportBuilderWindow` / `ManageLookupsWindow`) **before** `SqliteConnection.ClearAllPools()` so no background preview/export query holds a live SQLite handle during file replacement.
   - **Reload coverage (`ReloadOpenWindowsAfterRestoreAsync`, `App.xaml.cs:1194-1275`):** Add missing Sprint 31–33 windows (`MyWorkWindow`, `ExcelImportWindow`, `MonthlyReportDialog`) and new v2.0 windows (`ManageLookupsWindow`, `FlexibleReportBuilderWindow`) so none display stale pre-restore data or survive Admin demotion.
4. **`R4` — Post-Migration WAL Checkpoint & Pool Hygiene (`DatabaseMigrationService.cs` & `BackupService.cs`):**
   - At the end of `DatabaseMigrationService.InitializeDatabaseAsync` (after `MigrateAsync()` and backfill, when migrations were applied), execute `PRAGMA wal_checkpoint(TRUNCATE);`, close the EF connection, and call `SqliteConnection.ClearAllPools()`. This guarantees `BackupService.ReadAllCaseIdsFromDatabase` (which immediately opens the DB `SqliteOpenMode.ReadOnly`) never hits stale uncheckpointed WAL frames or `SQLITE_CANTOPEN`.
5. **`R5` — Atomic Safety Rollback (`BackupService.TryRollbackFromSafetyBackupAsync`, lines 3162-3192):**
   - Replace direct `File.Copy(safetyBackupPath, targetDbPath, overwrite: true)` with copy-to-same-directory `.rollback.tmp` + flush + `MoveFileWithRetryAsync(..., targetDbPath)` so rollback itself cannot leave a half-written DB file if interrupted, and surface rollback failures cleanly via `_loggingService` + exception message rather than swallowing silently.
6. **`R6` — `BackfillCasesNormalizedSearchAsync` Schema-Aware `MeterNumber` Read (`DatabaseMigrationService.cs:206-288`):**
   - Conditionally include `"MeterNumber"` when `ColumnExistsAsync(sqliteConnection, "Cases", "MeterNumber")` returns `true`, ensuring `v1.0.0`/`v1.0.1 → v2.0.0` restores backfill `NormalizedSearchText` using the exact v2.0 formula.
7. **`R7` — Mandatory Automated Restore-Upgrade Tests (`T19` / `T8`):**
   - Add xUnit integration tests restoring isolated `v1.0.0` (#16), `v1.0.1` (#17), and `v1.3.0` (#19) backups (both `.db` and Full `.zip`) inside `v2.0.0` (#22), asserting: `pre_restore_*` + `pre_migration_*` creation, exact row-count preservation across all legacy tables, `PRAGMA integrity_check == "ok"`, `NormalizedSearchText` backfill parity, `null` → «غير محدد» on new fields, post-restore `AuditLog` entry, and rejection of a simulated `#23_FutureMigration` backup.

---

## Section 4 — UI & DI Integration Plan

### 4.1 Screen-by-Screen UI Placement Map

| Window / Control | Exact v2.0 Placement & UX Design | Reused Guardrails & Styling |
| :--- | :--- | :--- |
| **`MainWindow`** (`MainWindow.xaml`, `CaseEditorViewModel.cs`) | • **Basic Data Tab → Customer Data `GroupBox`:** Add 2-column row: **«نوع المشترك»** (`ComboBox`: غير محدد / منزلي / تجاري) + **«النشاط التجاري»** (`ComboBox` bound to `LookupPickerOption`, enabled/required only when «تجاري» is selected, auto-cleared & disabled otherwise).<br>• **Basic Data Tab → Complaint Data `GroupBox`:** Add 2-column row above/beside `LastMeterReading` & `LastReadingDate`: **«رقم العداد»** (`TextBox`, LTR, `MaxLength=64`) + **«كود العداد»** (`ComboBox` bound to `LookupPickerOption`).<br>• **`CaseDetailsTabControl`:** Add **1 new consolidated tab** — **«بيانات العداد والنقل»** hosting reusable `Controls/CaseTechnicalDetailsPanel.xaml` (internal sub-tabs or compact stacked cards for: `أعطال العداد`, `خطأ القراءة`, `العبث بالعداد`, `نقل رقم المشترك`) — keeping top-level tabs at **6** (safe at `1024×768` & `150% DPI`).<br>• **Header «المزيد» Menu:** Add Admin-only **«إدارة القوائم المرجعية»** next to «إدارة التصنيفات»; add **«منشئ تقارير Excel المرن...»** (all authenticated users) next to «التقرير الإداري الشهري...». | `CaseEditorViewModel` dirty flag + inline `ValidationHelper` errors; `LookupPickerOption` preserving deactivated items as `«{الاسم} (غير نشط)»`; `DatePickerArabicBehavior` (`yyyy/MM/dd` / «اختر تاريخاً»); `AppTheme.xaml` tokens; `VirtualizingStackPanel` (`Recycling`) untouched. |
| **`CaseDetailWindow`** (`CaseDetailWindow.xaml(.cs)`) | • **Details Tab:** Mirror exact 4 fields (`SubscriberType`, `BusinessActivityId`, `MeterNumber`, `MeterCodeId`) in existing 2-column grids.<br>• **`DetailTabControl`:** Add the exact same reusable `Controls/CaseTechnicalDetailsPanel` tab (disabled with clear Arabic empty-state hint «احفظ الشكوى أولاً لإضافة بيانات العداد أو النقل» in Add mode; active & loaded in Edit mode — matching `CaseActionsPanel` and `CorrespondencesTabItem`). | `_isLoading` guard; legacy-safe untouched-field preservation; `ArabicConfirmDialog` three-choice close guard; `HasChildChanges` flag synced back to caller. |
| **`ManageLookupsWindow`** *(New Admin Window)* | • Dedicated Admin-only window with a **4-tab `TabControl`**: `الأنشطة التجارية`, `أكواد العدادات`, `أنواع أعطال العدادات`, `أنواع العبث بالعدادات`.<br>• Each tab hosts a reusable `LookupListEditorControl` modeled 1:1 on **`ManageCategoriesWindow.xaml(.cs)`**: toolbar (`➕ إضافة`, `✏ تعديل`, `⏸ تعطيل / ✅ إعادة تفعيل`, `🔄 تحديث` + search box), collapsible inline Add/Edit card, `DataGrid` (`الاسم`, `الحالة` badge, `عدد السجلات المرتبطة`), and summary footer.<br>• **No hard-delete button for referenced items** (`DeleteBehavior.Restrict`); deactivation is always non-destructive and confirmed via `ArabicConfirmDialog`.<br>• **Why separate from `SettingsWindow`:** Preserves `SettingsWindow`'s verified 4-tab layout and isolated `SaveSettings`/`ResetSettings` footer without coupling database lookup CRUD to JSON preferences. | `_currentUserSession.EnsureAdmin()` + `SessionChanged` demotion auto-close; `BusyScope`; `ValidationHelper`; `AppTheme.xaml` styles; triggers `App.RefreshLookupsAcrossOpenWindowsAsync()` on close when `HasChanges == true`. |
| **`SubscriberProfileWindow`** (`SubscriberProfileWindow.xaml(.cs)`) | • Add a collapsible/compact read-only **«سجل نقل رقم المشترك»** section (visible when ≥1 transfer exists for `NormalizedSubscriberDigits`, ordered chronologically `TransferDate ASC, Id ASC` showing: `تاريخ النقل`, `المشترك السابق`, `المشترك الجديد`, `تاريخ بدء الاستهلاك الفعلي`, `رقم الشكوى` with double-click to open that complaint).<br>• Add `اسم العميل بالشكوى` (`CustomerName`) column (or prominent line in `RowDetailsTemplate`) on `CasesTimelineDataGrid` so historical owner names per complaint remain transparently distinct after `A → B → C` transfers. | Keeps `Customers` edit card intact and never overwrites historical complaints; `SafeDateDisplayConverter` (`yyyy/MM/dd`); `AppDataGridStyle`. |
| **`FlexibleReportBuilderWindow`** *(New Window — All Authenticated Users)* | • Accessible from `DashboardWindow` (Statistics Header toolbar), `MainWindow` («المزيد» menu), and `AllCasesWindow` (Header toolbar).<br>• **3-Zone Responsive Layout (`MinWidth="960"`, `MinHeight="600"`):**<br>  1. **Right Pane — Field Picker & Column Order:** Grouped checkboxes (`بيانات الشكوى والعداد`, `خطأ القراءة 1:0..1`, `العبث بالعداد 1:0..1`, `نقل رقم المشترك 1:0..1`) + `ListBox` of selected columns with `▲ أعلى` / `▼ أسفل` / `✕ إزالة` buttons + optional checkboxes for linked `1:N` child sheets (`ورقة أعطال العدادات المرتبطة`, `ورقة السجل الزمني للإجراءات`).<br>  2. **Top-Left Pane — Structured Filter Builder:** Date range (`ReceivedDate`/`CreatedDate`), Status, Priority, Category, Responsible Employee, `SubscriberType`, `BusinessActivity`, `MeterCode`, Has Meter Fault / Ongoing Fault / Reading Error / Tampering / Transfer toggles, plus text search (Name / SubscriberNumber / MeterNumber).<br>  3. **Bottom-Left Pane — Bounded Live Preview & Export Bar:** Read-only `DataGrid` displaying top `200` matching rows + exact total count badge (`المطابق: X شكوى — معاينة أول 200 صف`) + **«📊 تصدير Excel (.xlsx)»** button launching `SaveFileDialog` + `ExportProgressDialog` (with cancellation). | `_isUiReady` guard (matching `MonthlyReportDialog.xaml.cs:28`); stale-request `CancellationTokenSource` for async preview; RBAC-filtered field catalog; `ExportProgressDialog`; `AppTheme.xaml` tokens; `Esc` close guard when not exporting; `ReloadAfterDatabaseRestoreAsync()`. |

---

### 4.2 Lookup Deactivated-Item Reuse Pattern (`LookupPickerOption` — Guardrail #2)

Mirroring `CategoryPickerOption.cs` and `EmployeePickerOption.cs` verbatim, introduce a single reusable `LookupPickerOption` in `CustomerIssuesManager`:

- **Properties:** `int? Id`, `string DisplayName`, `string ActualName`, `bool IsActive`.
- **`BuildOptions(activeItems, currentAssignedId, currentAssignedItem, allItems, includeUnspecifiedOption)`:**
  1. Optionally prepends `{ Id = null, DisplayName = "غير محدد", IsActive = true }` (used for optional `MeterCodeId` and non-commercial `BusinessActivityId`, mirroring `EmployeePickerOption.UnassignedLabel`).
  2. Appends all `IsActive == true` items sorted by `StringComparer.CurrentCulture`.
  3. If `currentAssignedId.HasValue && currentAssignedId > 0` and it is **not** in the active list (i.e., deactivated), resolves its name from `currentAssignedItem` or `allItems` and appends `{ Id = id, DisplayName = $"{actualName} (غير نشط)", ActualName = actualName, IsActive = false }`.
- **Service-Layer Enforcement:**
  - On **Create** (or when changing the FK to a **different** ID on Update): verify the target lookup row exists AND `IsActive == true`.
  - On **Update** when the FK equals the **unchanged** stored ID (`newId == originalId`): verify the target lookup row exists, **allowing `IsActive == false`** so legacy complaints remain 100% editable and saveable without forcing the user to change historical classifications!

---

### 4.3 DI Registration & Constructor Hygiene (`App.xaml.cs`)

Every new service and window MUST expose **strictly one `public` constructor** (optional `internal` constructor with `ResourceDictionary? preloadedResources` for STA unit tests, matching `ExcelImportWindow.xaml.cs:37-49` and `MonthlyReportDialog.xaml.cs:35-49`):

```text
Core Singleton Services (IDbContextFactory<AppDbContext>-backed, WPF-free):
- ILookupManagementService     → LookupManagementService
- ICaseMeterFaultService       → CaseMeterFaultService
- ICaseTechnicalDetailsService → CaseTechnicalDetailsService   (ReadingError + Tampering + Transfer CRUD & History)
- IFlexibleExcelReportService  → FlexibleExcelReportService    (Catalog + Preview + ClosedXML / SAX Multi-Sheet Export)

WPF Transient Windows:
- ManageLookupsWindow
- FlexibleReportBuilderWindow
```

- Register all of the above inside `App.ConfigureServices(IServiceCollection)` and verify via the existing `[Collection(RealAppDiValidationCollection.Name)]` real-DI validation test (`ValidateScopes = true, ValidateOnBuild = true`) + STA instantiation tests for both new windows and `CaseTechnicalDetailsPanel`.

---

## Section 5 — Discovered Edge Cases & Technical Risks

All 12 risks below were uncovered directly from inspecting the `v1.3.0` codebase and must be addressed explicitly during Sprints 35–38:

1. **Autofill After Subscriber Number Transfer (`CaseDetailWindow.xaml.cs:281-342`):**
   - `TryAutoFillCustomerBySubscriberAsync` queries `_caseService.GetCustomerBySubscriberNumberAsync(canonical)`, which reads `Customers` (unique per `NormalizedSubscriberNumber`). Because `Customers` must **never** be overwritten when a transfer `A → B` occurs, `Customers` may still hold `"A"`. If left unchanged, opening a new complaint for `"B"` would auto-fill `"A"` into an empty `CustomerNameTextBox`.
   - **Mitigation:** In `TryAutoFillCustomerBySubscriberAsync`, query the latest `CaseSubscriberTransfer` for `NormalizedSubscriberDigits` first; if a transfer exists, either prefill `NewCustomerName` (only when `CustomerNameTextBox` is empty, without filling stale `Phone`/`Address` from `A`) and show a subtle non-blocking info banner («يوجد سجل نقل لرقم المشترك — آخر مشترك مسجّل: {NewCustomerName}»). Never mutate `Customers`.
2. **`StreamingExcelExporter` Hardcoded 21-Column Ceiling (`StreamingExcelExporter.cs:78-81`):**
   - `ColumnLetters` currently contains only `"A"` through `"U"` (21 entries). A Flexible Excel Report combining `Case` + `1:0..1` Reading Error + Tampering + Transfer columns can easily reach 30–45 columns and would throw `IndexOutOfRangeException`.
   - **Mitigation:** Replace fixed `ColumnLetters` with an algorithmic `ToExcelColumnName(int zeroBasedIndex)` (`A..Z, AA..ZZ, ...`) and build a clean multi-sheet SAX writer (`StreamingFlexibleExcelExporter` or shared helper) using `OpenXmlWriter` with `quotePrefix="1"` + `@` on every cell across all sheets.
3. **EF Core + SQLite `decimal` Lexicographical Comparison Trap in Flexible Report Filters:**
   - EF Core's SQLite provider stores `decimal` columns (`LastMeterReading`, `DebtAmount`, `WrongReading`, `CorrectReading`) as `TEXT`. Translating numeric `>=` / `<=` LINQ predicates on SQLite `decimal` columns performs **string comparison** (`"90" > "1000"`!).
   - **Mitigation:** In `FlexibleExcelReportService`, either avoid SQLite `TEXT`-affinity range predicates on `decimal` fields by applying numeric comparison in C# after pushing all SQL-native filters (dates, statuses, categories, lookup IDs, subscriber/meter text) OR use explicit SQLite `CAST(... AS REAL)` / bounded post-filter with verified precision unit tests.
4. **EF Core Cartesian Explosion on Repeating `1:N` Sheets in Flexible Excel Reports:**
   - Including `CaseMeterFaults` (`1:N`) and `CaseActions` (`1:N`) in the main `Cases` query would multiply rows and blow up memory on `test-baseline-20k`.
   - **Mitigation:** Execute **separate `AsNoTracking()` queries**: (1) filtered main `Cases` projection (with optional `1:0..1` left joins — strictly 1 row per complaint), (2) if faults sheet selected, query `CaseMeterFaults` for matched `CaseId`s in chunks of `CaseSequenceHelper.IdQueryBatchSize` (`500`), (3) if actions sheet selected, query `CaseActions` similarly, keying every child sheet row by **رقم الشكوى** (`CaseNumber`) + `CaseId` fallback.
5. **Dual Dirty-Flag & Concurrency Coordination (`Case.RowVersion` vs. Child Technical Records):**
   - `MainWindow` edits `Case` fields via `CaseEditorViewModel` (buffered until «حفظ التغييرات» with `RowVersion` concurrency token), whereas `CaseActionsTimelinePanel` executes immediate transactional CRUD per row.
   - **Mitigation:** Keep `CaseMeterFaults` (`1:N`) on immediate per-row transactional CRUD (matching `CaseActionsTimelinePanel` with dedicated `CaseDatabaseLocks` lock), and give each `1:0..1` card (`ReadingError`, `Tampering`, `Transfer`) its own explicit «حفظ» / «حذف» action + `HasUnsavedSubFormChanges` check wired into `MainWindow` / `CaseDetailWindow` case-switch and window-close guards so unsaved technical inputs are never lost silently.
6. **Meter Fault Interval Boundary & `TimeProvider` Edge Cases:**
   - Closed `[Start, Return)` with `Return == Start` yields `0` days (valid since only `Return < Start` is rejected); adjacent periods `Next.Start == Prev.Return` must be accepted; ongoing `[Start, +∞)` yields `(Today.Date - Start.Date).Days + 1` (minimum `1` day when `Start == Today.Date`).
   - **Overlap corner cases to unit-test explicitly:** (a) closed `[Jan 1, Jan 10)` + adjacent ongoing `[Jan 10, null)` → **valid**; (b) closed `[Jan 1, Jan 11)` + ongoing `[Jan 10, null)` → **overlap rejected**; (c) two ongoing faults → **rejected by both service AND SQLite partial unique index**; (d) editing an existing fault must exclude its own `Id` from overlap and ongoing-count checks; (e) future `FaultStartDate > Today.Date` must be rejected (otherwise ongoing formula would produce `<= 0` days).
7. **Deactivated Lookup Items on Legacy Edit/Save (`IsActive = false`):**
   - If Admin deactivates a `BusinessActivity` (e.g., «مخبز») that is already assigned to 50 historical commercial complaints, opening and saving a status update on any of those complaints must **succeed**.
   - **Mitigation:** Service validation checks `IsActive == true` **only** when the lookup FK is newly assigned or changed relative to the existing DB row (`CaseService.UpdateCaseAsync`, `CaseMeterFaultService.UpdateFaultAsync`, `CaseTechnicalDetailsService.SaveTamperingAsync`).
8. **Soft-Delete Leakage & Permanent Delete Integrity (`RecycleBinService`):**
   - If any of the 4 new child tables omits `.HasQueryFilter(x => !x.Case!.IsDeleted)`, soft-deleted complaints' meter faults or subscriber transfers will silently appear in Flexible Excel Reports and `GetTransferHistoryBySubscriberNumberAsync`.
   - **Mitigation:** Apply global query filters to all 4 child entities in `AppDbContext.OnModelCreating`, and add explicit xUnit tests confirming soft-delete hides them, `RestoreCaseAsync` brings them back intact, and `PermanentDeleteCaseAsync` / `EmptyRecycleBinAsync` cascades cleanly with zero orphaned rows.
9. **Restore Stale-Window & Unsaved-Edits Gap (`App.xaml.cs:971-1275`):**
   - `App.ReloadOpenWindowsAfterRestoreAsync` already misses `MyWorkWindow`, `ExcelImportWindow`, and `MonthlyReportDialog`, and `MainWindow.PrepareForDatabaseRestoreAsync` (`MainWindow.xaml.cs:913`) discards unsaved editor edits without prompting.
   - **Mitigation:** Implement Gaps `R1–R7` (Section 3.3) before `v2.0` release.
10. **`test-baseline-20k` Performance Protection (`ADR-07`):**
    - `CaseService.ProjectCaseListItemsAsync` (`CaseService.cs:268-438`) achieves `816.7 ms Cold / 475.5 ms Warm` on 20,000 complaints by projecting lean scalar columns and hydrating `IssueCategories` / `Employees` via small in-memory dictionaries (**zero SQL JOINs**).
    - **Mitigation:** Do **not** add JOINs to `ProjectCaseListItemsAsync`. Search for `MeterNumber` rides free on the already-projected `CaseListItem.NormalizedSearchText`. Re-run `T28` (`CUST_C_RUN_BENCHMARKS=1`) on `test-baseline-20k` after Sprint 35 and Sprint 38 to verify zero latency/allocation regression.
11. **Reading Error Calendar Months Calculation Ambiguity:**
    - Dividing days by `30` produces inaccurate month counts across leap years and 31-day months.
    - **Mitigation:** Compute exact calendar months by advancing `ErrorStartDate.Date.AddMonths(months)` until the next increment would exceed `CorrectReadingDate.Date`, then computing remaining days `remainingDays = (CorrectReadingDate.Date - start.AddMonths(months)).Days`, alongside `totalDays = (CorrectReadingDate.Date - ErrorStartDate.Date).Days`.
12. **Legacy Arabic Terminology Drift in `CaseExportService.ExportHeaders` & `SearchFieldTypes` (`ADR-01`):**
    - Existing legacy `CaseExportService.ExportHeaders` (`CaseExportService.cs:62-84`) and `SearchFieldTypes` (`SearchCriteria.cs:35-48`) still contain pre-`v1.0.1` strings («عنوان القضية», «تصنيف المشكلة») kept for legacy CSV/search test compatibility, whereas `KpiDetailsHeaders` (`CaseExportService.cs:33-57`) follows `ADR-01`.
    - **Mitigation:** Do **not** copy `ExportHeaders` into `FlexibleReportFieldCatalog`. Author all Flexible Report column headers, filter labels, worksheet names, and audit diff labels strictly from `ADR-01` («رقم الشكوى», «موضوع الشكوى», «تصنيف الشكوى», «حالة الشكوى», «عنوان السكن»).
