# Pre-v2.0.0 Stabilization — Live Review Progress & Coverage Tracker (REVIEW_PROGRESS.md)

- **Branch:** `stabilize/pre-v2.0-review` (from clean `main` at `f8d9a23`, post-Sprint 39 merge `42856ae`)
- **Current Pass:** Pass A — Strict Read-Only Inventory & Deep Code Audit (`0` code/XAML/schema/package edits)
- **Allowed Modified Files in Pass A:** `REVIEW_PROGRESS.md`, `docs/PRE_V2_INVENTORY.md`, `docs/PRE_V2_AUDIT_REPORT.md`
- **Resume Checkpoint:** **Sub-Pass A2-a Completed (87 / 365 files deep-audited).** Next step on resume: **Sub-Pass A2-b** (deep file-by-file audit of `CustomerIssuesManager.Core/Services/`, 87 files, appending `AUD-xxx` entries directly into `docs/PRE_V2_AUDIT_REPORT.md`).

---

## 1. Sub-Pass Execution Checklist

- [x] **Sub-Pass A1 — Phase 1 Complete Current-State Inventory & Baseline** *(Completed 2027-01-02)*
  - Enumerated all **365** source files (**152,712** text lines + 4 binary assets) across `CustomerIssuesManager.Core` (174), `CustomerIssuesManager` (138), `CustomerIssuesManager.Core.Tests` (49), `packaging/` (2), and `scripts/` (2).
  - Verified clean Release build: `0 Warning(s), 0 Error(s)` (`53.25s`).
  - Executed consecutive Release xUnit runs: Run 1 `495/495` passed (`2m 1s`); Run 2 `494/495` (1 **Reproduced** SQLite lock failure in `BackupService.CreateSqliteBackupFileAsync`); Run 3 aborted at `331` (1 **Reproduced** test-script `Progress<T>`/`CancellationTokenSource.Dispose` race crash in `Sprint30CPerformanceOptimizationTests.cs:648`).
  - Verified `0` vulnerable NuGet packages (direct & transitive via `api.nuget.org`) and confirmed `%LocalAppData%\CustomerIssuesManager` untouched (42 files identical before and after).
  - Authored complete 7-section inventory in `docs/PRE_V2_INVENTORY.md` (2,013 lines).
- [x] **Sub-Pass A2-a — Phase 2 Deep Audit of `CustomerIssuesManager.Core` Data, Models, Migrations, Assets & `.csproj` (87 files)** *(Completed 2027-01-02)*
  - Deep-audited `Data/` (4), `Models/` (34), `Migrations/` (22 `.cs` + 22 `.Designer.cs` metadata/parity + `AppDbContextModelSnapshot.cs`), `Assets/` (3), and `CustomerIssuesManager.Core.csproj` (1).
  - Verified 100% WPF-free `.csproj`, valid Cairo TrueType fonts (`00 01 00 00`) + SIL OFL 1.1 license, all 17 `AppDbContext` entities & global query filters (zero soft-delete leakage across all 8 complaint-scoped entities), zero `ExecuteUpdate`/`ExecuteDelete` calls bypassing `SaveChanges`, 22/22 `.Designer.cs` migration ID parity, exact `BuildModel` parity between `#22 Designer` and `AppDbContextModelSnapshot.cs`, and SQLite upgrade safety across `#16/#17/#18/#19 → #22`.
  - Normalized `AUD-001` & `AUD-002` to **`Reproduced`** and logged 6 new findings in `docs/PRE_V2_AUDIT_REPORT.md`: **`AUD-003`**–**`AUD-006`** (`Confirmed by code reading`, Medium), **`AUD-007`** (`Potential (Latent)`, Medium), and **`AUD-008`** (`Potential (Latent)`, Low).
- [ ] **Sub-Pass A2-b — Phase 2 Deep File-by-File Audit of `CustomerIssuesManager.Core/Services/` (87 files)**
- [ ] **Sub-Pass A3 — Phase 2 Deep File-by-File Audit of `CustomerIssuesManager` WPF Project (138 files)**
- [ ] **Sub-Pass A4 — Audit `CustomerIssuesManager.Core.Tests` (49), `packaging/` (2), `scripts/` (2) + Mandatory Second Pass & Final Report Consolidation**
- [ ] **Stop Gate — User Review & Approval Before Phase 3 (Batch B Bug Fixes)**

---

## 2. Baseline Metrics Snapshot

| Check | Command / Scope | Result |
| :--- | :--- | :--- |
| Release Build | `dotnet build CustomerIssuesManager.sln -c Release --no-incremental` | **0 Warnings, 0 Errors** (`53.25s`) |
| Release Tests (Run 1) | `dotnet test CustomerIssuesManager.sln -c Release --no-build` | **495 / 495 Passed** (`2m 01s`) |
| Release Tests (Run 2) | `dotnet test CustomerIssuesManager.sln -c Release --no-build` | **494 / 495 Passed, 1 Failed** (`BackupService.cs:3069` `SQLite Error 5: database is locked` — Reproduced) |
| Release Tests (Run 3) | `dotnet test CustomerIssuesManager.sln -c Release --no-build` | **Aborted at 331** (`Sprint30CPerformanceOptimizationTests.cs:648` `ObjectDisposedException` on `Progress<T>` ThreadPool callback — Reproduced) |
| NuGet Vulnerability Audit | `dotnet list CustomerIssuesManager.sln package --vulnerable --include-transitive` | **0 Vulnerable Packages** (online against `api.nuget.org`) |
| `%LocalAppData%` Isolation | `%LocalAppData%\CustomerIssuesManager` pre/post file list, sizes, UTC timestamps | **100% Untouched** (42/42 files identical) |

---

## 3. File-by-File Audit Coverage Register (87 / 365 Deep-Audited; 365 / 365 Inventoried)

### `CustomerIssuesManager.Core` (87 / 174 Deep-Audited)

