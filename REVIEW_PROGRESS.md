# Pre-v2.0.0 Stabilization — Live Review Progress & Coverage Tracker (REVIEW_PROGRESS.md)

- **Branch:** `stabilize/pre-v2.0-review` (from clean `main` at `f8d9a23`, post-Sprint 39 merge `42856ae`)
- **Current Pass:** Pass A — Strict Read-Only Inventory & Deep Code Audit (`0` code/XAML/schema/package edits)
- **Allowed Modified Files in Pass A:** `REVIEW_PROGRESS.md`, `docs/PRE_V2_INVENTORY.md`, `docs/PRE_V2_AUDIT_REPORT.md`
- **Resume Checkpoint:** **Sub-Pass A3-b2 Completed (`312 / 365` files deep-audited — 100% of `CustomerIssuesManager.Core` (`174/174`) + 100% of `CustomerIssuesManager` WPF (`138/138`); `AUD-001`–`AUD-039` logged in `docs/PRE_V2_AUDIT_REPORT.md`).** Next step on resume: **Sub-Pass A4** (audit `CustomerIssuesManager.Core.Tests` (49), `packaging/` (2), `scripts/` (2) + Mandatory Second Pass & Final Report Consolidation).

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
- [x] **Sub-Pass A2-b — Phase 2 Deep File-by-File Audit of `CustomerIssuesManager.Core/Services/` (87 files)** *(Completed 2027-01-02 — `174 / 174` Core files audited; `AUD-009`–`AUD-025` logged and `AUD-001`/`AUD-005`/`AUD-006` expanded in `docs/PRE_V2_AUDIT_REPORT.md`)*
- [x] **Sub-Pass A3-a — Phase 2 Deep File-by-File Audit of `CustomerIssuesManager` WPF Shell, Lifecycle, ViewModels, Services, Controls, Styles, Converters & Helpers (64 / 138 files)** *(Completed 2027-01-02 — `238 / 365` files audited; `AUD-026`–`AUD-031` logged and `AUD-006`/`AUD-015`/`AUD-019`/`AUD-021`/`AUD-025` expanded in `docs/PRE_V2_AUDIT_REPORT.md`)*
- [x] **Sub-Pass A3-b — Phase 2 Deep File-by-File Audit of `CustomerIssuesManager` Secondary Windows & Dialogs (74 / 74 audited)**
  - [x] **Sub-Pass A3-b1 — 12 Heavy Operational Windows (`24` files, `19,104` lines)** *(Completed 2027-01-02 — `262 / 365` files; `88 / 138` WPF; `AUD-032`–`AUD-036` logged and `AUD-006`/`AUD-009`/`AUD-015`/`AUD-021`/`AUD-029`/`AUD-030`/`AUD-031` expanded in `docs/PRE_V2_AUDIT_REPORT.md`)*
  - [x] **Sub-Pass A3-b2 — 25 Remaining Admin/Utility/Progress/Auth Windows & Dialogs (`50` files, `10,695` lines)** *(Completed 2027-01-02 — `312 / 365` files; `138 / 138` WPF — 100% of Core + WPF audited; `AUD-037`–`AUD-039` logged and `AUD-002`/`AUD-006`/`AUD-036` expanded in `docs/PRE_V2_AUDIT_REPORT.md`)*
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

## 3. File-by-File Audit Coverage Register (312 / 365 Deep-Audited; 365 / 365 Inventoried)