| # | Status | File Path | Lines | Specific Audit Observation |
| :-: | :---: | :--- | :---: | :--- |
| 1 | `[x]` | `CustomerIssuesManager.Core/Assets/Fonts/Cairo-Bold.ttf` | Binary (72904 B) | Valid TrueType font (`00 01 00 00` header, 72,904 B), copied `PreserveNewest` for QuestPDF RTL Arabic rendering. |
| 2 | `[x]` | `CustomerIssuesManager.Core/Assets/Fonts/Cairo-Regular.ttf` | Binary (72752 B) | Valid TrueType font (`00 01 00 00` header, 72,752 B), copied `PreserveNewest` for QuestPDF RTL Arabic rendering. |
| 3 | `[x]` | `CustomerIssuesManager.Core/Assets/Fonts/OFL.txt` | 93 | Complete SIL OFL 1.1 license text for bundled Cairo fonts, copied `PreserveNewest` to output directory. |
| 4 | `[x]` | `CustomerIssuesManager.Core/CustomerIssuesManager.Core.csproj` | 47 | 100% WPF-free (`Microsoft.NET.Sdk`, zero `<UseWPF>`), Apache-2.0 compatible packages; version `1.3.0` pending Sprint 40 bump; non-UI description has «مشاكل». |
| 5 | `[x]` | `CustomerIssuesManager.Core/Data/AppDbContext.cs` | 612 | All 8 complaint-scoped entities have matching global query filters (0 soft-delete leaks); 4 unconfigured FKs default to `Cascade` (`AUD-005`); `SynchronizeNormalizedSearchColumns` skips `Customer.NormalizedSubscriberNumber` (debt note). |
| 6 | `[x]` | `CustomerIssuesManager.Core/Data/DatabasePathResolver.cs` | 368 | `NormalizeDirectory` strips backslash from Windows drive roots (`E:\`→`E:`, `AUD-003`); `ResolveDatabasePath` uses `IsPathRooted` vs `IsPathFullyQualified` & lacks malformed-path guard (`AUD-004`). |
| 7 | `[x]` | `CustomerIssuesManager.Core/Data/DbContextLease.cs` | 48 | Clean `readonly struct` `IAsyncDisposable` managing factory-owned vs shared `AppDbContext`; no disposal leaks or locking issues. |
| 8 | `[x]` | `CustomerIssuesManager.Core/Data/DesignTimeDbContextFactory.cs` | 15 | Minimal EF Core design-time factory targeting `Data Source=CustomerIssues.db`; clean, design-time only. |
| 9 | `[x]` | `CustomerIssuesManager.Core/Migrations/20250720151844_InitialCreate.cs` | 299 | Immutable `#1` schema: creates 6 core tables; `LastMeterReading` created as `string`/`TEXT` (`AUD-007`) and 4 FKs defaulted to `Cascade` (`AUD-005`). |
| 10 | `[x]` | `CustomerIssuesManager.Core/Migrations/20250720151844_InitialCreate.Designer.cs` | 440 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `9.0.7`, immutable. |
| 11 | `[x]` | `CustomerIssuesManager.Core/Migrations/20250720162632_AddEnhancedCategories.cs` | 133 | Immutable `#2`: updates seed categories `1..5` and inserts `6..11` (historical seed text «مشكلة فواتير»); safe forward/down. |
| 12 | `[x]` | `CustomerIssuesManager.Core/Migrations/20250720162632_AddEnhancedCategories.Designer.cs` | 482 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `9.0.7`, immutable. |
| 13 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225094941_SyncExistingSchema.cs` | 78 | Immutable `#3`: alters `PerformanceNumber` to `TEXT`, `Cases.CreatedDate` nullable, adds nullable `Attachments.FileSize`, backfills admin `'1'`. |
| 14 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225094941_SyncExistingSchema.Designer.cs` | 486 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 15 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225095138_PreserveAuditLogsOnCaseDelete.cs` | 60 | Immutable `#4`: makes `AuditLogs.CaseId` nullable with `SetNull` on delete so audit logs survive case deletion. |
| 16 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225095138_PreserveAuditLogsOnCaseDelete.Designer.cs` | 485 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 17 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225135033_AddCorrespondenceReplyFields.cs` | 69 | Immutable `#5`: adds 5 nullable reply/routing columns to `Correspondences`; safe additive change. |
| 18 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225135033_AddCorrespondenceReplyFields.Designer.cs` | 500 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 19 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225140815_AddCasePriority.cs` | 29 | Immutable `#6`: adds `Cases.Priority` non-null with safe default `"متوسطة"`; clean additive migration. |
| 20 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225140815_AddCasePriority.Designer.cs` | 506 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 21 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225142236_AddResponsibleEmployee.cs` | 49 | Immutable `#7`: adds nullable `Cases.ResponsibleEmployeeId`, index, and `SetNull` FK to `Employees`. |
| 22 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225142236_AddResponsibleEmployee.Designer.cs` | 520 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 23 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225163747_AddPerformanceIndexes.cs` | 79 | Immutable `#8`: adds 6 performance indexes + 5 `CREATE INDEX IF NOT EXISTS` statements for legacy DB compatibility. |
| 24 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225163747_AddPerformanceIndexes.Designer.cs` | 532 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 25 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225173653_AddCaseTitleAndCorrespondenceRef.cs` | 49 | Immutable `#9`: adds nullable `Cases.Title` (max 200) and `Correspondences.ManualReferenceNumber` (max 100) + index. |
| 26 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225173653_AddCaseTitleAndCorrespondenceRef.Designer.cs` | 542 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 27 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225202932_AddEmployeeAuthAndRoles.cs` | 59 | Immutable `#10`: adds `MustChangePassword` (default `false`), `PasswordHash`, `Role` (default `"Employee"`); sets seed `Id=1` role `"Employee"` (queued for A2-b check). |
| 28 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261225202932_AddEmployeeAuthAndRoles.Designer.cs` | 560 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 29 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261226113200_AddCaseNumber.cs` | 90 | Immutable `#11`: adds nullable `Cases.CaseNumber`, backfills `YYYY-MM-NNNN` safely via CTE, adds partial unique index (`IS NOT NULL`). |
| 30 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261226113200_AddCaseNumber.Designer.cs` | 568 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 31 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230165117_AddCategoryIsActive.cs` | 29 | Immutable `#12`: adds `IssueCategories.IsActive` with safe default `true`; clean additive migration. |
| 32 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230165117_AddCategoryIsActive.Designer.cs` | 584 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 33 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230172355_MigrateAttachmentPathsToRelative.cs` | 60 | Immutable `#13`: safely converts managed `Attachments/Case_<id>/...` paths to relative forward-slash paths while preserving external paths and rejecting `..`. |
| 34 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230172355_MigrateAttachmentPathsToRelative.Designer.cs` | 584 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 35 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230174936_AddCaseConcurrencyVersion.cs` | 29 | Immutable `#14`: adds `Cases.RowVersion` concurrency token with safe default `1`. |
| 36 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230174936_AddCaseConcurrencyVersion.Designer.cs` | 590 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 37 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230181712_AddSoftDeleteAndSequenceCounters.cs` | 238 | Immutable `#15`: adds soft-delete fields, `SequenceCounters`, deduplicates `YearlySequenceNumber` before unique index, and idempotently seeds counters. |
| 38 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230181712_AddSoftDeleteAndSequenceCounters.Designer.cs` | 656 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 39 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230183955_AddCustomersRegistryAndReplyTracking.cs` | 305 | Immutable `#16` (`v1.0.0` baseline): creates `Customers`, reply tracking columns, `Cases.CustomerId` (`SetNull`), and idempotent Arabic-digit-aware customer backfill. |
| 40 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261230183955_AddCustomersRegistryAndReplyTracking.Designer.cs` | 766 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `8.0.0`, immutable. |
| 41 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261231095806_AddPersistentLoginLockout.cs` | 47 | Immutable `#17` (`v1.0.1`, upgrade `#16→#22`): adds `FailedLoginAttempts` (default `0`) and nullable `LockoutEndUtc`; safe additive upgrade, no table rebuild. |
| 42 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261231095806_AddPersistentLoginLockout.Designer.cs` | 775 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `10.0.16`, immutable. |
| 43 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261231194832_AddNormalizedSearchColumnsAndIndexes.cs` | 77 | Immutable `#18` (upgrade `#16/#17→#22`): adds 4 nullable normalized search columns + 2 non-unique indexes; safe additive upgrade, no table rebuild. |
| 44 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261231194832_AddNormalizedSearchColumnsAndIndexes.Designer.cs` | 792 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `10.0.16`, immutable. |
| 45 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261231203156_AddCaseActionsAndCategorySla.cs` | 151 | Immutable `#19` (`v1.3.0`, upgrade `#16–#18→#22`): adds nullable `IssueCategories.SlaTargetDays` and `CaseActions` table (`Cascade`/`SetNull`); safe additive upgrade. |
| 46 | `[x]` | `CustomerIssuesManager.Core/Migrations/20261231203156_AddCaseActionsAndCategorySla.Designer.cs` | 862 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `10.0.16`, immutable. |
| 47 | `[x]` | `CustomerIssuesManager.Core/Migrations/20270101105304_AddV2LookupsAndCaseSubscriberMeterFields.cs` | 240 | Immutable `#20` (v2.0): adds 4 nullable `Cases` fields, 4 lookup tables, and 2 `Restrict` FKs on `Cases` (triggers safe SQLite table rebuild with NULL FK columns). |
| 48 | `[x]` | `CustomerIssuesManager.Core/Migrations/20270101105304_AddV2LookupsAndCaseSubscriberMeterFields.Designer.cs` | 1035 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `10.0.16`, immutable. |
| 49 | `[x]` | `CustomerIssuesManager.Core/Migrations/20270101113930_AddCaseMeterFaultsAndReadingErrors.cs` | 109 | Immutable `#21` (v2.0): creates `CaseMeterFaults` (partial unique ongoing index `"IsDeleted"=0 AND "MeterReturnDate" IS NULL`) and `CaseMeterReadingErrors` (1:0..1); safe additive. |
| 50 | `[x]` | `CustomerIssuesManager.Core/Migrations/20270101113930_AddCaseMeterFaultsAndReadingErrors.Designer.cs` | 1169 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `10.0.16`, immutable. |
| 51 | `[x]` | `CustomerIssuesManager.Core/Migrations/20270101120342_AddCaseTamperingAndSubscriberTransfers.cs` | 107 | Immutable `#22` (v2.0): creates `CaseMeterTamperings` (1:0..1, `Restrict` type FK) and `CaseSubscriberTransfers` (1:0..1 + transfer history index); safe additive. |
| 52 | `[x]` | `CustomerIssuesManager.Core/Migrations/20270101120342_AddCaseTamperingAndSubscriberTransfers.Designer.cs` | 1304 | Generated designer verified: exact migration ID parity, `AppDbContext`, EF Core `ProductVersion` `10.0.16`, exact match to snapshot. |
| 53 | `[x]` | `CustomerIssuesManager.Core/Migrations/AppDbContextModelSnapshot.cs` | 1301 | Exact `BuildModel` parity with `#22 Designer` (zero snapshot drift, EF `10.0.16`); confirms 4 unconfigured `Cascade` FKs (`AUD-005`) and `LastMeterReading` `decimal?` (`AUD-007`). |
| 54 | `[x]` | `CustomerIssuesManager.Core/Models/Attachment.cs` | 48 | Clean entity; `FormattedFileSize` handles null safely (`"—"`); `UploadDate` defaults to `DateTime.Now`; `UploadedById` FK defaults to `Cascade` (`AUD-005`). |
| 55 | `[x]` | `CustomerIssuesManager.Core/Models/AuditLog.cs` | 33 | Clean entity preserving nullable `CaseId`; `Timestamp` defaults to `DateTime.Now`; `PerformedById` FK defaults to `Cascade` (`AUD-005`). |
| 56 | `[x]` | `CustomerIssuesManager.Core/Models/AuditLogQuery.cs` | 30 | Clean query/result DTOs with safe `DefaultMaxRows = 1000` and truncation flag; zero defects. |
| 57 | `[x]` | `CustomerIssuesManager.Core/Models/BulkCaseOperationModels.cs` | 36 | Clean bulk action enum/progress/result DTOs; `Percentage` safely guards `TotalCount <= 0` and caps at `100.0`. |
| 58 | `[x]` | `CustomerIssuesManager.Core/Models/Case.cs` | 170 | Core complaint entity + `CasePriorities`; `LastMeterReading` `decimal?` latent legacy-text crash risk (`AUD-007`); `CategoryId` FK defaults to `Cascade` (`AUD-005`); `CreatedDate` defaults to `DateTime.Now`. |
| 59 | `[x]` | `CustomerIssuesManager.Core/Models/CaseAction.cs` | 112 | Clean timeline entity + `CaseActionTypes` constants matching DB `MaxLength` (`64`/`2000`) and `ADR-01` Arabic labels; zero defects. |
| 60 | `[x]` | `CustomerIssuesManager.Core/Models/CaseListItem.cs` | 94 | Clean lean projection DTO + `FromCase` null-guarded factory + `QuickFilterChipCountsSummary`; zero defects. |
| 61 | `[x]` | `CustomerIssuesManager.Core/Models/CaseMeterFault.cs` | 104 | Clean v2.0 1:N fault entity/request/DTOs with `MaxNotesLength = 1000` matching DB and dynamic days display (`"مستمر"`/`"—"`). |
| 62 | `[x]` | `CustomerIssuesManager.Core/Models/CaseMeterReadingError.cs` | 92 | Clean v2.0 1:0..1 reading-error entity/request/DTOs with `decimal` readings (SQLite `TEXT` — verify queries in A2-b) and matching `MaxLength` (`200`/`1000`). |
| 63 | `[x]` | `CustomerIssuesManager.Core/Models/CaseMeterTampering.cs` | 67 | Clean v2.0 1:0..1 tampering entity/request/DTOs with `MaxDetailsLength = 2000` matching DB; zero financial fields. |
| 64 | `[x]` | `CustomerIssuesManager.Core/Models/CaseStatistics.cs` | 39 | Clean statistics DTO with initialized dictionaries and safe defaults; zero defects. |
| 65 | `[x]` | `CustomerIssuesManager.Core/Models/CaseStatuses.cs` | 49 | Canonical 4 workflow statuses preserved verbatim; `IsActive` treats non-terminal/unknown legacy values as active; `NormalizeOrDefault` preserves legacy values. |
| 66 | `[x]` | `CustomerIssuesManager.Core/Models/CaseSubscriberTransfer.cs` | 110 | Clean v2.0 1:0..1 transfer entity/request/DTOs + history DTO with `MaxLength` constants (`64`/`200`/`1000`) matching DB schema. |
| 67 | `[x]` | `CustomerIssuesManager.Core/Models/CategorySummary.cs` | 20 | Clean summary DTO; `StatusDisplay` and `SlaDisplay` null-safe and `ADR-01` compliant. |
| 68 | `[x]` | `CustomerIssuesManager.Core/Models/Correspondence.cs` | 91 | `IsExpectedReplyOverdue` hardcodes `DateTime.Today` (`AUD-008`); `CreatedById` FK defaults to `Cascade` (`AUD-005`); `SentDate`/`CreatedDate` default to `DateTime.Now`. |
| 69 | `[x]` | `CustomerIssuesManager.Core/Models/Customer.cs` | 50 | Clean subscriber registry entity matching DB `[MaxLength]` constraints; `NormalizedSubscriberNumber` not auto-synced in `AppDbContext` (verify writes in A2-b). |
| 70 | `[x]` | `CustomerIssuesManager.Core/Models/Employee.cs` | 68 | `[JsonIgnore]` protects `PasswordHash`; `IsCurrentlyLockedOut` uses `DateTime.UtcNow` and `DateTime.SpecifyKind(..., Utc)` without converting `Local` (`AUD-008`). |
| 71 | `[x]` | `CustomerIssuesManager.Core/Models/EmployeeRoles.cs` | 62 | Clean 2-role RBAC constants (`Admin`/`Employee`), case-insensitive `IsValid`/`IsAdmin`, safe `Normalize` accepting Arabic admin label. |
| 72 | `[x]` | `CustomerIssuesManager.Core/Models/ExcelImportModels.cs` | 124 | Clean preview/options/progress/result DTOs; `Percentage` guards `TotalRows <= 0`; `NotesSummary` handles all states cleanly. |
| 73 | `[x]` | `CustomerIssuesManager.Core/Models/ExportProgressInfo.cs` | 27 | Clean export progress DTO; `Percentage` clamps to `[0, 100]` and handles `TotalRows <= 0` safely. |
| 74 | `[x]` | `CustomerIssuesManager.Core/Models/FlexibleExcelReportModels.cs` | 114 | Clean v2.0 strongly-typed flexible report enums/criteria/request/preview/export DTOs with RBAC `AdminOnly` flag and zero raw SQL. |
| 75 | `[x]` | `CustomerIssuesManager.Core/Models/IssueCategory.cs` | 29 | Clean entity with nullable `SlaTargetDays` and `IsActive = true`; `Cases` reverse FK defaults to `Cascade` (`AUD-005`). |
| 76 | `[x]` | `CustomerIssuesManager.Core/Models/LookupEntities.cs` | 171 | Clean v2.0 `ILookupEntity`, 4 lookup entities (`MaxNameLength = 150`), summary DTO, and `ADR-01`-compliant `LookupEntityMetadata` labels. |
| 77 | `[x]` | `CustomerIssuesManager.Core/Models/MonthlyManagementReportModels.cs` | 262 | Clean monthly report DTOs with strict `Validate()` (`1901..2100`, `1..12`), `InvariantCulture` formatting, and bounds-checked `ArabicMonthNames.GetMonthName`. |
| 78 | `[x]` | `CustomerIssuesManager.Core/Models/MyWorkQueueModels.cs` | 117 | Clean daily work queue DTOs; null-safe date/subject formatters and `DueStatusLabel` (minor Arabic dual grammar «يومان», cosmetic only). |
| 79 | `[x]` | `CustomerIssuesManager.Core/Models/OperationResult.cs` | 77 | Clean WPF-free structured result primitives (`OperationResult`, `OperationResult<T>`, `OperationSeverity`) supporting Core UI isolation. |
| 80 | `[x]` | `CustomerIssuesManager.Core/Models/PendingCorrespondenceItem.cs` | 105 | Clean pending-reply DTO; `ComputeExpectedReplyStatus` & `ComputeWaitingDays` guard `<= 1900` dates and support injectable `referenceToday` (default `DateTime.Today`). |
| 81 | `[x]` | `CustomerIssuesManager.Core/Models/RecycleBinModels.cs` | 57 | Clean recycle-bin DTOs (`DeletedCaseItem`, `DeletedCorrespondenceItem`, `PermanentDeleteResult`); zero defects. |
| 82 | `[x]` | `CustomerIssuesManager.Core/Models/RelatedCaseItem.cs` | 51 | Clean related-case DTO with null-safe `SubjectDisplay`, `FormattedDate`, and `ADR-01` Arabic `MatchReasonArabic`. |
| 83 | `[x]` | `CustomerIssuesManager.Core/Models/SearchCriteria.cs` | 57 | `SearchFieldTypes` contains forbidden `ADR-01` terms («عنوان القضية», «تصنيف المشكلة», «حالة المشكلة», «وصف المشكلة», «العنوان») (`AUD-006`). |
| 84 | `[x]` | `CustomerIssuesManager.Core/Models/SequenceCounter.cs` | 20 | Clean sequence counter entity (`SequenceKey` max 64, `Year`, `LastValue`, `UpdatedAt = DateTime.Now`); zero defects. |
| 85 | `[x]` | `CustomerIssuesManager.Core/Models/SubscriberProfileModels.cs` | 102 | Clean subscriber profile/timeline DTOs; `AgeLabel` safely handles `<= 0` days and `EffectiveDate == null` with `InvariantCulture`. |
| 86 | `[x]` | `CustomerIssuesManager.Core/Models/SubscriberTypes.cs` | 38 | Clean v2.0 subscriber-type constants (`Residential=1`, `Commercial=2`, null=unspecified) and `ADR-01` Arabic display names. |
| 87 | `[x]` | `CustomerIssuesManager.Core/Models/WordExportModels.cs` | 70 | Clean Word template/letter/dossier DTOs with safe list defaults and `HasWarnings` computed property; zero defects. |
| 88 | `[ ]` | `CustomerIssuesManager.Core/Services/AdminGuardLock.cs` | 83 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 89 | `[ ]` | `CustomerIssuesManager.Core/Services/ArabicTextNormalizer.cs` | 139 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 90 | `[ ]` | `CustomerIssuesManager.Core/Services/AttachmentsHealthService.cs` | 488 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 91 | `[ ]` | `CustomerIssuesManager.Core/Services/AuditLogDiffHelper.cs` | 736 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 92 | `[ ]` | `CustomerIssuesManager.Core/Services/AuthService.cs` | 1052 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 93 | `[ ]` | `CustomerIssuesManager.Core/Services/BackupService.cs` | 4190 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 94 | `[ ]` | `CustomerIssuesManager.Core/Services/BulkCaseOperationsService.cs` | 638 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 95 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseActionService.cs` | 443 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 96 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseAgingHelper.cs` | 218 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 97 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseAuditSerializer.cs` | 235 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 98 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseConcurrencyConflictException.cs` | 29 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 99 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseDatabaseLocks.cs` | 83 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 100 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseDateValidator.cs` | 63 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 101 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseDossierExportService.cs` | 603 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 102 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseExportService.cs` | 1573 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 103 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseFilterHelper.cs` | 542 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 104 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseMeterFaultCalculator.cs` | 230 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 105 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseMeterFaultService.cs` | 515 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 106 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseNumberHelper.cs` | 246 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 107 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseSequenceHelper.cs` | 376 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 108 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseService.cs` | 4163 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 109 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseSlaHelper.cs` | 223 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 110 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseStatisticsService.cs` | 451 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 111 | `[ ]` | `CustomerIssuesManager.Core/Services/CaseTechnicalDetailsService.cs` | 1107 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 112 | `[ ]` | `CustomerIssuesManager.Core/Services/ComplaintSummaryFormatter.cs` | 205 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 113 | `[ ]` | `CustomerIssuesManager.Core/Services/CorrespondenceService.cs` | 711 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 114 | `[ ]` | `CustomerIssuesManager.Core/Services/CurrentUserSession.cs` | 120 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 115 | `[ ]` | `CustomerIssuesManager.Core/Services/DatabaseMaintenanceService.cs` | 1029 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 116 | `[ ]` | `CustomerIssuesManager.Core/Services/DatabaseMigrationService.cs` | 629 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 117 | `[ ]` | `CustomerIssuesManager.Core/Services/DateDisplayFormatter.cs` | 120 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 118 | `[ ]` | `CustomerIssuesManager.Core/Services/EmployeeService.cs` | 679 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 119 | `[ ]` | `CustomerIssuesManager.Core/Services/ExcelCaseImportService.cs` | 1567 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 120 | `[ ]` | `CustomerIssuesManager.Core/Services/FileManagerService.cs` | 1773 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 121 | `[ ]` | `CustomerIssuesManager.Core/Services/FlexibleExcelReportService.cs` | 1525 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 122 | `[ ]` | `CustomerIssuesManager.Core/Services/FlexibleReportFieldCatalog.cs` | 268 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 123 | `[ ]` | `CustomerIssuesManager.Core/Services/IAttachmentsHealthService.cs` | 58 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 124 | `[ ]` | `CustomerIssuesManager.Core/Services/IAuthService.cs` | 99 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 125 | `[ ]` | `CustomerIssuesManager.Core/Services/IBackupService.cs` | 246 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 126 | `[ ]` | `CustomerIssuesManager.Core/Services/IBulkCaseOperationsService.cs` | 39 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 127 | `[ ]` | `CustomerIssuesManager.Core/Services/ICaseActionService.cs` | 35 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 128 | `[ ]` | `CustomerIssuesManager.Core/Services/ICaseDossierExportService.cs` | 25 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 129 | `[ ]` | `CustomerIssuesManager.Core/Services/ICaseExportService.cs` | 38 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 130 | `[ ]` | `CustomerIssuesManager.Core/Services/ICaseMeterFaultService.cs` | 32 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 131 | `[ ]` | `CustomerIssuesManager.Core/Services/ICaseService.cs` | 143 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 132 | `[ ]` | `CustomerIssuesManager.Core/Services/ICaseStatisticsService.cs` | 11 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 133 | `[ ]` | `CustomerIssuesManager.Core/Services/ICaseTechnicalDetailsService.cs` | 63 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 134 | `[ ]` | `CustomerIssuesManager.Core/Services/ICorrespondenceService.cs` | 19 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 135 | `[ ]` | `CustomerIssuesManager.Core/Services/ICurrentUserSession.cs` | 19 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 136 | `[ ]` | `CustomerIssuesManager.Core/Services/IDatabaseMaintenanceService.cs` | 84 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 137 | `[ ]` | `CustomerIssuesManager.Core/Services/IDatabaseMigrationService.cs` | 27 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 138 | `[ ]` | `CustomerIssuesManager.Core/Services/IEmployeeService.cs` | 23 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 139 | `[ ]` | `CustomerIssuesManager.Core/Services/IExcelCaseImportService.cs` | 23 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 140 | `[ ]` | `CustomerIssuesManager.Core/Services/IFileManagerService.cs` | 70 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 141 | `[ ]` | `CustomerIssuesManager.Core/Services/IFlexibleExcelReportService.cs` | 38 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 142 | `[ ]` | `CustomerIssuesManager.Core/Services/ILoggingService.cs` | 28 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 143 | `[ ]` | `CustomerIssuesManager.Core/Services/ILookupManagementService.cs` | 38 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 144 | `[ ]` | `CustomerIssuesManager.Core/Services/IMonthlyManagementReportService.cs` | 32 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 145 | `[ ]` | `CustomerIssuesManager.Core/Services/IMyWorkQueueService.cs` | 13 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 146 | `[ ]` | `CustomerIssuesManager.Core/Services/IPasswordHasher.cs` | 23 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 147 | `[ ]` | `CustomerIssuesManager.Core/Services/IPdfReportService.cs` | 108 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 148 | `[ ]` | `CustomerIssuesManager.Core/Services/IRecycleBinService.cs` | 16 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 149 | `[ ]` | `CustomerIssuesManager.Core/Services/ISettingsService.cs` | 77 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 150 | `[ ]` | `CustomerIssuesManager.Core/Services/ISupportBundleService.cs` | 24 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 151 | `[ ]` | `CustomerIssuesManager.Core/Services/IWordExportService.cs` | 29 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 152 | `[ ]` | `CustomerIssuesManager.Core/Services/IWordTemplateService.cs` | 28 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 153 | `[ ]` | `CustomerIssuesManager.Core/Services/LegacyDataMigrationService.cs` | 809 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 154 | `[ ]` | `CustomerIssuesManager.Core/Services/LoggingService.cs` | 237 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 155 | `[ ]` | `CustomerIssuesManager.Core/Services/LookupManagementService.cs` | 529 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 156 | `[ ]` | `CustomerIssuesManager.Core/Services/MeterReadingErrorCalculator.cs` | 154 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 157 | `[ ]` | `CustomerIssuesManager.Core/Services/MonthlyManagementReportService.cs` | 1973 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 158 | `[ ]` | `CustomerIssuesManager.Core/Services/MyWorkQueueService.cs` | 307 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 159 | `[ ]` | `CustomerIssuesManager.Core/Services/NotificationService.cs` | 20 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 160 | `[ ]` | `CustomerIssuesManager.Core/Services/Pbkdf2PasswordHasher.cs` | 168 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 161 | `[ ]` | `CustomerIssuesManager.Core/Services/PdfReportService.cs` | 1476 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 162 | `[ ]` | `CustomerIssuesManager.Core/Services/PhoneNumberNormalizer.cs` | 37 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 163 | `[ ]` | `CustomerIssuesManager.Core/Services/RecycleBinService.cs` | 734 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 164 | `[ ]` | `CustomerIssuesManager.Core/Services/SearchNormalizationHelper.cs` | 290 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 165 | `[ ]` | `CustomerIssuesManager.Core/Services/SettingsService.cs` | 784 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 166 | `[ ]` | `CustomerIssuesManager.Core/Services/SingleInstanceGuard.cs` | 131 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 167 | `[ ]` | `CustomerIssuesManager.Core/Services/StartupEnvironmentValidator.cs` | 415 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 168 | `[ ]` | `CustomerIssuesManager.Core/Services/StreamingExcelExporter.cs` | 1302 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 169 | `[ ]` | `CustomerIssuesManager.Core/Services/SubscriberNumberFormatter.cs` | 319 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 170 | `[ ]` | `CustomerIssuesManager.Core/Services/SupportBundleService.cs` | 541 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 171 | `[ ]` | `CustomerIssuesManager.Core/Services/TransactionRollbackHelper.cs` | 54 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 172 | `[ ]` | `CustomerIssuesManager.Core/Services/WordExportService.cs` | 539 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 173 | `[ ]` | `CustomerIssuesManager.Core/Services/WordRtlDocumentBuilder.cs` | 498 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 174 | `[ ]` | `CustomerIssuesManager.Core/Services/WordTemplateService.cs` | 749 | *(Inventoried in A1; deep Phase 2 audit pending)* |

### `CustomerIssuesManager` (138 files)

| # | Status | File Path | Lines | Specific Audit Observation |
| :-: | :---: | :--- | :---: | :--- |
| 1 | `[ ]` | `CustomerIssuesManager/AdminResetPasswordDialog.xaml` | 106 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 2 | `[ ]` | `CustomerIssuesManager/AdminResetPasswordDialog.xaml.cs` | 153 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 3 | `[ ]` | `CustomerIssuesManager/AdvancedSearchWindow.xaml` | 340 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 4 | `[ ]` | `CustomerIssuesManager/AdvancedSearchWindow.xaml.cs` | 357 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 5 | `[ ]` | `CustomerIssuesManager/AllCasesWindow.xaml` | 417 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 6 | `[ ]` | `CustomerIssuesManager/AllCasesWindow.xaml.cs` | 1172 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 7 | `[ ]` | `CustomerIssuesManager/app.manifest` | 26 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 8 | `[ ]` | `CustomerIssuesManager/App.xaml` | 23 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 9 | `[ ]` | `CustomerIssuesManager/App.xaml.cs` | 1585 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 10 | `[ ]` | `CustomerIssuesManager/AppVersionHelper.cs` | 34 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 11 | `[ ]` | `CustomerIssuesManager/ArabicConfirmDialog.xaml` | 101 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 12 | `[ ]` | `CustomerIssuesManager/ArabicConfirmDialog.xaml.cs` | 258 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 13 | `[ ]` | `CustomerIssuesManager/AssemblyInfo.cs` | 10 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 14 | `[ ]` | `CustomerIssuesManager/Assets/app.ico` | Binary (18029 B) | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 15 | `[ ]` | `CustomerIssuesManager/AttachmentCopyProgressDialog.xaml` | 95 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 16 | `[ ]` | `CustomerIssuesManager/AttachmentCopyProgressDialog.xaml.cs` | 159 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 17 | `[ ]` | `CustomerIssuesManager/AttachmentDetailsWindow.xaml` | 146 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 18 | `[ ]` | `CustomerIssuesManager/AttachmentDetailsWindow.xaml.cs` | 317 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 19 | `[ ]` | `CustomerIssuesManager/AttachmentModeDialog.xaml` | 125 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 20 | `[ ]` | `CustomerIssuesManager/AttachmentModeDialog.xaml.cs` | 135 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 21 | `[ ]` | `CustomerIssuesManager/AttachmentQuickActionHelper.cs` | 536 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 22 | `[ ]` | `CustomerIssuesManager/AttachmentZipBackupHelper.cs` | 219 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 23 | `[ ]` | `CustomerIssuesManager/AuditLogDetailsDialog.xaml` | 218 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 24 | `[ ]` | `CustomerIssuesManager/AuditLogDetailsDialog.xaml.cs` | 170 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 25 | `[ ]` | `CustomerIssuesManager/AuditLogWindow.xaml` | 246 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 26 | `[ ]` | `CustomerIssuesManager/AuditLogWindow.xaml.cs` | 418 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 27 | `[ ]` | `CustomerIssuesManager/BackupProgressDialog.xaml` | 89 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 28 | `[ ]` | `CustomerIssuesManager/BackupProgressDialog.xaml.cs` | 158 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 29 | `[ ]` | `CustomerIssuesManager/BusyScope.cs` | 106 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 30 | `[ ]` | `CustomerIssuesManager/CaseDetailWindow.xaml` | 822 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 31 | `[ ]` | `CustomerIssuesManager/CaseDetailWindow.xaml.cs` | 3462 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 32 | `[ ]` | `CustomerIssuesManager/CategoryPickerOption.cs` | 88 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 33 | `[ ]` | `CustomerIssuesManager/ChangePasswordDialog.xaml` | 119 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 34 | `[ ]` | `CustomerIssuesManager/ChangePasswordDialog.xaml.cs` | 231 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 35 | `[ ]` | `CustomerIssuesManager/Controls/CaseActionsTimelinePanel.xaml` | 272 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 36 | `[ ]` | `CustomerIssuesManager/Controls/CaseActionsTimelinePanel.xaml.cs` | 578 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 37 | `[ ]` | `CustomerIssuesManager/Controls/CaseAttachmentsPanel.xaml` | 225 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 38 | `[ ]` | `CustomerIssuesManager/Controls/CaseAttachmentsPanel.xaml.cs` | 206 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 39 | `[ ]` | `CustomerIssuesManager/Controls/CaseAuditLogPanel.xaml` | 69 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 40 | `[ ]` | `CustomerIssuesManager/Controls/CaseAuditLogPanel.xaml.cs` | 107 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 41 | `[ ]` | `CustomerIssuesManager/Controls/CaseCorrespondencesPanel.xaml` | 132 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 42 | `[ ]` | `CustomerIssuesManager/Controls/CaseCorrespondencesPanel.xaml.cs` | 142 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 43 | `[ ]` | `CustomerIssuesManager/Controls/CaseMeterFaultsPanel.xaml` | 362 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 44 | `[ ]` | `CustomerIssuesManager/Controls/CaseMeterFaultsPanel.xaml.cs` | 695 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 45 | `[ ]` | `CustomerIssuesManager/Controls/CaseReadingErrorPanel.xaml` | 233 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 46 | `[ ]` | `CustomerIssuesManager/Controls/CaseReadingErrorPanel.xaml.cs` | 436 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 47 | `[ ]` | `CustomerIssuesManager/Controls/CaseSubscriberTransferPanel.xaml` | 296 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 48 | `[ ]` | `CustomerIssuesManager/Controls/CaseSubscriberTransferPanel.xaml.cs` | 445 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 49 | `[ ]` | `CustomerIssuesManager/Controls/CaseTamperingPanel.xaml` | 160 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 50 | `[ ]` | `CustomerIssuesManager/Controls/CaseTamperingPanel.xaml.cs` | 413 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 51 | `[ ]` | `CustomerIssuesManager/Controls/CaseTechnicalDetailsPanel.xaml` | 46 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 52 | `[ ]` | `CustomerIssuesManager/Controls/CaseTechnicalDetailsPanel.xaml.cs` | 158 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 53 | `[ ]` | `CustomerIssuesManager/Controls/LookupListEditorControl.xaml` | 240 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 54 | `[ ]` | `CustomerIssuesManager/Controls/LookupListEditorControl.xaml.cs` | 465 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 55 | `[ ]` | `CustomerIssuesManager/Controls/RelatedCasesPanel.xaml` | 127 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 56 | `[ ]` | `CustomerIssuesManager/Controls/RelatedCasesPanel.xaml.cs` | 126 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 57 | `[ ]` | `CustomerIssuesManager/Converters/CaseMonthGroupConverter.cs` | 19 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 58 | `[ ]` | `CustomerIssuesManager/Converters/CaseMonthGroupHeaderConverter.cs` | 19 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 59 | `[ ]` | `CustomerIssuesManager/Converters/CaseSlaBadgeConverter.cs` | 106 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 60 | `[ ]` | `CustomerIssuesManager/Converters/ColorCodeToBrushConverter.cs` | 114 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 61 | `[ ]` | `CustomerIssuesManager/Converters/PriorityToColorConverter.cs` | 49 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 62 | `[ ]` | `CustomerIssuesManager/Converters/SafeDateDisplayConverter.cs` | 31 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 63 | `[ ]` | `CustomerIssuesManager/Converters/StatusToColorConverter.cs` | 61 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 64 | `[ ]` | `CustomerIssuesManager/Converters/SubscriberNumberDisplayConverter.cs` | 20 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 65 | `[ ]` | `CustomerIssuesManager/CorrespondenceDialog.xaml` | 306 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 66 | `[ ]` | `CustomerIssuesManager/CorrespondenceDialog.xaml.cs` | 486 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 67 | `[ ]` | `CustomerIssuesManager/CustomerIssuesManager.csproj` | 36 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 68 | `[ ]` | `CustomerIssuesManager/CustomersWindow.xaml` | 287 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 69 | `[ ]` | `CustomerIssuesManager/CustomersWindow.xaml.cs` | 526 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 70 | `[ ]` | `CustomerIssuesManager/DashboardWindow.xaml` | 706 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 71 | `[ ]` | `CustomerIssuesManager/DashboardWindow.xaml.cs` | 1892 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 72 | `[ ]` | `CustomerIssuesManager/DatePickerArabicBehavior.cs` | 378 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 73 | `[ ]` | `CustomerIssuesManager/DiagnosticWindow.xaml` | 261 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 74 | `[ ]` | `CustomerIssuesManager/DiagnosticWindow.xaml.cs` | 361 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 75 | `[ ]` | `CustomerIssuesManager/EmployeePickerOption.cs` | 202 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 76 | `[ ]` | `CustomerIssuesManager/ExcelImportWindow.xaml` | 394 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 77 | `[ ]` | `CustomerIssuesManager/ExcelImportWindow.xaml.cs` | 521 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 78 | `[ ]` | `CustomerIssuesManager/ExitBackupStatusWindow.xaml` | 49 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 79 | `[ ]` | `CustomerIssuesManager/ExitBackupStatusWindow.xaml.cs` | 76 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 80 | `[ ]` | `CustomerIssuesManager/ExportProgressDialog.xaml` | 88 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 81 | `[ ]` | `CustomerIssuesManager/ExportProgressDialog.xaml.cs` | 162 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 82 | `[ ]` | `CustomerIssuesManager/FlexibleReportBuilderWindow.xaml` | 577 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 83 | `[ ]` | `CustomerIssuesManager/FlexibleReportBuilderWindow.xaml.cs` | 995 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 84 | `[ ]` | `CustomerIssuesManager/GenerateWordLetterDialog.xaml` | 261 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 85 | `[ ]` | `CustomerIssuesManager/GenerateWordLetterDialog.xaml.cs` | 298 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 86 | `[ ]` | `CustomerIssuesManager/InitialAdminSetupDialog.xaml` | 148 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 87 | `[ ]` | `CustomerIssuesManager/InitialAdminSetupDialog.xaml.cs` | 241 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 88 | `[ ]` | `CustomerIssuesManager/LargeAttachmentWarningDialog.xaml` | 103 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 89 | `[ ]` | `CustomerIssuesManager/LargeAttachmentWarningDialog.xaml.cs` | 91 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 90 | `[ ]` | `CustomerIssuesManager/LoginWindow.xaml` | 152 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 91 | `[ ]` | `CustomerIssuesManager/LoginWindow.xaml.cs` | 336 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 92 | `[ ]` | `CustomerIssuesManager/LookupPickerOption.cs` | 102 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 93 | `[ ]` | `CustomerIssuesManager/MainWindow.xaml` | 1647 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 94 | `[ ]` | `CustomerIssuesManager/MainWindow.xaml.cs` | 5724 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 95 | `[ ]` | `CustomerIssuesManager/ManageCategoriesWindow.xaml` | 339 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 96 | `[ ]` | `CustomerIssuesManager/ManageCategoriesWindow.xaml.cs` | 561 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 97 | `[ ]` | `CustomerIssuesManager/ManageEmployeesWindow.xaml` | 284 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 98 | `[ ]` | `CustomerIssuesManager/ManageEmployeesWindow.xaml.cs` | 576 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 99 | `[ ]` | `CustomerIssuesManager/ManageLookupsWindow.xaml` | 87 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 100 | `[ ]` | `CustomerIssuesManager/ManageLookupsWindow.xaml.cs` | 214 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 101 | `[ ]` | `CustomerIssuesManager/MonthlyReportDialog.xaml` | 337 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 102 | `[ ]` | `CustomerIssuesManager/MonthlyReportDialog.xaml.cs` | 704 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 103 | `[ ]` | `CustomerIssuesManager/MoveAttachmentDialog.xaml` | 193 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 104 | `[ ]` | `CustomerIssuesManager/MoveAttachmentDialog.xaml.cs` | 354 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 105 | `[ ]` | `CustomerIssuesManager/MyWorkWindow.xaml` | 468 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 106 | `[ ]` | `CustomerIssuesManager/MyWorkWindow.xaml.cs` | 300 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 107 | `[ ]` | `CustomerIssuesManager/PendingCorrespondencesWindow.xaml` | 312 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 108 | `[ ]` | `CustomerIssuesManager/PendingCorrespondencesWindow.xaml.cs` | 431 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 109 | `[ ]` | `CustomerIssuesManager/PrintPreviewWindow.xaml` | 128 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 110 | `[ ]` | `CustomerIssuesManager/PrintPreviewWindow.xaml.cs` | 183 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 111 | `[ ]` | `CustomerIssuesManager/RecycleBinWindow.xaml` | 264 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 112 | `[ ]` | `CustomerIssuesManager/RecycleBinWindow.xaml.cs` | 622 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 113 | `[ ]` | `CustomerIssuesManager/Services/AttachmentImageHelper.cs` | 275 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 114 | `[ ]` | `CustomerIssuesManager/Services/ClipboardHelper.cs` | 51 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 115 | `[ ]` | `CustomerIssuesManager/Services/IPrintService.cs` | 63 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 116 | `[ ]` | `CustomerIssuesManager/Services/LoadingService.cs` | 267 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 117 | `[ ]` | `CustomerIssuesManager/Services/NotificationService.cs` | 421 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 118 | `[ ]` | `CustomerIssuesManager/Services/PrintService.cs` | 1257 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 119 | `[ ]` | `CustomerIssuesManager/SettingsWindow.xaml` | 743 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 120 | `[ ]` | `CustomerIssuesManager/SettingsWindow.xaml.cs` | 2198 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 121 | `[ ]` | `CustomerIssuesManager/ShortcutsWindow.xaml` | 260 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 122 | `[ ]` | `CustomerIssuesManager/ShortcutsWindow.xaml.cs` | 30 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 123 | `[ ]` | `CustomerIssuesManager/SplashScreen.xaml` | 60 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 124 | `[ ]` | `CustomerIssuesManager/SplashScreen.xaml.cs` | 20 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 125 | `[ ]` | `CustomerIssuesManager/ss.ico` | Binary (67646 B) | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 126 | `[ ]` | `CustomerIssuesManager/StaTestResourceContext.cs` | 56 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 127 | `[ ]` | `CustomerIssuesManager/Styles/AppTheme.xaml` | 810 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 128 | `[ ]` | `CustomerIssuesManager/SubscriberNumberInputHelper.cs` | 393 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 129 | `[ ]` | `CustomerIssuesManager/SubscriberProfileWindow.xaml` | 451 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 130 | `[ ]` | `CustomerIssuesManager/SubscriberProfileWindow.xaml.cs` | 549 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 131 | `[ ]` | `CustomerIssuesManager/ValidationHelper.cs` | 459 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 132 | `[ ]` | `CustomerIssuesManager/ViewModels/CaseAttachmentsViewModel.cs` | 151 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 133 | `[ ]` | `CustomerIssuesManager/ViewModels/CaseCorrespondencesViewModel.cs` | 191 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 134 | `[ ]` | `CustomerIssuesManager/ViewModels/CaseEditorViewModel.cs` | 672 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 135 | `[ ]` | `CustomerIssuesManager/ViewModels/CaseExportPrintCoordinator.cs` | 380 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 136 | `[ ]` | `CustomerIssuesManager/ViewModels/CaseListFilterViewModel.cs` | 1149 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 137 | `[ ]` | `CustomerIssuesManager/ViewModels/ViewModelBase.cs` | 31 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 138 | `[ ]` | `CustomerIssuesManager/WindowBoundsHelper.cs` | 429 | *(Inventoried in A1; deep Phase 2 audit pending)* |

### `CustomerIssuesManager.Core.Tests` (49 files)

| # | Status | File Path | Lines | Specific Audit Observation |
| :-: | :---: | :--- | :---: | :--- |
| 1 | `[ ]` | `CustomerIssuesManager.Core.Tests/ArchitectureAndConcurrencyTests.cs` | 746 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 2 | `[ ]` | `CustomerIssuesManager.Core.Tests/AttachmentActionsTests.cs` | 726 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 3 | `[ ]` | `CustomerIssuesManager.Core.Tests/AuthAndRbacTests.cs` | 922 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 4 | `[ ]` | `CustomerIssuesManager.Core.Tests/BackupRestoreTests.cs` | 529 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 5 | `[ ]` | `CustomerIssuesManager.Core.Tests/CaseExportTests.cs` | 837 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 6 | `[ ]` | `CustomerIssuesManager.Core.Tests/CaseNumberAndMonthlyViewTests.cs` | 605 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 7 | `[ ]` | `CustomerIssuesManager.Core.Tests/CasePriorityTests.cs` | 350 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 8 | `[ ]` | `CustomerIssuesManager.Core.Tests/CaseServiceAuditLogTests.cs` | 332 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 9 | `[ ]` | `CustomerIssuesManager.Core.Tests/CorrespondenceEditTests.cs` | 581 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 10 | `[ ]` | `CustomerIssuesManager.Core.Tests/CustomerIssuesManager.Core.Tests.csproj` | 25 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 11 | `[ ]` | `CustomerIssuesManager.Core.Tests/DatabaseMaintenanceAndBackupHygieneTests.cs` | 582 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 12 | `[ ]` | `CustomerIssuesManager.Core.Tests/DatabaseMigrationTests.cs` | 944 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 13 | `[ ]` | `CustomerIssuesManager.Core.Tests/DateDisplayFormatterAndSettingsTests.cs` | 195 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 14 | `[ ]` | `CustomerIssuesManager.Core.Tests/EmployeeServiceTests.cs` | 310 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 15 | `[ ]` | `CustomerIssuesManager.Core.Tests/ExtraFieldsTests.cs` | 928 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 16 | `[ ]` | `CustomerIssuesManager.Core.Tests/FileManagerServiceTests.cs` | 449 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 17 | `[ ]` | `CustomerIssuesManager.Core.Tests/PdfReportServiceTests.cs` | 693 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 18 | `[ ]` | `CustomerIssuesManager.Core.Tests/Performance/Sprint30CBenchmarkTests.cs` | 405 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 19 | `[ ]` | `CustomerIssuesManager.Core.Tests/Performance/TestBaseline20kGenerator.cs` | 784 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 20 | `[ ]` | `CustomerIssuesManager.Core.Tests/PreReleaseV1PolishTests.cs` | 600 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 21 | `[ ]` | `CustomerIssuesManager.Core.Tests/PrintServiceTests.cs` | 710 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 22 | `[ ]` | `CustomerIssuesManager.Core.Tests/ProductivityPackTests.cs` | 443 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 23 | `[ ]` | `CustomerIssuesManager.Core.Tests/ResponsibleEmployeeTests.cs` | 620 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 24 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint22CategoriesAuditLoggingTests.cs` | 689 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 25 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint23DataProtectionTests.cs` | 936 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 26 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint24AuthConcurrencyAndSafetyTests.cs` | 516 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 27 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint25RecycleBinAndSequenceTests.cs` | 814 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 28 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint26CustomersSearchAgingExportTests.cs` | 724 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 29 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint27BAppDataAndPortableModeTests.cs` | 639 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 30 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint27CReleasePackagingTests.cs` | 161 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 31 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint28ABackupSafetyAndLockoutTests.cs` | 955 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 32 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint28BUiTerminologyAndFormattingTests.cs` | 493 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 33 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint28CReleaseV101PackagingTests.cs` | 175 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 34 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint29ACoreRefactorTests.cs` | 851 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 35 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint29BMainWindowRefactorTests.cs` | 799 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 36 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint30AWordAndExcelOutputsTests.cs` | 1036 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 37 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint30BDailyUxAndMaintenanceTests.cs` | 1067 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 38 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint30CPerformanceOptimizationTests.cs` | 761 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 39 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint31TimelineSlaAndMyWorkTests.cs` | 1227 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 40 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint32BulkActionsAndExcelImportTests.cs` | 1242 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 41 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint33MonthlyManagementReportsTests.cs` | 1170 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 42 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint33ReleaseV130PackagingTests.cs` | 744 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 43 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint35V2LookupsAndSubscriberMeterTests.cs` | 1159 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 44 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint36V2MeterFaultsAndReadingErrorTests.cs` | 1008 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 45 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint37V2TamperingAndTransferTests.cs` | 1021 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 46 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint38V2FlexibleExcelReportsTests.cs` | 1248 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 47 | `[ ]` | `CustomerIssuesManager.Core.Tests/Sprint39V2UpgradeSafetyAndRestoreTests.cs` | 999 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 48 | `[ ]` | `CustomerIssuesManager.Core.Tests/SubscriberNumberTests.cs` | 463 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 49 | `[ ]` | `CustomerIssuesManager.Core.Tests/TestPathIsolationInitializer.cs` | 44 | *(Inventoried in A1; deep Phase 2 audit pending)* |

### `packaging` (2 files)

| # | Status | File Path | Lines | Specific Audit Observation |
| :-: | :---: | :--- | :---: | :--- |
| 1 | `[ ]` | `packaging/build-release.ps1` | 396 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 2 | `[ ]` | `packaging/installer.iss` | 82 | *(Inventoried in A1; deep Phase 2 audit pending)* |

### `scripts` (2 files)

| # | Status | File Path | Lines | Specific Audit Observation |
| :-: | :---: | :--- | :---: | :--- |
| 1 | `[ ]` | `scripts/build-user-guide.ps1` | 265 | *(Inventoried in A1; deep Phase 2 audit pending)* |
| 2 | `[ ]` | `scripts/postprocess_docx_rtl.py` | 860 | *(Inventoried in A1; deep Phase 2 audit pending)* |