### `CustomerIssuesManager.Core` (174 / 174 Deep-Audited)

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
| 88 | `[x]` | `CustomerIssuesManager.Core/Services/AdminGuardLock.cs` | 83 | Per-DB `ConcurrentDictionary<string, SemaphoreSlim>` guard preventing concurrent last-active-Admin demotion/deactivation. |
| 89 | `[x]` | `CustomerIssuesManager.Core/Services/ArabicTextNormalizer.cs` | 139 | Solid Arabic Alef/Teh-Marbuta/Yeh/Hamza, Tatweel, diacritics, and Eastern Arabic/Persian digit normalizer. |
| 90 | `[x]` | `CustomerIssuesManager.Core/Services/AttachmentsHealthService.cs` | 488 | Admin-guarded read-only attachment health & orphan scanner (`IgnoreQueryFilters()`) with safe relink/repair transactions. |
| 91 | `[x]` | `CustomerIssuesManager.Core/Services/AuditLogDiffHelper.cs` | 736 | OWASP 6-trigger CSV sanitization + JSON diff formatter; writes CSV non-atomically (`AUD-024`) and maps `CaseNumber` to `"رقم القضية"` (`AUD-006`). |
| 92 | `[x]` | `CustomerIssuesManager.Core/Services/AuthService.cs` | 1052 | Solid PBKDF2 auth, 5-attempt/5-min UTC lockout, `AdminGuardLock`, and legacy `Id=1` promotion without hardcoded default password. |
| 93 | `[x]` | `CustomerIssuesManager.Core/Services/BackupService.cs` | 4190 | Atomic `.tmp`/SHA-256/`R1`-`R2` pipeline; has `SQLITE_BUSY`/global `ClearAllPools` contention (`AUD-001`), full-ZIP `CustomAttachmentsFolder` overlap data-loss hazard (`AUD-009`), and WAL-header sidecar/read-only share trap (`AUD-012`). |
| 94 | `[x]` | `CustomerIssuesManager.Core/Services/BulkCaseOperationsService.cs` | 638 | Per-case transaction isolation + `RowVersion++` + `EnsureAdmin()` on bulk soft-delete and status/category/assignee/priority updates. |
| 95 | `[x]` | `CustomerIssuesManager.Core/Services/CaseActionService.cs` | 443 | `UpdateActionAsync` coalesces `null` `performedByEmployeeId` to existing performer (cannot unassign) and rejects note edits on legacy future `ActionDate` (`AUD-016`). |
| 96 | `[x]` | `CustomerIssuesManager.Core/Services/CaseAgingHelper.cs` | 218 | Clean leap-year-safe (`AddYears(-1/-3/-5)`) active-complaint aging calculator guarding dates `< 1901-01-01`. |
| 97 | `[x]` | `CustomerIssuesManager.Core/Services/CaseAuditSerializer.cs` | 235 | Serializes full `v2.0` `Case` snapshots; `ResolveAuditActorAsync` prioritizes `preferredActorId` over session and silently attributes system actions to first Admin (`AUD-023`). |
| 98 | `[x]` | `CustomerIssuesManager.Core/Services/CaseConcurrencyConflictException.cs` | 29 | Uses colloquial Egyptian Arabic and names non-existent button `«تحديث البيانات»` instead of `«إعادة تحميل»` (`AUD-006`). |
| 99 | `[x]` | `CustomerIssuesManager.Core/Services/CaseDatabaseLocks.cs` | 83 | Clean per-DB `SemaphoreSlim` dictionaries keyed by normalized full SQLite file path for sequences, categories, lookups, and technical details. |
| 100 | `[x]` | `CustomerIssuesManager.Core/Services/CaseDateValidator.cs` | 63 | Clean future-date validator using `TimeProvider` local date with unchanged `originalStoredValue` tolerance. |
| 101 | `[x]` | `CustomerIssuesManager.Core/Services/CaseDossierExportService.cs` | 603 | Atomic `.tmp` ZIP dossier builder with collision-safe names; misses `!c.IsDeleted` on in-memory correspondences (`AUD-019`) and `v2.0` fields (`AUD-025`). |
| 102 | `[x]` | `CustomerIssuesManager.Core/Services/CaseExportService.cs` | 1573 | OWASP 6-trigger CSV/Excel exporter; KPI `COUNTIF` miscounts wildcards (`AUD-020`), Aging omits `ActiveCasesUnknownAge` (`AUD-021`), retains `"الحالات"`/`"عنوان القضية"`/`yyyy-MM-dd` (`AUD-006`). |
| 103 | `[x]` | `CustomerIssuesManager.Core/Services/CaseFilterHelper.cs` | 542 | Fast pre-normalized Arabic/phone/meter/subscriber filter using effective `ReceivedDate ?? CreatedDate`; retains legacy `SearchFieldTypes` literals (`AUD-006`). |
| 104 | `[x]` | `CustomerIssuesManager.Core/Services/CaseMeterFaultCalculator.cs` | 230 | Inclusive fault-days, merged overlapping-interval days, and billing-overlap calculator; throws `ArgumentException` when `end < start` (`AUD-011`). |
| 105 | `[x]` | `CustomerIssuesManager.Core/Services/CaseMeterFaultService.cs` | 515 | Per-DB locked ongoing-fault uniqueness + audit logging, but `MapToDto` calls `ComputeFaultDays` unguarded on read under clock skew (`AUD-011`). |
| 106 | `[x]` | `CustomerIssuesManager.Core/Services/CaseNumberHelper.cs` | 246 | `YYYY-MM-NNNN` formatter/parser; `GetMonthGroupKey` groups strictly by `CreatedDate` rather than effective `ReceivedDate ?? CreatedDate` (`AUD-015`). |
| 107 | `[x]` | `CustomerIssuesManager.Core/Services/CaseSequenceHelper.cs` | 376 | Solid monotonic `SequenceCounters` allocator (`CASE:YYYY-MM`, `CORR:YYYY`, `CASE_CORR:<id>`) scanning `IgnoreQueryFilters()` high-water marks. |
| 108 | `[x]` | `CustomerIssuesManager.Core/Services/CaseService.cs` | 4163 | Non-transactional partial commit in `UpdateCaseAsync` (`AUD-010`), unversioned `Case.CustomerId` link/unlink (`AUD-022`), validation & search parity gaps (`AUD-023`), linked-attachment batch copy (`AUD-024`). |
| 109 | `[x]` | `CustomerIssuesManager.Core/Services/CaseSlaHelper.cs` | 223 | Clean SLA target validator (`1..3650` days) and due/remaining/overdue badge calculator handling terminal `SolvedDate` vs active `today`. |
| 110 | `[x]` | `CustomerIssuesManager.Core/Services/CaseStatisticsService.cs` | 451 | `GetQuickFilterChipCountsAsync` counts `CurrentMonthCount` by `CreatedDate` instead of effective `ReceivedDate ?? CreatedDate` (`AUD-015`); zero SQL decimal-comparison traps. |
| 111 | `[x]` | `CustomerIssuesManager.Core/Services/CaseTechnicalDetailsService.cs` | 1107 | Solid Sprint 36–37 reading-error, tampering, and subscriber-transfer 1:0..1 upserts with per-DB locks, inactive-lookup guards, and audit diffs. |
| 112 | `[x]` | `CustomerIssuesManager.Core/Services/ComplaintSummaryFormatter.cs` | 205 | Clean formal Arabic `ADR-01` text summary formatter (`yyyy/MM/dd`); omits Sprint 35–37 `v2.0` subscriber/meter/technical fields (`AUD-025`). |
| 113 | `[x]` | `CustomerIssuesManager.Core/Services/CorrespondenceService.cs` | 711 | Per-DB locked yearly sequence allocator + soft-delete; lacks future-date validation, allows empty `MessageContent` on create, and has English errors (`AUD-023`, `AUD-006`). |
| 114 | `[x]` | `CustomerIssuesManager.Core/Services/CurrentUserSession.cs` | 120 | Thread-safe lock-protected session holder raising `SessionChanged` outside the lock and enforcing `EnsureAuthenticated`/`EnsureAdmin`. |
| 115 | `[x]` | `CustomerIssuesManager.Core/Services/DatabaseMaintenanceService.cs` | 1029 | Admin-guarded `PRAGMA integrity_check`, `ANALYZE`, `REINDEX`, and mandatory pre-backup `VACUUM` rejecting single-quote paths. |
| 116 | `[x]` | `CustomerIssuesManager.Core/Services/DatabaseMigrationService.cs` | 629 | Pre-EF-history legacy bootstrapper + automatic pre-migration safety backup + post-migration normalized search-column backfill. |
| 117 | `[x]` | `CustomerIssuesManager.Core/Services/DateDisplayFormatter.cs` | 120 | Canonical `yyyy/MM/dd` and `yyyy/MM/dd HH:mm` formatter (`InvariantCulture`) rejecting `DateTime.MinValue` / `Year <= 1`. |
| 118 | `[x]` | `CustomerIssuesManager.Core/Services/EmployeeService.cs` | 679 | Admin-guarded employee CRUD + soft deactivation (never hard-deletes); misses blank `Name` validation and `AdminGuardLock` on create (`AUD-023`). |
| 119 | `[x]` | `CustomerIssuesManager.Core/Services/ExcelCaseImportService.cs` | 1567 | Admin-guarded `.xlsx`/`.csv` preview & import with mandatory `CreatePreImportBackupAsync` and duplicate warnings; imports `v1.x` columns only (`AUD-025`). |
| 120 | `[x]` | `CustomerIssuesManager.Core/Services/FileManagerService.cs` | 1773 | Safe traversal-guarded relative path resolver + atomic async copy; colloquial `OpenFile` warning (`AUD-006`) and non-atomic/nested folder migration (`AUD-024`). |
| 121 | `[x]` | `CustomerIssuesManager.Core/Services/FlexibleExcelReportService.cs` | 1525 | Dual ClosedXML / SAX streaming v2 report builder with RBAC column stripping + OWASP sanitization; sentinel `0001-01-01` date & unbackfilled search gaps (`AUD-017`). |
| 122 | `[x]` | `CustomerIssuesManager.Core/Services/FlexibleReportFieldCatalog.cs` | 268 | 49-field catalog across 7 groups + 5 presets + `AdminOnly` enforcement; omits `Case.DebtAmount` («مبلغ المديونية») (`AUD-017`). |
| 123 | `[x]` | `CustomerIssuesManager.Core/Services/IAttachmentsHealthService.cs` | 58 | Clean interface and immutable attachment health report DTO definitions. |
| 124 | `[x]` | `CustomerIssuesManager.Core/Services/IAuthService.cs` | 99 | Auth service contract; `LoginFailureNoPasswordSetMessage` (`line 38`) uses colloquial Egyptian Arabic violating `ADR-01` (`AUD-006`). |
| 125 | `[x]` | `CustomerIssuesManager.Core/Services/IBackupService.cs` | 246 | Comprehensive backup, validation, restore-preview (`R1`/`R2`), health-status, and artifact-cleanup contract + result records. |
| 126 | `[x]` | `CustomerIssuesManager.Core/Services/IBulkCaseOperationsService.cs` | 39 | Clean bulk status/assignee/category/priority/soft-delete service contract. |
| 127 | `[x]` | `CustomerIssuesManager.Core/Services/ICaseActionService.cs` | 35 | Clean complaint timeline action CRUD contract. |
| 128 | `[x]` | `CustomerIssuesManager.Core/Services/ICaseDossierExportService.cs` | 25 | Clean 1-click complaint dossier ZIP export contract. |
| 129 | `[x]` | `CustomerIssuesManager.Core/Services/ICaseExportService.cs` | 38 | Clean text/CSV/Excel/KPI/Aging export contract with progress and cancellation overloads. |
| 130 | `[x]` | `CustomerIssuesManager.Core/Services/ICaseMeterFaultService.cs` | 32 | Clean Sprint 36 meter fault (`1:N`) overview and CRUD contract. |
| 131 | `[x]` | `CustomerIssuesManager.Core/Services/ICaseService.cs` | 143 | Primary complaint, category, attachment, search, audit-query, and customer-registry contract + migration result DTO. |
| 132 | `[x]` | `CustomerIssuesManager.Core/Services/ICaseStatisticsService.cs` | 11 | Clean dashboard statistics and quick-filter chip counts contract. |
| 133 | `[x]` | `CustomerIssuesManager.Core/Services/ICaseTechnicalDetailsService.cs` | 63 | Clean Sprint 36–37 reading-error, tampering, and subscriber-transfer service contract. |
| 134 | `[x]` | `CustomerIssuesManager.Core/Services/ICorrespondenceService.cs` | 19 | Clean correspondence CRUD, yearly sequence, and pending-reply query contract. |
| 135 | `[x]` | `CustomerIssuesManager.Core/Services/ICurrentUserSession.cs` | 19 | Clean current user session and RBAC guard interface. |
| 136 | `[x]` | `CustomerIssuesManager.Core/Services/IDatabaseMaintenanceService.cs` | 84 | Clean SQLite integrity/optimize/vacuum maintenance contract and result DTOs. |
| 137 | `[x]` | `CustomerIssuesManager.Core/Services/IDatabaseMigrationService.cs` | 27 | Clean startup/post-restore migration initializer contract and `DatabaseMigrationResult`. |
| 138 | `[x]` | `CustomerIssuesManager.Core/Services/IEmployeeService.cs` | 23 | Clean employee lookup and management service contract. |
| 139 | `[x]` | `CustomerIssuesManager.Core/Services/IExcelCaseImportService.cs` | 23 | Clean Excel/CSV template, preview, and batch import contract. |
| 140 | `[x]` | `CustomerIssuesManager.Core/Services/IFileManagerService.cs` | 70 | Managed attachment storage, path resolution, batch copy, folder migration, and ZIP backup contract. |
| 141 | `[x]` | `CustomerIssuesManager.Core/Services/IFlexibleExcelReportService.cs` | 38 | Clean Sprint 38 flexible report catalog, filter-lookup, preview, and Excel export contract. |
| 142 | `[x]` | `CustomerIssuesManager.Core/Services/ILoggingService.cs` | 28 | Clean structured file logging and log cleanup contract. |
| 143 | `[x]` | `CustomerIssuesManager.Core/Services/ILookupManagementService.cs` | 38 | Clean Sprint 35 admin lookup list CRUD, activation toggle, and usage summary contract. |
| 144 | `[x]` | `CustomerIssuesManager.Core/Services/IMonthlyManagementReportService.cs` | 32 | Clean Sprint 33 monthly management report data, Word `.docx`, and Excel `.xlsx` export contract. |
| 145 | `[x]` | `CustomerIssuesManager.Core/Services/IMyWorkQueueService.cs` | 13 | Clean employee daily work queue contract. |
| 146 | `[x]` | `CustomerIssuesManager.Core/Services/IPasswordHasher.cs` | 23 | Clean password hash/verify/rehash abstraction. |
| 147 | `[x]` | `CustomerIssuesManager.Core/Services/IPdfReportService.cs` | 108 | Clean QuestPDF single-case, filtered-list, correspondence, and statistics PDF report contract. |
| 148 | `[x]` | `CustomerIssuesManager.Core/Services/IRecycleBinService.cs` | 16 | Clean Admin Recycle Bin list, restore, permanent-delete, and empty contract. |
| 149 | `[x]` | `CustomerIssuesManager.Core/Services/ISettingsService.cs` | 77 | Application settings, backup telemetry, recent searches, and JSON import/export contract. |
| 150 | `[x]` | `CustomerIssuesManager.Core/Services/ISupportBundleService.cs` | 24 | Clean redacted diagnostic support bundle ZIP contract. |
| 151 | `[x]` | `CustomerIssuesManager.Core/Services/IWordExportService.cs` | 29 | Clean OpenXML `.docx` single-case, filtered-list, correspondence, and statistics export contract. |
| 152 | `[x]` | `CustomerIssuesManager.Core/Services/IWordTemplateService.cs` | 28 | Clean `.docx` correspondence template discovery, creation, placeholder preview, and letter generation contract. |
| 153 | `[x]` | `CustomerIssuesManager.Core/Services/LegacyDataMigrationService.cs` | 809 | Admin-guarded external legacy SQLite importer; `CreateBackupAsync` calls `BackupDatabase` without `busy_timeout`/retry (`AUD-001`). |
| 154 | `[x]` | `CustomerIssuesManager.Core/Services/LoggingService.cs` | 237 | Lock-protected UTF-8 daily rolling file logger (`app_yyyy-MM-dd.log`) swallowing I/O errors safely to `Debug`. |
| 155 | `[x]` | `CustomerIssuesManager.Core/Services/LookupManagementService.cs` | 529 | Solid Sprint 35 admin lookup CRUD enforcing `EnsureAdmin()`, Arabic-normalized duplicate checks, `IgnoreQueryFilters()` delete guards, and audit logs. |
| 156 | `[x]` | `CustomerIssuesManager.Core/Services/MeterReadingErrorCalculator.cs` | 154 | Clean pure `decimal` reading-difference, direction, and inclusive error-days calculator. |
| 157 | `[x]` | `CustomerIssuesManager.Core/Services/MonthlyManagementReportService.cs` | 1973 | Clean Sprint 33 monthly Word/Excel report builder with atomic `.tmp` writes, RTL OpenXML, OWASP sanitization, and `ADR-01` terminology. |
| 158 | `[x]` | `CustomerIssuesManager.Core/Services/MyWorkQueueService.cs` | 307 | Clean employee/all-active work queue builder computing SLA overdue/due-soon and pending reply buckets on `AsNoTracking()` projections. |
| 159 | `[x]` | `CustomerIssuesManager.Core/Services/NotificationService.cs` | 20 | WPF-free `INotificationService` contract in `Core` (implemented in WPF `CustomerIssuesManager/Services/NotificationService.cs`). |
| 160 | `[x]` | `CustomerIssuesManager.Core/Services/Pbkdf2PasswordHasher.cs` | 168 | Solid `Rfc2898DeriveBytes.Pbkdf2` (`SHA256`, `600,000` iterations, 16-B salt, 32-B key) using `CryptographicOperations.FixedTimeEquals`. |
| 161 | `[x]` | `CustomerIssuesManager.Core/Services/PdfReportService.cs` | 1476 | Bundled-Cairo RTL QuestPDF builder (`LicenseType.Community`) with atomic `.tmp` writes; misses `!c.IsDeleted` (`AUD-019`), `ActiveCasesUnknownAge` (`AUD-021`), and `ADR-01` terms (`AUD-006`). |
| 162 | `[x]` | `CustomerIssuesManager.Core/Services/PhoneNumberNormalizer.cs` | 37 | Clean phone digit normalizer converting Eastern Arabic/Persian digits and stripping punctuation. |
| 163 | `[x]` | `CustomerIssuesManager.Core/Services/RecycleBinService.cs` | 734 | Admin-guarded restore (preserving sequence numbers, unlinking missing FKs) & permanent delete; audit descriptions retain `"المشكلة"` (`AUD-006`). |
| 164 | `[x]` | `CustomerIssuesManager.Core/Services/SearchNormalizationHelper.cs` | 290 | Builds pre-normalized search/subscriber/meter keys and safe `CaseNumber` SQL patterns (`YYYY-MM-NNNN`). |
| 165 | `[x]` | `CustomerIssuesManager.Core/Services/SettingsService.cs` | 784 | Atomic `.tmp` settings writer; omits `EnsureAdmin()` on export, skips `ValidateSettings()` on JSON load, lacks `_settings` thread lock, and misses path-overlap checks (`AUD-009`, `AUD-013`). |
| 166 | `[x]` | `CustomerIssuesManager.Core/Services/SingleInstanceGuard.cs` | 131 | Clean per-user-and-data-root SHA-256 named `Mutex` + `EventWaitHandle` activation listener handling `AbandonedMutexException`. |
| 167 | `[x]` | `CustomerIssuesManager.Core/Services/StartupEnvironmentValidator.cs` | 415 | Pre-DB write-probe validator detecting read-only `Program Files` vs `portable.mode` conflicts with formal Arabic recovery guidance. |
| 168 | `[x]` | `CustomerIssuesManager.Core/Services/StreamingExcelExporter.cs` | 1302 | Low-memory SAX `OpenXmlWriter` `.xlsx` streamer (`> 10,000` rows) with OWASP 6-trigger protection; shares KPI `COUNTIF` wildcard issue (`AUD-020`) and `"الحالات"` default (`AUD-006`). |
| 169 | `[x]` | `CustomerIssuesManager.Core/Services/SubscriberNumberFormatter.cs` | 319 | Canonical 7x2 (`14`-digit) formatter preserving legacy non-14-digit strings verbatim without inventing meanings for the 7 groups. |
| 170 | `[x]` | `CustomerIssuesManager.Core/Services/SupportBundleService.cs` | 541 | Admin-guarded diagnostic ZIP builder; `Pbkdf2HashRegex` misses `v1$PBKDF2-SHA256$...` hashes, verifier omits `portable.mode`, summary omits v2 tables (`AUD-014`). |
| 171 | `[x]` | `CustomerIssuesManager.Core/Services/TransactionRollbackHelper.cs` | 54 | Clean rollback helper logging rollback failures and aggregating exceptions (`AggregateException`) so rollback errors are never swallowed. |
| 172 | `[x]` | `CustomerIssuesManager.Core/Services/WordExportService.cs` | 539 | RTL OpenXML `.docx` report builder (`OpenXmlValidator`-clean, atomic `.tmp`); misses `!c.IsDeleted` on in-memory correspondences (`AUD-019`) and `v2.0` fields (`AUD-025`). |
| 173 | `[x]` | `CustomerIssuesManager.Core/Services/WordRtlDocumentBuilder.cs` | 498 | Sprint 39 schema-valid OpenXML RTL builder (`TableBorders` canonical child order `Top,Left,Bottom,Right,InsideH,InsideV`, `BiDi`, `RightToLeftText`, XML char sanitization). |
| 174 | `[x]` | `CustomerIssuesManager.Core/Services/WordTemplateService.cs` | 749 | Run-coalescing `.docx` template letter generator; non-atomic correspondence/copy/attachment pipeline risks orphaned files & duplicate sequence numbers (`AUD-018`) and lacks v2 placeholders (`AUD-025`). |

### `CustomerIssuesManager` (138 / 138 Deep-Audited)

| # | Status | File Path | Lines | Specific Audit Observation |
| :-: | :---: | :--- | :---: | :--- |
| 1 | `[x]` | `CustomerIssuesManager/AdminResetPasswordDialog.xaml` | 106 | Clean RTL dialog, `ADR-01` compliant, scrollable body, semantic colors clean; raw `🔑` emoji & hardcoded `FontSize` (`13`/`14`) (Phase 5 hygiene). |
| 2 | `[x]` | `CustomerIssuesManager/AdminResetPasswordDialog.xaml.cs` | 153 | Clean `_isSubmitting` `Closing`/Cancel guard, clears both `PasswordBox`es on success, calls `AdminResetPasswordAsync` (zero `AUD-026`); zero defects. |
| 3 | `[x]` | `CustomerIssuesManager/AdvancedSearchWindow.xaml` | 340 | Clean RTL search criteria + resizable inline results grid, `ADR-01` compliant (no `SearchFieldTypes` drift); raw emojis (Phase 5); note no `FromDate`/`ToDate` pickers. |
| 4 | `[x]` | `CustomerIssuesManager/AdvancedSearchWindow.xaml.cs` | 357 | Clean `FindParent<DataGridRow>` & `BusyScope`; minor: `LoadComboBoxData` omits `"(غير نشط)"` suffix used by `RefreshCategoriesAsync`; zero new bugs. |
| 5 | `[x]` | `CustomerIssuesManager/AllCasesWindow.xaml` | 417 | Clean RTL/DPI list + Admin bulk actions bar, `ADR-01` compliant, semantic red strictly on bulk soft-delete; duplicated header export/report buttons & raw emojis (Phase 5). |
| 6 | `[x]` | `CustomerIssuesManager/AllCasesWindow.xaml.cs` | 1172 | `MouseDoubleClick` misses `|| detailWindow.HasChildChanges` (`AUD-035`), `YearFilterComboBox` uses `CreatedDate` vs effective date (`AUD-015`), no `SessionChanged` live-demotion handler; bulk double-click guards clean. |
| 7 | `[x]` | `CustomerIssuesManager/app.manifest` | 26 | Clean `asInvoker` + `PerMonitorV2` DPI manifest; `assemblyIdentity version="1.3.0.0"` pending Sprint 40 release bump. |
| 8 | `[x]` | `CustomerIssuesManager/App.xaml` | 23 | Clean merged `Styles/AppTheme.xaml` + 8 global converters; zero missing resource keys. |
| 9 | `[x]` | `CustomerIssuesManager/App.xaml.cs` | 1585 | Solid DI (`ValidateScopes`/`ValidateOnBuild`) & `R3` restore flow; `SwitchUserAsync`/forced-logout miss `CaseDetailWindow` dirty/force-close, `ShutdownMode` recovery & restore re-entrancy guard (`AUD-027`). |
| 10 | `[x]` | `CustomerIssuesManager/AppVersionHelper.cs` | 34 | Clean informational/assembly version reader stripping `+commit` suffix; fallback string `"1.0.1"` is minor cosmetic only. |
| 11 | `[x]` | `CustomerIssuesManager/ArabicConfirmDialog.xaml` | 101 | Clean RTL confirmation dialog, `ADR-01` compliant, semantic red strictly on destructive buttons; raw Unicode glyphs (`⚠`/`ℹ`/`❓`) & hardcoded `FontSize` (`13`/`18`/`15`/`13.5`) (Phase 5 hygiene). |
| 12 | `[x]` | `CustomerIssuesManager/ArabicConfirmDialog.xaml.cs` | 258 | Solid safety guards: never defaults destructive buttons, focuses Cancel when destructive, `_decisionCommitted` double-click guard, safe `Owner` resolution, `Escape` cancels; zero defects. |
| 13 | `[x]` | `CustomerIssuesManager/AssemblyInfo.cs` | 10 | Standard WPF `ThemeInfo` assembly attribute; zero defects. |
| 14 | `[x]` | `CustomerIssuesManager/Assets/app.ico` | Binary (18029 B) | Valid ICO binary (`00 00 01 00`, 4 images, 18,029 B) wired as `<ApplicationIcon>` in `.csproj`. |
| 15 | `[x]` | `CustomerIssuesManager/AttachmentCopyProgressDialog.xaml` | 95 | Very clean RTL progress dialog using vector `IconAttachGeometry` (zero raw emojis), `FontSizeBody` token, `ADR-01` compliant. |
| 16 | `[x]` | `CustomerIssuesManager/AttachmentCopyProgressDialog.xaml.cs` | 159 | Zero `AUD-002` crash: `Progress<T>` runs on UI dispatcher & checks `_canClose` before `_cts.IsCancellationRequested`; blocks `X` mid-write; minor pre-`Loaded` `Closing` edge case (`AUD-002` note). |
| 17 | `[x]` | `CustomerIssuesManager/AttachmentDetailsWindow.xaml` | 146 | Clean RTL attachment metadata window, `ADR-01` compliant, scrollable body, missing-file banner; raw emojis & hardcoded `FontSize` (`13`/`12.5`/`12`) (Phase 5 hygiene). |
| 18 | `[x]` | `CustomerIssuesManager/AttachmentDetailsWindow.xaml.cs` | 317 | 4 colloquial Egyptian Arabic alerts (`lines 154, 175, 208, 239`, `AUD-006`); allocates unfrozen brushes (`lines 139, 145`), uses `App.CurrentUser?.Id` directly (`line 266`); clean move propagation. |
| 19 | `[x]` | `CustomerIssuesManager/AttachmentModeDialog.xaml` | 125 | Clean RTL copy-mode confirmation dialog, `ADR-01` compliant, scrollable body; raw emojis (`📎`/`✅`) & hardcoded `FontSize` (`13`/`12`) (Phase 5 hygiene). |
| 20 | `[x]` | `CustomerIssuesManager/AttachmentModeDialog.xaml.cs` | 135 | Clean mandatory copy-mode dialog handling single & batch files safely; unused `defaultIsCopy` parameter retained for compatibility (Phase 4 note). |
| 21 | `[x]` | `CustomerIssuesManager/AttachmentQuickActionHelper.cs` | 536 | Solid batch copy/rollback & large-image guard; user-facing missing-file alerts use colloquial Egyptian Arabic (`AUD-006`). |
| 22 | `[x]` | `CustomerIssuesManager/AttachmentZipBackupHelper.cs` | 219 | Clean case-attachments ZIP helper with `BusyScope` & missing-file summary; minor raw `"⚠"` glyph in dialog text (Phase 5 hygiene). |
| 23 | `[x]` | `CustomerIssuesManager/AuditLogDetailsDialog.xaml` | 218 | Clean RTL diff dialog, `ADR-01` compliant, legacy non-JSON fallback; raw `📋` emoji & hardcoded `FontSize` (`13`) (Phase 5 hygiene). |
| 24 | `[x]` | `CustomerIssuesManager/AuditLogDetailsDialog.xaml.cs` | 170 | Clean diff rendering & `Escape` handler; calls `Clipboard.SetText` directly (`line 157`) instead of retrying `ClipboardHelper.SetText`; zero major defects. |
| 25 | `[x]` | `CustomerIssuesManager/AuditLogWindow.xaml` | 246 | Clean RTL audit log grid, truncation banner, `ADR-01` compliant; raw emojis & hardcoded `FontSize` (`13`/`12`) (Phase 5 hygiene). |
| 26 | `[x]` | `CustomerIssuesManager/AuditLogWindow.xaml.cs` | 418 | Colloquial Arabic on CSV export error (`line 411`, `AUD-006`); clean `SessionChanged`, `FindParent<DataGridRow>`, `IOException` UX, `ReloadAfterDatabaseRestoreAsync`; uses non-atomic CSV writer (`AUD-024`). |
| 27 | `[x]` | `CustomerIssuesManager/BackupProgressDialog.xaml` | 89 | Clean RTL progress dialog, `ADR-01` compliant; raw `🗜` emoji & hardcoded `FontSize` (`13`/`15`/`13.5`) (Phase 5 hygiene). |
| 28 | `[x]` | `CustomerIssuesManager/BackupProgressDialog.xaml.cs` | 158 | Zero `AUD-002` crash: checks `_canClose` before `_cts.IsCancellationRequested`, catches `ObjectDisposedException`, blocks `X` mid-write; caller inspects `BackupException`; minor pre-`Loaded` close note. |
| 29 | `[x]` | `CustomerIssuesManager/BusyScope.cs` | 106 | Clean ref-counted nestable wait-cursor & control-disable scope restoring original `IsEnabled` states on `Dispose`; zero defects. |
| 30 | `[x]` | `CustomerIssuesManager/CaseDetailWindow.xaml` | 822 | Clean RTL 6-tab complaint editor, `ADR-01` compliant, semantic red strictly on attachment delete; mixed raw Unicode emojis vs vector icons (Phase 5 hygiene). |
| 31 | `[x]` | `CustomerIssuesManager/CaseDetailWindow.xaml.cs` | 3462 | `SaveButton_Click` sets `_bypassCloseGuard=true` & silently drops unsaved Tab 6 edits (`AUD-030`), `RefreshCategoriesAsync` omits `_isLoading=true` (`AUD-032`), unprotected `async void` lambdas (`AUD-029`), misses `CaseActionsPanel` dirty guard (`AUD-031`); Phase 4 split candidate. |
| 32 | `[x]` | `CustomerIssuesManager/CategoryPickerOption.cs` | 88 | Clean active-only picker preserving deactivated legacy categories as `"{Name} (غير نشط)"`; zero defects. |
| 33 | `[x]` | `CustomerIssuesManager/ChangePasswordDialog.xaml` | 119 | Clean RTL dialog, `ADR-01` compliant, scrollable body; raw emojis (`🔑`/`🔒`/`💾`/`✅`) & hardcoded `FontSize` (`13`/`14`) (Phase 5 hygiene). |
| 34 | `[x]` | `CustomerIssuesManager/ChangePasswordDialog.xaml.cs` | 231 | `FirstTimeSetup` banner uses colloquial Egyptian Arabic (`line 71`, `AUD-006`); clean `_isSubmitting` `Closing`/Cancel guards, clears all `PasswordBox`es on success, zero `AUD-026`. |
| 35 | `[x]` | `CustomerIssuesManager/Controls/CaseActionsTimelinePanel.xaml` | 272 | Clean RTL timeline grid + collapsible inline form & legacy `ActionsTaken` banner; semantic red strictly on delete; `ADR-01` compliant. |
| 36 | `[x]` | `CustomerIssuesManager/Controls/CaseActionsTimelinePanel.xaml.cs` | 578 | `RefreshActionsButton_Click` `async void` lacks `try/catch`, `SaveActionButton_Click` omits `originalStoredValue` (`AUD-016`), and dirty inline form isn't wired to parent navigation guard (`AUD-031`). |
| 37 | `[x]` | `CustomerIssuesManager/Controls/CaseAttachmentsPanel.xaml` | 225 | Clean RTL attachments grid, drag-drop border, context menu & empty state; semantic red strictly on delete; `ADR-01` compliant. |
| 38 | `[x]` | `CustomerIssuesManager/Controls/CaseAttachmentsPanel.xaml.cs` | 206 | Clean pure-event UserControl with `CanAcceptFileDrop` guard, `FindParent<DataGridRow>` double-click check, and `StaTestResourceContext`; zero defects. |
| 39 | `[x]` | `CustomerIssuesManager/Controls/CaseAuditLogPanel.xaml` | 69 | Clean RTL audit log DataGrid with expandable row details & empty state; `ADR-01` compliant. |
| 40 | `[x]` | `CustomerIssuesManager/Controls/CaseAuditLogPanel.xaml.cs` | 107 | Clean pure-event UserControl with `FindParent<DataGridRow>` double-click guard and `StaTestResourceContext`; zero defects. |
| 41 | `[x]` | `CustomerIssuesManager/Controls/CaseCorrespondencesPanel.xaml` | 132 | Clean RTL correspondences DataGrid with expandable message/reply details, `SafeDateDisplayConverter`, and semantic red strictly on delete. |
| 42 | `[x]` | `CustomerIssuesManager/Controls/CaseCorrespondencesPanel.xaml.cs` | 142 | Clean pure-event UserControl with `SelectAndScrollTo`, `FindParent<DataGridRow>` guard, and `StaTestResourceContext`; zero defects. |
| 43 | `[x]` | `CustomerIssuesManager/Controls/CaseMeterFaultsPanel.xaml` | 362 | Clean v2.0 RTL faults summary banner, collapsible inline form (`DatePickerArabicBehavior`) & DataGrid; semantic red strictly on delete. |
| 44 | `[x]` | `CustomerIssuesManager/Controls/CaseMeterFaultsPanel.xaml.cs` | 695 | Solid inactive-lookup preservation & `_loadVersion` guard; `RefreshFaultsButton_Click` & `ShowFormAsync` `async void` callers omit `try/catch` (`AUD-031`). |
| 45 | `[x]` | `CustomerIssuesManager/Controls/CaseReadingErrorPanel.xaml` | 233 | Clean v2.0 live-computed summary cards + 1:0..1 reading-error form (`DatePickerArabicBehavior`, semantic red strictly on delete). |
| 46 | `[x]` | `CustomerIssuesManager/Controls/CaseReadingErrorPanel.xaml.cs` | 436 | Solid live decimal/duration calculator, `_loadVersion` race guard, dirty tracking & full `try/catch` on save/delete/load; zero defects. |
| 47 | `[x]` | `CustomerIssuesManager/Controls/CaseSubscriberTransferPanel.xaml` | 296 | Clean v2.0 1:0..1 subscriber-transfer form + chronological transfer history mini-grid (`SafeDateDisplayConverter`, semantic red strictly on delete). |
| 48 | `[x]` | `CustomerIssuesManager/Controls/CaseSubscriberTransferPanel.xaml.cs` | 445 | Solid dirty tracking, `_loadVersion` stale-history guard, pre-populated subscriber number & full `try/catch` on save/delete/load; zero defects. |
| 49 | `[x]` | `CustomerIssuesManager/Controls/CaseTamperingPanel.xaml` | 160 | Clean v2.0 1:0..1 tampering form with empty-lookup admin guidance banner and zero financial/fine fields; semantic red strictly on delete. |
| 50 | `[x]` | `CustomerIssuesManager/Controls/CaseTamperingPanel.xaml.cs` | 413 | Solid parallel lookup+record loading, inactive-lookup preservation, `_loadVersion` guard & full `try/catch`; zero defects. |
| 51 | `[x]` | `CustomerIssuesManager/Controls/CaseTechnicalDetailsPanel.xaml` | 46 | Clean 4-sub-tab v2.0 technical details container + unsaved-case empty-state overlay; `ADR-01` compliant. |
| 52 | `[x]` | `CustomerIssuesManager/Controls/CaseTechnicalDetailsPanel.xaml.cs` | 158 | Clean orchestrator aggregating `HasUnsavedChanges`, `LoadForCaseAsync`, `RefreshLookupsAsync`, `TrySavePendingChangesAsync` & `DiscardUnsavedChanges`; zero defects. |
| 53 | `[x]` | `CustomerIssuesManager/Controls/LookupListEditorControl.xaml` | 240 | Clean reusable admin lookup editor toolbar, inline form, status badges & search bar; `ADR-01` compliant. |
| 54 | `[x]` | `CustomerIssuesManager/Controls/LookupListEditorControl.xaml.cs` | 465 | Solid Admin RBAC guards, Arabic-normalized search, non-destructive toggle & `BusyScope`; minor: `MouseDoubleClick` lacks `DataGridRow` parent check. |
| 55 | `[x]` | `CustomerIssuesManager/Controls/RelatedCasesPanel.xaml` | 127 | Clean collapsible RTL related-complaints expander & DataGrid with status badges and row details; `ADR-01` compliant. |
| 56 | `[x]` | `CustomerIssuesManager/Controls/RelatedCasesPanel.xaml.cs` | 126 | Clean pure-event UserControl with `FindParent<DataGridRow>` & Enter activation; never populated on normal `MainWindow` selection (`AUD-028`). |
| 57 | `[x]` | `CustomerIssuesManager/Converters/CaseMonthGroupConverter.cs` | 19 | Thin converter delegating to `CaseNumberHelper.GetMonthGroupKey`; zero defects. |
| 58 | `[x]` | `CustomerIssuesManager/Converters/CaseMonthGroupHeaderConverter.cs` | 19 | Thin converter delegating to `CaseNumberHelper.FormatMonthGroupHeader`; zero defects. |
| 59 | `[x]` | `CustomerIssuesManager/Converters/CaseSlaBadgeConverter.cs` | 106 | Clean high-contrast SLA badge converter using frozen brushes and `CaseSlaHelper.Evaluate`; zero defects. |
| 60 | `[x]` | `CustomerIssuesManager/Converters/ColorCodeToBrushConverter.cs` | 114 | Thread-safe `ConcurrentDictionary` hex-to-frozen-brush converter with automatic WCAG AA contrast adjustment; zero defects. |
| 61 | `[x]` | `CustomerIssuesManager/Converters/PriorityToColorConverter.cs` | 49 | Clean frozen-brush priority converter (`>= 5.0:1` contrast with white); zero defects. |
| 62 | `[x]` | `CustomerIssuesManager/Converters/SafeDateDisplayConverter.cs` | 31 | Clean `yyyy/MM/dd` date/time converter delegating to `DateDisplayFormatter`; zero defects. |
| 63 | `[x]` | `CustomerIssuesManager/Converters/StatusToColorConverter.cs` | 61 | Clean frozen-brush workflow-status converter (`>= 5.0:1` contrast with white); zero defects. |
| 64 | `[x]` | `CustomerIssuesManager/Converters/SubscriberNumberDisplayConverter.cs` | 20 | Thin converter delegating to `SubscriberNumberFormatter.FormatForDisplay`; zero defects. |
| 65 | `[x]` | `CustomerIssuesManager/CorrespondenceDialog.xaml` | 306 | Clean RTL correspondence dialog, fixed bottom action bar, `ADR-01` compliant; raw `💾` emoji & hardcoded `FontSize` (`13`/`14`/`11.5`) (Phase 5 hygiene). |
| 66 | `[x]` | `CustomerIssuesManager/CorrespondenceDialog.xaml.cs` | 486 | Verified `SentDatePicker` locked in edit mode (so `PendingCorrespondencesWindow` omitting `SentDate` is safe); good date/future/author validation; minor: no dirty-close guard on `Esc`/`X`, stale preview number on invalid year. |
| 67 | `[x]` | `CustomerIssuesManager/CustomerIssuesManager.csproj` | 36 | Clean `net10.0-windows` WPF project; version `1.3.0` pending Sprint 40 bump; non-UI `<Title>`/`<Description>` retain «مشاكل». |
| 68 | `[x]` | `CustomerIssuesManager/CustomersWindow.xaml` | 287 | Clean RTL subscriber registry & side form, `ADR-01` compliant, semantic red strictly on Admin delete; raw emojis (Phase 5 hygiene). |
| 69 | `[x]` | `CustomerIssuesManager/CustomersWindow.xaml.cs` | 526 | Clean `SessionChanged` cleanup, legacy subscriber preservation, phone validation, and `_isSaving` double-click guard on delete; zero new bugs. |
| 70 | `[x]` | `CustomerIssuesManager/DashboardWindow.xaml` | 706 | Clean RTL/DPI drill-down dashboard, `ADR-01` compliant, no misplaced red; omits `ActiveCasesUnknownAge` aging card (`AUD-021`); duplicated report buttons & raw emojis (Phase 5). |
| 71 | `[x]` | `CustomerIssuesManager/DashboardWindow.xaml.cs` | 1892 | `UpdateProgressBars` omits `InProgressProgressBar.Value = 0` when `TotalCases == 0` (`AUD-034`); colloquial Arabic messages (`AUD-006`); clean `SessionChanged` cleanup & `IOException` UX; Phase 4 split candidate. |
| 72 | `[x]` | `CustomerIssuesManager/DatePickerArabicBehavior.cs` | 378 | Solid `yyyy/MM/dd` attached behavior with `ConditionalWeakTable`, re-entrancy guard & `Unloaded` cleanup; zero defects. |
| 73 | `[x]` | `CustomerIssuesManager/DiagnosticWindow.xaml` | 261 | Clean RTL storage-mode & diagnostics UI, `ADR-01` compliant, scrollable paths; raw emojis & hardcoded `FontSize` (`13`/`12`) (Phase 5 hygiene). |
| 74 | `[x]` | `CustomerIssuesManager/DiagnosticWindow.xaml.cs` | 361 | Fallback log filename uses hyphen `app-yyyy-MM-dd.log` (`line 286`) vs `LoggingService` `app_yyyy-MM-dd.log`; `TestServicesButton_Click` loads all full `Case` entities just for `.Count()` (`line 200`); clean `SessionChanged` & `FileShare.ReadWrite`. |
| 75 | `[x]` | `CustomerIssuesManager/EmployeePickerOption.cs` | 202 | Clean active-employee picker preserving deactivated legacy assignees/authors as `"{Name} (غير نشط)"`; zero defects. |
| 76 | `[x]` | `CustomerIssuesManager/ExcelImportWindow.xaml` | 394 | Very clean RTL step-by-step Excel import UI, vector icons only (zero raw emojis), `ADR-01` compliant, mandatory backup notice & clear empty/error states. |
| 77 | `[x]` | `CustomerIssuesManager/ExcelImportWindow.xaml.cs` | 521 | Clean Admin guards, `R3` `HasActiveDatabaseOperation`, `IOException` UX & cancellation; minor: `_activeCts` stays non-null during post-import preview refresh & no `SessionChanged` listener. |
| 78 | `[x]` | `CustomerIssuesManager/ExitBackupStatusWindow.xaml` | 49 | Clean non-dismissible RTL exit-backup status dialog, `ADR-01` compliant; raw `💾` emoji & hardcoded `FontSize` (`13`/`15`) (Phase 5 hygiene). |
| 79 | `[x]` | `CustomerIssuesManager/ExitBackupStatusWindow.xaml.cs` | 76 | No `CancellationTokenSource` (zero `AUD-002` risk); `Progress<string>` guards `IsLoaded && !_canClose`, `Closing` blocks truncation, `App.xaml.cs:963` logs `BackupException`. |
| 80 | `[x]` | `CustomerIssuesManager/ExportProgressDialog.xaml` | 88 | Clean RTL export progress dialog, `ADR-01` compliant; raw `📊` emoji & hardcoded `FontSize` (`13`/`15`/`13.5`) (Phase 5 hygiene). |
| 81 | `[x]` | `CustomerIssuesManager/ExportProgressDialog.xaml.cs` | 162 | Zero `AUD-002` crash: checks `_canClose` before `_cts.IsCancellationRequested`, catches `ObjectDisposedException`, blocks `X` mid-write; all 8 callers check `ExportException`/`WasCancelled`; minor pre-`Loaded` close note. |
| 82 | `[x]` | `CustomerIssuesManager/FlexibleReportBuilderWindow.xaml` | 577 | Clean 3-zone RTL report builder, `ADR-01` compliant, vector icons; minor Phase 5 visual defect: `ClearFiltersButton` uses white `HeaderTextBrush` icon on light `SecondaryButtonStyle` (`line 369`). |
| 83 | `[x]` | `CustomerIssuesManager/FlexibleReportBuilderWindow.xaml.cs` | 995 | Clean live Admin-demotion `SessionChanged` stripping, `R3` guard, `IOException` UX & date-range check; minor: superseded `RunPreviewAsync` `finally` clears `LoadingOverlay` early & `SessionChanged` async lambda lacks `try/catch`. |
| 84 | `[x]` | `CustomerIssuesManager/GenerateWordLetterDialog.xaml` | 261 | Very clean RTL letter-generator UI using vector icons only (zero raw emojis), `{StaticResource FontSizeBody}`, `ADR-01` compliant. |
| 85 | `[x]` | `CustomerIssuesManager/GenerateWordLetterDialog.xaml.cs` | 298 | `catch (IOException)` mislabels missing template/folder `FileNotFoundException` as "open in Word" + no `Closing` guard while `_isGenerating` (`AUD-038`); silent `catch {}` (`line 118`); `MouseDoubleClick` lacks `DataGridRow` guard; inherits `AUD-018`/`AUD-025`. |
| 86 | `[x]` | `CustomerIssuesManager/InitialAdminSetupDialog.xaml` | 148 | Clean RTL dialog, `ADR-01` compliant, scrollable body, semantic colors clean; raw emojis (`🛡`/`✅`) & hardcoded `FontSize` (`13`/`13.5`/`14`) (Phase 5 hygiene). |
| 87 | `[x]` | `CustomerIssuesManager/InitialAdminSetupDialog.xaml.cs` | 241 | Clean `_isSubmitting` `Closing`/Cancel guards, clears passwords on success, validates policy/match, clamps after error; zero `AUD-026`; zero defects. |
| 88 | `[x]` | `CustomerIssuesManager/LargeAttachmentWarningDialog.xaml` | 103 | Very clean RTL warning dialog using vector icons only (zero raw emojis), `{StaticResource FontSizeBody}`, semantic amber/primary (no red), `ADR-01` compliant; minor `#FFFFFF` literal (Phase 5). |
| 89 | `[x]` | `CustomerIssuesManager/LargeAttachmentWarningDialog.xaml.cs` | 91 | Clean `_decisionCommitted` double-click guard, `Escape` cancel, and `InvalidOperationException` `DialogResult` fallback; zero defects. |
| 90 | `[x]` | `CustomerIssuesManager/LoginWindow.xaml` | 152 | Clean RTL login dialog, scrollable errors, `ADR-01` formal banner (`line 97`); raw `🔐` emoji, hardcoded `FontSize` & red close-hover (`HeaderCloseButtonStyle`) (Phase 5 hygiene). |
| 91 | `[x]` | `CustomerIssuesManager/LoginWindow.xaml.cs` | 336 | Colloquial Egyptian Arabic on `lines 216, 242` (`AUD-006`); clean lockout/forced-change UX & password clearing; minor: `ExitButton`/Esc lack `_isLoggingIn` guard; zero `AUD-026`. |
| 92 | `[x]` | `CustomerIssuesManager/LookupPickerOption.cs` | 102 | Clean v2.0 lookup & subscriber-type picker preserving inactive legacy items as `"{Name} (غير نشط)"`; zero defects. |
| 93 | `[x]` | `CustomerIssuesManager/MainWindow.xaml` | 1647 | Clean RTL/DPI layout, semantic red strictly on destructive delete, `ADR-01` compliant; duplicated toolbar/menu export & navigation actions queued for Phase 5 UI simplification. |
| 94 | `[x]` | `CustomerIssuesManager/MainWindow.xaml.cs` | 5724 | `RelatedCasesPanel` never populated/cleared on selection (`AUD-028`), unprotected `async void` lambdas & timer leak (`AUD-029`), `Ctrl+S`/Save ignores Tab 6 & `Ctrl+Up/Down` ignores filters (`AUD-030`); top Phase 4 split candidate. |
| 95 | `[x]` | `CustomerIssuesManager/ManageCategoriesWindow.xaml` | 339 | Clean RTL category manager & WCAG swatch preview, `ADR-01` compliant, semantic red strictly on delete; raw emojis & `ColorCode` binding omits `ColorCodeToBrushConverter` (`line 261`, Phase 4/5). |
| 96 | `[x]` | `CustomerIssuesManager/ManageCategoriesWindow.xaml.cs` | 561 | Forbidden «مشاكل»/«مشكلة» tooltips (`lines 188-190`, `AUD-006`); `SessionChanged`/`Esc` lack `_isActionInProgress` guard (`AUD-036`), `SaveCategoryButton_Click` checks but never sets `_isActionInProgress`, `MouseDoubleClick` lacks `DataGridRow` guard; cross-window refresh gap (`AUD-037`). |
| 97 | `[x]` | `CustomerIssuesManager/ManageEmployeesWindow.xaml` | 284 | Clean RTL employee manager, `ADR-01` compliant, semantic red strictly on deactivation; raw emojis & hardcoded `FontSize` (Phase 5 hygiene). |
| 98 | `[x]` | `CustomerIssuesManager/ManageEmployeesWindow.xaml.cs` | 576 | `LoadEmployees()` resets grid to unfiltered `_allEmployees` ignoring active `SearchTextBox` (`line 172`); `IsCancel`/demotion close lack `_isActionInProgress` guard (`AUD-036`); no `HasChanges` / cross-window employee refresh (`AUD-037`); clean last-Admin & `AdminUnlockEmployeeAsync` UX. |
| 99 | `[x]` | `CustomerIssuesManager/ManageLookupsWindow.xaml` | 87 | Very clean RTL 4-tab lookup manager using vector `IconLookupsGeometry`, `FontSizeBody`, zero raw emojis, `ADR-01` compliant. |
| 100 | `[x]` | `CustomerIssuesManager/ManageLookupsWindow.xaml.cs` | 214 | Clean `ComponentDispatcher.IsThreadModal` guard & lazy tab loading (`_loadedKinds.Add` runs before `LoadItemsAsync` completes); `SessionChanged` lacks busy guard (`AUD-036`); omits `FlexibleReportBuilderWindow` refresh (`AUD-037`). |
| 101 | `[x]` | `CustomerIssuesManager/MonthlyReportDialog.xaml` | 337 | Clean RTL monthly report dialog, zero raw emojis (vector icons), `ADR-01` compliant, DPI-safe ScrollViewer & semantic colors clean. |
| 102 | `[x]` | `CustomerIssuesManager/MonthlyReportDialog.xaml.cs` | 704 | Clean `R3` `HasActiveDatabaseOperation`, `IOException` UX, `Interlocked.Exchange` CTS cancellation/disposal, zero `AUD-002` crash; zero new bugs. |
| 103 | `[x]` | `CustomerIssuesManager/MoveAttachmentDialog.xaml` | 193 | Clean RTL move-attachment picker, `ADR-01` compliant, semantic colors clean; raw emojis (`↪`/`🔎`) & hardcoded `FontSize` (`13`) (Phase 5 hygiene). |
| 104 | `[x]` | `CustomerIssuesManager/MoveAttachmentDialog.xaml.cs` | 354 | `FindParent<T>` calls `VisualTreeHelper.GetParent` without `Visual`/`Visual3D` check inside unguarded `async void` (`lines 190, 352`, `AUD-039`); clean `FileNotFoundException`/`IOException` handling, `_isMoving` `Closing` guard; loads all full `Case` entities (`line 96`, Phase 4). |
| 105 | `[x]` | `CustomerIssuesManager/MyWorkWindow.xaml` | 468 | Very clean RTL daily work queue tabs/KPIs/empty states, vector icons only (zero raw emojis), `ADR-01` compliant, semantic colors clean. |
| 106 | `[x]` | `CustomerIssuesManager/MyWorkWindow.xaml.cs` | 300 | Clean `BusyScope` re-entrancy guard, `ReloadAfterDatabaseRestoreAsync` `IsLoaded` check, `FindParent<DataGridRow>` guard & auto-fallback scope logic; zero new bugs. |
| 107 | `[x]` | `CustomerIssuesManager/PendingCorrespondencesWindow.xaml` | 312 | Clean RTL pending-replies UI, `SafeDateDisplayConverter` (`yyyy/MM/dd`), `ADR-01` compliant; raw emojis & hardcoded `FontSize` (`13`/`12`/`11.5`) (Phase 5 hygiene). |
| 108 | `[x]` | `CustomerIssuesManager/PendingCorrespondencesWindow.xaml.cs` | 431 | Colloquial Arabic on missing correspondence (`line 348`, `AUD-006`); clean `FindParent<DataGridRow>` & `_isRecordingReply` guards, `ReloadAfterDatabaseRestoreAsync`; `CloseButton_Click` assigns `DialogResult` unconditionally; `RecordReplyButton_Click` omits `SentDate` copy (verify in Cluster 4). |
| 109 | `[x]` | `CustomerIssuesManager/PrintPreviewWindow.xaml` | 128 | Clean RTL `FlowDocumentScrollViewer` preview with zoom controls, `ADR-01` compliant; raw `🖨` emoji, hardcoded `FontSize` (`13`/`12`) & `#0F172A` (Phase 5 hygiene). |
| 110 | `[x]` | `CustomerIssuesManager/PrintPreviewWindow.xaml.cs` | 183 | Record-`«حالة»` subtitle `"تقرير حالة العميل:"` (`line 33`, `AUD-006`); clean `_isPrinting` guard & print status dialogs; inherits `PrintService` `AUD-019`/`AUD-021`/`AUD-025`; minor: `Closing` allowed mid-print. |
| 111 | `[x]` | `CustomerIssuesManager/RecycleBinWindow.xaml` | 264 | Clean RTL 2-tab Recycle Bin, `ADR-01` compliant; minor Phase 5 note: destructive `EmptyRecycleBinButton` uses `WarningButtonStyle` (amber) instead of `DangerButtonStyle`. |
| 112 | `[x]` | `CustomerIssuesManager/RecycleBinWindow.xaml.cs` | 622 | Clean double-click confirmation guards & `SessionChanged` unsubscribe; `Escape`/demotion close lack `_isBusy` guard & `LoadRecycleBinAsync` clears `_isBusy` early (`AUD-036`). |
| 113 | `[x]` | `CustomerIssuesManager/Services/AttachmentImageHelper.cs` | 275 | Clean WPF-only image compression & clipboard capture with `BitmapCacheOption.OnLoad`/`Freeze()` (zero file locks); zero defects. |
| 114 | `[x]` | `CustomerIssuesManager/Services/ClipboardHelper.cs` | 51 | Clean Windows clipboard retry helper guarding transient `COMException`/`ExternalException`; zero defects. |
| 115 | `[x]` | `CustomerIssuesManager/Services/IPrintService.cs` | 63 | Clean `PrintStatus`, `PrintResult`, and `IPrintService` contract; zero defects. |
| 116 | `[x]` | `CustomerIssuesManager/Services/LoadingService.cs` | 267 | Clean ref-counted loading overlay with `Closed` cleanup & `BusyScope`; uses raw `"⏳"` emoji (Phase 5 icon hygiene note). |
| 117 | `[x]` | `CustomerIssuesManager/Services/NotificationService.cs` | 421 | Clean WCAG AA toast service with `Closed` timer cleanup & LiveRegion a11y; uses raw Unicode emojis (`✅❌⚠ℹ`, Phase 5 icon hygiene note). |
| 118 | `[x]` | `CustomerIssuesManager/Services/PrintService.cs` | 1257 | Solid RTL `FlowDocument` layout & print error mapping; shares `ADR-01` drift (`AUD-006`), missing `!IsDeleted` (`AUD-019`), missing `ActiveCasesUnknownAge` (`AUD-021`), and missing `v2.0` fields (`AUD-025` / Phase 6). |
| 119 | `[x]` | `CustomerIssuesManager/SettingsWindow.xaml` | 743 | Clean 4-tab RTL settings layout, `ADR-01` compliant, semantic red strictly on policy cleanup; note single shared Save/Reset across all 4 tabs; mixed raw emojis vs vector icons (Phase 5). |
| 120 | `[x]` | `CustomerIssuesManager/SettingsWindow.xaml.cs` | 2198 | Missing `CustomAttachmentsFolder` overlap/drive-root UI guard (`AUD-009`), writes absolute default path breaking Portable Mode + saves before `ValidateSettings()` (`AUD-033`), colloquial Arabic (`AUD-006`); clean `SessionChanged` cleanup. |
| 121 | `[x]` | `CustomerIssuesManager/ShortcutsWindow.xaml` | 260 | 100% accurate vs actual shortcuts in `MainWindow.xaml.cs:743-807` & `CaseDetailWindow.xaml.cs:254`, `ADR-01` compliant; raw `⌨` emoji & hardcoded `FontSize` (`13`/`12.5`) (Phase 5 hygiene). |
| 122 | `[x]` | `CustomerIssuesManager/ShortcutsWindow.xaml.cs` | 30 | Minimal RTL help window with work-area clamp & `Escape` handler; zero defects. |
| 123 | `[x]` | `CustomerIssuesManager/SplashScreen.xaml` | 60 | Clean RTL borderless splash screen, `ADR-01` compliant; static fallback `"الإصدار 1.0.1"` (overwritten in ctor), hardcoded hex colors & `FontSize` (Phase 5 hygiene). |
| 124 | `[x]` | `CustomerIssuesManager/SplashScreen.xaml.cs` | 20 | Minimal splash code-behind setting version from `AppVersionHelper.GetDisplayVersion()` and clamping to work area; zero defects. |
| 125 | `[x]` | `CustomerIssuesManager/ss.ico` | Binary (67646 B) | Valid ICO binary (`00 00 01 00`, 1 image, 67,646 B); unused root icon asset (Phase 4 dead-asset cleanup candidate). |
| 126 | `[x]` | `CustomerIssuesManager/StaTestResourceContext.cs` | 56 | Clean `[ThreadStatic]` headless-STA resource scope completely inactive when `Application.Current != null`; zero defects. |
| 127 | `[x]` | `CustomerIssuesManager/Styles/AppTheme.xaml` | 810 | Clean WCAG AA palette, `FontSize*` tokens, crisp vector `StreamGeometry` icons, global `DatePicker` Arabic watermark («اختر تاريخاً»), zero raw emojis, semantic red strictly on destructive styles. |
| 128 | `[x]` | `CustomerIssuesManager/SubscriberNumberInputHelper.cs` | 393 | Solid 7x2 slash masking & legacy preservation; `ConfirmDuplicateSubscriberNumber` uses colloquial Egyptian Arabic + «حالة» (`AUD-006`) and passes `owner: null`. |
| 129 | `[x]` | `CustomerIssuesManager/SubscriberProfileWindow.xaml` | 451 | Clean RTL profile + transfer history + historical `CustomerName`, `ADR-01` compliant; Phase 5 layout note: `OpenCasesValueText`/`ClosedSolvedValueText` (`FontSize=22`, no wrap) can clip inside 6-col `UniformGrid`; raw emojis. |
| 130 | `[x]` | `CustomerIssuesManager/SubscriberProfileWindow.xaml.cs` | 549 | Clean transfer-history refresh, `HasChildChanges` & `CreatedCases` propagation, `BusyScope`; `EditCustomerInfoButton_Click` omits phone validation (check sibling in `CustomersWindow`). |
| 131 | `[x]` | `CustomerIssuesManager/ValidationHelper.cs` | 459 | Solid inline error + ToolTip save/restore (`ConditionalWeakTable`) + `Assertive` LiveRegion helper using frozen brushes; zero defects. |
| 132 | `[x]` | `CustomerIssuesManager/ViewModels/CaseAttachmentsViewModel.cs` | 151 | Clean attachment state & managed-vs-linked delete ViewModel; deletes DB row first and surfaces file-lock warning; zero defects. |
| 133 | `[x]` | `CustomerIssuesManager/ViewModels/CaseCorrespondencesViewModel.cs` | 191 | Clean correspondences/audit-log ViewModel; relies on EF global filter (no in-memory `!c.IsDeleted` guard); zero defects. |
| 134 | `[x]` | `CustomerIssuesManager/ViewModels/CaseEditorViewModel.cs` | 672 | Solid form validation, legacy phone/subscriber/date preservation, detached payload & `RowVersion` wiring; minor Arabic gender typo («حالة الشكوى مطلوب»). |
| 135 | `[x]` | `CustomerIssuesManager/ViewModels/CaseExportPrintCoordinator.cs` | 380 | Clean export/print/dossier coordinator with proper audit logging and extension enforcement; zero defects. |
| 136 | `[x]` | `CustomerIssuesManager/ViewModels/CaseListFilterViewModel.cs` | 1149 | Fast pre-compiled filter/sort ViewModel; `ComputeQuickFilterChipCounts*` counts `CurrentMonth` by `CreatedDate` while filter uses `ReceivedDate ?? CreatedDate` (`AUD-015`). |
| 137 | `[x]` | `CustomerIssuesManager/ViewModels/ViewModelBase.cs` | 31 | Minimal, dependency-free `INotifyPropertyChanged` base class; zero defects. |
| 138 | `[x]` | `CustomerIssuesManager/WindowBoundsHelper.cs` | 429 | Solid PerMonitorV2 multi-monitor work-area clamp using `ConditionalWeakTable` and full handler unsubscription on `Closed`; zero defects. |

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

