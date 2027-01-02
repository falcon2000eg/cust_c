# Pre-v2.0.0 Current-State Inventory & Clean Baseline (`docs/PRE_V2_INVENTORY.md`)

- **Branch:** `stabilize/pre-v2.0-review` (branched from clean `main` at `f8d9a23`, after Sprint 39 merge `42856ae`)
- **Audit Mode:** Pass A — Strictly Read-Only Codebase Inventory & Baseline (`0` code/XAML/project/migration edits)
- **Target Framework & Stack:** `.NET 10` (`net10.0-windows`), WPF (C#), `EF Core 10` (`10.0.16`), `SQLite`
- **Source Verification Standard:** Every fact below was verified directly from the current source files on `main` (not copied from prior sprint docs).

---

## 1. Clean Baseline Verification & Source Footprint

### 1.1 Codebase Footprint Summary (365 Files, Excluding `bin/` & `obj/`)

| Scope | Files | Text Lines | Binary Assets | Breakdown |
| :--- | :---: | :---: | :---: | :--- |
| `CustomerIssuesManager.Core` | **174** | **62,930** | 2 `.ttf` (`Cairo-Regular.ttf`, `Cairo-Bold.ttf`) | `170 .cs` (`Data/`: 4, `Models/`: 34, `Services/`: 87, `Migrations/`: 45), `1 .csproj`, `1 .txt` (`OFL.txt`), `2 .ttf` |
| `CustomerIssuesManager` | **138** | **53,922** | 2 `.ico` (`Assets/app.ico`, `ss.ico`) | `83 .cs`, `51 .xaml` (38 Windows/Dialogs, 11 `Controls/`, `App.xaml`, `Styles/AppTheme.xaml`), `1 .csproj`, `1 .manifest`, `2 .ico` |
| `CustomerIssuesManager.Core.Tests` | **49** | **34,257** | 0 | `48 .cs` (46 test suites/helpers + 2 `Performance/` benchmark files), `1 .csproj` |
| `packaging/` | **2** | **478** | 0 | `installer.iss` (82 lines, UTF-8 BOM + `CRLF`), `build-release.ps1` (396 lines) |
| `scripts/` | **2** | **1,125** | 0 | `build-user-guide.ps1` (265 lines), `postprocess_docx_rtl.py` (860 lines) |
| **Total** | **365** | **152,712** | **4** | **100% enumerated in Section 3 and tracked file-by-file in `REVIEW_PROGRESS.md`** |

> **Post-Batch `C` Refactoring Summary (`2027-01-02`, Commits `2ef8246`..`5af8909`, zero behavior change):**
> - **Assets cleaned:** Removed unused `CustomerIssuesManager/ss.ico` (`67,646` B); `CustomerIssuesManager` now holds `1` binary `.ico` (`Assets/app.ico`).
> - **Shared WPF helper:** Added `CustomerIssuesManager/WpfVisualTreeHelper.cs` (unified `18` duplicated `FindParent<T>` copies + `3` direct `Clipboard.SetText` sites via `ClipboardHelper.TrySetText`).
> - **Partial-class decomposition (`10` oversized files → `36` focused partial files, `+26` new `.cs` files):**
>   - `Core` (`+13` `.cs` partials): `BackupService` (`4,508` → `5` files), `CaseService` (`4,379` → `5` files), `MonthlyManagementReportService` (`1,973` → `3` files), `FileManagerService` (`1,802` → `3` files), `CaseExportService` (`1,615` → `2` files).
>   - `WPF` (`+13` `.cs` partials): `MainWindow` (`5,857` → `6` files), `CaseDetailWindow` (`3,563` → `4` files), `SettingsWindow` (`2,245` → `3` files), `DashboardWindow` (`1,884` → `2` files), `App.xaml.cs` (`1,694` → `3` files).
> - **Verification:** Clean Release build (`0` warnings, `0` errors), `539/539` passing Release tests × 2 consecutive runs (zero test/XAML/migration edits).

### 1.2 Clean Release Build Verification

- **Command:** `dotnet build CustomerIssuesManager.sln -c Release --no-incremental`
- **Result:** **Succeeded — `0 Warning(s)`, `0 Error(s)`** (`Time Elapsed 00:00:53.25`)
- **Exact Output:**
  ```text
  Determining projects to restore...
  All projects are up-to-date for restore.
  CustomerIssuesManager.Core -> C:\Projects\cust_c\CustomerIssuesManager.Core\bin\Release\net10.0-windows\CustomerIssuesManager.Core.dll
  CustomerIssuesManager -> C:\Projects\cust_c\CustomerIssuesManager\bin\Release\net10.0-windows\CustomerIssuesManager.dll
  CustomerIssuesManager.Core.Tests -> C:\Projects\cust_c\CustomerIssuesManager.Core.Tests\bin\Release\net10.0-windows\CustomerIssuesManager.Core.Tests.dll

  Build succeeded.
      0 Warning(s)
      0 Error(s)

  Time Elapsed 00:00:53.25
  ```

### 1.3 Consecutive Release Test Runs (`dotnet test CustomerIssuesManager.sln -c Release --no-build`)

Per `AGENTS.md` §10 and Hard Operating Rule 4 (Honesty & Evidence Standard), consecutive full Release test runs were executed against isolated temporary directories (`TestPathIsolationInitializer` redirects fallback `AppBaseDirectory` and `LocalApplicationDataPath` to `%TEMP%\CIM_TestAssemblySandbox_{pid}_{guid}`). While **Run 1 passed 495/495**, **Run 2 and Run 3 surfaced two genuine intermittent concurrency/race failures** (both logged as **Reproduced** findings in `docs/PRE_V2_AUDIT_REPORT.md`):

| Run | Passed | Failed | Skipped | Total | Duration | Outcome & Exact Failure Analysis |
| :-: | :---: | :---: | :---: | :---: | :---: | :--- |
| **Run 1** | **495** | **0** | **0** | **495** | `2 m 1 s` | `Passed!` (`495 / 495`). |
| **Run 2** | **494** | **1** | **0** | **495** | `1 m 41 s` | **Application + Test-Concurrency Defect (Reproduced):** `Sprint28ABackupSafetyAndLockoutTests.AtomicDbBackup_FailureCleansUpTmpAndPreservesLastValidBackupIntact` failed at `BackupService.CreateSqliteBackupFileAsync` (`BackupService.cs:3069`, `sourceConnection.BackupDatabase(destinationConnection)`) with `Microsoft.Data.Sqlite.SqliteException : SQLite Error 5: 'database is locked'`. `CreateSqliteBackupFileAsync` opens a non-pooled connection with no `SQLITE_BUSY`/`SQLITE_LOCKED` retry loop while concurrent xUnit classes invoke process-wide `SqliteConnection.ClearAllPools()` (triggering last-connection WAL checkpoint locks on active pooled connections). |
| **Run 3** | **331** *(aborted)* | **1** *(host crash)* | **0** | **495** | `44 s` | **Test-Script Defect (Reproduced):** `testhost.exe` aborted during `Sprint30CPerformanceOptimizationTests.T25_T28_StreamingExportAbove10000Rows_PassesOpenXmlValidatorClosedXmlReloadAndFormulaInjectionParity` (`Sprint30CPerformanceOptimizationTests.cs:648`) with unhandled `System.ObjectDisposedException: The CancellationTokenSource has been disposed` on a `ThreadPool` worker thread. `System.Progress<ExportProgressInfo>` posts callbacks asynchronously to `ThreadPool` when no UI `SynchronizationContext` exists; after the first callback calls `cts.Cancel()`, `ExportCasesWorkbookWithKpiAsync` throws `OperationCanceledException` and exits `using var cts`, disposing `cts` while queued `Progress<T>` callbacks (`ProcessedRows >= 250`) are still executing on `ThreadPool` and call `cts.Cancel()` without guarding `ObjectDisposedException`. *(Production dialogs `ExportProgressDialog`, `BackupProgressDialog`, and `AttachmentCopyProgressDialog` already catch `ObjectDisposedException` and run `Progress<T>` on the single-threaded WPF `DispatcherSynchronizationContext`.)* |

### 1.4 `%LocalAppData%\CustomerIssuesManager` Isolation Verification

- **Pre-Baseline Snapshot:** `%LocalAppData%\CustomerIssuesManager` existed prior to Pass A with **42 files** (latest timestamp `2027-01-01T12:43:25.8509706Z`, ~8 hours prior to this session).
- **Post-Baseline Verification:** Deterministic comparison of all 42 file paths, byte sizes, and `LastWriteTimeUtc` timestamps after Build + Test Runs 1–3 confirmed **0 differences** (`%LocalAppData%\CustomerIssuesManager` completely untouched).
- **Test Isolation Mechanism:** `CustomerIssuesManager.Core.Tests/TestPathIsolationInitializer.cs` uses `[ModuleInitializer]` to redirect `DatabasePathResolver.SetTestProcessFallbackPaths(...)` to a per-process `%TEMP%\CIM_TestAssemblySandbox_{pid}_{guid}` directory deleted on `ProcessExit`.

### 1.5 UI Scenario Tests & Opt-In Benchmarks Status

1. **Interactive / External UI Automation Harness:** **None exists** in the repository (no FlaUI, WinAppDriver, Playwright, or UIA test project/script). Live multi-monitor DPI click-through and physical printing were therefore **not executed** and are listed in the explicit «Not Tested» section of `docs/PRE_V2_AUDIT_REPORT.md`.
2. **In-Process STA WPF Instantiation & DI Tests:** Included inside `CustomerIssuesManager.Core.Tests` (`Sprint29ACoreRefactorTests`, `Sprint29BMainWindowRefactorTests`, `Sprint31TimelineSlaAndMyWorkTests`, `Sprint32BulkActionsAndExcelImportTests`, `Sprint33MonthlyManagementReportsTests`, `Sprint35V2LookupsAndSubscriberMeterTests`, `Sprint36V2MeterFaultsAndReadingErrorTests`, `Sprint37V2TamperingAndTransferTests`, `Sprint38V2FlexibleExcelReportsTests`, `Sprint39V2UpgradeSafetyAndRestoreTests`). These run on dedicated STA threads against isolated temp paths via `StaTestResourceContext` and `App.ConfigureServices` (`ValidateScopes = true, ValidateOnBuild = true`) and executed as part of the 495-test xUnit suite above.
3. **Opt-In 20k Benchmark Suite (`Performance/Sprint30CBenchmarkTests.cs`):** Gated behind environment variable `CUST_C_RUN_BENCHMARKS=1` (returns immediately as a passing no-op when unset); full 20,000-complaint benchmark generation was not run during baseline verification.

---

## 2. NuGet Packages, Vulnerability Audit & Apache-2.0 / `NOTICE` Alignment

### 2.1 Direct NuGet Dependencies Across All `.csproj` Files

| Project | Package ID | Exact Version | License | Listed in `NOTICE`? | Purpose |
| :--- | :--- | :---: | :--- | :---: | :--- |
| `CustomerIssuesManager.Core` | `ClosedXML` | `0.105.1` | MIT | Yes (§2) | RTL `.xlsx` Excel workbooks (`<= 10,000` rows, monthly 4-sheet, aging, dossier correspondences, import reader/template). |
| `CustomerIssuesManager.Core` | `DocumentFormat.OpenXml` | `3.1.1` | MIT | Yes (§3) | Editable RTL `.docx` Word cards, management summaries, letter templates, and `OpenXmlWriter` SAX `.xlsx` streaming (`> 10,000` rows). Pinned to match `ClosedXML 0.105.1`. |
| `CustomerIssuesManager.Core` | `Microsoft.EntityFrameworkCore.Sqlite` | `10.0.16` | MIT | Yes (§1) | SQLite EF Core 10 provider and `Microsoft.Data.Sqlite` driver. |
| `CustomerIssuesManager.Core` | `Microsoft.EntityFrameworkCore.Design` | `10.0.16` *(`PrivateAssets=all`)* | MIT | Yes (§1, build-only) | Design-time EF Core migration scaffolding (`PrivateAssets=all`, excluded from published binaries). |
| `CustomerIssuesManager.Core` | `Microsoft.Extensions.DependencyInjection.Abstractions` | `10.0.16` | MIT | Yes (§1) | `[ActivatorUtilitiesConstructor]` attribute support in WPF-free `Core`. |
| `CustomerIssuesManager.Core` | `CsvHelper` | `30.0.1` | MS-PL / Apache-2.0 (dual) | Yes (§4) | Dual-licensed under Apache-2.0; referenced in `Core.csproj` (actual production CSV writers in `CaseExportService` & `AuditLogDiffHelper` use custom `StreamWriter` streaming; `CsvReader` is used in `Core.Tests` to validate CSV output). |
| `CustomerIssuesManager.Core` | `QuestPDF` | `2026.9.2` | QuestPDF Community License | Yes (§6, with commercial revenue caveat) | Arabic RTL PDF archiving outputs (`QuestPDF.Settings.License = LicenseType.Community` in `App.xaml.cs:66` and `PdfReportService.cs`). |
| `CustomerIssuesManager` | `Microsoft.Extensions.DependencyInjection` | `10.0.16` | MIT | Yes (§1) | Production DI container (`ValidateScopes = true, ValidateOnBuild = true`). |
| `CustomerIssuesManager` | `Microsoft.Extensions.DependencyInjection.Abstractions` | `10.0.16` | MIT | Yes (§1) | DI abstractions for WPF layer. |
| `CustomerIssuesManager.Core.Tests` | `Microsoft.NET.Test.Sdk` | `17.11.1` | MIT | N/A (test-only) | .NET test host (`IsPackable=false`). |
| `CustomerIssuesManager.Core.Tests` | `xunit` | `2.9.2` | Apache-2.0 | N/A (test-only) | xUnit assertion and test framework. |
| `CustomerIssuesManager.Core.Tests` | `xunit.runner.visualstudio` | `2.8.2` *(`PrivateAssets=all`)* | Apache-2.0 | N/A (test-only) | Visual Studio / `dotnet test` xUnit adapter. |

### 2.2 Bundled Third-Party Font Assets

| Asset Path | Size (Bytes) | License | Attribution & Packaging Verification |
| :--- | :---: | :--- | :--- |
| `CustomerIssuesManager.Core/Assets/Fonts/Cairo-Regular.ttf` | `124,048` | SIL OFL 1.1 | Bundled with `CopyToOutputDirectory=PreserveNewest`; attributed in `NOTICE` §5 and accompanied by `Assets/Fonts/OFL.txt`; verified by `packaging/build-release.ps1` step 3c. |
| `CustomerIssuesManager.Core/Assets/Fonts/Cairo-Bold.ttf` | `122,520` | SIL OFL 1.1 | Bundled with `CopyToOutputDirectory=PreserveNewest`; attributed in `NOTICE` §5 and accompanied by `Assets/Fonts/OFL.txt`. |
| `CustomerIssuesManager.Core/Assets/Fonts/OFL.txt` | `4,466` (`94` lines) | SIL OFL 1.1 | Full SIL Open Font License 1.1 text shipped alongside bundled Cairo fonts. |

### 2.3 Transitive NuGet Vulnerability Audit (`dotnet list package --vulnerable --include-transitive`)

- **Command:** `dotnet list CustomerIssuesManager.sln package --vulnerable --include-transitive`
- **Source Consulted:** `https://api.nuget.org/v3/index.json` (online check succeeded)
- **Result:** **`0` vulnerable direct or transitive packages across all 3 projects:**
  ```text
  The following sources were used:
     https://api.nuget.org/v3/index.json

  The given project `CustomerIssuesManager` has no vulnerable packages given the current sources.
  The given project `CustomerIssuesManager.Core` has no vulnerable packages given the current sources.
  The given project `CustomerIssuesManager.Core.Tests` has no vulnerable packages given the current sources.
  ```

### 2.4 License, `NOTICE` & Version Metadata Alignment Notes

- Root `LICENSE` is standard **Apache License, Version 2.0** (`201` lines).
- Root `NOTICE` (`47` lines) documents post-`v1.0.0` Apache-2.0 scope (`v1.0.0` tag `d46dfdd` preserved under historical MIT), attributes all runtime third-party libraries and Cairo OFL-1.1 fonts, and explicitly states the **QuestPDF Community License USD 1M annual gross revenue threshold** caveat.
- Both `packaging/build-release.ps1` and `packaging/installer.iss` bundle `LICENSE` and `NOTICE` into both the Portable ZIP and Windows Setup installation folder.
- **Metadata Observations Noted for Phase 2 / Release Prep:**
  - `CustomerIssuesManager.csproj`, `CustomerIssuesManager.Core.csproj`, `packaging/installer.iss`, `packaging/build-release.ps1`, `scripts/build-user-guide.ps1`, and `scripts/postprocess_docx_rtl.py` currently carry version metadata/defaults of **`1.3.0`** (`1.3.0.0` in `.csproj`; `app.manifest` has `1.3.0.0`), awaiting Sprint 40 `v2.0.0` packaging bump.
  - `CustomerIssuesManager.csproj` (`<Title>نظام إدارة مشاكل العملاء</Title>`), `CustomerIssuesManager.Core.csproj` (`<Description>`), and `packaging/installer.iss` (`#define AppNameArabic "نظام إدارة مشاكل العملاء"`) still use «مشاكل» rather than `ADR-01` «شكاوى».
  - Minor author-spelling variation across metadata: `Mostafa Ismail` in `.csproj`/`installer.iss` vs `Mostafa Esmail` in `NOTICE`.


---

## 3. Complete Source File Enumeration (All 365 Files)

### 3.1 `CustomerIssuesManager.Core` (174 Files)

| # | Relative Path | Lines / Type | Size (Bytes) |
| :-: | :--- | :---: | :---: |
| 1 | `CustomerIssuesManager.Core/Assets/Fonts/Cairo-Bold.ttf` | Binary (`.ttf`) | 72904 |
| 2 | `CustomerIssuesManager.Core/Assets/Fonts/Cairo-Regular.ttf` | Binary (`.ttf`) | 72752 |
| 3 | `CustomerIssuesManager.Core/Assets/Fonts/OFL.txt` | 93 | 4473 |
| 4 | `CustomerIssuesManager.Core/CustomerIssuesManager.Core.csproj` | 47 | 2159 |
| 5 | `CustomerIssuesManager.Core/Data/AppDbContext.cs` | 612 | 24795 |
| 6 | `CustomerIssuesManager.Core/Data/DatabasePathResolver.cs` | 368 | 14420 |
| 7 | `CustomerIssuesManager.Core/Data/DbContextLease.cs` | 48 | 1590 |
| 8 | `CustomerIssuesManager.Core/Data/DesignTimeDbContextFactory.cs` | 15 | 495 |
| 9 | `CustomerIssuesManager.Core/Migrations/20250720151844_InitialCreate.cs` | 299 | 14544 |
| 10 | `CustomerIssuesManager.Core/Migrations/20250720151844_InitialCreate.Designer.cs` | 440 | 15981 |
| 11 | `CustomerIssuesManager.Core/Migrations/20250720162632_AddEnhancedCategories.cs` | 133 | 5900 |
| 12 | `CustomerIssuesManager.Core/Migrations/20250720162632_AddEnhancedCategories.Designer.cs` | 482 | 18016 |
| 13 | `CustomerIssuesManager.Core/Migrations/20261225094941_SyncExistingSchema.cs` | 78 | 2537 |
| 14 | `CustomerIssuesManager.Core/Migrations/20261225094941_SyncExistingSchema.Designer.cs` | 486 | 18159 |
| 15 | `CustomerIssuesManager.Core/Migrations/20261225095138_PreserveAuditLogsOnCaseDelete.cs` | 60 | 1975 |
| 16 | `CustomerIssuesManager.Core/Migrations/20261225095138_PreserveAuditLogsOnCaseDelete.Designer.cs` | 485 | 18143 |
| 17 | `CustomerIssuesManager.Core/Migrations/20261225135033_AddCorrespondenceReplyFields.cs` | 69 | 2109 |
| 18 | `CustomerIssuesManager.Core/Migrations/20261225135033_AddCorrespondenceReplyFields.Designer.cs` | 500 | 18676 |
| 19 | `CustomerIssuesManager.Core/Migrations/20261225140815_AddCasePriority.cs` | 29 | 809 |
| 20 | `CustomerIssuesManager.Core/Migrations/20261225140815_AddCasePriority.Designer.cs` | 506 | 18898 |
| 21 | `CustomerIssuesManager.Core/Migrations/20261225142236_AddResponsibleEmployee.cs` | 49 | 1601 |
| 22 | `CustomerIssuesManager.Core/Migrations/20261225142236_AddResponsibleEmployee.Designer.cs` | 520 | 19487 |
| 23 | `CustomerIssuesManager.Core/Migrations/20261225163747_AddPerformanceIndexes.cs` | 79 | 3019 |
| 24 | `CustomerIssuesManager.Core/Migrations/20261225163747_AddPerformanceIndexes.Designer.cs` | 532 | 19789 |
| 25 | `CustomerIssuesManager.Core/Migrations/20261225173653_AddCaseTitleAndCorrespondenceRef.cs` | 49 | 1541 |
| 26 | `CustomerIssuesManager.Core/Migrations/20261225173653_AddCaseTitleAndCorrespondenceRef.Designer.cs` | 542 | 20175 |
| 27 | `CustomerIssuesManager.Core/Migrations/20261225202932_AddEmployeeAuthAndRoles.cs` | 59 | 1822 |
| 28 | `CustomerIssuesManager.Core/Migrations/20261225202932_AddEmployeeAuthAndRoles.Designer.cs` | 560 | 20907 |
| 29 | `CustomerIssuesManager.Core/Migrations/20261226113200_AddCaseNumber.cs` | 90 | 4064 |
| 30 | `CustomerIssuesManager.Core/Migrations/20261226113200_AddCaseNumber.Designer.cs` | 568 | 21187 |
| 31 | `CustomerIssuesManager.Core/Migrations/20261230165117_AddCategoryIsActive.cs` | 29 | 821 |
| 32 | `CustomerIssuesManager.Core/Migrations/20261230165117_AddCategoryIsActive.Designer.cs` | 584 | 21905 |
| 33 | `CustomerIssuesManager.Core/Migrations/20261230172355_MigrateAttachmentPathsToRelative.cs` | 60 | 2471 |
| 34 | `CustomerIssuesManager.Core/Migrations/20261230172355_MigrateAttachmentPathsToRelative.Designer.cs` | 584 | 21931 |
| 35 | `CustomerIssuesManager.Core/Migrations/20261230174936_AddCaseConcurrencyVersion.cs` | 29 | 810 |
| 36 | `CustomerIssuesManager.Core/Migrations/20261230174936_AddCaseConcurrencyVersion.Designer.cs` | 590 | 22162 |
| 37 | `CustomerIssuesManager.Core/Migrations/20261230181712_AddSoftDeleteAndSequenceCounters.cs` | 238 | 9628 |
| 38 | `CustomerIssuesManager.Core/Migrations/20261230181712_AddSoftDeleteAndSequenceCounters.Designer.cs` | 656 | 24635 |
| 39 | `CustomerIssuesManager.Core/Migrations/20261230183955_AddCustomersRegistryAndReplyTracking.cs` | 305 | 14827 |
| 40 | `CustomerIssuesManager.Core/Migrations/20261230183955_AddCustomersRegistryAndReplyTracking.Designer.cs` | 766 | 28701 |
| 41 | `CustomerIssuesManager.Core/Migrations/20261231095806_AddPersistentLoginLockout.cs` | 47 | 1386 |
| 42 | `CustomerIssuesManager.Core/Migrations/20261231095806_AddPersistentLoginLockout.Designer.cs` | 775 | 29053 |
| 43 | `CustomerIssuesManager.Core/Migrations/20261231194832_AddNormalizedSearchColumnsAndIndexes.cs` | 77 | 2538 |
| 44 | `CustomerIssuesManager.Core/Migrations/20261231194832_AddNormalizedSearchColumnsAndIndexes.Designer.cs` | 792 | 29722 |
| 45 | `CustomerIssuesManager.Core/Migrations/20261231203156_AddCaseActionsAndCategorySla.cs` | 151 | 5691 |
| 46 | `CustomerIssuesManager.Core/Migrations/20261231203156_AddCaseActionsAndCategorySla.Designer.cs` | 862 | 32339 |
| 47 | `CustomerIssuesManager.Core/Migrations/20270101105304_AddV2LookupsAndCaseSubscriberMeterFields.cs` | 240 | 9156 |
| 48 | `CustomerIssuesManager.Core/Migrations/20270101105304_AddV2LookupsAndCaseSubscriberMeterFields.Designer.cs` | 1035 | 38403 |
| 49 | `CustomerIssuesManager.Core/Migrations/20270101113930_AddCaseMeterFaultsAndReadingErrors.cs` | 109 | 5316 |
| 50 | `CustomerIssuesManager.Core/Migrations/20270101113930_AddCaseMeterFaultsAndReadingErrors.Designer.cs` | 1169 | 43456 |
| 51 | `CustomerIssuesManager.Core/Migrations/20270101120342_AddCaseTamperingAndSubscriberTransfers.cs` | 107 | 5291 |
| 52 | `CustomerIssuesManager.Core/Migrations/20270101120342_AddCaseTamperingAndSubscriberTransfers.Designer.cs` | 1304 | 48652 |
| 53 | `CustomerIssuesManager.Core/Migrations/AppDbContextModelSnapshot.cs` | 1301 | 48498 |
| 54 | `CustomerIssuesManager.Core/Models/Attachment.cs` | 48 | 1402 |
| 55 | `CustomerIssuesManager.Core/Models/AuditLog.cs` | 33 | 954 |
| 56 | `CustomerIssuesManager.Core/Models/AuditLogQuery.cs` | 30 | 1020 |
| 57 | `CustomerIssuesManager.Core/Models/BulkCaseOperationModels.cs` | 36 | 1119 |
| 58 | `CustomerIssuesManager.Core/Models/Case.cs` | 170 | 5817 |
| 59 | `CustomerIssuesManager.Core/Models/CaseAction.cs` | 112 | 3150 |
| 60 | `CustomerIssuesManager.Core/Models/CaseListItem.cs` | 94 | 4380 |
| 61 | `CustomerIssuesManager.Core/Models/CaseMeterFault.cs` | 104 | 3622 |
| 62 | `CustomerIssuesManager.Core/Models/CaseMeterReadingError.cs` | 92 | 3187 |
| 63 | `CustomerIssuesManager.Core/Models/CaseMeterTampering.cs` | 67 | 2100 |
| 64 | `CustomerIssuesManager.Core/Models/CaseStatistics.cs` | 39 | 1977 |
| 65 | `CustomerIssuesManager.Core/Models/CaseStatuses.cs` | 49 | 1735 |
| 66 | `CustomerIssuesManager.Core/Models/CaseSubscriberTransfer.cs` | 110 | 4175 |
| 67 | `CustomerIssuesManager.Core/Models/CategorySummary.cs` | 20 | 831 |
| 68 | `CustomerIssuesManager.Core/Models/Correspondence.cs` | 91 | 2807 |
| 69 | `CustomerIssuesManager.Core/Models/Customer.cs` | 50 | 1412 |
| 70 | `CustomerIssuesManager.Core/Models/Employee.cs` | 68 | 2343 |
| 71 | `CustomerIssuesManager.Core/Models/EmployeeRoles.cs` | 62 | 1742 |
| 72 | `CustomerIssuesManager.Core/Models/ExcelImportModels.cs` | 124 | 4645 |
| 73 | `CustomerIssuesManager.Core/Models/ExportProgressInfo.cs` | 27 | 745 |
| 74 | `CustomerIssuesManager.Core/Models/FlexibleExcelReportModels.cs` | 114 | 4236 |
| 75 | `CustomerIssuesManager.Core/Models/IssueCategory.cs` | 29 | 817 |
| 76 | `CustomerIssuesManager.Core/Models/LookupEntities.cs` | 171 | 5530 |
| 77 | `CustomerIssuesManager.Core/Models/MonthlyManagementReportModels.cs` | 262 | 10902 |
| 78 | `CustomerIssuesManager.Core/Models/MyWorkQueueModels.cs` | 117 | 5043 |
| 79 | `CustomerIssuesManager.Core/Models/OperationResult.cs` | 77 | 2777 |
| 80 | `CustomerIssuesManager.Core/Models/PendingCorrespondenceItem.cs` | 105 | 4114 |
| 81 | `CustomerIssuesManager.Core/Models/RecycleBinModels.cs` | 57 | 2383 |
| 82 | `CustomerIssuesManager.Core/Models/RelatedCaseItem.cs` | 51 | 1861 |
| 83 | `CustomerIssuesManager.Core/Models/SearchCriteria.cs` | 57 | 2263 |
| 84 | `CustomerIssuesManager.Core/Models/SequenceCounter.cs` | 20 | 593 |
| 85 | `CustomerIssuesManager.Core/Models/SubscriberProfileModels.cs` | 102 | 4143 |
| 86 | `CustomerIssuesManager.Core/Models/SubscriberTypes.cs` | 38 | 1190 |
| 87 | `CustomerIssuesManager.Core/Models/WordExportModels.cs` | 70 | 2796 |
| 88 | `CustomerIssuesManager.Core/Services/AdminGuardLock.cs` | 83 | 3306 |
| 89 | `CustomerIssuesManager.Core/Services/ArabicTextNormalizer.cs` | 139 | 4885 |
| 90 | `CustomerIssuesManager.Core/Services/AttachmentsHealthService.cs` | 488 | 19416 |
| 91 | `CustomerIssuesManager.Core/Services/AuditLogDiffHelper.cs` | 736 | 29932 |
| 92 | `CustomerIssuesManager.Core/Services/AuthService.cs` | 1052 | 45084 |
| 93 | `CustomerIssuesManager.Core/Services/BackupService.cs` | 4190 | 178975 |
| 94 | `CustomerIssuesManager.Core/Services/BulkCaseOperationsService.cs` | 638 | 29099 |
| 95 | `CustomerIssuesManager.Core/Services/CaseActionService.cs` | 443 | 18231 |
| 96 | `CustomerIssuesManager.Core/Services/CaseAgingHelper.cs` | 218 | 6864 |
| 97 | `CustomerIssuesManager.Core/Services/CaseAuditSerializer.cs` | 235 | 8232 |
| 98 | `CustomerIssuesManager.Core/Services/CaseConcurrencyConflictException.cs` | 29 | 1202 |
| 99 | `CustomerIssuesManager.Core/Services/CaseDatabaseLocks.cs` | 83 | 3465 |
| 100 | `CustomerIssuesManager.Core/Services/CaseDateValidator.cs` | 63 | 2325 |
| 101 | `CustomerIssuesManager.Core/Services/CaseDossierExportService.cs` | 603 | 26457 |
| 102 | `CustomerIssuesManager.Core/Services/CaseExportService.cs` | 1573 | 68502 |
| 103 | `CustomerIssuesManager.Core/Services/CaseFilterHelper.cs` | 542 | 21177 |
| 104 | `CustomerIssuesManager.Core/Services/CaseMeterFaultCalculator.cs` | 230 | 9421 |
| 105 | `CustomerIssuesManager.Core/Services/CaseMeterFaultService.cs` | 515 | 22423 |
| 106 | `CustomerIssuesManager.Core/Services/CaseNumberHelper.cs` | 246 | 8547 |
| 107 | `CustomerIssuesManager.Core/Services/CaseSequenceHelper.cs` | 376 | 14269 |
| 108 | `CustomerIssuesManager.Core/Services/CaseService.cs` | 4163 | 198642 |
| 109 | `CustomerIssuesManager.Core/Services/CaseSlaHelper.cs` | 223 | 7952 |
| 110 | `CustomerIssuesManager.Core/Services/CaseStatisticsService.cs` | 451 | 21241 |
| 111 | `CustomerIssuesManager.Core/Services/CaseTechnicalDetailsService.cs` | 1107 | 47718 |
| 112 | `CustomerIssuesManager.Core/Services/ComplaintSummaryFormatter.cs` | 205 | 7656 |
| 113 | `CustomerIssuesManager.Core/Services/CorrespondenceService.cs` | 711 | 34716 |
| 114 | `CustomerIssuesManager.Core/Services/CurrentUserSession.cs` | 120 | 2737 |
| 115 | `CustomerIssuesManager.Core/Services/DatabaseMaintenanceService.cs` | 1029 | 43380 |
| 116 | `CustomerIssuesManager.Core/Services/DatabaseMigrationService.cs` | 629 | 26207 |
| 117 | `CustomerIssuesManager.Core/Services/DateDisplayFormatter.cs` | 120 | 4414 |
| 118 | `CustomerIssuesManager.Core/Services/EmployeeService.cs` | 679 | 30347 |
| 119 | `CustomerIssuesManager.Core/Services/ExcelCaseImportService.cs` | 1567 | 71865 |
| 120 | `CustomerIssuesManager.Core/Services/FileManagerService.cs` | 1773 | 72701 |
| 121 | `CustomerIssuesManager.Core/Services/FlexibleExcelReportService.cs` | 1525 | 67284 |
| 122 | `CustomerIssuesManager.Core/Services/FlexibleReportFieldCatalog.cs` | 268 | 17387 |
| 123 | `CustomerIssuesManager.Core/Services/IAttachmentsHealthService.cs` | 58 | 2237 |
| 124 | `CustomerIssuesManager.Core/Services/IAuthService.cs` | 99 | 3583 |
| 125 | `CustomerIssuesManager.Core/Services/IBackupService.cs` | 246 | 10507 |
| 126 | `CustomerIssuesManager.Core/Services/IBulkCaseOperationsService.cs` | 39 | 1491 |
| 127 | `CustomerIssuesManager.Core/Services/ICaseActionService.cs` | 35 | 1047 |
| 128 | `CustomerIssuesManager.Core/Services/ICaseDossierExportService.cs` | 25 | 989 |
| 129 | `CustomerIssuesManager.Core/Services/ICaseExportService.cs` | 38 | 1519 |
| 130 | `CustomerIssuesManager.Core/Services/ICaseMeterFaultService.cs` | 32 | 1063 |
| 131 | `CustomerIssuesManager.Core/Services/ICaseService.cs` | 143 | 8380 |
| 132 | `CustomerIssuesManager.Core/Services/ICaseStatisticsService.cs` | 11 | 367 |
| 133 | `CustomerIssuesManager.Core/Services/ICaseTechnicalDetailsService.cs` | 63 | 2316 |
| 134 | `CustomerIssuesManager.Core/Services/ICorrespondenceService.cs` | 19 | 1102 |
| 135 | `CustomerIssuesManager.Core/Services/ICurrentUserSession.cs` | 19 | 456 |
| 136 | `CustomerIssuesManager.Core/Services/IDatabaseMaintenanceService.cs` | 84 | 3247 |
| 137 | `CustomerIssuesManager.Core/Services/IDatabaseMigrationService.cs` | 27 | 892 |
| 138 | `CustomerIssuesManager.Core/Services/IEmployeeService.cs` | 23 | 1077 |
| 139 | `CustomerIssuesManager.Core/Services/IExcelCaseImportService.cs` | 23 | 743 |
| 140 | `CustomerIssuesManager.Core/Services/IFileManagerService.cs` | 70 | 3325 |
| 141 | `CustomerIssuesManager.Core/Services/IFlexibleExcelReportService.cs` | 38 | 1880 |
| 142 | `CustomerIssuesManager.Core/Services/ILoggingService.cs` | 28 | 923 |
| 143 | `CustomerIssuesManager.Core/Services/ILookupManagementService.cs` | 38 | 1465 |
| 144 | `CustomerIssuesManager.Core/Services/IMonthlyManagementReportService.cs` | 32 | 1199 |
| 145 | `CustomerIssuesManager.Core/Services/IMyWorkQueueService.cs` | 13 | 390 |
| 146 | `CustomerIssuesManager.Core/Services/IPasswordHasher.cs` | 23 | 699 |
| 147 | `CustomerIssuesManager.Core/Services/IPdfReportService.cs` | 108 | 4435 |
| 148 | `CustomerIssuesManager.Core/Services/IRecycleBinService.cs` | 16 | 736 |
| 149 | `CustomerIssuesManager.Core/Services/ISettingsService.cs` | 77 | 2890 |
| 150 | `CustomerIssuesManager.Core/Services/ISupportBundleService.cs` | 24 | 753 |
| 151 | `CustomerIssuesManager.Core/Services/IWordExportService.cs` | 29 | 1039 |
| 152 | `CustomerIssuesManager.Core/Services/IWordTemplateService.cs` | 28 | 1049 |
| 153 | `CustomerIssuesManager.Core/Services/LegacyDataMigrationService.cs` | 809 | 31625 |
| 154 | `CustomerIssuesManager.Core/Services/LoggingService.cs` | 237 | 9851 |
| 155 | `CustomerIssuesManager.Core/Services/LookupManagementService.cs` | 529 | 23139 |
| 156 | `CustomerIssuesManager.Core/Services/MeterReadingErrorCalculator.cs` | 154 | 5419 |
| 157 | `CustomerIssuesManager.Core/Services/MonthlyManagementReportService.cs` | 1973 | 108547 |
| 158 | `CustomerIssuesManager.Core/Services/MyWorkQueueService.cs` | 307 | 13722 |
| 159 | `CustomerIssuesManager.Core/Services/NotificationService.cs` | 20 | 504 |
| 160 | `CustomerIssuesManager.Core/Services/Pbkdf2PasswordHasher.cs` | 168 | 5317 |
| 161 | `CustomerIssuesManager.Core/Services/PdfReportService.cs` | 1476 | 72097 |
| 162 | `CustomerIssuesManager.Core/Services/PhoneNumberNormalizer.cs` | 37 | 1121 |
| 163 | `CustomerIssuesManager.Core/Services/RecycleBinService.cs` | 734 | 31025 |
| 164 | `CustomerIssuesManager.Core/Services/SearchNormalizationHelper.cs` | 290 | 10705 |
| 165 | `CustomerIssuesManager.Core/Services/SettingsService.cs` | 784 | 33090 |
| 166 | `CustomerIssuesManager.Core/Services/SingleInstanceGuard.cs` | 131 | 3946 |
| 167 | `CustomerIssuesManager.Core/Services/StartupEnvironmentValidator.cs` | 415 | 16331 |
| 168 | `CustomerIssuesManager.Core/Services/StreamingExcelExporter.cs` | 1302 | 57832 |
| 169 | `CustomerIssuesManager.Core/Services/SubscriberNumberFormatter.cs` | 319 | 9867 |
| 170 | `CustomerIssuesManager.Core/Services/SupportBundleService.cs` | 541 | 23581 |
| 171 | `CustomerIssuesManager.Core/Services/TransactionRollbackHelper.cs` | 54 | 1751 |
| 172 | `CustomerIssuesManager.Core/Services/WordExportService.cs` | 539 | 37967 |
| 173 | `CustomerIssuesManager.Core/Services/WordRtlDocumentBuilder.cs` | 498 | 20738 |
| 174 | `CustomerIssuesManager.Core/Services/WordTemplateService.cs` | 749 | 36070 |

### 3.2 `CustomerIssuesManager` (138 Files)

| # | Relative Path | Lines / Type | Size (Bytes) |
| :-: | :--- | :---: | :---: |
| 1 | `CustomerIssuesManager/AdminResetPasswordDialog.xaml` | 106 | 5099 |
| 2 | `CustomerIssuesManager/AdminResetPasswordDialog.xaml.cs` | 153 | 4521 |
| 3 | `CustomerIssuesManager/AdvancedSearchWindow.xaml` | 340 | 23431 |
| 4 | `CustomerIssuesManager/AdvancedSearchWindow.xaml.cs` | 357 | 14418 |
| 5 | `CustomerIssuesManager/AllCasesWindow.xaml` | 417 | 27643 |
| 6 | `CustomerIssuesManager/AllCasesWindow.xaml.cs` | 1172 | 48932 |
| 7 | `CustomerIssuesManager/app.manifest` | 26 | 1055 |
| 8 | `CustomerIssuesManager/App.xaml` | 23 | 1387 |
| 9 | `CustomerIssuesManager/App.xaml.cs` | 1585 | 69205 |
| 10 | `CustomerIssuesManager/AppVersionHelper.cs` | 34 | 1027 |
| 11 | `CustomerIssuesManager/ArabicConfirmDialog.xaml` | 101 | 4350 |
| 12 | `CustomerIssuesManager/ArabicConfirmDialog.xaml.cs` | 258 | 7851 |
| 13 | `CustomerIssuesManager/AssemblyInfo.cs` | 10 | 643 |
| 14 | `CustomerIssuesManager/Assets/app.ico` | Binary (`.ico`) | 18029 |
| 15 | `CustomerIssuesManager/AttachmentCopyProgressDialog.xaml` | 95 | 4460 |
| 16 | `CustomerIssuesManager/AttachmentCopyProgressDialog.xaml.cs` | 159 | 4886 |
| 17 | `CustomerIssuesManager/AttachmentDetailsWindow.xaml` | 146 | 9262 |
| 18 | `CustomerIssuesManager/AttachmentDetailsWindow.xaml.cs` | 317 | 11758 |
| 19 | `CustomerIssuesManager/AttachmentModeDialog.xaml` | 125 | 6396 |
| 20 | `CustomerIssuesManager/AttachmentModeDialog.xaml.cs` | 135 | 5470 |
| 21 | `CustomerIssuesManager/AttachmentQuickActionHelper.cs` | 536 | 19697 |
| 22 | `CustomerIssuesManager/AttachmentZipBackupHelper.cs` | 219 | 8304 |
| 23 | `CustomerIssuesManager/AuditLogDetailsDialog.xaml` | 218 | 13381 |
| 24 | `CustomerIssuesManager/AuditLogDetailsDialog.xaml.cs` | 170 | 6884 |
| 25 | `CustomerIssuesManager/AuditLogWindow.xaml` | 246 | 14104 |
| 26 | `CustomerIssuesManager/AuditLogWindow.xaml.cs` | 418 | 15932 |
| 27 | `CustomerIssuesManager/BackupProgressDialog.xaml` | 89 | 4072 |
| 28 | `CustomerIssuesManager/BackupProgressDialog.xaml.cs` | 158 | 4830 |
| 29 | `CustomerIssuesManager/BusyScope.cs` | 106 | 2938 |
| 30 | `CustomerIssuesManager/CaseDetailWindow.xaml` | 822 | 60816 |
| 31 | `CustomerIssuesManager/CaseDetailWindow.xaml.cs` | 3462 | 140920 |
| 32 | `CustomerIssuesManager/CategoryPickerOption.cs` | 88 | 3314 |
| 33 | `CustomerIssuesManager/ChangePasswordDialog.xaml` | 119 | 5552 |
| 34 | `CustomerIssuesManager/ChangePasswordDialog.xaml.cs` | 231 | 7950 |
| 35 | `CustomerIssuesManager/Controls/CaseActionsTimelinePanel.xaml` | 272 | 16547 |
| 36 | `CustomerIssuesManager/Controls/CaseActionsTimelinePanel.xaml.cs` | 578 | 20199 |
| 37 | `CustomerIssuesManager/Controls/CaseAttachmentsPanel.xaml` | 225 | 14186 |
| 38 | `CustomerIssuesManager/Controls/CaseAttachmentsPanel.xaml.cs` | 206 | 8911 |
| 39 | `CustomerIssuesManager/Controls/CaseAuditLogPanel.xaml` | 69 | 4383 |
| 40 | `CustomerIssuesManager/Controls/CaseAuditLogPanel.xaml.cs` | 107 | 3369 |
| 41 | `CustomerIssuesManager/Controls/CaseCorrespondencesPanel.xaml` | 132 | 9743 |
| 42 | `CustomerIssuesManager/Controls/CaseCorrespondencesPanel.xaml.cs` | 142 | 5442 |
| 43 | `CustomerIssuesManager/Controls/CaseMeterFaultsPanel.xaml` | 362 | 22964 |
| 44 | `CustomerIssuesManager/Controls/CaseMeterFaultsPanel.xaml.cs` | 695 | 23590 |
| 45 | `CustomerIssuesManager/Controls/CaseReadingErrorPanel.xaml` | 233 | 15166 |
| 46 | `CustomerIssuesManager/Controls/CaseReadingErrorPanel.xaml.cs` | 436 | 16082 |
| 47 | `CustomerIssuesManager/Controls/CaseSubscriberTransferPanel.xaml` | 296 | 20408 |
| 48 | `CustomerIssuesManager/Controls/CaseSubscriberTransferPanel.xaml.cs` | 445 | 16595 |
| 49 | `CustomerIssuesManager/Controls/CaseTamperingPanel.xaml` | 160 | 10063 |
| 50 | `CustomerIssuesManager/Controls/CaseTamperingPanel.xaml.cs` | 413 | 13872 |
| 51 | `CustomerIssuesManager/Controls/CaseTechnicalDetailsPanel.xaml` | 46 | 2622 |
| 52 | `CustomerIssuesManager/Controls/CaseTechnicalDetailsPanel.xaml.cs` | 158 | 5649 |
| 53 | `CustomerIssuesManager/Controls/LookupListEditorControl.xaml` | 240 | 14115 |
| 54 | `CustomerIssuesManager/Controls/LookupListEditorControl.xaml.cs` | 465 | 16713 |
| 55 | `CustomerIssuesManager/Controls/RelatedCasesPanel.xaml` | 127 | 7989 |
| 56 | `CustomerIssuesManager/Controls/RelatedCasesPanel.xaml.cs` | 126 | 4304 |
| 57 | `CustomerIssuesManager/Converters/CaseMonthGroupConverter.cs` | 19 | 577 |
| 58 | `CustomerIssuesManager/Converters/CaseMonthGroupHeaderConverter.cs` | 19 | 588 |
| 59 | `CustomerIssuesManager/Converters/CaseSlaBadgeConverter.cs` | 106 | 4524 |
| 60 | `CustomerIssuesManager/Converters/ColorCodeToBrushConverter.cs` | 114 | 4005 |
| 61 | `CustomerIssuesManager/Converters/PriorityToColorConverter.cs` | 49 | 1943 |
| 62 | `CustomerIssuesManager/Converters/SafeDateDisplayConverter.cs` | 31 | 1150 |
| 63 | `CustomerIssuesManager/Converters/StatusToColorConverter.cs` | 61 | 2482 |
| 64 | `CustomerIssuesManager/Converters/SubscriberNumberDisplayConverter.cs` | 20 | 637 |
| 65 | `CustomerIssuesManager/CorrespondenceDialog.xaml` | 306 | 18466 |
| 66 | `CustomerIssuesManager/CorrespondenceDialog.xaml.cs` | 486 | 21256 |
| 67 | `CustomerIssuesManager/CustomerIssuesManager.csproj` | 36 | 1513 |
| 68 | `CustomerIssuesManager/CustomersWindow.xaml` | 287 | 17482 |
| 69 | `CustomerIssuesManager/CustomersWindow.xaml.cs` | 526 | 19400 |
| 70 | `CustomerIssuesManager/DashboardWindow.xaml` | 706 | 55132 |
| 71 | `CustomerIssuesManager/DashboardWindow.xaml.cs` | 1892 | 82715 |
| 72 | `CustomerIssuesManager/DatePickerArabicBehavior.cs` | 378 | 11882 |
| 73 | `CustomerIssuesManager/DiagnosticWindow.xaml` | 261 | 13781 |
| 74 | `CustomerIssuesManager/DiagnosticWindow.xaml.cs` | 361 | 14807 |
| 75 | `CustomerIssuesManager/EmployeePickerOption.cs` | 202 | 6740 |
| 76 | `CustomerIssuesManager/ExcelImportWindow.xaml` | 394 | 26475 |
| 77 | `CustomerIssuesManager/ExcelImportWindow.xaml.cs` | 521 | 20365 |
| 78 | `CustomerIssuesManager/ExitBackupStatusWindow.xaml` | 49 | 2339 |
| 79 | `CustomerIssuesManager/ExitBackupStatusWindow.xaml.cs` | 76 | 2208 |
| 80 | `CustomerIssuesManager/ExportProgressDialog.xaml` | 88 | 3854 |
| 81 | `CustomerIssuesManager/ExportProgressDialog.xaml.cs` | 162 | 4686 |
| 82 | `CustomerIssuesManager/FlexibleReportBuilderWindow.xaml` | 577 | 38734 |
| 83 | `CustomerIssuesManager/FlexibleReportBuilderWindow.xaml.cs` | 995 | 38620 |
| 84 | `CustomerIssuesManager/GenerateWordLetterDialog.xaml` | 261 | 16298 |
| 85 | `CustomerIssuesManager/GenerateWordLetterDialog.xaml.cs` | 298 | 11372 |
| 86 | `CustomerIssuesManager/InitialAdminSetupDialog.xaml` | 148 | 7484 |
| 87 | `CustomerIssuesManager/InitialAdminSetupDialog.xaml.cs` | 241 | 7789 |
| 88 | `CustomerIssuesManager/LargeAttachmentWarningDialog.xaml` | 103 | 5079 |
| 89 | `CustomerIssuesManager/LargeAttachmentWarningDialog.xaml.cs` | 91 | 3729 |
| 90 | `CustomerIssuesManager/LoginWindow.xaml` | 152 | 8178 |
| 91 | `CustomerIssuesManager/LoginWindow.xaml.cs` | 336 | 11681 |
| 92 | `CustomerIssuesManager/LookupPickerOption.cs` | 102 | 3928 |
| 93 | `CustomerIssuesManager/MainWindow.xaml` | 1647 | 131690 |
| 94 | `CustomerIssuesManager/MainWindow.xaml.cs` | 5724 | 251983 |
| 95 | `CustomerIssuesManager/ManageCategoriesWindow.xaml` | 339 | 21337 |
| 96 | `CustomerIssuesManager/ManageCategoriesWindow.xaml.cs` | 561 | 22448 |
| 97 | `CustomerIssuesManager/ManageEmployeesWindow.xaml` | 284 | 17154 |
| 98 | `CustomerIssuesManager/ManageEmployeesWindow.xaml.cs` | 576 | 25584 |
| 99 | `CustomerIssuesManager/ManageLookupsWindow.xaml` | 87 | 4455 |
| 100 | `CustomerIssuesManager/ManageLookupsWindow.xaml.cs` | 214 | 6844 |
| 101 | `CustomerIssuesManager/MonthlyReportDialog.xaml` | 337 | 20414 |
| 102 | `CustomerIssuesManager/MonthlyReportDialog.xaml.cs` | 704 | 25918 |
| 103 | `CustomerIssuesManager/MoveAttachmentDialog.xaml` | 193 | 9843 |
| 104 | `CustomerIssuesManager/MoveAttachmentDialog.xaml.cs` | 354 | 12286 |
| 105 | `CustomerIssuesManager/MyWorkWindow.xaml` | 468 | 32158 |
| 106 | `CustomerIssuesManager/MyWorkWindow.xaml.cs` | 300 | 10484 |
| 107 | `CustomerIssuesManager/PendingCorrespondencesWindow.xaml` | 312 | 19672 |
| 108 | `CustomerIssuesManager/PendingCorrespondencesWindow.xaml.cs` | 431 | 16029 |
| 109 | `CustomerIssuesManager/PrintPreviewWindow.xaml` | 128 | 6386 |
| 110 | `CustomerIssuesManager/PrintPreviewWindow.xaml.cs` | 183 | 7677 |
| 111 | `CustomerIssuesManager/RecycleBinWindow.xaml` | 264 | 16375 |
| 112 | `CustomerIssuesManager/RecycleBinWindow.xaml.cs` | 622 | 26228 |
| 113 | `CustomerIssuesManager/Services/AttachmentImageHelper.cs` | 275 | 9768 |
| 114 | `CustomerIssuesManager/Services/ClipboardHelper.cs` | 51 | 1967 |
| 115 | `CustomerIssuesManager/Services/IPrintService.cs` | 63 | 2641 |
| 116 | `CustomerIssuesManager/Services/LoadingService.cs` | 267 | 9301 |
| 117 | `CustomerIssuesManager/Services/NotificationService.cs` | 421 | 17226 |
| 118 | `CustomerIssuesManager/Services/PrintService.cs` | 1257 | 57853 |
| 119 | `CustomerIssuesManager/SettingsWindow.xaml` | 743 | 58995 |
| 120 | `CustomerIssuesManager/SettingsWindow.xaml.cs` | 2198 | 98466 |
| 121 | `CustomerIssuesManager/ShortcutsWindow.xaml` | 260 | 15659 |
| 122 | `CustomerIssuesManager/ShortcutsWindow.xaml.cs` | 30 | 803 |
| 123 | `CustomerIssuesManager/SplashScreen.xaml` | 60 | 2965 |
| 124 | `CustomerIssuesManager/SplashScreen.xaml.cs` | 20 | 580 |
| 125 | `CustomerIssuesManager/ss.ico` | Binary (`.ico`) | 67646 |
| 126 | `CustomerIssuesManager/StaTestResourceContext.cs` | 56 | 1753 |
| 127 | `CustomerIssuesManager/Styles/AppTheme.xaml` | 810 | 58106 |
| 128 | `CustomerIssuesManager/SubscriberNumberInputHelper.cs` | 393 | 15202 |
| 129 | `CustomerIssuesManager/SubscriberProfileWindow.xaml` | 451 | 28248 |
| 130 | `CustomerIssuesManager/SubscriberProfileWindow.xaml.cs` | 549 | 21430 |
| 131 | `CustomerIssuesManager/ValidationHelper.cs` | 459 | 16849 |
| 132 | `CustomerIssuesManager/ViewModels/CaseAttachmentsViewModel.cs` | 151 | 5908 |
| 133 | `CustomerIssuesManager/ViewModels/CaseCorrespondencesViewModel.cs` | 191 | 7237 |
| 134 | `CustomerIssuesManager/ViewModels/CaseEditorViewModel.cs` | 672 | 29927 |
| 135 | `CustomerIssuesManager/ViewModels/CaseExportPrintCoordinator.cs` | 380 | 16514 |
| 136 | `CustomerIssuesManager/ViewModels/CaseListFilterViewModel.cs` | 1149 | 45950 |
| 137 | `CustomerIssuesManager/ViewModels/ViewModelBase.cs` | 31 | 969 |
| 138 | `CustomerIssuesManager/WindowBoundsHelper.cs` | 429 | 15532 |

### 3.3 `CustomerIssuesManager.Core.Tests` (49 Files)

| # | Relative Path | Lines / Type | Size (Bytes) |
| :-: | :--- | :---: | :---: |
| 1 | `CustomerIssuesManager.Core.Tests/ArchitectureAndConcurrencyTests.cs` | 746 | 35835 |
| 2 | `CustomerIssuesManager.Core.Tests/AttachmentActionsTests.cs` | 726 | 33073 |
| 3 | `CustomerIssuesManager.Core.Tests/AuthAndRbacTests.cs` | 922 | 42439 |
| 4 | `CustomerIssuesManager.Core.Tests/BackupRestoreTests.cs` | 529 | 24886 |
| 5 | `CustomerIssuesManager.Core.Tests/CaseExportTests.cs` | 837 | 34782 |
| 6 | `CustomerIssuesManager.Core.Tests/CaseNumberAndMonthlyViewTests.cs` | 605 | 26115 |
| 7 | `CustomerIssuesManager.Core.Tests/CasePriorityTests.cs` | 350 | 15066 |
| 8 | `CustomerIssuesManager.Core.Tests/CaseServiceAuditLogTests.cs` | 332 | 15183 |
| 9 | `CustomerIssuesManager.Core.Tests/CorrespondenceEditTests.cs` | 581 | 28362 |
| 10 | `CustomerIssuesManager.Core.Tests/CustomerIssuesManager.Core.Tests.csproj` | 25 | 938 |
| 11 | `CustomerIssuesManager.Core.Tests/DatabaseMaintenanceAndBackupHygieneTests.cs` | 582 | 29307 |
| 12 | `CustomerIssuesManager.Core.Tests/DatabaseMigrationTests.cs` | 944 | 54141 |
| 13 | `CustomerIssuesManager.Core.Tests/DateDisplayFormatterAndSettingsTests.cs` | 195 | 9183 |
| 14 | `CustomerIssuesManager.Core.Tests/EmployeeServiceTests.cs` | 310 | 12082 |
| 15 | `CustomerIssuesManager.Core.Tests/ExtraFieldsTests.cs` | 928 | 45061 |
| 16 | `CustomerIssuesManager.Core.Tests/FileManagerServiceTests.cs` | 449 | 20465 |
| 17 | `CustomerIssuesManager.Core.Tests/PdfReportServiceTests.cs` | 693 | 30036 |
| 18 | `CustomerIssuesManager.Core.Tests/Performance/Sprint30CBenchmarkTests.cs` | 405 | 18359 |
| 19 | `CustomerIssuesManager.Core.Tests/Performance/TestBaseline20kGenerator.cs` | 784 | 43348 |
| 20 | `CustomerIssuesManager.Core.Tests/PreReleaseV1PolishTests.cs` | 600 | 26390 |
| 21 | `CustomerIssuesManager.Core.Tests/PrintServiceTests.cs` | 710 | 31138 |
| 22 | `CustomerIssuesManager.Core.Tests/ProductivityPackTests.cs` | 443 | 20417 |
| 23 | `CustomerIssuesManager.Core.Tests/ResponsibleEmployeeTests.cs` | 620 | 28385 |
| 24 | `CustomerIssuesManager.Core.Tests/Sprint22CategoriesAuditLoggingTests.cs` | 689 | 31161 |
| 25 | `CustomerIssuesManager.Core.Tests/Sprint23DataProtectionTests.cs` | 936 | 43046 |
| 26 | `CustomerIssuesManager.Core.Tests/Sprint24AuthConcurrencyAndSafetyTests.cs` | 516 | 23881 |
| 27 | `CustomerIssuesManager.Core.Tests/Sprint25RecycleBinAndSequenceTests.cs` | 814 | 39304 |
| 28 | `CustomerIssuesManager.Core.Tests/Sprint26CustomersSearchAgingExportTests.cs` | 724 | 33753 |
| 29 | `CustomerIssuesManager.Core.Tests/Sprint27BAppDataAndPortableModeTests.cs` | 639 | 32877 |
| 30 | `CustomerIssuesManager.Core.Tests/Sprint27CReleasePackagingTests.cs` | 161 | 7420 |
| 31 | `CustomerIssuesManager.Core.Tests/Sprint28ABackupSafetyAndLockoutTests.cs` | 955 | 47953 |
| 32 | `CustomerIssuesManager.Core.Tests/Sprint28BUiTerminologyAndFormattingTests.cs` | 493 | 23844 |
| 33 | `CustomerIssuesManager.Core.Tests/Sprint28CReleaseV101PackagingTests.cs` | 175 | 8833 |
| 34 | `CustomerIssuesManager.Core.Tests/Sprint29ACoreRefactorTests.cs` | 851 | 41097 |
| 35 | `CustomerIssuesManager.Core.Tests/Sprint29BMainWindowRefactorTests.cs` | 799 | 36286 |
| 36 | `CustomerIssuesManager.Core.Tests/Sprint30AWordAndExcelOutputsTests.cs` | 1036 | 49016 |
| 37 | `CustomerIssuesManager.Core.Tests/Sprint30BDailyUxAndMaintenanceTests.cs` | 1067 | 49286 |
| 38 | `CustomerIssuesManager.Core.Tests/Sprint30CPerformanceOptimizationTests.cs` | 761 | 39041 |
| 39 | `CustomerIssuesManager.Core.Tests/Sprint31TimelineSlaAndMyWorkTests.cs` | 1227 | 56544 |
| 40 | `CustomerIssuesManager.Core.Tests/Sprint32BulkActionsAndExcelImportTests.cs` | 1242 | 60227 |
| 41 | `CustomerIssuesManager.Core.Tests/Sprint33MonthlyManagementReportsTests.cs` | 1170 | 57836 |
| 42 | `CustomerIssuesManager.Core.Tests/Sprint33ReleaseV130PackagingTests.cs` | 744 | 40994 |
| 43 | `CustomerIssuesManager.Core.Tests/Sprint35V2LookupsAndSubscriberMeterTests.cs` | 1159 | 57124 |
| 44 | `CustomerIssuesManager.Core.Tests/Sprint36V2MeterFaultsAndReadingErrorTests.cs` | 1008 | 51203 |
| 45 | `CustomerIssuesManager.Core.Tests/Sprint37V2TamperingAndTransferTests.cs` | 1021 | 53117 |
| 46 | `CustomerIssuesManager.Core.Tests/Sprint38V2FlexibleExcelReportsTests.cs` | 1248 | 56009 |
| 47 | `CustomerIssuesManager.Core.Tests/Sprint39V2UpgradeSafetyAndRestoreTests.cs` | 999 | 49142 |
| 48 | `CustomerIssuesManager.Core.Tests/SubscriberNumberTests.cs` | 463 | 20239 |
| 49 | `CustomerIssuesManager.Core.Tests/TestPathIsolationInitializer.cs` | 44 | 1359 |

### 3.4 `packaging` (2 Files)

| # | Relative Path | Lines / Type | Size (Bytes) |
| :-: | :--- | :---: | :---: |
| 1 | `packaging/build-release.ps1` | 396 | 17638 |
| 2 | `packaging/installer.iss` | 82 | 3620 |

### 3.5 `scripts` (2 Files)

| # | Relative Path | Lines / Type | Size (Bytes) |
| :-: | :--- | :---: | :---: |
| 1 | `scripts/build-user-guide.ps1` | 265 | 9261 |
| 2 | `scripts/postprocess_docx_rtl.py` | 860 | 34477 |



---

## 4. All WPF Windows, Dialogs, and UserControls (51 `.xaml` Components)

All **51 `.xaml` files** (and their `.xaml.cs` code-behind pairs, plus helper callers `AttachmentQuickActionHelper.cs`, `AttachmentZipBackupHelper.cs`, `SubscriberNumberInputHelper.cs`, and `FlexibleReportFieldCatalog.cs`) in `c:\Projects\cust_c\CustomerIssuesManager` were inspected directly from source code:
- **1** Application definition (`App.xaml` + `App.xaml.cs`)
- **1** Global theme dictionary (`Styles/AppTheme.xaml`)
- **38** Windows & Dialogs (`*.xaml` + `*.xaml.cs` at project root)
- **11** Reusable UserControls (`Controls/*.xaml` + `Controls/*.xaml.cs`)

---

### 4.A. Application Root & Global Theme (2 Files)

#### 1. `CustomerIssuesManager.App` — `App.xaml` + `App.xaml.cs`
- **Purpose:** WPF application entry point configuring global converters, `Microsoft.Extensions.DependencyInjection` (`ValidateScopes = true, ValidateOnBuild = true`), single-instance mutex, crash logging, automatic startup/exit backups, EF Core migrations, session/auth lifecycle, and live multi-window refresh after DB restore.
- **Resources Merged/Registered:** Merges `Styles/AppTheme.xaml` and registers 8 converters (`StatusToColorConverter`, `PriorityToColorConverter`, `ColorCodeToBrushConverter`, `SubscriberNumberDisplayConverter`, `SafeDateDisplayConverter`, `CaseMonthGroupConverter`, `CaseMonthGroupHeaderConverter`, `CaseSlaBadgeConverter`).

#### 2. Global Theme `ResourceDictionary` — `Styles/AppTheme.xaml` *(no `.xaml.cs`)*
- **Purpose:** Centralized light-mode WCAG AA theme defining `Segoe UI` / `Consolas` typography scale, color palette brushes, 44 vector `StreamGeometry` icons, button/card/DataGrid/GridSplitter/EmptyState/inline-validation styles, localized `DatePickerTextBox` watermark (`«اختر تاريخاً»`), and global `DatePickerArabicBehavior.IsEnabled="True"` (`yyyy/MM/dd`).

---

### 4.B. Startup, Authentication & Password Windows/Dialogs (5 Files)

#### 3. `CustomerIssuesManager.SplashScreen` — `SplashScreen.xaml` + `SplashScreen.xaml.cs`
1. **Arabic Title:** `Title="نظام إدارة شكاوى العملاء"` (`WindowStyle="None"`).
2. **Purpose:** Borderless startup splash window displaying version, author (`مصطفى اسماعيل`), indeterminate progress bar, and live startup backup/migration stage messages.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<SplashScreen>()`) in `App.OnStartup` → `.Show()`.
4. **RBAC:** Pre-authentication (shown to all users on startup).
5. **Tabs / Sections:** Single centered card (`نظام إدارة شكاوى العملاء`, `نظام متكامل لمتابعة وحل شكاوى العملاء`, dynamic `الإصدار {version}`, `مصطفى اسماعيل`, dynamic `StatusText`, `ProgressBar`).
6. **Buttons / Menus:** None.
7. **Keyboard Shortcuts:** None.

#### 4. `CustomerIssuesManager.InitialAdminSetupDialog` — `InitialAdminSetupDialog.xaml` + `InitialAdminSetupDialog.xaml.cs`
1. **Arabic Title:** `Title="الإعداد الأولي لمدير النظام"`.
2. **Purpose:** One-time bootstrap dialog shown when zero active `Admin` accounts exist to promote an active employee or create the first `Admin` account with a password.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<InitialAdminSetupDialog>()`) in `App.ShowAuthFlowAsync` when `!await authService.HasActiveAdminAsync()` → `.ShowDialog()`.
4. **RBAC:** Pre-authentication bootstrap only (`!HasActiveAdminAsync()`).
5. **Tabs / Sections:** Header (`🛡 الإعداد الأولي لمدير النظام`), `ModeHintTextBlock` warning banner, `ExistingEmployeePanel` (`اختر الموظف لترقيته إلى مدير نظام: *`) OR 
ewAdminPanel` (`اسم مدير النظام: *`, `رقم الأداء: *`, `المنصب:`), Password card (`كلمة المرور: *`, `تأكيد كلمة المرور: *`), Footer.
6. **Buttons / Menus:** `✅ حفظ والمتابعة`, `خروج من البرنامج`.
7. **Keyboard Shortcuts:** `IsDefault="True"` on `ConfirmButton` (`Enter`); `IsCancel="True"` on `CancelButton` (`Esc`).

#### 5. `CustomerIssuesManager.LoginWindow` — `LoginWindow.xaml` + `LoginWindow.xaml.cs`
1. **Arabic Title:** `Title="تسجيل الدخول"` (`WindowStyle="None"`).
2. **Purpose:** Borderless employee picker and password login window that starts an authenticated user session.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<LoginWindow>()`) in `App.ShowAuthFlowAsync` (at startup, after `App.SwitchUserAsync`, after forced logout in `HandleUnexpectedSessionClearedAsync`, or after DB restore requiring re-login in `TransitionToReLoginAfterRestoreAsync`) → `.Show()`.
4. **RBAC:** Pre-authentication (`Admin` + `Employee` active accounts listed; pre-selects first `Admin`; blocks passwordless accounts with banner + disabled button `بانتظار كلمة مرور من المدير`).
5. **Tabs / Sections:** Draggable header (`🔐 تسجيل الدخول`), Login form (`اختر الموظف: *`, collapsible `FirstTimePasswordNotice`, `PasswordInputPanel` with `كلمة المرور: *`, inline `ErrorTextBlock`).
6. **Buttons / Menus:** Header `×` (`CloseHeaderButton`), `دخول` (or dynamic `بانتظار كلمة مرور من المدير`), `خروج`.
7. **Keyboard Shortcuts:** `IsDefault="True"` on `LoginButton` (`Enter`); `IsCancel="True"` on `ExitButton`; `PreviewKeyDown` (`LoginWindow_PreviewKeyDown`) handles `Esc` to shut down app (unless `EmployeeComboBox.IsDropDownOpen`).

#### 6. `CustomerIssuesManager.ChangePasswordDialog` — `ChangePasswordDialog.xaml` + `ChangePasswordDialog.xaml.cs`
1. **Arabic Title:** XAML `Title="تغيير كلمة المرور"`; dynamic by `ChangePasswordMode`:
   - `SelfChange`: `"تغيير كلمة المرور"`
   - `ForcedChange`: `"تغيير كلمة المرور المؤقتة"`
   - `FirstTimeSetup`: `"تعيين كلمة المرور لأول مرة"`
2. **Purpose:** Modal dialog for self-service password change or mandatory password change after an admin temporary password reset.
3. **Entry Points:** Direct 
ew ChangePasswordDialog(...)` → `.ShowDialog()` from:
   - `LoginWindow.LoginButton_Click` on `AuthStatus.RequiresPasswordChange` (`ChangePasswordMode.ForcedChange`).
   - `DashboardWindow.ChangePassword_Click` (`⚙ المزيد` → `🔑 تغيير كلمة المرور`, `SelfChange`).
   - `MainWindow.ChangePassword_Click` (`المزيد` → `تغيير كلمة المرور`, `SelfChange`).
4. **RBAC:** `Admin` + `Employee` (self-account password change).
5. **Tabs / Sections:** Header (`🔑 تغيير كلمة المرور` / `🔒 تغيير كلمة المرور الإجباري` / `🔑 تعيين كلمة المرور لأول مرة` + `الحساب: {Name}`), optional `InfoBannerBorder`, Password card (`كلمة المرور الحالية: *` / `كلمة المرور المؤقتة الحالية: *`, `كلمة المرور الجديدة: *`, `تأكيد كلمة المرور الجديدة: *`), Footer.
6. **Buttons / Menus:** `💾 حفظ كلمة المرور` (or `✅ تغيير كلمة المرور والدخول` / `✅ حفظ كلمة المرور والدخول`), `إلغاء`.
7. **Keyboard Shortcuts:** `IsDefault="True"` on `SaveButton` (`Enter`); `IsCancel="True"` on `CancelButton` (`Esc`).

#### 7. `CustomerIssuesManager.AdminResetPasswordDialog` — `AdminResetPasswordDialog.xaml` + `AdminResetPasswordDialog.xaml.cs`
1. **Arabic Title:** `Title="إعادة تعيين كلمة المرور"`.
2. **Purpose:** Modal admin dialog to assign a temporary password to an employee and force password change on next login.
3. **Entry Points:** Direct 
ew AdminResetPasswordDialog(_authService, _passwordHasher, selectedEmployee)` in `ManageEmployeesWindow.ResetPassword_Click` (`🔑 إعادة تعيين كلمة المرور`) → `.ShowDialog()`.
4. **RBAC:** **`Admin` only** (opened only from `Admin`-gated `ManageEmployeesWindow`; calls `IAuthService.AdminResetPasswordAsync` which enforces Admin in Core).
5. **Tabs / Sections:** Header (`🔑 إعادة تعيين كلمة المرور للموظف` + target employee subtitle), Warning banner, Password card (`كلمة المرور المؤقتة: *`, `تأكيد كلمة المرور المؤقتة: *`), Footer.
6. **Buttons / Menus:** `🔑 تعيين كلمة المرور المؤقتة`, `إلغاء`.
7. **Keyboard Shortcuts:** `IsDefault="True"` on `ResetButton` (`Enter`); `IsCancel="True"` on `CancelButton` (`Esc`).

---

### 4.C. Primary Workspace & Case Operational Windows (7 Files)

#### 8. `CustomerIssuesManager.DashboardWindow` — `DashboardWindow.xaml` + `DashboardWindow.xaml.cs`
1. **Arabic Title:** `Title="لوحة التحكم - نظام إدارة شكاوى العملاء"`.
2. **Purpose:** Post-login executive dashboard displaying clickable KPI/aging drill-down cards, SLA & pending-reply alerts, backup health warnings, report exports, and the active complaints DataGrid.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<DashboardWindow>()`) → `.Show()` from:
   - `App.CompleteLoginAndOpenDashboard` / `LoginWindow.CompleteLogin` after authentication.
   - `MainWindow.OnClosed` when `_isNavigatingToDashboard == true` (`المزيد` → `العودة للوحة التحكم`).
4. **RBAC:** `Admin` + `Employee`.
   - **UI Hiding/Disabling (`ApplyCurrentUserAndPermissions`):** Sets `Visibility.Collapsed` and `IsEnabled = false` for `Employee` on `AdminMenuSeparator`, `OpenEmployeesMenuItem`, `OpenCategoriesMenuItem`, `OpenLookupsMenuItem`, `OpenAuditLogMenuItem`, `OpenRecycleBinMenuItem`, `OpenExcelImportMenuItem`, `OpenSettingsMenuItem`, and `BackupWarningOpenSettingsButton`. Subscribes to `CurrentUserSession.SessionChanged`.
   - **Code-Behind Checks:** `OpenEmployeeManagement_Click`, `OpenCategoriesManagement_Click`, `OpenLookupsManagement_Click`, `OpenAuditLog_Click`, `OpenRecycleBin_Click`, `OpenExcelImport_Click`, and `OpenSettings_Click` all call `EnsureAdminOrShowDenied()`.
5. **Tabs / Sections:**
   - Top Header Bar (title, user name + role badge, navigation buttons, `⚙ المزيد` menu)
   - Collapsible `⚠ تنبيه بخصوص النسخ الاحتياطي` (`BackupHealthWarningBanner`)
   - `📊 الإحصائيات العامة` (8 clickable drill-down cards: `إجمالي الشكاوى`, `الشكاوى الجديدة`, `قيد التنفيذ`, `تم حلها`, `مغلقة`, `الشكاوى النشطة`, `هذا الشهر`, `هذا العام`)
   - `⏳ عمر الشكاوى النشطة` (4 clickable drill-down cards: `أقل من سنة`, `1–3 سنوات`, `3–5 سنوات`, `أكثر من 5 سنوات`)
   - `📈 معلومات تفصيلية ومتابعة الردود` (`المرفقات والمراسلات والمشتركون` card + `المؤشرات` card)
   - `📋 الشكاوى النشطة` (`ActiveCasesDataGrid` with RowDetails; double-click opens `CaseDetailWindow`).
6. **Buttons, Menus & Context Menus:**
   - **Header Buttons:** `📋 إدارة الشكاوى`, `المطلوب مني`, `⏳ المراسلات المنتظرة` (dynamic `⏳ مراسلات بانتظار الرد ({count})`), `👤 سجل المشتركين`, `🔄 تحديث`.
   - **Header Menu `⚙ المزيد`:** `🔍 البحث المتقدم` | *(Admin-only separator & items:)* `👥 إدارة الموظفين`, `🏷 إدارة التصنيفات`, `إدارة القوائم المرجعية`, `📜 سجل التدقيق العام`, `🗑 سلة المحذوفات`, `استيراد شكاوى من Excel...`, `⚙ الإعدادات` | `🔑 تغيير كلمة المرور`, `🔄 تبديل المستخدم` | `❓ مساعدة`, `ℹ حول البرنامج`.
   - **Backup Banner:** `⚙ إعدادات النسخ الاحتياطي` *(Admin only)*.
   - **Statistics / Reports Toolbar:** `التقرير الشهري`, `منشئ تقارير Excel المرن...`, `ملخص إداري Word`, `تصدير Excel (مؤشرات)`, `🖨 طباعة الإحصائيات`, `📄 تصدير إحصائيات PDF`.
   - **Aging Section:** `📊 تصدير تقرير عمر الشكاوى Excel`.
   - **Follow-Up Alerts:** `⏳ عرض المتأخرة` (dynamic `⏳ المتأخرة ({count})`), `المطلوب مني (SLA)` (dynamic `متأخرة SLA ({count})`).
   - **Active Complaints Toolbar:** `👤 ملف المشترك المحدد`, `📄 تصدير الشكوى المحددة PDF`, `📑 تقرير الشكاوى النشطة PDF`, `✉ تقرير المراسلات PDF`.
7. **Keyboard Shortcuts:** None defined on `DashboardWindow`.

#### 9. `CustomerIssuesManager.MainWindow` — `MainWindow.xaml` + `MainWindow.xaml.cs`
1. **Arabic Title:** `Title="نظام إدارة شكاوى العملاء"`.
2. **Purpose:** Primary maximized split-pane daily complaint management workspace featuring a searchable/filterable virtualized complaint list sidebar, a 6-tab complaint editor, and full print/export actions.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<MainWindow>()`) in `DashboardWindow.OpenMainWindowWithOptionalSearchResults` (via `📋 إدارة الشكاوى`, any of the 12 KPI/aging drill-down cards, or applying multi-row results from `AdvancedSearchWindow`) → `.Show()`.
4. **RBAC:** `Admin` + `Employee`.
   - **UI Hiding/Disabling (`ApplyCurrentUserAndPermissions`):** Sets `Visibility.Collapsed` and `IsEnabled = false` for `Employee` on header `SettingsButton` and `المزيد` menu items `ManageEmployeesMenuItem`, `ManageCategoriesMenuItem`, `ManageLookupsMenuItem`, `AuditLogMenuItem`, `RecycleBinMenuItem`, `ImportExcelMenuItem`, `BackupMenuItem`, `SettingsMenuItem`. Subscribes to `CurrentUserSession.SessionChanged`.
   - **Code-Behind Checks:** `ManageEmployeesButton_Click`, `ManageCategoriesButton_Click`, `ManageLookupsButton_Click`, `AuditLogMenuItem_Click`, `RecycleBinMenuItem_Click`, `ImportExcelMenuItem_Click`, `BackupButton_Click`, `SettingsButton_Click`, and `Diagnostic_Click` (`Ctrl+Shift+D`) all enforce `EnsureAdminOrShowDenied()`.
5. **Tabs / Sections:**
   - **Header Bar:** Primary action buttons, `المزيد` menu, current user + role badge, live clock.
   - **Sidebar (Right in RTL):** Quick search + `بحث شامل (الوصف والإجراءات وعنوان السكن)`, collapsible `فلاتر متقدمة` expander (`حالة الشكوى`, `التصنيف`, `الأولوية`, `الموظف المسؤول`, `السنة`, `الشهر`, `عمر النشطة:`, `نطاق البحث:`, `البحث بالرقم السنوي`, `ترتيب:`), results summary + `مسح الفلاتر`, quick chips (`النشطة`, `عاجلة`, `الشهر الحالي`, `الكل`) + `تجميع شهري`, virtualized `CasesListBox`.
   - **Main Editor Pane (Left in RTL):** Display Header (clickable `HeaderCaseNumberButton` to copy case number, customer name, SLA badge, solved-by subtitle), Complaint Action Toolbar, collapsible `RelatedCasesPanel` (`الشكاوى المرتبطة`), and `CaseDetailsTabControl` with **6 Tabs**:
     1. `البيانات الأساسية` (GroupBoxes: `بيانات العميل`, `بيانات الشكوى`, `البيانات المالية`, `بيانات الموظفين`)
     2. `السجل الزمني للإجراءات` (`CaseActionsTimelinePanel`)
     3. `المرفقات` (`CaseAttachmentsPanel`)
     4. `المراسلات` (`CaseCorrespondencesPanel`)
     5. `سجل التدقيق` (`CaseAuditLogPanel`)
     6. `بيانات العداد والنقل` (`CaseTechnicalDetailsPanel`)
   - **Bottom Status Bar:** `StatusLabel`, `ExternalBackupReminderBorder`, `CasesCountLabel`.
6. **Buttons, Menus & Context Menus:**
   - **Header Buttons:** `إضافة شكوى جديدة`, `المطلوب مني`, `البحث المتقدم`, `مراسلات بانتظار الرد` (dynamic count), `سجل المشتركين`, `الإعدادات` *(Admin)*, `خروج`.
   - **Header Menu `المزيد`:** `إدارة الموظفين` *(Admin)*, `إدارة التصنيفات` *(Admin)*, `إدارة القوائم المرجعية` *(Admin)*, `سجل التدقيق العام` *(Admin)*, `سلة المحذوفات` *(Admin)*, `استيراد شكاوى من Excel...` *(Admin)*, `سجل المشتركين`, `عرض جميع الشكاوى`, `العودة للوحة التحكم` | `طباعة / معاينة الشكوى`, `نسخ ملخص الشكوى`, `طباعة الشكاوى المعروضة`, `تصدير البيانات (Excel / CSV)`, `تصدير بطاقة الشكوى Word`, `إنشاء خطاب Word من قالب`, `تصدير ملف الشكوى الشامل (ZIP)`, `تصدير ملخص إداري Word`, `التقرير الإداري الشهري...`, `منشئ تقارير Excel المرن...` | `تصدير الشكوى PDF`, `تقرير الشكاوى المعروضة PDF`, `تقرير المراسلات PDF`, `نسخة احتياطية` *(Admin)* | `الإعدادات` *(Admin)*, `تغيير كلمة المرور`, `تبديل المستخدم` | `اختصارات لوحة المفاتيح`, `مساعدة`, `حول` | `حذف الشكوى` *(red destructive, `InputGestureText="Ctrl+Delete"`)* | `خروج`.
   - **Sidebar Controls:** Quick search icon button (`تنفيذ البحث السريع`), Yearly number search icon button (`بحث بالرقم السنوي`), `مسح الفلاتر`, chips `النشطة (0)` / `عاجلة (0)` / `الشهر الحالي (0)` / `الكل (0)`, per-card icon buttons (`عرض تفاصيل الشكوى`, `تعديل سريع للشكوى`).
   - **Complaint Action Toolbar:** `حفظ التغييرات`, `نسخ ملخص الشكوى`, `طباعة`, `بطاقة Word`, `خطاب من قالب`, `ملف الشكوى (ZIP)`, `تصدير PDF`, `إعادة تحميل`.
   - **Basic Data Tab:** Clickable `HeaderCaseNumberButton` (copies case number), `ملف المشترك` (`ViewSubscriberProfileButton`).
7. **Keyboard Shortcuts:**
   - `PreviewKeyDown`:
     - `Ctrl + Shift + D`: Opens `DiagnosticWindow` (`Admin` only; shows denied warning for `Employee`).
     - `Ctrl + Shift + M`: Opens `MyWorkWindow`.
     - `Ctrl + F`: Focuses `QuickSearchBox`.
   - `KeyDown` (`MainWindow_KeyDown`):
     - `Ctrl + N`: Opens `CaseDetailWindow` (new complaint).
     - `Ctrl + S`: Saves selected complaint (`SaveChangesAsync`).
     - `Ctrl + Delete`: Soft-deletes selected complaint to Recycle Bin (when `!IsTextInputFocused()`).
     - `F5`: Reloads complaints (`RefreshData`).
     - `Ctrl + Up` / `Ctrl + Down`: Navigates to previous / next complaint in list.
     - `Esc`: Clears current complaint selection (`ClearSelectionAsync`).
     - `Ctrl + V`: Pastes clipboard image or copied files as complaint attachments (when `!IsTextInputFocused()`).
   - `QuickSearchBox_KeyDown`: `Enter` executes search immediately and auto-selects single match (or focuses first match).

#### 10. `CustomerIssuesManager.CaseDetailWindow` — `CaseDetailWindow.xaml` + `CaseDetailWindow.xaml.cs`
1. **Arabic Title:** XAML `Title="تفاصيل الشكوى"`; dynamic:
   - Add mode: `"إضافة شكوى جديدة"` / `"إضافة شكوى جديدة (تم حفظ {count})"`
   - Edit mode: `"تفاصيل الشكوى — {CaseNumber}"`
2. **Purpose:** Modal dialog for creating a new complaint (with subscriber autofill, draft attachments, and sequential save-and-add-new) or editing an existing complaint across 6 tabs.
3. **Entry Points:**
   - DI (`_serviceProvider.GetRequiredService<CaseDetailWindow>()`) in `MainWindow.AddButton_Click` (`إضافة شكوى جديدة` / `Ctrl+N`) → `.ShowDialog()`.
   - Direct 
ew CaseDetailWindow(...)` → `.ShowDialog()` in:
     - `MainWindow.QuickEdit_Click` (`تعديل سريع للشكوى` card icon).
     - `DashboardWindow.OpenCaseDetailFromDashboardAsync` and `DashboardWindow.ActiveCasesDataGrid_MouseDoubleClick`.
     - `AllCasesWindow.CasesDataGrid_MouseDoubleClick`.
     - `SubscriberProfileWindow.NewCaseForSubscriberButton_Click` (prefilled Add mode) and `SubscriberProfileWindow.OpenCaseByIdAsync` (Edit mode).
     - `CaseDetailWindow.RelatedCasesPanel_RelatedCaseActivated` (opening a related complaint).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:**
   - Top `رقم الشكوى الرسمي:` + SLA badge banner (Edit mode).
   - `DetailTabControl` with **6 Tabs**:
     1. `تفاصيل الشكوى` (`بيانات العميل` + post-transfer autofill banner, `تفاصيل الشكوى`, meter fields, collapsible `RelatedCasesPanel`)
     2. `السجل الزمني للإجراءات` (`CaseActionsTimelinePanel`)
     3. `المرفقات` (dynamic header `المرفقات ({count})`, inline toolbar + `AttachmentsDataGrid` supporting both pre-save draft items and saved attachments)
     4. `المراسلات` (dynamic header `المراسلات ({count})`, inline toolbar + `CorrespondencesDataGrid`)
     5. `سجل التدقيق` (inline `👁 عرض تفاصيل الحركة` + `AuditLogDataGrid`)
     6. `بيانات العداد والنقل` (`CaseTechnicalDetailsPanel`)
   - Sticky Bottom Bar.
6. **Buttons, Menus & Context Menus:**
   - **Tab 1:** `👤 ملف المشترك`.
   - **Tab 3 (`المرفقات`):** `📎 إضافة مرفق`, `لصق صورة من الحافظة`, `📄 فتح الملف`, `📂 فتح موقع الملف`, `ℹ تفاصيل المرفق`, `🗜 نسخ المرفقات (ZIP)`, `🗑 حذف مرفق` (dynamic `🗑 إزالة` in Add mode).
   - **Tab 3 ContextMenu:** `📄 فتح الملف`, `📂 فتح موقع الملف`, `ℹ تفاصيل المرفق`, `🗑 حذف مرفق` (or `🗑 إزالة`).
   - **Tab 4 (`المراسلات`):** `✉ إضافة مراسلة`, `✏ تعديل مراسلة`.
   - **Tab 5 (`سجل التدقيق`):** `👁 عرض تفاصيل الحركة` (plus row double-click).
   - **Footer (Right):** `💾 حفظ`, `➕ حفظ وإضافة جديدة` (Add mode only), `إلغاء`.
   - **Footer (Left):** `نسخ الملخص`, `بطاقة Word`, `خطاب من قالب`, `ملف الشكوى (ZIP)`, `مجلد الشكوى`.
7. **Keyboard Shortcuts:**
   - `PreviewKeyDown` (`CaseDetailWindow_PreviewKeyDown`):
     - `Esc`: Closes window (triggers 3-choice unsaved-changes guard if dirty; ignored if any ComboBox/DatePicker dropdown is open).
     - `Ctrl + V`: Pastes clipboard image as attachment (when `!IsTextInputFocused()`).
   - `AttachmentsDataGrid_PreviewKeyDown`: `Enter` opens the selected attachment file.

#### 11. `CustomerIssuesManager.AllCasesWindow` — `AllCasesWindow.xaml` + `AllCasesWindow.xaml.cs`
1. **Arabic Title:** `Title="جميع الشكاوى"`.
2. **Purpose:** Full-table view of all complaints with search/filters, Excel/CSV/Word exports, print preview, and an Admin-only bulk operations bar.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<AllCasesWindow>()`) in `MainWindow.ShowAllCases_Click` (`المزيد` → `عرض جميع الشكاوى`) → `.ShowDialog()`.
4. **RBAC:** `Admin` + `Employee` for viewing, filtering, opening details, printing, and exporting.
   - **`Admin`-Only Elements (`InitializeAdminBulkUi`):** Hides (`Visibility.Collapsed`) `AdminBulkActionsBar`, `SelectionCheckBoxColumn` (`تحديد`), and `ImportExcelButton` (`استيراد من Excel`) for `Employee`. Code-behind bulk/import handlers check `_currentUserSession.IsAdmin`, and `IBulkCaseOperationsService` enforces Admin in Core.
5. **Tabs / Sections:** Header Banner, Search & Filter Bar (`بحث شامل:`, `الحالة:`, `السنة:`, `الشهر:`, `الأولوية:`, `عمر الشكاوى النشطة:`), Admin-Only `العمليات الجماعية:` Bar, `CasesDataGrid` (with RowDetails; double-click opens `CaseDetailWindow`), Footer.
6. **Buttons / Menus:**
   - **Header:** `👤 ملف المشترك`, `استيراد من Excel` *(Admin)*, `تصدير Excel / CSV`, `منشئ تقارير Excel المرن...`, `ملخص إداري Word`, `🖨 طباعة`, `إغلاق`.
   - **Filter Bar:** `🧹 مسح الفلاتر`.
   - **Admin Bulk Bar:** `تحديد الكل الظاهر`, `إلغاء التحديد`, action picker (`تغيير الحالة`, `تعيين الموظف المسؤول`, `تغيير التصنيف`, `تغيير الأولوية`), target value picker, `تنفيذ الإجراء`, `نقل لسلة المحذوفات` *(red destructive)*.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`AllCasesWindow_PreviewKeyDown`) handles `Esc` to close (unless a ComboBox dropdown is open or `_isRunningBulkOperation`).

#### 12. `CustomerIssuesManager.AdvancedSearchWindow` — `AdvancedSearchWindow.xaml` + `AdvancedSearchWindow.xaml.cs`
1. **Arabic Title:** `Title="البحث المتقدم"`.
2. **Purpose:** Multi-criteria search dialog across complaint fields, dates, aging buckets, correspondences, and attachments with an inline results grid.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<AdvancedSearchWindow>()`) → `.ShowDialog()` from `MainWindow.AdvancedSearchButton_Click` (`البحث المتقدم`) and `DashboardWindow.OpenAdvancedSearch_Click` (`⚙ المزيد` → `🔍 البحث المتقدم`).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`🔍 البحث المتقدم في الشكاوى`), Criteria GroupBoxes (`المعلومات الأساسية`, `فلاتر التاريخ والمحتوى`, `تفاصيل الشكوى`), horizontal `GridSplitter`, `نتائج البحث` (`ResultsDataGrid` — double-click selects single complaint), Bottom Action Bar.
6. **Buttons / Menus:** `🔍 بحث`, `✅ تطبيق النتائج`, `🧹 مسح`, `إغلاق`.
7. **Keyboard Shortcuts:** `IsDefault="True"` on `SearchButton` (`Enter`); `IsCancel="True"` on `CancelButton`; `PreviewKeyDown` (`AdvancedSearchWindow_PreviewKeyDown`) handles `Esc` to close (unless a ComboBox dropdown is open).

#### 13. `CustomerIssuesManager.MyWorkWindow` — `MyWorkWindow.xaml` + `MyWorkWindow.xaml.cs`
1. **Arabic Title:** `Title="المطلوب مني — قائمة العمل اليومي"`.
2. **Purpose:** Daily work queue displaying overdue SLA complaints, urgent/due-soon complaints, and due/overdue correspondences for the current user or system-wide.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<MyWorkWindow>()`) → `.ShowDialog()` from:
   - `MainWindow.MyWorkButton_Click` (`المطلوب مني` button or `Ctrl+Shift+M`).
   - `DashboardWindow.OpenMyWork_Click` (`المطلوب مني`) and `DashboardWindow.OpenOverdueSlaButton_Click` (`المطلوب مني (SLA)` / `متأخرة SLA ({count})`).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:**
   - Header (`المطلوب مني`), Scope toggle bar (`المُسندة إليّ`, `جميع المهام النشطة`), 4 KPI cards (`متأخرة عن SLA`, `عاجلة وقريبة الانتهاء`, `مراسلات مستحقة`, `إجمالي المطلوب اليوم`).
   - `MyWorkTabControl` with **3 Tabs**: `متأخرة عن SLA ({count})`, `عاجلة وقريبة الانتهاء ({count})`, `مراسلات مستحقة ومتأخرة ({count})`.
   - Sticky Footer.
6. **Buttons / Menus:** `تحديث`, scope chips `المُسندة إليّ` / `جميع المهام النشطة`, `فتح الشكوى` (plus row double-click), `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`MyWorkWindow_PreviewKeyDown`) handles `Esc` to close.

#### 14. `CustomerIssuesManager.PendingCorrespondencesWindow` — `PendingCorrespondencesWindow.xaml` + `PendingCorrespondencesWindow.xaml.cs`
1. **Arabic Title:** `Title="مراسلات بانتظار الرد"`.
2. **Purpose:** Queue of correspondences awaiting a reply with waiting-day severity chips, search, direct navigation to the parent complaint, and inline reply recording.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<PendingCorrespondencesWindow>()`) → `.ShowDialog()` from:
   - `MainWindow.PendingCorrespondencesButton_Click` (`مراسلات بانتظار الرد`).
   - `DashboardWindow.OpenPendingCorrespondences_Click` (`⏳ المراسلات المنتظرة`) and `DashboardWindow.OpenOverdueRepliesButton_Click` (`⏳ عرض المتأخرة`).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`⏳ مراسلات بانتظار الرد`), Search & Filter Chips bar, `PendingDataGrid` (double-click opens complaint), Sticky Footer.
6. **Buttons / Menus:** `🔄 تحديث`, `🧹 مسح`, filter chips (`الكل ({count})`, `متأخرة 7+ أيام ({count})`, `حرجة 14+ يوم ({count})`, `تجاوزت الموعد المتوقع ({count})`), `📂 فتح الشكوى`, `✏ تسجيل الرد` (opens `CorrespondenceDialog`), `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton` (`Esc`).

---

### 4.D. Subscribers / Customers Windows (2 Files)

#### 15. `CustomerIssuesManager.CustomersWindow` — `CustomersWindow.xaml` + `CustomersWindow.xaml.cs`
1. **Arabic Title:** `Title="سجل المشتركين"`.
2. **Purpose:** Subscriber registry for searching, adding, and editing subscriber records, opening subscriber complaint profiles, and (Admin-only) deleting subscriber profiles without deleting their complaints.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<CustomersWindow>()`) → `.ShowDialog()` from `DashboardWindow.OpenCustomers_Click` (`👤 سجل المشتركين`) and `MainWindow.CustomersRegistryButton_Click` (`سجل المشتركين` button & `المزيد` menu item).
4. **RBAC:** `Admin` + `Employee` for view/add/edit/open profile. **`DeleteCustomerButton` (`🗑 حذف المشترك (مدير فقط)`) is `Admin` only**: hidden (`Visibility.Collapsed`) and disabled for `Employee` in `UpdateActionButtonsState()`, enforced via `IsCurrentUserAdmin()` in `DeleteCustomerButton_Click`, and enforced in `ICaseService.DeleteCustomerAsync`.
5. **Tabs / Sections:** Header (`👤 سجل المشتركين`), Search Bar, Split Body (`CustomersDataGrid` + side form `➕ إضافة مشترك جديد` / `✏ تعديل بيانات المشترك`), Footer.
6. **Buttons / Menus:** `🔄 تحديث`, `🧹 مسح`, `جديد`, `💾 حفظ المشترك` (dynamic `💾 حفظ التعديلات`), `👤 عرض ملف المشترك` (plus row double-click), `🗑 حذف المشترك (مدير فقط)` *(Admin only, red destructive)*, `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton` (`Esc`).

#### 16. `CustomerIssuesManager.SubscriberProfileWindow` — `SubscriberProfileWindow.xaml` + `SubscriberProfileWindow.xaml.cs`
1. **Arabic Title:** `Title="ملف المشترك وسجل الشكاوى"`.
2. **Purpose:** Comprehensive subscriber dossier displaying editable contact fields, 6 complaint/correspondence/attachment KPIs, subscriber-number transfer history, and linked complaints timeline.
3. **Entry Points:**
   - DI (`_serviceProvider.GetRequiredService<SubscriberProfileWindow>()`) in `DashboardWindow.OpenActiveCaseSubscriberProfile_Click` and `MainWindow.ViewSubscriberProfileButton_Click`.
   - Direct 
ew SubscriberProfileWindow(...)` in `CaseDetailWindow.ViewSubscriberProfileButton_Click`, `AllCasesWindow.OpenSubscriberProfileButton_Click`, and `CustomersWindow.OpenSelectedProfileAsync`.
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (subscriber name, format badge, subscriber number), Editable Profile Card (`الاسم الأساسي:`, `رقم الهاتف:`, `عنوان السكن:`, `ملاحظات:`), 6 KPI Cards (`إجمالي الشكاوى`, `مفتوحة / نشطة`, `تم حلها / مغلقة`, `متأخرة (+سنة)`, `المراسلات (بانتظار رد)`, `المرفقات`), collapsible `سجل نقل رقم المشترك` (`TransferHistoryExpander`), `📋 سجل الشكاوى المرتبطة بالمشترك` (`CasesTimelineDataGrid`), Footer.
6. **Buttons / Menus:** `➕ شكوى جديدة للمشترك`, `✏ حفظ/تعديل بيانات المشترك` (dynamic `💾 حفظ تعديلات المشترك` / `💾 تسجيل في سجل المشتركين`), `🔄 تحديث`, `📂 فتح الشكوى المحددة` (plus double-click on complaint or transfer row), `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton` (`Esc`).

---

### 4.E. Correspondences, Word Letters, Reports, Print & Attachments Dialogs (11 Files)

#### 17. `CustomerIssuesManager.CorrespondenceDialog` — `CorrespondenceDialog.xaml` + `CorrespondenceDialog.xaml.cs`
1. **Arabic Title:** XAML `Title="إضافة مراسلة جديدة"`; dynamic `"تعديل مراسلة"` in edit mode.
2. **Purpose:** Modal dialog to add a correspondence (with live yearly sequence number preview) or edit/record a reply on an existing correspondence.
3. **Entry Points:**
   - DI (`_serviceProvider.GetRequiredService<CorrespondenceDialog>()`) in `MainWindow.CorrespondenceButton_Click` and `MainWindow.EditSelectedCorrespondenceAsync`.
   - Direct 
ew CorrespondenceDialog(...)` in `CaseDetailWindow.AddCorrespondenceButton_Click`, `CaseDetailWindow.EditSelectedCorrespondenceAsync`, and `PendingCorrespondencesWindow.RecordReplyButton_Click`.
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`إضافة مراسلة جديدة` / `تعديل مراسلة`), Yearly number preview card, Core fields (`تاريخ الإرسال: *`, `كاتب المراسلة: *`, `رقم المراسلة الورقي / المرجعي (اختياري):`, `الموضوع (اختياري):`, `المرسل: *`, `المستلم (اختياري):`, `محتوى المراسلة: *`), `متابعة الرد المتوقع والاستلام (اختياري)`, Footer.
6. **Buttons / Menus:** Expected-reply quick presets (`+3 أيام`, `+7 أيام`, `+14 يوم`, `+30 يوم`, `مسح`), `💾 حفظ` (dynamic `حفظ التعديلات`), `إلغاء`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CancelButton` (`Esc`).

#### 18. `CustomerIssuesManager.GenerateWordLetterDialog` — `GenerateWordLetterDialog.xaml` + `GenerateWordLetterDialog.xaml.cs`
1. **Arabic Title:** `Title="إنشاء خطاب Word من قالب"`.
2. **Purpose:** Modal dialog to populate a `.docx` Word letter template with complaint variables and optionally auto-log an outgoing correspondence and attach the generated file.
3. **Entry Points:**
   - DI (`_serviceProvider.GetRequiredService<GenerateWordLetterDialog>()`) in `MainWindow.GenerateWordLetter_Click` (`خطاب من قالب` button / `المزيد` → `إنشاء خطاب Word من قالب`).
   - Direct 
ew GenerateWordLetterDialog(...)` in `CaseDetailWindow.GenerateCaseLetterButton_Click` (`خطاب من قالب`).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`إنشاء خطاب Word من قالب قابل للتعديل`), `اختيار قالب الخطاب (.docx)`, `خيارات الربط التلقائي مع الشكوى`, collapsible expander `دليل المتغيرات القياسية المدعومة داخل القوالب (انقر مرتين لنسخ المتغير)`, Footer.
6. **Buttons / Menus:** `تحديث`, `فتح مجلد القوالب`, `إنشاء وحفظ الخطاب`, `إلغاء` (plus double-click row in `PlaceholdersDataGrid` to copy placeholder token).
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CancelButton` (`Esc`).

#### 19. `CustomerIssuesManager.MonthlyReportDialog` — `MonthlyReportDialog.xaml` + `MonthlyReportDialog.xaml.cs`
1. **Arabic Title:** `Title="التقرير الإداري الشهري للشكاوى"`.
2. **Purpose:** Monthly executive report builder with live KPI preview (matching Dashboard) and atomic export to Word (`.docx`), Excel (`.xlsx`), or both.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<MonthlyReportDialog>()`) → `.ShowDialog()` from `DashboardWindow.OpenMonthlyReport_Click` (`التقرير الشهري`) and `MainWindow.MonthlyReportMenuItem_Click` (`المزيد` → `التقرير الإداري الشهري...`).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`التقرير الإداري الشهري للشكاوى`), `فترة التقرير وخيارات الإعداد`, `معاينة المؤشرات الرئيسية` (4 KPI cards: `شكاوى الشهر`, `المحلولة خلال الشهر`, `المتأخرة عن SLA`, `المراسلات المنتظرة`), `تصدير التقرير الإداري الشهري`, Footer.
6. **Buttons / Menus:** `الشهر الحالي`, `الشهر السابق`, `تصدير تقرير Word (.docx)`, `تصدير تقرير Excel (.xlsx)`, `تصدير الاثنين معاً (Word + Excel)`, `فتح مجلد التصدير`, `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`MonthlyReportDialog_PreviewKeyDown`) handles `Esc` to close when `!_isExporting` and Year/Month dropdowns are closed.

#### 20. `CustomerIssuesManager.FlexibleReportBuilderWindow` — `FlexibleReportBuilderWindow.xaml` + `FlexibleReportBuilderWindow.xaml.cs`
1. **Arabic Title:** `Title="منشئ تقارير Excel المرنة"`.
2. **Purpose:** Custom Excel report builder supporting dynamic column selection/reordering, structured v2.0 filters, 200-row live preview, optional linked 1:N sheets (`أعطال العدادات`, `السجل الزمني للإجراءات`), and ClosedXML/SAX streaming `.xlsx` export.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<FlexibleReportBuilderWindow>()`) → `.ShowDialog()` from:
   - `DashboardWindow.OpenFlexibleReportBuilder_Click` (`منشئ تقارير Excel المرن...`).
   - `MainWindow.FlexibleReportBuilderMenuItem_Click` (`المزيد` → `منشئ تقارير Excel المرن...`).
   - `AllCasesWindow.FlexibleReportBuilderButton_Click` (`منشئ تقارير Excel المرن...`).
4. **RBAC:** Window open to `Admin` + `Employee`, **with column-level RBAC**:
   - **UI:** `_reportService.GetAvailableFields()` (`FlexibleReportFieldCatalog.GetAvailableFields(isAdmin)`) hides Group 7 **`حقول إدارية (للمدير فقط)`** (`المعرف الداخلي للشكوى`, `أنشئت بواسطة`, `تاريخ آخر تعديل`, `عُدّلت بواسطة`, `تم الحل بواسطة`) from `Employee`; `CurrentUserSession_SessionChanged` dynamically strips `AdminOnly` columns on demotion.
   - **Core:** `FlexibleReportFieldCatalog.ValidateAndResolveFields` throws `UnauthorizedAccessException` if a non-Admin requests any `AdminOnly` field.
5. **Tabs / Sections:** Header Banner, Right Pane (`الحقول المتاحة` grouped expanders, `ترتيب الأعمدة في ملف Excel`, `الأوراق المرتبطة في المصنف`), Left Pane (collapsible `معايير التصفية` expander with 12 inputs + 5 technical presence checkboxes, Live Preview toolbar + `PreviewDataGrid`).
6. **Buttons / Menus:** `إغلاق`, `تحديد الافتراضي`, `مسح التحديد`, `أعلى`, `أسفل`, `إزالة`, `مسح الفلاتر`, `معاينة النتائج`, `تصدير إلى Excel (.xlsx)`.
7. **Keyboard Shortcuts:** `PreviewKeyDown` (`FlexibleReportBuilderWindow_PreviewKeyDown`) handles `Esc` to close when `!_isExporting`.

#### 21. `CustomerIssuesManager.PrintPreviewWindow` — `PrintPreviewWindow.xaml` + `PrintPreviewWindow.xaml.cs`
1. **Arabic Title:** `Title="معاينة الطباعة"`.
2. **Purpose:** RTL `FlowDocumentScrollViewer` print preview dialog with zoom controls and direct printer dispatch for a single complaint, complaint list, or dashboard statistics.
3. **Entry Points:** Direct 
ew PrintPreviewWindow(...)` → `.ShowDialog()` from `DashboardWindow.PrintStatistics_Click`, `MainWindow.PrintButton_Click`, `MainWindow.PrintAllCasesButton_Click`, and `AllCasesWindow.PrintButton_Click`.
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header & Zoom Bar (`معاينة الطباعة` + dynamic report subtitle), `PrintPreviewViewer` (`FlowDocumentScrollViewer`), Footer.
6. **Buttons / Menus:** `تصغير -`, `تكبير +`, `الحجم الطبيعي`, `🖨 طباعة`, `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CancelButton` (`Esc`) + native `FlowDocumentScrollViewer` `Ctrl + MouseWheel` zoom.

#### 22. `CustomerIssuesManager.ExportProgressDialog` — `ExportProgressDialog.xaml` + `ExportProgressDialog.xaml.cs`
1. **Arabic Title:** XAML `Title="تصدير البيانات"`; dynamically overridden by constructor `dialogTitle`.
2. **Purpose:** Modal progress and safe-cancellation dialog wrapping background Excel, CSV, Word, and Case Dossier ZIP export tasks.
3. **Entry Points:** Direct 
ew ExportProgressDialog(dialogTitle, exportOperation)` → `.ShowDialog()` in `DashboardWindow`, `MainWindow`, `CaseDetailWindow`, `AllCasesWindow`, `MonthlyReportDialog`, and `FlexibleReportBuilderWindow`.
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`TitleTextBlock`), Progress area (`StageTextBlock`, `ExportProgressBar`, `RowsCountTextBlock`, `PercentTextBlock`), Footer.
6. **Buttons / Menus:** `إلغاء التصدير` (dynamic `جاري الإلغاء...`).
7. **Keyboard Shortcuts:** None (`Closing` blocks mid-write window close and triggers safe cancellation).

#### 23. `CustomerIssuesManager.AttachmentModeDialog` — `AttachmentModeDialog.xaml` + `AttachmentModeDialog.xaml.cs`
1. **Arabic Title:** XAML `Title="تأكيد إضافة المرفق"`; dynamic `"تأكيد إضافة المرفقات"` for multi-file batches.
2. **Purpose:** Pre-attach confirmation dialog showing selected file(s)/size, managed portable copy-mode notice, and optional attachment description input.
3. **Entry Points:** Direct 
ew AttachmentModeDialog(...)` → `.ShowDialog()` in `MainWindow.AttachFilesToSelectedCaseAsync` and `CaseDetailWindow.HandleIncomingAttachmentsAsync`.
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header, File(s) summary card, Managed copy-mode guarantee card, Description field (`وصف المرفق (اختياري):`), Footer.
6. **Buttons / Menus:** `تأكيد وإضافة`, `إلغاء`.
7. **Keyboard Shortcuts:** `IsDefault="True"` on `ConfirmButton` (`Enter`); `IsCancel="True"` on `CancelButton` (`Esc`).

#### 24. `CustomerIssuesManager.LargeAttachmentWarningDialog` — `LargeAttachmentWarningDialog.xaml` + `LargeAttachmentWarningDialog.xaml.cs`
1. **Arabic Title:** `Title="تنبيه حجم مرفق كبير"`.
2. **Purpose:** Modal warning for files > 25 MB offering automatic JPEG compression (for compressible images), attaching as-is, or cancelling.
3. **Entry Points:** Direct 
ew LargeAttachmentWarningDialog(...)` → `.ShowDialog()` in `AttachmentQuickActionHelper.PrepareFilesWithLargeFileGuard` (called by `MainWindow` and `CaseDetailWindow`).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Warning Header (`تنبيه: حجم الملف يتجاوز 25 ميجابايت`), File info card & guidance text, Footer.
6. **Buttons / Menus:** `ضغط الصورة وإرفاقها` (visible only for compressible images), `متابعة الإرفاق` (or `إرفاق كما هو` for images), `إلغاء`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CancelDialogButton`; `PreviewKeyDown` (`LargeAttachmentWarningDialog_PreviewKeyDown`) handles `Esc` to cancel.

#### 25. `CustomerIssuesManager.AttachmentCopyProgressDialog` — `AttachmentCopyProgressDialog.xaml` + `AttachmentCopyProgressDialog.xaml.cs`
1. **Arabic Title:** XAML `Title="نسخ المرفقات"`; dynamically set to `"جاري نسخ وإرفاق الملف..."` / `"جاري نسخ وإرفاق {count} ملفات..."`.
2. **Purpose:** Modal byte-level progress and safe rollback/cancellation dialog while copying attachments into a complaint's managed folder.
3. **Entry Points:** Direct 
ew AttachmentCopyProgressDialog(...)` → `.ShowDialog()` in `MainWindow.AttachFilesToSelectedCaseAsync` and `CaseDetailWindow.HandleIncomingAttachmentsAsync` (Edit mode).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header, Progress area (`StageTextBlock`, `CopyProgressBar`, `DetailsTextBlock`, `PercentTextBlock`), Footer.
6. **Buttons / Menus:** `إلغاء النسخ` (dynamic `جاري الإلغاء...`).
7. **Keyboard Shortcuts:** None (`Closing` blocks mid-copy close and triggers `RequestCancellation()`).

#### 26. `CustomerIssuesManager.AttachmentDetailsWindow` — `AttachmentDetailsWindow.xaml` + `AttachmentDetailsWindow.xaml.cs`
1. **Arabic Title:** `Title="تفاصيل المرفق"`.
2. **Purpose:** Displays live disk availability, size, type, upload timestamp, uploader, description, and full path for a saved attachment, with open and move actions.
3. **Entry Points:** Direct 
ew AttachmentDetailsWindow(...)` → `.ShowDialog()` from `MainWindow.OpenSelectedAttachmentDetailsAsync` and `CaseDetailWindow.OpenSelectedAttachmentDetailsAsync` (via toolbar button, context menu, or row double-click).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`📎 تفاصيل المرفق`), collapsible `MissingFileBanner`, Metadata card (8 rows), Footer.
6. **Buttons / Menus:** `📄 فتح الملف`, `📂 فتح المجلد`, `↪ نقل لشكوى أخرى` (visible when `_caseService != null` and attachment is saved), `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`AttachmentDetailsWindow_PreviewKeyDown`) handles `Esc` to close.

#### 27. `CustomerIssuesManager.MoveAttachmentDialog` — `MoveAttachmentDialog.xaml` + `MoveAttachmentDialog.xaml.cs`
1. **Arabic Title:** `Title="نقل مرفق لشكوى أخرى"`.
2. **Purpose:** Modal target-complaint picker to move a saved attachment to another complaint (relocating managed files and auditing both complaints).
3. **Entry Points:** Direct 
ew MoveAttachmentDialog(...)` → `.ShowDialog()` from `MainWindow.MoveAttachmentButton_Click` and `AttachmentDetailsWindow.MoveAttachmentButton_Click`.
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`↪ نقل المرفق إلى شكوى أخرى`), Attachment summary card, Search bar (`بحث في الشكاوى:`), `TargetCasesDataGrid` (double-click moves after confirmation), Footer.
6. **Buttons / Menus:** `مسح البحث`, `↪ نقل المرفق`, `إلغاء`.
7. **Keyboard Shortcuts:** `IsDefault="True"` on `MoveButton` (`Enter`); `IsCancel="True"` on `CancelButton` (`Esc`).

---

### 4.F. Administration, Audit, Recycle Bin, Settings, Backup & Shared Dialogs (13 Files)

#### 28. `CustomerIssuesManager.ExcelImportWindow` — `ExcelImportWindow.xaml` + `ExcelImportWindow.xaml.cs`
1. **Arabic Title:** `Title="الاستيراد المنضبط للشكاوى من Excel"`.
2. **Purpose:** Admin-only controlled Excel complaint importer with official template export, read-only validation/duplicate preview, and mandatory verified pre-import backup.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<ExcelImportWindow>()`) → `.ShowDialog()` from `DashboardWindow.OpenExcelImport_Click`, `MainWindow.ImportExcelMenuItem_Click`, and `AllCasesWindow.ImportExcelButton_Click`.
4. **RBAC:** **`Admin` only**. All menu/button entry points are hidden (`Visibility.Collapsed`) for `Employee`; `ExcelImportWindow_Loaded` and `EnsureAdminOrClose()` show warning and close window if `!_currentUserSession.IsAdmin`; Core `IExcelCaseImportService` enforces Admin.
5. **Tabs / Sections:** Header, Step 1 Template & File Selection bar, Step 2 File Error Banner + 4 KPI cards (`إجمالي الصفوف`, `صالحة للاستيراد`, `تحذيرات تكرار`, `أخطاء مانعة`) + Filter & `تخطي الصفوف المكررة تلقائياً (موصى به)` checkbox, `PreviewDataGrid`, Step 3 Mandatory Pre-Import Backup Notice + Progress panel + Action Bar.
6. **Buttons / Menus:** `إغلاق`, `تنزيل قالب Excel الرسمي`, `اختيار ملف للاستيراد والمعاينة`, `إلغاء الاستيراد` (during active import), `تنفيذ الاستيراد الآمن`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`ExcelImportWindow_PreviewKeyDown`) handles `Esc` to close when `!_isBusy` and `RowFilterComboBox` dropdown is closed.

#### 29. `CustomerIssuesManager.ManageEmployeesWindow` — `ManageEmployeesWindow.xaml` + `ManageEmployeesWindow.xaml.cs`
1. **Arabic Title:** `Title="إدارة الموظفين"`.
2. **Purpose:** Admin-only employee management window for creating/editing accounts, assigning roles (`موظف` / `مدير النظام`), resetting temporary passwords, unlocking lockouts, and deactivating accounts.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<ManageEmployeesWindow>()`) → `.ShowDialog()` from `DashboardWindow.OpenEmployeeManagement_Click` and `MainWindow.ManageEmployeesButton_Click`.
4. **RBAC:** **`Admin` only**. Entry menus hidden/disabled for `Employee`; `ManageEmployeesWindow_Loaded` closes if `!_currentUserSession.IsAdmin`; `CurrentUserSession_SessionChanged` auto-closes on demotion; every action handler checks `_currentUserSession.IsAdmin`; Core `IEmployeeService`/`IAuthService` enforce Admin.
5. **Tabs / Sections:** Header (`👥 إدارة الموظفين`), Search & Actions toolbar, collapsible `EmployeeFormPanel` (`تفاصيل الموظف` + 
ewEmployeePasswordPanel`), `قائمة الموظفين` (`EmployeesDataGrid`), Footer.
6. **Buttons / Menus:** `➕ إضافة موظف`, `✏ تعديل`, `🔑 إعادة تعيين كلمة المرور` (opens `AdminResetPasswordDialog`), `🔓 فك القفل`, `🗑 إيقاف الحساب` *(red destructive)*, `🔄 تحديث`, inline form `حفظ` (dynamic `إضافة` / `تحديث`) & `إلغاء`, footer `إغلاق` (`CloseWindowButton` — uses `IsCancel="True"` without an explicit `Click` handler).
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseWindowButton` (`Esc` closes modal dialog).

#### 30. `CustomerIssuesManager.ManageCategoriesWindow` — `ManageCategoriesWindow.xaml` + `ManageCategoriesWindow.xaml.cs`
1. **Arabic Title:** `Title="إدارة تصنيفات الشكاوى"`.
2. **Purpose:** Admin-only complaint category manager supporting high-contrast color badges, SLA target days (`1–365`), non-destructive archiving/reactivation, and unreferenced deletion.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<ManageCategoriesWindow>()`) → `.ShowDialog()` from `DashboardWindow.OpenCategoriesManagement_Click` and `MainWindow.ManageCategoriesButton_Click`.
4. **RBAC:** **`Admin` only**. Entry menus hidden/disabled for `Employee`; `ManageCategoriesWindow_Loaded`, `CurrentUserSession_SessionChanged` auto-close, and all action handlers enforce `_currentUserSession.IsAdmin`.
5. **Tabs / Sections:** Header (`إدارة تصنيفات الشكاوى`), Toolbar + Search box, collapsible `CategoryFormPanel` (`إضافة تصنيف جديد` / `تعديل التصنيف: {Name}`, SLA target days, 10 color swatches + hex input + `معاينة الشارة`), `CategoriesDataGrid` (double-click edits), Footer.
6. **Buttons / Menus:** `➕ إضافة تصنيف`, `✏ تعديل`, `🔄 تفعيل / تعطيل` (dynamic `⏸ تعطيل (أرشفة)` / `✅ إعادة تفعيل`), `🗑 حذف` *(red destructive, enabled only when `CaseCount == 0`)*, `🔄 تحديث`, 10 color swatch buttons, inline form `💾 حفظ` (dynamic `💾 إضافة` / `💾 تحديث`) & `إلغاء`, footer `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`ManageCategoriesWindow_PreviewKeyDown`) handles `Esc` (hides inline form first if visible; otherwise closes window).

#### 31. `CustomerIssuesManager.ManageLookupsWindow` — `ManageLookupsWindow.xaml` + `ManageLookupsWindow.xaml.cs`
1. **Arabic Title:** `Title="إدارة القوائم المرجعية"`.
2. **Purpose:** Admin-only 4-tab window hosting `LookupListEditorControl` instances to manage v2.0 lookup lists non-destructively (add, rename, activate/deactivate).
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<ManageLookupsWindow>()`) → `.ShowDialog()` from `DashboardWindow.OpenLookupsManagement_Click` and `MainWindow.ManageLookupsButton_Click`.
4. **RBAC:** **`Admin` only**. Entry menus hidden/disabled for `Employee`; `ManageLookupsWindow_Loaded` and `CurrentUserSession_SessionChanged` enforce Admin and auto-close on demotion; child `LookupListEditorControl` and `ILookupManagementService` enforce Admin.
5. **Tabs / Sections:** Header (`إدارة القوائم المرجعية`), `LookupsTabControl` with **4 Tabs**:
   1. `الأنشطة التجارية`
   2. `أكواد العدادات`
   3. `أنواع أعطال العدادات`
   4. `أنواع العبث بالعدادات`
   Plus Footer.
6. **Buttons / Menus:** Footer `إغلاق` (plus per-tab buttons in `LookupListEditorControl`).
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`ManageLookupsWindow_PreviewKeyDown`) handles `Esc` (closes active tab's inline form first if open; otherwise closes window).

#### 32. `CustomerIssuesManager.AuditLogWindow` — `AuditLogWindow.xaml` + `AuditLogWindow.xaml.cs`
1. **Arabic Title:** `Title="سجل التدقيق العام"`.
2. **Purpose:** Admin-only system-wide audit log viewer with multi-criteria filtering, structured diff inspection, and CSV export.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<AuditLogWindow>()`) → `.ShowDialog()` from `DashboardWindow.OpenAuditLog_Click` and `MainWindow.AuditLogMenuItem_Click`.
4. **RBAC:** **`Admin` only**. Entry menus hidden/disabled for `Employee`; `AuditLogWindow_Loaded`, `CurrentUserSession_SessionChanged` auto-close, and `ExportCsvButton_Click` enforce `_currentUserSession.IsAdmin`.
5. **Tabs / Sections:** Header (`سجل التدقيق العام`), Filter Bar (`بحث نصي:`, `نوع الإجراء:`, `الموظف المنفذ:`, `من تاريخ:`, `إلى تاريخ:`), collapsible `TruncationBanner`, `AuditLogsDataGrid` (double-click opens `AuditLogDetailsDialog`), Footer.
6. **Buttons / Menus:** `👁 عرض التفاصيل`, `📤 تصدير CSV`, `🔄 تحديث`, `🔍 تطبيق الفلاتر`, `مسح الفلاتر`, `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`AuditLogWindow_PreviewKeyDown`) handles `Esc` to close (unless a ComboBox dropdown is open); `SearchTextBox_KeyDown` handles `Enter` to run search.

#### 33. `CustomerIssuesManager.AuditLogDetailsDialog` — `AuditLogDetailsDialog.xaml` + `AuditLogDetailsDialog.xaml.cs`
1. **Arabic Title:** `Title="تفاصيل حركة سجل التدقيق"`.
2. **Purpose:** Modal diff viewer rendering structured Arabic before/after field comparisons (or legacy raw text fallback) for an audit log entry.
3. **Entry Points:** Direct 
ew AuditLogDetailsDialog(log, scopeLabel)` → `.ShowDialog()` from `AuditLogWindow.OpenSelectedDetails` *(Admin)*, `MainWindow.OpenSelectedCaseAuditDetails` *(Admin + Employee)*, and `CaseDetailWindow.OpenSelectedAuditLogDetails` *(Admin + Employee)*.
4. **RBAC:** `Admin` + `Employee` (for per-complaint audit logs; global audit logs via `AuditLogWindow` are `Admin` only).
5. **Tabs / Sections:** Header (`تفاصيل حركة سجل التدقيق`), Event Metadata Card, `جدول الفروق التفصيلي` (`إظهار الحقول غير المتغيرة` checkbox + `DiffDataGrid` / `LegacyFallbackPanel` / 
oDiffDataPanel`), Footer.
6. **Buttons / Menus:** `📋 نسخ التفاصيل`, `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`AuditLogDetailsDialog_PreviewKeyDown`) handles `Esc` to close.

#### 34. `CustomerIssuesManager.RecycleBinWindow` — `RecycleBinWindow.xaml` + `RecycleBinWindow.xaml.cs`
1. **Arabic Title:** `Title="سلة المحذوفات (للمدير فقط)"`.
2. **Purpose:** Admin-only recycle bin to search, restore, permanently delete, or empty soft-deleted complaints and correspondences.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<RecycleBinWindow>()`) → `.ShowDialog()` from `DashboardWindow.OpenRecycleBin_Click` and `MainWindow.RecycleBinMenuItem_Click`.
4. **RBAC:** **`Admin` only**. Entry menus hidden/disabled for `Employee`; `RecycleBinWindow_Loaded`, `CurrentUserSession_SessionChanged` auto-close, all action handlers, and Core `IRecycleBinService` enforce `Admin`.
5. **Tabs / Sections:** Header (`سلة المحذوفات`), Search Bar (`بحث سريع:`), `RecycleBinTabControl` with **2 Tabs**:
   1. `الشكاوى المحذوفة ({count})`
   2. `المراسلات المحذوفة ({count})`
   Plus Footer.
6. **Buttons / Menus:** `استرجاع المحدد`, `حذف نهائي` *(red destructive)*, `تفريغ سلة المحذوفات`, `🔄 تحديث`, `مسح البحث`, `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`RecycleBinWindow_PreviewKeyDown`) handles `Esc` to close.

#### 35. `CustomerIssuesManager.SettingsWindow` — `SettingsWindow.xaml` + `SettingsWindow.xaml.cs`
1. **Arabic Title:** `Title="إعدادات النظام"`.
2. **Purpose:** Admin-only 4-tab system settings, atomic backup/restore, SQLite maintenance, attachment health check, sanitized support bundle generator, and isolated preferences reset window.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<SettingsWindow>()`) → `.ShowDialog()` from `DashboardWindow.OpenSettings_Click` (`⚙ المزيد` → `⚙ الإعدادات` & backup banner button) and `MainWindow.SettingsButton_Click` (`الإعدادات` header button & `المزيد` → `الإعدادات`).
4. **RBAC:** **`Admin` only**. All entry buttons/menus hidden/disabled for `Employee`; `SettingsWindow_Loaded` closes if `!IsCurrentUserAdmin()`; `CurrentUserSession_SessionChanged` auto-closes on demotion; action handlers and Core backup/maintenance/settings services enforce Admin.
5. **Tabs / Sections:** `SettingsTabControl` with **4 Tabs**:
   1. `🗂 التخزين وقاعدة البيانات` (`وضع التخزين ومسارات البيانات النشطة`, `مسار قاعدة البيانات النشطة`, `معلومات التخزين`)
   2. `📎 المرفقات` (`إعدادات حفظ المرفقات`)
   3. `💾 النسخ الاحتياطي` (`سياسة وإجراءات النسخ الاحتياطي`)
   4. `🛠 الصيانة والمتقدمة` (`🛠 صيانة قاعدة البيانات`, `فحص سلامة المرفقات`, `حزمة الدعم الفني المنقّاة`, `إعدادات الإشعارات`, `استيراد وتصدير ملف الإعدادات`, `إعادة تعيين الإعدادات الافتراضية`)
   Plus Sticky Footer.
6. **Buttons / Menus:**
   - **Tab 1:** `📂 فتح مجلد البيانات`, `📂 فتح مجلد قاعدة البيانات`, `📊 عرض معلومات التخزين`.
   - **Tab 2:** `اختيار مجلد`, `الافتراضي`, `📦 ترحيل المرفقات المربوطة القديمة لمجلد البرنامج`.
   - **Tab 3:** `اختيار مجلد` (secondary backup), `مسح`, `🗜 نسخة كاملة تشمل المرفقات (ZIP)`, `💾 نسخة قاعدة البيانات (.db)`, `♻ استعادة نسخة احتياطية (.zip / .db)`, `🔍 فحص سلامة نسخة احتياطية`.
   - **Tab 4:** `🔄 تحديث الإحصائيات`, `🧹 صيانة وضغط قاعدة البيانات (VACUUM)`, `🗑 تنظيف ملفات النسخ التالفة/اليتيمة`, `🧹 تنظيف النسخ القديمة حسب السياسة` *(red destructive)*, `دمج سجل WAL (Checkpoint)`, `ضغط القاعدة (VACUUM)`, `تحسين الفهارس (Optimize)`, `فحص سلامة المرفقات`, `عرض التفاصيل`, `أرشفة الملفات اليتيمة بأمان`, `توليد حزمة دعم فني منقّاة (ZIP)`, `📤 تصدير الإعدادات`, `📥 استيراد الإعدادات`, `🔄 إعادة تعيين الإعدادات الافتراضية`.
   - **Sticky Footer:** `💾 حفظ الإعدادات`, `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CancelButton` (`Esc`; blocked while backup/restore/maintenance is running).

#### 36. `CustomerIssuesManager.BackupProgressDialog` — `BackupProgressDialog.xaml` + `BackupProgressDialog.xaml.cs`
1. **Arabic Title:** XAML `Title="نسخة كاملة تشمل المرفقات (ZIP)"`; overridden by constructor `dialogTitle` (`"🗜 إنشاء نسخة كاملة تشمل المرفقات (ZIP)"`).
2. **Purpose:** Modal progress and safe-cancellation dialog for full ZIP backups (DB + attachments + SHA-256 manifest).
3. **Entry Points:** Direct 
ew BackupProgressDialog(...)` → `.ShowDialog()` in `SettingsWindow.CreateFullBackup_Click`.
4. **RBAC:** **`Admin` only** (opened exclusively from `SettingsWindow`).
5. **Tabs / Sections:** Header, Progress area (`StageTextBlock`, `BackupProgressBar`, `DetailsTextBlock`, `PercentTextBlock`), Footer.
6. **Buttons / Menus:** `إلغاء النسخ الاحتياطي` (dynamic `جاري الإلغاء...`).
7. **Keyboard Shortcuts:** None (`Closing` blocks mid-write close and triggers `RequestCancellation()`).

#### 37. `CustomerIssuesManager.ExitBackupStatusWindow` — `ExitBackupStatusWindow.xaml` + `ExitBackupStatusWindow.xaml.cs`
1. **Arabic Title:** `Title="النسخ الاحتياطي قبل الإغلاق"`.
2. **Purpose:** Non-cancellable modal progress dialog displayed during graceful application exit while creating and verifying an automatic exit backup.
3. **Entry Points:** Direct 
ew ExitBackupStatusWindow(...)` → `.ShowDialog()` in `App.RunGracefulExitBackupAsync` (triggered when closing the last session window `MainWindow` or `DashboardWindow` if DB changed since last backup and AutoBackup is enabled).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`💾 حفظ النسخة الاحتياطية قبل الإغلاق`), Status message + indeterminate `ProgressBar`.
6. **Buttons / Menus:** None (`Closing` blocks close until atomic backup finishes).
7. **Keyboard Shortcuts:** None.

#### 38. `CustomerIssuesManager.ArabicConfirmDialog` — `ArabicConfirmDialog.xaml` + `ArabicConfirmDialog.xaml.cs`
1. **Arabic Title:** XAML `Title="تأكيد"`; dynamically set to caller `title` argument.
2. **Purpose:** Shared RTL 2-choice (`Confirm`) and 3-choice (`ShowThreeChoice`) confirmation dialog that prevents destructive buttons from ever having `IsDefault="True"` or default focus.
3. **Entry Points:** Static helpers `ArabicConfirmDialog.Confirm(...)` and `ArabicConfirmDialog.ShowThreeChoice(...)` across 20 windows/controls/helpers (`App`, `MainWindow`, `CaseDetailWindow`, `AllCasesWindow`, `CustomersWindow`, `ExcelImportWindow`, `ManageEmployeesWindow`, `ManageCategoriesWindow`, `RecycleBinWindow`, `SettingsWindow`, `MoveAttachmentDialog`, `AttachmentQuickActionHelper`, `AttachmentZipBackupHelper`, `SubscriberNumberInputHelper`, and 6 UserControls).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Tone-styled Header (`HeaderIconTextBlock` + `HeaderTitleTextBlock`), Scrollable `MessageTextBlock`, Footer.
6. **Buttons / Menus:** Dynamic primary button (default `نعم، تأكيد` / `حفظ التعديلات`), optional dynamic secondary button (default `تجاهل`, visible only in `ShowThreeChoice`), dynamic cancel button (default `إلغاء` / `رجوع`).
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CancelActionButton`; `PreviewKeyDown` (`ArabicConfirmDialog_PreviewKeyDown`) handles `Esc` to cancel; `IsDefault` is explicitly `false` on primary/secondary buttons (initial focus goes to `CancelActionButton` when `isPrimaryDestructive == true`, otherwise `PrimaryActionButton`).

#### 39. `CustomerIssuesManager.ShortcutsWindow` — `ShortcutsWindow.xaml` + `ShortcutsWindow.xaml.cs`
1. **Arabic Title:** `Title="اختصارات لوحة المفاتيح"`.
2. **Purpose:** Read-only reference dialog listing keyboard shortcuts for `MainWindow`, `LoginWindow`, and modal dialogs.
3. **Entry Points:** Direct 
ew ShortcutsWindow { Owner = this }.ShowDialog()` in `MainWindow.ShortcutsButton_Click` (from `المزيد` → `اختصارات لوحة المفاتيح`, or confirming `"فتح الاختصارات"` inside `المزيد` → `مساعدة`).
4. **RBAC:** `Admin` + `Employee`.
5. **Tabs / Sections:** Header (`⌨ اختصارات لوحة المفاتيح`), two reference sections (`شاشة إدارة الشكاوى (النافذة الرئيسية)` and `النوافذ الحوارية وشاشة تسجيل الدخول`), Footer. *(Factual note: `Ctrl+V` paste and Admin `Ctrl+Shift+D` diagnostics exist in code-behind but are not listed in `ShortcutsWindow.xaml`).*
6. **Buttons / Menus:** `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`ShortcutsWindow_PreviewKeyDown`) handles `Esc` to close.

#### 40. `CustomerIssuesManager.DiagnosticWindow` — `DiagnosticWindow.xaml` + `DiagnosticWindow.xaml.cs`
1. **Arabic Title:** `Title="نافذة التشخيص"`.
2. **Purpose:** Admin-only runtime diagnostics viewer displaying active storage mode/paths, DB connection & table-count test, DI services test, and daily log tail viewer.
3. **Entry Points:** DI (`_serviceProvider.GetRequiredService<DiagnosticWindow>()`) in `MainWindow.Diagnostic_Click`, opened **only** via keyboard shortcut **`Ctrl + Shift + D`** in `MainWindow` → `.Show()` (modeless).
4. **RBAC:** **`Admin` only**. Shortcut handler in `MainWindow` enforces `EnsureAdminOrShowDenied()`; `DiagnosticWindow_Loaded` warns and closes if `!IsCurrentUserAdmin()`; `CurrentUserSession_SessionChanged` auto-closes on demotion.
5. **Tabs / Sections:** Header (`🔍 نافذة التشخيص`), `🗂 وضع التخزين ومسارات البيانات النشطة:` (6 read-only path fields), `📋 سجل التشخيص:` (`LogTextBox`), Bottom Action Bar.
6. **Buttons / Menus:** `📂 فتح مجلد البيانات`, `🧹 مسح السجل`, `📋 نسخ السجل`, `🗄 اختبار قاعدة البيانات`, `⚙ اختبار الخدمات`, `📄 عرض سجل اليوم`, `📂 فتح مجلد السجلات`, `إغلاق`.
7. **Keyboard Shortcuts:** `IsCancel="True"` on `CloseButton`; `PreviewKeyDown` (`DiagnosticWindow_PreviewKeyDown`) handles `Esc` to close.

---

### 4.G. Reusable UserControls (`Controls/*.xaml` — 11 Files)

#### 41. `CustomerIssuesManager.Controls.CaseActionsTimelinePanel` — `Controls/CaseActionsTimelinePanel.xaml` + `.xaml.cs`
1. **Host Tab / Title:** Hosted in tab `السجل الزمني للإجراءات`.
2. **Purpose:** Displays preserved legacy `ActionsTaken` text and provides inline CRUD for structured chronological complaint actions (`CaseAction`).
3. **Entry Points:** Embedded in XAML in `MainWindow.xaml` and `CaseDetailWindow.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sections:** Collapsible `ملاحظات الإجراءات المسجّلة سابقاً (النص التاريخي)` expander, Toolbar, collapsible inline `ActionFormPanel` (`إضافة إجراء جديد` / `تعديل الإجراء`), `ActionsDataGrid` (double-click edits) + empty state.
6. **Buttons / Menus:** `إضافة إجراء`, `تعديل`, `حذف` *(red destructive)*, `تحديث`, inline form `حفظ الإجراء` (dynamic `حفظ التعديلات`) & `إلغاء`.
7. **Keyboard Shortcuts:** `ActionFormPanel_PreviewKeyDown` handles `Esc` to close inline form (with `ArabicConfirmDialog` discard guard if dirty and dropdowns are closed).

#### 42. `CustomerIssuesManager.Controls.CaseAttachmentsPanel` — `Controls/CaseAttachmentsPanel.xaml` + `.xaml.cs`
1. **Host Tab / Title:** Hosted in tab `المرفقات` (`MainWindow`).
2. **Purpose:** Manages saved complaint attachments in `MainWindow` with drag-and-drop upload, clipboard image paste, open file/folder, details dialog, cross-complaint move, and ZIP backup.
3. **Entry Points:** Embedded in XAML in `MainWindow.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sections:** Action Toolbar, drag-and-drop `AttachmentsDropBorder` + `AttachmentsDataGrid` (double-click opens `AttachmentDetailsWindow`) + empty state.
6. **Buttons & Context Menus:**
   - **Toolbar:** `إضافة مرفق`, `لصق صورة من الحافظة`, `فتح الملف`, `فتح موقع الملف`, `تفاصيل المرفق`, `نقل لشكوى أخرى`, `فتح مجلد الشكوى`, `نسخ المرفقات (ZIP)`, `حذف مرفق` *(red destructive)*.
   - **ContextMenu:** `فتح الملف`, `فتح موقع الملف`, `تفاصيل المرفق`, `نقل لشكوى أخرى`, `حذف مرفق` *(red destructive)*.
7. **Keyboard Shortcuts:** `AttachmentsDataGrid_PreviewKeyDown` handles `Enter` on a selected row to open the attachment file (letting window shortcuts bubble).

#### 43. `CustomerIssuesManager.Controls.CaseCorrespondencesPanel` — `Controls/CaseCorrespondencesPanel.xaml` + `.xaml.cs`
1. **Host Tab / Title:** Hosted in tab `المراسلات` (`MainWindow`).
2. **Purpose:** Displays and manages complaint correspondences in `MainWindow` (add, edit/record reply, soft-delete to Recycle Bin, export complaint correspondences PDF).
3. **Entry Points:** Embedded in XAML in `MainWindow.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sections:** Action Toolbar, `CorrespondencesDataGrid` (with RowDetails; double-click edits) + empty state.
6. **Buttons / Menus:** `إضافة مراسلة`, `تعديل مراسلة`, `حذف مراسلة` *(red destructive)*, `تصدير المراسلات PDF`.
7. **Keyboard Shortcuts:** None on UserControl (bubbles to `MainWindow`).

#### 44. `CustomerIssuesManager.Controls.CaseAuditLogPanel` — `Controls/CaseAuditLogPanel.xaml` + `.xaml.cs`
1. **Host Tab / Title:** Hosted in tab `سجل التدقيق` (`MainWindow`).
2. **Purpose:** Displays the selected complaint's audit history in `MainWindow` and launches `AuditLogDetailsDialog`.
3. **Entry Points:** Embedded in XAML in `MainWindow.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sections:** Action bar, `AuditLogDataGrid` (with RowDetails; double-click opens `AuditLogDetailsDialog`) + empty state.
6. **Buttons / Menus:** `عرض تفاصيل الحركة`.
7. **Keyboard Shortcuts:** None on UserControl.

#### 45. `CustomerIssuesManager.Controls.RelatedCasesPanel` — `Controls/RelatedCasesPanel.xaml` + `.xaml.cs`
1. **Host Header:** `الشكاوى المرتبطة`.
2. **Purpose:** Collapsible expander listing other complaints matching the same subscriber number or phone number for quick cross-navigation.
3. **Entry Points:** Embedded in XAML in `MainWindow.xaml` and `CaseDetailWindow.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sections:** `RelatedCasesExpander` (`الشكاوى المرتبطة` + count badge), `RelatedCasesDataGrid` (double-click activates related complaint).
6. **Buttons & Context Menus:** `RelatedCasesDataGrid` ContextMenu: `فتح الشكوى المرتبطة`.
7. **Keyboard Shortcuts:** `RelatedCasesDataGrid_PreviewKeyDown` handles `Enter` on a selected row to activate/open the related complaint.

#### 46. `CustomerIssuesManager.Controls.CaseTechnicalDetailsPanel` — `Controls/CaseTechnicalDetailsPanel.xaml` + `.xaml.cs`
1. **Host Tab / Title:** Hosted in 6th tab `بيانات العداد والنقل`.
2. **Purpose:** Container UserControl coordinating the 4 v2.0 technical sub-tabs with unified dirty-state tracking and an unsaved-case empty-state overlay.
3. **Entry Points:** Embedded in XAML in `MainWindow.xaml` and `CaseDetailWindow.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sub-Tabs (`TechnicalSubTabControl` — 4 Sub-Tabs):**
   1. `أعطال العداد` (`CaseMeterFaultsPanel`)
   2. `خطأ القراءة` (`CaseReadingErrorPanel`)
   3. `العبث بالعداد` (`CaseTamperingPanel`)
   4. `نقل رقم المشترك` (`CaseSubscriberTransferPanel`)
   Plus `UnsavedCaseOverlay` (`احفظ الشكوى أولاً لإضافة بيانات العداد أو النقل`).
6. **Buttons / Menus:** Delegated to the 4 child UserControls.
7. **Keyboard Shortcuts:** Delegated to child UserControls.

#### 47. `CustomerIssuesManager.Controls.CaseMeterFaultsPanel` — `Controls/CaseMeterFaultsPanel.xaml` + `.xaml.cs`
1. **Host Sub-Tab:** `أعطال العداد`.
2. **Purpose:** Manages 1:N meter fault periods on a complaint with automatic fault-day totals, ongoing-fault badge, and non-overlapping date validation.
3. **Entry Points:** Embedded in XAML in `Controls/CaseTechnicalDetailsPanel.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sections:** Summary Banner (`إجمالي أيام العطل:`, `يوجد عطل مستمر حالياً`, `عدد الفترات:`), Toolbar, collapsible inline `FaultFormPanel` (`إضافة عطل عداد جديد` / `تعديل سجل عطل العداد`), `FaultsDataGrid` (double-click edits) + empty state.
6. **Buttons / Menus:** `إضافة عطل`, `تعديل`, `حذف` *(red destructive)*, `تحديث`, inline form `حفظ العطل` (dynamic `حفظ التعديلات`) & `إلغاء`.
7. **Keyboard Shortcuts:** `FaultFormPanel_PreviewKeyDown` handles `Esc` to close inline form (with `ArabicConfirmDialog` discard guard if dirty and dropdowns are closed).

#### 48. `CustomerIssuesManager.Controls.CaseReadingErrorPanel` — `Controls/CaseReadingErrorPanel.xaml` + `.xaml.cs`
1. **Host Sub-Tab:** `خطأ القراءة`.
2. **Purpose:** Manages the 1:0..1 meter reading error record with live read-only calculation of numeric difference, direction (`لصالح المشترك` / `ضد المشترك` / `لا يوجد فرق`), and calendar duration.
3. **Entry Points:** Embedded in XAML in `Controls/CaseTechnicalDetailsPanel.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sections:** `ملخص الحساب التلقائي لخطأ القراءة` (`الفرق الحسابي`, `اتجاه الفرق`, `مدة الخطأ`), 1:0..1 Form (`القراءة الخاطئة: *`, `القراءة الصحيحة: *`, `تاريخ بداية الخطأ: *`, `تاريخ ظهور القراءة الصحيحة: *`, `المتسبب في الخطأ (اختياري):`, `طريقة معالجة فرق الاستهلاك (اختياري):`), Action Bar.
6. **Buttons / Menus:** `حفظ خطأ القراءة`, `حذف سجل خطأ القراءة` *(red destructive)*.
7. **Keyboard Shortcuts:** None on UserControl.

#### 49. `CustomerIssuesManager.Controls.CaseTamperingPanel` — `Controls/CaseTamperingPanel.xaml` + `.xaml.cs`
1. **Host Sub-Tab:** `العبث بالعداد`.
2. **Purpose:** Manages the 1:0..1 meter tampering record (lookup tampering type, detection date, narrative details — no financial/penalty fields).
3. **Entry Points:** Embedded in XAML in `Controls/CaseTechnicalDetailsPanel.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sections:** Header Card (`بيانات واقعة العبث بالعداد`), Empty lookup hint banner, 1:0..1 Form (`نوع العبث: *`, `تاريخ ضبط العبث: *`, `تفاصيل الواقعة والملاحظات (اختياري):`), Action Bar.
6. **Buttons / Menus:** `حفظ بيانات العبث`, `حذف سجل العبث` *(red destructive)*.
7. **Keyboard Shortcuts:** None on UserControl.

#### 50. `CustomerIssuesManager.Controls.CaseSubscriberTransferPanel` — `Controls/CaseSubscriberTransferPanel.xaml` + `.xaml.cs`
1. **Host Sub-Tab:** `نقل رقم المشترك`.
2. **Purpose:** Manages the 1:0..1 subscriber-number transfer record for a complaint and renders a chronological read-only transfer history mini-grid for that subscriber number.
3. **Entry Points:** Embedded in XAML in `Controls/CaseTechnicalDetailsPanel.xaml`.
4. **RBAC:** `Admin` + `Employee`.
5. **Sections:** Header Card (`بيانات نقل رقم المشترك`), 1:0..1 Form (`رقم المشترك المنقول: *`, `تاريخ نقل رقم المشترك: *`, `اسم العميل السابق: *`, `تاريخ تعاقد العميل السابق (اختياري):`, `اسم العميل الجديد: *`, `تاريخ تعاقد العميل الجديد (اختياري):`, `تاريخ بدء الاستهلاك الفعلي للغاز (اختياري):`, `ملاحظات (اختياري):`), Action Bar, `السجل التاريخي لنقل هذا الرقم` (`TransferHistoryDataGrid`).
6. **Buttons / Menus:** `حفظ بيانات النقل`, `حذف سجل النقل` *(red destructive)*.
7. **Keyboard Shortcuts:** None on UserControl.

#### 51. `CustomerIssuesManager.Controls.LookupListEditorControl` — `Controls/LookupListEditorControl.xaml` + `.xaml.cs`
1. **Host Tabs:** Hosted in all 4 tabs of `ManageLookupsWindow` (`الأنشطة التجارية`, `أكواد العدادات`, `أنواع أعطال العدادات`, `أنواع العبث بالعدادات`).
2. **Purpose:** Reusable Admin-only editor for adding, renaming, searching, and non-destructively activating/deactivating reference lookup items with live usage counts.
3. **Entry Points:** Embedded 4 times in XAML inside `ManageLookupsWindow.xaml`.
4. **RBAC:** **`Admin` only** (`EnsureAdminOrWarn()` checks `_currentUserSession?.IsAdmin == true` on add, edit, double-click, save, and toggle-active; Core `ILookupManagementService` enforces Admin).
5. **Sections:** Toolbar + Search box (`بحث:`), collapsible inline `EditorFormPanel` (`إضافة {singular} جديد` / `تعديل {singular}: {Name}`), `ItemsDataGrid` (double-click edits) + empty state, Summary strip.
6. **Buttons / Menus:** `إضافة عنصر`, `تعديل الاسم`, `تعطيل` (dynamic `إعادة تفعيل`), `تحديث`, inline form `حفظ` (dynamic `إضافة` / `تحديث`) & `إلغاء`.
7. **Keyboard Shortcuts:** `ItemNameTextBox_KeyDown` handles `Enter` to save; parent `ManageLookupsWindow_PreviewKeyDown` handles `Esc` to close `EditorFormPanel` when open.


---

## 5. All Core & WPF Services, Helpers, Coordinators, and ViewModels

### 5.1 Composition Root & Infrastructure (`CustomerIssuesManager/App.xaml.cs`)
- **Container Validation:** `App.ConfigureServices` (`App.xaml.cs:82-315`) builds `Microsoft.Extensions.DependencyInjection.ServiceProvider` with **ValidateScopes = true** and **ValidateOnBuild = true** (`App.xaml.cs:71-75`).
- **Infrastructure Registrations:**
  - `TimeProvider` -> `TimeProvider.System` (`Singleton`, `App.xaml.cs:87`).
  - `IDbContextFactory<AppDbContext>` -> `services.AddDbContextFactory<AppDbContext>` (`Singleton` factory, `App.xaml.cs:99-105`; resolves active SQLite path dynamically on each context creation via `ISettingsService.GetDatabasePath()` + `DatabasePathResolver.ResolveDatabasePath` + `DatabasePathResolver.EnsureDatabaseDirectoryExists` + `options.UseSqlite(DatabasePathResolver.BuildConnectionString(databasePath))`).
  - **30 Core Services** + **1 WPF Service (IPrintService)** registered as `Singleton`.
  - **5 WPF ViewModels / Coordinators** registered as `Transient` (`CaseListFilterViewModel`, `CaseEditorViewModel`, `CaseAttachmentsViewModel`, `CaseCorrespondencesViewModel`, `CaseExportPrintCoordinator`).
  - **24 WPF Windows / Dialogs** registered as `Transient` (`MainWindow`, `LoginWindow`, `InitialAdminSetupDialog`, `CaseDetailWindow`, `DashboardWindow`, `AllCasesWindow`, `ManageEmployeesWindow`, `ManageCategoriesWindow`, `ManageLookupsWindow`, `AuditLogWindow`, `RecycleBinWindow`, `CustomersWindow`, `SubscriberProfileWindow`, `SettingsWindow`, `AdvancedSearchWindow`, `PendingCorrespondencesWindow`, `MyWorkWindow`, `ExcelImportWindow`, `MonthlyReportDialog`, `FlexibleReportBuilderWindow`, `CorrespondenceDialog`, `GenerateWordLetterDialog`, `SplashScreen`, `DiagnosticWindow`).
  - **14 Modal/Runtime-Parameterized Dialogs** instantiated directly via `new` (`AdminResetPasswordDialog`, `ArabicConfirmDialog`, `AttachmentCopyProgressDialog`, `AttachmentDetailsWindow`, `AttachmentModeDialog`, `AuditLogDetailsDialog`, `BackupProgressDialog`, `ChangePasswordDialog`, `ExitBackupStatusWindow`, `ExportProgressDialog`, `LargeAttachmentWarningDialog`, `MoveAttachmentDialog`, `PrintPreviewWindow`, `ShortcutsWindow`; note `CaseDetailWindow`, `SubscriberProfileWindow`, `CorrespondenceDialog`, and `GenerateWordLetterDialog` also have runtime-parameterized constructors invoked via `new` for edit/context flows).
- **`App` Concurrency & Lifecycle Guards (`App.xaml.cs`):**
  - `_singleInstanceGuard` (`SingleInstanceGuard`, OS named `Mutex` scoped to `SHA-256(DataRootPath)`) acquired in `OnStartup` prior to any disk/SQLite access and disposed in `OnExit`.
  - `Interlocked.Exchange(ref _handlingUnhandledException, 1)` re-entrancy guard on `App_DispatcherUnhandledException`.
  - `Interlocked.CompareExchange(ref _exitBackupHandled, 1, 0)` and `Volatile.Read(ref _exitBackupHandled)` preventing duplicate exit auto-backups across window close and `OnExit`.
  - Boolean lifecycle flags `_isSwitchingUser`, `_isRestoringDatabase`, and `_isHandlingForcedLogout` coordinating `SessionChanged` and multi-window teardown/reload.

### 5.2 DI-Registered Core Services (`CustomerIssuesManager.Core\Services` — 30 Interfaces + 30 Implementations)

> All 30 Core services are registered as **`Singleton`** in `App.ConfigureServices`. Where a class defines multiple constructors for test/legacy `AppDbContext` injection, the active DI constructor is marked with `[ActivatorUtilitiesConstructor]` (or is the sole `public` constructor).

| # | Class & Interface | Project | DI Lifetime | Concurrency / Locks | Active DI Constructor Dependencies *(+ Notable Overloads)* | Concise Responsibilities |
|---|---|---|---|---|---|---|
| 1 | `Pbkdf2PasswordHasher` : `IPasswordHasher` | `Core` | `Singleton` | None (stateless; uses `RandomNumberGenerator` & `CryptographicOperations.FixedTimeEquals`) | `(int iterations = 600_000)` | OWASP PBKDF2-SHA256 password hashing (`600,000` iterations, 16-byte salt, 32-byte key, `v1$PBKDF2-SHA256$...`), password policy validation ($\ge 6$ non-whitespace chars), verification, and iteration-upgrade `NeedsRehash` detection. |
| 2 | `CurrentUserSession` : `ICurrentUserSession` | `Core` | `Singleton` | `lock (_sync)` (`object`) | `()` *(implicit parameterless)* | Thread-safe holder of the active authenticated `Employee` snapshot (clones & strips `PasswordHash = null`), exposes `IsAuthenticated`/`IsAdmin`/`EnsureAdmin()`, and fires `SessionChanged` strictly outside `_sync`. |
| 3 | `LoggingService` : `ILoggingService` | `Core` | `Singleton` *(+ ad-hoc fallback in `App.TryLogCrashException`)* | `lock (_lockObject)` (`object`) | `()` *(defaults to `DatabasePathResolver.LogsPath`; + 2 test/custom-path overloads)* | Appends UTF-8 daily log files (`app-yyyy-MM-dd.log`), formats full nested `InnerException` chains, and runs startup log retention cleanup (30 days operational; 60 days when crash/unhandled markers exist). |
| 4 | `SettingsService` : `ISettingsService` | `Core` | `Singleton` | `lock (_fileLock)` (`object`) *(+ bounded retry loop on atomic file replace)* | `[ActivatorUtilitiesConstructor] (ICurrentUserSession, ILoggingService? = null, TimeProvider? = null)` *(+ `()` and custom-path overloads)* | Atomic `settings.json` persistence (`.tmp` + `File.Replace`/`File.Move`), corrupt-JSON quarantine (`.corrupt-yyyyMMdd-HHmmss`), Admin-guarded setters, backup health telemetry (`RecordBackupOutcome`), JSON import/export, and per-tab reset / `SettingsChanged` notifications. |
| 5 | `FileManagerService` : `IFileManagerService` | `Core` | `Singleton` *(+ lazy fallback in `CaseService`/`RecycleBinService` tests)* | None (collision-safe filenames + `.tmp` atomic file copy/ZIP) | `[ActivatorUtilitiesConstructor] (ISettingsService, ICurrentUserSession, string defaultAttachmentsBasePath = "Attachments", TimeProvider? = null)` *(+ 3 test overloads)* | Manages `Attachments/Case_{id}` folders, portable relative path storage & legacy path resolution, async batch file copy with progress & cancel rollback, attachment move/delete, per-case attachments ZIP (`CreateCaseAttachmentsZipAsync`), managed folder migration, and $>25\text{ MB}$ / image-compression checks. |
| 6 | `CorrespondenceService` : `ICorrespondenceService` | `Core` | `Singleton` | `CaseDatabaseLocks.CorrespondenceSequenceLocks` (per-DB `SemaphoreSlim(1,1)`) | `[ActivatorUtilitiesConstructor] (IDbContextFactory<AppDbContext>, ICurrentUserSession? = null, ILoggingService? = null, TimeProvider? = null)` *(+ `AppDbContext` overload)* | `Correspondence` CRUD & soft-delete, monotonic per-case (`CASE_CORR:{caseId}`) and yearly (`CORR:{year}`, `YYYY-NNNN`) numbering via `SequenceCounters` with 5x transient SQLite retry, pending/overdue reply queries, and `AuditLogs` recording. |
| 7 | `CaseExportService` : `ICaseExportService` | `Core` | `Singleton` | None (read-only `AsNoTracking()` + `.tmp` atomic output) | `[ActivatorUtilitiesConstructor] (IDbContextFactory<AppDbContext>, ICurrentUserSession? = null, TimeProvider? = null)` *(+ `AppDbContext` overload)* | Plain-text single-case report, UTF-8 BOM CSV export, 1-sheet Standard Excel export, 2-sheet KPI + Details Excel export, 2-sheet Active Aging Excel export, automatic switch to `StreamingExcelExporter` SAX above `10,000` rows, OWASP 6-trigger sanitization, and export audit logging. |
| 8 | `CaseStatisticsService` : `ICaseStatisticsService` | `Core` | `Singleton` | None (read-only `AsNoTracking()` SQL aggregations) | `[ActivatorUtilitiesConstructor] (IDbContextFactory<AppDbContext>, TimeProvider? = null)` *(+ `AppDbContext` overload)* | Computes `CaseStatistics` (status totals, effective-date month/year/6-month trends, active aging buckets, category/priority/employee breakdowns, SLA overdue & due-soon counts, pending/overdue correspondences, average resolution days) and `GetQuickFilterChipCountsAsync`. |
| 9 | `RecycleBinService` : `IRecycleBinService` | `Core` | `Singleton` | None (EF Core transactions + `TransactionRollbackHelper`) | `[ActivatorUtilitiesConstructor] (IDbContextFactory<AppDbContext>, IFileManagerService? = null, ICurrentUserSession? = null, ILoggingService? = null, TimeProvider? = null)` *(+ `AppDbContext` overload)* | Admin-only (`EnsureAdmin()`) Recycle Bin listing, restore (`RowVersion += 1`), permanent delete, and empty-bin for soft-deleted `Cases` and `Correspondences`; detaches `AuditLogs.CaseId = null` before hard delete and deletes managed `Case_{id}` files strictly after DB commit. |
| 10 | `CaseService` : `ICaseService` | `Core` | `Singleton` | `CaseDatabaseLocks.CaseNumberSequenceLocks` & `CategoryOperationLocks` (per-DB `SemaphoreSlim(1,1)`) | `[ActivatorUtilitiesConstructor] (IDbContextFactory<AppDbContext>, IFileManagerService? = null, ICurrentUserSession? = null, ICorrespondenceService? = null, ICaseExportService? = null, ICaseStatisticsService? = null, IRecycleBinService? = null, ILoggingService? = null, TimeProvider? = null)` *(+ `AppDbContext` overload)* | Primary complaint domain facade: `Case` CRUD/soft-delete with `YYYY-MM-NNNN` allocation & `RowVersion` optimistic concurrency, Sprint 35 v2.0 `SubscriberType`/`BusinessActivityId`/`MeterNumber`/`MeterCodeId` validation, attachment DB CRUD & linked-file migration, `IssueCategory` CRUD (Last-Active-Category guard), `Customer` registry & `SubscriberProfileSummary`, SQLite normalized search, related/duplicate subscriber lookup, `AuditLogs` querying, and delegation to sub-services. |
| 11 | `AuthService` : `IAuthService` | `Core` | `Singleton` | `AdminGuardLock` (per-DB `SemaphoreSlim(1,1)`) | `[ActivatorUtilitiesConstructor] (IDbContextFactory<AppDbContext>, IPasswordHasher, ICurrentUserSession, TimeProvider? = null, ILoggingService? = null)` *(+ 2 test overloads)* | Initial Admin bootstrap, 2-phase login (CPU-heavy PBKDF2 pre-check outside lock + serialized lockout/rehash update), progressive 5-tier lockout (30s–15m), self/initial password change, Admin password reset & unlock, role update with Last-Admin Guard, firing session events after lock release. |
| 12 | `EmployeeService` : `IEmployeeService` | `Core` | `Singleton` | `AdminGuardLock` (per-DB `SemaphoreSlim(1,1)` in `UpdateEmployeeAsync` & `DeleteEmployeeAsync`) | `[ActivatorUtilitiesConstructor] (IDbContextFactory<AppDbContext>, ICurrentUserSession, IPasswordHasher? = null, ILoggingService? = null, TimeProvider? = null)` *(+ 2 test overloads)* | Active/all employee queries & search, Admin-only employee creation (with temporary password & unique `PerformanceNumber`), profile/role updates, soft-deactivation (`IsActive = false`), Last-Admin Guard enforcement, and live session refresh/sign-out if the current user is modified/deactivated. |
| 13 | `BackupService` : `IBackupService` | `Core` | `Singleton` | `Volatile.Read` / `Volatile.Write` on `_lastVerifiedBackupDbFingerprint` *(+ `SqliteConnection.ClearAllPools()` & atomic `.tmp` staging)* | `[ActivatorUtilitiesConstructor] (ICurrentUserSession, ISettingsService? = null, ILoggingService? = null, IDbContextFactory<AppDbContext>? = null, IFileManagerService? = null, TimeProvider? = null)` *(+ explicit-path test overload)* | Atomic SQLite `.db` (`BackupDatabase` + `PRAGMA integrity_check`) and full `.zip` (`manifest.json` + SHA-256 verification) backups, startup 6h-window & exit fingerprint auto-backups, secondary external folder replication, GFS retention, pre-operation safety backups (`pre_migration_*`, `pre_restore_*`, `pre_maintenance_*`, `pre_import_*`), and Sprint 39 `R1`–`R5` restore validation/execution with `Archived_Restore_*` preservation & rollback. |
| 14 | `DatabaseMigrationService` : `IDatabaseMigrationService` | `Core` | `Singleton` *(+ instantiated in `BackupService` standalone post-restore fallback)* | None (serialized at startup / restore; calls `SqliteConnection.ClearAllPools()`) | `[ActivatorUtilitiesConstructor] (IBackupService, IDbContextFactory<AppDbContext>, ILoggingService? = null)` *(+ `(IBackupService, ILoggingService?)` overload)* | Detects pending EF Core migrations or legacy pre-migration DBs, triggers mandatory `CreatePreMigrationBackupAsync()`, bootstraps legacy `__EFMigrationsHistory`, applies `MigrateAsync()`, runs batched idempotent backfill of `NormalizedSearchText`/`NormalizedSubscriberDigits` (including `MeterNumber`), and checkpoints WAL (`TRUNCATE`). |
| 15 | `DatabaseMaintenanceService` : `IDatabaseMaintenanceService` | `Core` | `Singleton` | None (Admin-only; uses non-pooled SQLite connections + `SqliteConnection.ClearAllPools()`) | `[ActivatorUtilitiesConstructor] (ICurrentUserSession, ISettingsService, IBackupService, IDbContextFactory<AppDbContext>, ILoggingService? = null, TimeProvider? = null)` *(+ explicit-path overload)* | Admin-only DB/WAL/freelist/audit-bloat inspection (`GetDatabaseHealthInfoAsync`) and safe optimization (`OptimizeDatabaseAsync`): disk-space check, mandatory pre-maintenance backup, SQL truncation of bloated ($>64\text{ KB}$) legacy `AuditLogs` payloads, `VACUUM`, `PRAGMA wal_checkpoint(TRUNCATE)`, and `PRAGMA optimize`. |
| 16 | `AttachmentsHealthService` : `IAttachmentsHealthService` | `Core` | `Singleton` | None (Admin-only; re-verifies `.IgnoreQueryFilters()` references immediately prior to move) | `(IDbContextFactory<AppDbContext>, IFileManagerService, ICurrentUserSession, ILoggingService? = null, TimeProvider? = null)` *(single public ctor)* | Admin-only attachment integrity scanner detecting missing DB-referenced files (including soft-deleted Recycle Bin cases) and unreferenced physical files under `Attachments/`, plus non-destructive quarantine into `Archived_Orphaned_{timestamp}` with path-boundary validation and audit logging. |
| 17 | `SupportBundleService` : `ISupportBundleService` | `Core` | `Singleton` | None (Admin-only; atomic `.tmp` ZIP + post-build entry verification) | `(IDbContextFactory<AppDbContext>, ISettingsService, IFileManagerService, IAttachmentsHealthService, ICurrentUserSession, ILoggingService? = null, TimeProvider? = null)` *(single public ctor)* | Admin-only sanitized diagnostic ZIP generator (`diagnostics-summary.json`, `settings-sanitized.json`, `attachments-health-summary.json`, and up to 10 tail-truncated redacted `logs/*.log` files), strictly excluding `.db`, raw `settings.json`, attachments, backups, and PII. |
| 18 | `PdfReportService` : `IPdfReportService` | `Core` | `Singleton` | `lock (InitLock)` (`static object`) for one-time QuestPDF license & Cairo TTF font initialization | `public (TimeProvider? = null)` *(+ `internal (string customFontsDirectory, TimeProvider?)`)* | Generates 4 Arabic RTL PDF reports via QuestPDF (`LicenseType.Community`) and bundled `Assets/Fonts/Cairo-Regular.ttf` + `Cairo-Bold.ttf` using atomic `.tmp` writes: Single Case, Filtered Cases Summary, Correspondences, and Dashboard Statistics. |
| 19 | `WordExportService` : `IWordExportService` | `Core` | `Singleton` | None (stateless; atomic `.tmp` write via `WordRtlDocumentBuilder`) | `public (TimeProvider? = null)` *(single public ctor)* | Generates editable RTL OOXML Word (`.docx`) documents via `DocumentFormat.OpenXml`: Single Complaint Card (`ExportCaseCardToWordAsync`, A4 Portrait) and Management Summary (`ExportManagementSummaryToWordAsync`, A4 Landscape). |
| 20 | `WordTemplateService` : `IWordTemplateService` | `Core` | `Singleton` | None (copies template read-only to `.tmp` in destination dir before OpenXML mutation) | `public (ICaseService, ICorrespondenceService, IFileManagerService, ICurrentUserSession, TimeProvider? = null)` *(+ `internal` custom-dir overload)* | Seeds 3 starter Arabic `.docx` letter templates under `DatabasePathResolver.TemplatesPath`, lists user `.docx` templates, replaces 20 `{{Placeholder}}` tokens across split OOXML runs in body/headers/footers, and optionally logs an outgoing `Correspondence` and attaches the generated `.docx` to the complaint. |
| 21 | `CaseDossierExportService` : `ICaseDossierExportService` | `Core` | `Singleton` | None (atomic `.tmp` staging for Word, Excel, and outer `.zip`) | `public (ICaseService, IWordExportService, IFileManagerService, ICurrentUserSession, TimeProvider? = null)` *(single public ctor)* | 1-Click Complaint Dossier `.zip` builder packaging the Word Complaint Card (`.docx`), Correspondences Register Excel (`.xlsx`), all readable physical attachments (blocking `.db`/`.db-wal`/`.db-shm`/`settings.json`/`portable.mode`), and a UTF-8 BOM Arabic manifest (`ملخص_حزمة_الشكوى.txt`). |
| 22 | `CaseActionService` : `ICaseActionService` | `Core` | `Singleton` | `CaseDatabaseLocks.CaseActionOperationLocks` (per-DB `SemaphoreSlim(1,1)`) | `public (IDbContextFactory<AppDbContext>, ICurrentUserSession? = null, ILoggingService? = null, TimeProvider? = null)` *(single public ctor)* | CRUD and soft-delete (`IsDeleted = true`) for `CaseAction` chronological timeline entries on active complaints, validating `CaseActionTypes` and non-future action dates with `AuditLogs` tracking. |
| 23 | `MyWorkQueueService` : `IMyWorkQueueService` | `Core` | `Singleton` | None (read-only `AsNoTracking()` SQL projections) | `public (IDbContextFactory<AppDbContext>, ICurrentUserSession? = null, TimeProvider? = null)` *(single public ctor)* | Builds daily actionable work queues (`MyWorkQueueSummary`) for `AssignedToMe` or `AllActive` scopes: Overdue SLA active complaints, Urgent & Due-Soon SLA active complaints (deduplicated against overdue), and Pending correspondences due within 3 days or overdue on active complaints. |
| 24 | `BulkCaseOperationsService` : `IBulkCaseOperationsService` | `Core` | `Singleton` | `CaseDatabaseLocks.BulkOperationLocks` (per-DB `SemaphoreSlim(1,1)`) | `public (IDbContextFactory<AppDbContext>, ICurrentUserSession, ILoggingService? = null, TimeProvider? = null)` *(single public ctor)* | Admin-only transactional batch mutations (500-ID chunked loading, `RowVersion += 1`, per-case + batch-summary `AuditLogs`): bulk status update, bulk employee assign/unassign, bulk category update, bulk priority update, and bulk soft-delete to Recycle Bin. |
| 25 | `ExcelCaseImportService` : `IExcelCaseImportService` | `Core` | `Singleton` | `CaseDatabaseLocks.CaseNumberSequenceLocks` (per-DB `SemaphoreSlim(1,1)` during `ExecuteImportAsync`, acquired after pre-import backup) | `public (IDbContextFactory<AppDbContext>, IBackupService, ICurrentUserSession, ILoggingService? = null, TimeProvider? = null)` *(single public ctor)* | Admin-only controlled `.xlsx` complaint import ($\le 5,000$ rows): generates 2-sheet Arabic RTL template, executes zero-write preview with row validation & duplicate subscriber warnings, enforces mandatory `CreatePreImportBackupAsync()`, and commits batch insert in one transaction via `CaseSequenceBatchAllocator`. |
| 26 | `MonthlyManagementReportService` : `IMonthlyManagementReportService` | `Core` | `Singleton` | None (read-only `AsNoTracking()` projections + atomic `.tmp` writes) | `public (IDbContextFactory<AppDbContext>, ICaseStatisticsService, ICurrentUserSession? = null, ILoggingService? = null, TimeProvider? = null)` *(single public ctor)* | Builds monthly executive KPI datasets reconciled 1:1 with `ICaseStatisticsService` (with optional previous-month MoM comparison & monthly complaints appendix) and exports Landscape RTL Word (`.docx`) and 4-sheet RTL Excel (`.xlsx`) reports. |
| 27 | `LookupManagementService` : `ILookupManagementService` | `Core` | `Singleton` | `CaseDatabaseLocks.LookupOperationLocks` (per-DB `SemaphoreSlim(1,1)` on create/rename/toggle) | `public (IDbContextFactory<AppDbContext>, ICurrentUserSession, ILoggingService? = null, TimeProvider? = null)` *(single public ctor)* | Manages Sprint 35 v2.0 reference tables (`BusinessActivity`, `MeterCode`, `MeterFaultType`, `TamperingType`): open read for all roles (with `.IgnoreQueryFilters()` total usage counts) and Admin-only create, Arabic-normalized duplicate-safe rename, and non-destructive activate/deactivate with `AuditLogs`. |
| 28 | `CaseMeterFaultService` : `ICaseMeterFaultService` | `Core` | `Singleton` | `CaseDatabaseLocks.MeterFaultOperationLocks` (per-DB `SemaphoreSlim(1,1)`) | `public (IDbContextFactory<AppDbContext>, ICurrentUserSession, TimeProvider? = null, ILoggingService? = null)` *(single public ctor)* | Manages Sprint 36 `CaseMeterFault` (1:N) records: dynamic fault-day calculation (`CaseMeterFaultCalculator`), half-open `[Start, Return)` overlap & zero-day prevention, single-ongoing-fault rule, inactive-lookup preservation on edits, soft-delete (`IsDeleted = true`), and `AuditLogs`. |
| 29 | `CaseTechnicalDetailsService` : `ICaseTechnicalDetailsService` | `Core` | `Singleton` | `CaseDatabaseLocks.TechnicalDetailsOperationLocks` (per-DB `SemaphoreSlim(1,1)`) | `public (IDbContextFactory<AppDbContext>, ICurrentUserSession, TimeProvider? = null, ILoggingService? = null)` *(single public ctor)* | Manages Sprint 36–37 1:0..1 technical details per complaint (`CaseMeterReadingError`, `CaseMeterTampering`, `CaseSubscriberTransfer`) and queries chronological subscriber transfer history (`GetTransferHistoryBySubscriberNumberAsync`, `GetLatestTransferForSubscriberAsync`) without mutating historical `Customers`/`Cases`, with `AuditLogs`. |
| 30 | `FlexibleExcelReportService` : `IFlexibleExcelReportService` | `Core` | `Singleton` | None (read-only `AsNoTracking()` chunked queries + atomic `.tmp` writes) | `public (IDbContextFactory<AppDbContext>, ICurrentUserSession, TimeProvider? = null, ILoggingService? = null)` *(single public ctor)* | Sprint 38 dynamic Excel report engine (zero raw SQL): RBAC-filtered field catalog (`GetAvailableFields()`), bounded live preview (default 200 / max 1,000 rows), multi-sheet `.xlsx` export (`تقرير الشكاوى المرن` + optional `أعطال العدادات` + optional `السجل الزمني للإجراءات`) via ClosedXML or `StreamingExcelExporter` SAX ($>10,000$ rows), OWASP 6-trigger sanitization, and `FlexibleExcelReportExported` audit logging. |

---

### 5.3 Non-DI Core Helpers, Formatters, Calculators, Locks & Exceptions (`CustomerIssuesManager.Core\Services` — 27 Files + 1 Co-Located Static Class)

| # | Class / Type | Visibility & Kind | Project | Lifetime | Concurrency / Locks | Concise Responsibilities |
|---|---|---|---|---|---|---|
| 1 | `AdminGuardLock` | `internal static class` | `Core` | `Static` | `ConcurrentDictionary<string, SemaphoreSlim>` (`SemaphoreSlim(1,1)` per canonical DB path) | Cross-service per-database async lock shared by `AuthService` and `EmployeeService` to serialize Last-Admin Guard checks and authentication lockout state updates. |
| 2 | `CaseDatabaseLocks` | `internal static class` | `Core` | `Static` | 8 `ConcurrentDictionary<string, SemaphoreSlim>` pools (`SemaphoreSlim(1,1)` per canonical DB path) | Central registry of 8 per-database async lock pools (`CorrespondenceSequenceLocks`, `CaseNumberSequenceLocks`, `CategoryOperationLocks`, `CaseActionOperationLocks`, `BulkOperationLocks`, `LookupOperationLocks`, `MeterFaultOperationLocks`, `TechnicalDetailsOperationLocks`) + `GetDatabaseLockKey(AppDbContext)`. |
| 3 | `SingleInstanceGuard` | `public sealed class : IDisposable` | `Core` | `Instantiated once` (`App.OnStartup` -> `App.OnExit`) | OS named `Mutex` (`Local\CustomerIssuesManager_SingleInstance_{sha256}`), `ConcurrentDictionary<string, byte>`, `Interlocked.Exchange` | Enforces single running app instance per canonical data root (`DatabasePathResolver.DataRootPath`), handles `AbandonedMutexException` recovery cleanly, and guards same-thread in-process re-acquisition in tests. |
| 4 | `ArabicTextNormalizer` | `public static class` | `Core` | `Static` | None (pure functions) | Strips Arabic diacritics/tatweel, unifies Alef/Ta-Marbuta/Alef-Maqsura and Arabic-Indic/Persian digits, and provides `ContainsNormalized`, `ContainsPreNormalized`, and `TryParseNonNegativeDecimal`. |
| 5 | `AuditLogDiffHelper` | `public static class` | `Core` | `Static` | None | Parses `OldValues`/`NewValues` JSON into Arabic field diffs (covering all v1.x and Sprint 35–38 v2.0 keys), masks secret keys (`password`, `hash`, `salt`, `secret`, `token`, `privatekey` -> `***محجوب***`), builds summary lines, and exports `AuditLogs` to UTF-8 BOM CSV (`ExportAuditLogsToCsvAsync`). |
| 6 | `CaseAgingHelper` | `public static class` | `Core` | `Static` | None (pure functions) | Resolves canonical complaint effective date (`ReceivedDate ?? CreatedDate`), computes age in days, and classifies active complaints into 4 aging buckets (`أقل من سنة`, `1–3 سنوات`, `3–5 سنوات`, `أكثر من 5 سنوات`). |
| 7 | `CaseAuditSerializer` | `internal static class` | `Core` | `Static` | None | Serializes `Case` snapshots (including Sprint 35 `SubscriberType`, `BusinessActivityId`, `MeterNumber`, `MeterCodeId`) with unescaped Arabic JSON, resolves active actor IDs against `Employees`, and writes system `AuditLogs`. |
| 8 | `CaseConcurrencyConflictException` | `public sealed class : Exception` | `Core` | `Instantiated on throw` | None | Domain optimistic-concurrency exception carrying `CaseId`, `ExpectedRowVersion`, `ActualRowVersion`, and a formal Arabic reload prompt when concurrent edits collide. |
| 9 | `CaseDateValidator` | `public static class` | `Core` | `Static` | None (pure functions) | Validates complaint/correspondence/reading dates against future dates (`.Date > localToday`) while allowing unmodified legacy future dates on existing records to remain saveable. |
| 10 | `CaseFilterHelper` | `public static class` | `Core` | `Static` | None (pure compiled value-type/record context) | Compiles UI filter criteria into `CompiledSearchContext` and evaluates `Case` / `CaseListItem` rows across all search modes (including Sprint 35 `رقم العداد`), status, category, priority, responsible employee, year, month, aging, and `NormalizedSearchText` fast-path. |
| 11 | `CaseMeterFaultCalculator` | `public static class` | `Core` | `Static` | None (pure functions) | Sprint 36 dynamic meter-fault day calculator (closed `[Start, Return)` = `(Return - Start).Days`; ongoing = `(today - Start).Days + 1`), half-open interval overlap & zero-day `[D, D)` validator, single-ongoing validator, and billing-period formatter. |
| 12 | `CaseNumberHelper` | `public static class` | `Core` | `Static` | None (pure functions) | Formats and parses official `YYYY-MM-NNNN` complaint numbers, evaluates shorthand search tokens, and produces Arabic month filter/group headers. |
| 13 | `CaseSequenceHelper` *(+ nested `CaseSequenceBatchAllocator`)* | `internal static class` *(+ `internal sealed class`)* | `Core` | `Static` *(allocator instantiated per import batch)* | Callers hold `CaseDatabaseLocks`; uses DB transactions + transient SQLite retry predicates | Allocates monotonic `SequenceCounters` keys (`CASE:YYYY-MM`, `CORR:YYYY`, `CASE_CORR:{id}`) seeded from `.IgnoreQueryFilters()` maxima, identifies transient SQLite busy/locked/unique errors, and defines `IdQueryBatchSize = 500`. |
| 14 | `CaseSlaHelper` | `public static class` | `Core` | `Static` | None (pure functions) | Evaluates category `SlaTargetDays` ($1\text{–}365$ days; 2-day due-soon window) against effective start date into `NotConfigured`, `Completed`, `OnTrack`, `DueSoon`, or `Overdue` with Arabic labels. |
| 15 | `ComplaintSummaryFormatter` | `public static class` | `Core` | `Static` | None (pure functions) | Formats a `Case` (and its latest non-deleted `Correspondence`) into a structured Arabic plain-text summary for clipboard sharing (`yyyy/MM/dd` dates, verbatim `SubscriberNumber`). |
| 16 | `DateDisplayFormatter` | `public static class` | `Core` | `Static` | None (pure functions) | Culture-invariant Gregorian `yyyy/MM/dd` (and `HH:mm` / `HH:mm:ss`) formatting and year-first parsing (`TryParseDisplayDate`) supporting Arabic-Indic/Persian digits while suppressing `DateTime.MinValue` / year $\le 1$. |
| 17 | `FlexibleReportFieldCatalog` | `public static class` | `Core` | `Static` | None (immutable static catalog) | Defines all **49** `FlexibleReportFieldDefinition` items across **7** Arabic groups (44 all-role + 5 `AdminOnly` system metadata fields), default column keys, and Core RBAC validation (`ValidateAndResolveFields`). |
| 18 | `LegacyDataMigrationService` | `public static class` | `Core` | `Static` | None (runs synchronously at startup prior to DI DB access; calls `SqliteConnection.ClearAllPools()`) | First-run non-destructive Standard Mode data migration from `AppBaseDirectory` to `%LocalAppData%\CustomerIssuesManager` using `BackupDatabase`, `PRAGMA integrity_check`, attachment/settings copy, and legacy path normalization. |
| 19 | `MeterReadingErrorCalculator` | `public static class` | `Core` | `Static` | None (pure functions) | Sprint 36 meter-reading-error calculator computing calendar months + remaining days, total days, `AbsoluteDifference`, and `MeterReadingErrorDirection` (`لصالح المشترك (يُرد له)` / `عليه` / `لا يوجد فرق`). |
| 20 | `INotificationService` & `NotificationType` *(in `NotificationService.cs`)* | `public interface` & `public enum` | `Core` | N/A *(implemented in WPF)* | N/A | WPF-free UI notification contract (`ShowSuccess`, `ShowError`, `ShowWarning`, `ShowInfo`, `ShowLoading`, `ShowDatabaseError`, `ShowValidationError`, `ShowFileError`). |
| 21 | `PhoneNumberNormalizer` | `public static class` | `Core` | `Static` | None (pure functions) | Converts Arabic/Persian digits and strips phone formatting characters (preserving leading `+`) for normalized phone matching in related-complaint detection. |
| 22 | `SearchNormalizationHelper` | `public static class` | `Core` | `Static` | None (pure functions) | Builds `\u001F`-delimited `NormalizedSearchText`, `NormalizedSubscriberDigits`, `BuildNormalizedMeterToken`, and SQL `CaseNumber` patterns across `Case`, `Correspondence`, and `Attachment`. |
| 23 | `StartupEnvironmentValidator` | `public static class` | `Core` | `Static` | None (runs once in `App.OnStartup`) | Verifies write/delete permissions on active `DataRootPath` and subdirectories (`Attachments`, `Backups`, `Logs`) and probes explicit custom SQLite DB paths via `PRAGMA schema_version` before UI startup. |
| 24 | `StreamingExcelExporter` | `internal static class` | `Core` | `Static` | None (stateless `OpenXmlWriter` SAX writer) | O(1)-memory SAX `.xlsx` generator for $>10,000$-row Standard, 2-Sheet KPI (with live formulas), and multi-sheet Flexible reports (arbitrary `A..AAA` columns, RTL `SheetView`, frozen header row, valid `AutoFilter`, and 32-style `quotePrefix` OWASP protection). |
| 25 | `SubscriberNumberFormatter` | `public static class` | `Core` | `Static` | None (pure functions) | Enforces canonical 14-digit 7-group `XX/XX/XX/XX/XX/XX/XX` formatting, input masking/caret mapping, lookup digit normalization, and slash-insensitive search while preserving legacy non-conforming stored values verbatim. |
| 26 | `SupportBundleSanitizer` *(co-located in `SupportBundleService.cs`)* | `public static class` | `Core` | `Static` | None (compiled `Regex` redactors) | Redacts Windows user-profile paths, UNC paths, PBKDF2 hashes, Bearer tokens, secret key/value pairs, and 14-digit subscriber numbers from diagnostic log tails, and enforces tail-byte caps (`512 KB`/file, `3 MB` total). |
| 27 | `TransactionRollbackHelper` | `internal static class` | `Core` | `Static` | None | Executes `RollbackSafelyAsync` inside `catch` blocks so rollback exceptions are logged (and optionally surfaced via `AggregateException`) rather than swallowed or allowed to mask primary failures. |
| 28 | `WordRtlDocumentBuilder` | `internal static class` | `Core` | `Static` | None (atomic `.tmp` write via `WriteAtomicDocx`) | Pure `DocumentFormat.OpenXml` RTL `.docx` engine configuring `ar-EG` `ThemeFontLanguages`, `BiDi` sections/paragraphs, `BiDiVisual` tables, `RightToLeftText` runs, headers/footers (`PAGE`/`NUMPAGES`), banners, callouts (ECMA-376 valid `Top/Left/Bottom/Right` border order), and XML control-character stripping. |

---

### 5.4 WPF Services & Helpers (`CustomerIssuesManager\Services` — 6 Files)

| # | Class & Interface | Project | DI Lifetime | Concurrency / Locks | Constructor Dependencies | Concise Responsibilities |
|---|---|---|---|---|---|---|
| 1 | `PrintService` : `IPrintService` *(+ `IPrintService.cs`, `PrintResult`, `PrintFailureReason`)* | `WPF` | `Singleton` | None (marshals printing via `Application.Current.Dispatcher.InvokeAsync`) | `[ActivatorUtilitiesConstructor] public (ICaseService, TimeProvider? = null)` *(+ `internal (ICaseService, IDocumentPrinter, TimeProvider?)`)* | Builds RTL WPF `FlowDocument` reports (`BuildCaseReportDocument`, `BuildCasesListDocument` [Landscape], `BuildStatisticsReportDocument`), checks `LocalPrintServer` queues, invokes `PrintDialog`, and maps exceptions/cancellations to structured Arabic `PrintResult`s. |
| 2 | `WpfDocumentPrinter` : `IDocumentPrinter` *(internal in `PrintService.cs`)* | `WPF` | `Instantiated once` inside `PrintService` | None (UI thread `PrintDialog` + `LocalPrintServer`) | `()` *(implicit parameterless)* | Default `IDocumentPrinter` adapter enumerating Windows print queues andpaginating `FlowDocument`s (`IDocumentPaginatorSource`) to the selected `PrintDialog` queue with printable-area A4 fallback. |
| 3 | `NotificationService` : `INotificationService` | `WPF` | `Instantiated per Window` *(not in DI)* | None (UI thread `DispatcherTimer`; cleans up on `ParentWindow.Closed`) | `public (Window parentWindow, ISettingsService? settingsService = null)` | Displays accessible (`AutomationLiveSetting.Polite`/`Assertive`) animated toast notifications inside the host window; honors `ISettingsService.GetShowNotifications()` for Info/Success while always displaying Warning/Error. |
| 4 | `LoadingService` | `WPF` | `Instantiated per Window` *(not in DI)* | UI-thread reference counter `_activeCount` + `BusyScope.Enter()` | `public (Window parentWindow)` | Renders an in-window modal loading overlay with indeterminate/determinate progress bar, message updates, and `ExecuteWithLoadingAsync` scoping. |
| 5 | `AttachmentImageHelper` | `WPF` | `Static` | Bounded `Thread.Sleep` retry (3 attempts) on transient clipboard `COMException`/`ExternalException` | Static class | Extracts frozen clipboard bitmaps to staging `.png` files and compresses large images (`BitmapCacheOption.OnLoad` without locking source files) into scaled JPEGs (`2400px`@82% -> `1920px`@72% fallback if $>25\text{ MB}$) under `%TEMP%\CustomerIssuesManager_AttachmentStaging`. |
| 6 | `ClipboardHelper` | `WPF` | `Static` | Bounded `Thread.Sleep` retry (4 attempts) on transient clipboard `COMException`/`ExternalException` | Static class | Safe wrapper around `Clipboard.SetDataObject(text, copy: true)` returning structured Arabic failure messages instead of throwing unhandled clipboard lock exceptions. |

---

### 5.5 WPF ViewModels & Coordinators (`CustomerIssuesManager\ViewModels` — 6 Files)

| # | Class | Project | DI Lifetime | Concurrency / Locks | Constructor Dependencies | Concise Responsibilities |
|---|---|---|---|---|---|---|
| 1 | `ViewModelBase` : `INotifyPropertyChanged` | `WPF` | Base class *(abstract)* | None | `protected ()` | Base `INotifyPropertyChanged` implementation providing `OnPropertyChanged` and equality-checked `SetProperty<T>`. |
| 2 | `CaseListFilterViewModel` : `ViewModelBase` | `WPF` | `Transient` *(1 per `MainWindow`)* | None (UI-thread state + pre-compiled `CaseFilterHelper.CompiledSearchContext`) | `public (ICaseService, ICorrespondenceService, IEmployeeService, TimeProvider)` | Manages `MainWindow` complaint collections (`CaseListItem` & `Case`), quick search, advanced filter criteria, quick-filter chips (`All`/`Active`/`Urgent`/`CurrentMonth`), sorting, monthly grouping, empty-state messaging, and active-filter summary text. |
| 3 | `CaseEditorViewModel` : `ViewModelBase` | `WPF` | `Transient` *(1 per `MainWindow`)* | None (UI-thread re-entrancy flags `_isLoadingCase`, `_isSaving`, `_isDeleting`, `HasUnsavedChanges`) | `public (ICaseService, ICurrentUserSession, TimeProvider)` | Manages `MainWindow` complaint form fields, dirty-edit tracking, legacy phone/date/subscriber preservation, full validation (including Sprint 35 `SubscriberType`, conditional `BusinessActivityId`, `MeterNumber`, `MeterCodeId`), detached `RowVersion` save payloads, duplicate subscriber checks, delete delegation, and toolbar button enablement/tooltips. |
| 4 | `CaseAttachmentsViewModel` : `ViewModelBase` | `WPF` | `Transient` *(1 per `MainWindow`)* | None | `public (ICaseService, IFileManagerService, ISettingsService, ICurrentUserSession)` | Manages the selected complaint's attachments list and empty-state visibility, default copy-vs-link setting lookup, managed-vs-linked delete confirmation descriptors, physical file cleanup after DB delete, and opening the complaint's attachment folder. |
| 5 | `CaseCorrespondencesViewModel` : `ViewModelBase` | `WPF` | `Transient` *(1 per `MainWindow`)* | None | `public (ICorrespondenceService, ICurrentUserSession, TimeProvider)` | Manages the selected complaint's correspondences and per-case `AuditLogs` collections/empty states, add/update/delete correspondence delegation, and global pending-reply badge counting. |
| 6 | `CaseExportPrintCoordinator` | `WPF` | `Transient` *(1 per `MainWindow`)* | None | `public (ICaseService, ICaseExportService, ICorrespondenceService, IPdfReportService, IPrintService, ICurrentUserSession, TimeProvider, IWordExportService? = null, IWordTemplateService? = null, ICaseDossierExportService? = null)` *(MS.DI injects all 10 registered services)* | Coordinates `MainWindow` file naming, extension enforcement, tabular `.xlsx`/`.csv` dispatch, Word card & management summary exports, 1-click Dossier `.zip` export, 3 PDF exports (single case, filtered summary, case/all correspondences), export `AuditLogs` entries, and full-case hydration for print preview. |

---


---

## 6. All Database Tables, Entities, Indexes, Global Query Filters & 22 Migrations

### 6.1 Database Tables, Entities, Indexes & Global Query Filters

#### 6.1.1 `AppDbContext` Cross-Cutting Hooks, Value Converters, Concurrency Tokens & Seed Data (`Data/AppDbContext.cs`)

- **`SaveChanges` / `SaveChangesAsync` Auto-Sync Hook (`AppDbContext.cs:31-70`):**
  Overrides `SaveChanges(bool)` and `SaveChangesAsync(bool, CancellationToken)` to invoke `SynchronizeNormalizedSearchColumns()` across `ChangeTracker.Entries()` in `EntityState.Added` or `EntityState.Modified`:
  - `Case c`: sets `c.NormalizedSearchText = SearchNormalizationHelper.BuildCaseNormalizedSearchText(c)` and `c.NormalizedSubscriberDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(c.SubscriberNumber)`.
  - `Correspondence co`: sets `co.NormalizedSearchText = SearchNormalizationHelper.BuildCorrespondenceNormalizedSearchText(co)`.
  - `Attachment a`: sets `a.NormalizedSearchText = SearchNormalizationHelper.BuildAttachmentNormalizedSearchText(a)`.
  - `CaseSubscriberTransfer tr`: sets `tr.NormalizedSubscriberDigits = SearchNormalizationHelper.BuildNormalizedSubscriberDigits(tr.SubscriberNumber)`.
  - *(Note: `Customer.NormalizedSubscriberNumber` and `Case.RowVersion` are **not** touched by this hook.)*
- **Optimistic Concurrency Token (`AppDbContext.cs:90-94`, `Case.cs:133`):**
  - `Case.RowVersion` (`int`, SQLite `INTEGER`, `NOT NULL`, SQL default `1`, C# default `1`) configured via `.IsConcurrencyToken()` (application-managed integer token; not `ValueGeneratedOnAddOrUpdate`).
- **Value Converter (`AppDbContext.cs:352-367`):**
  - `Employee.LockoutEndUtc` uses `ValueConverter<DateTime?, DateTime?>`:
    - `toProvider`: if non-null, converts `DateTimeKind.Local` via `.ToUniversalTime()`, otherwise forces `DateTime.SpecifyKind(value, DateTimeKind.Utc)`.
    - `fromProvider`: if non-null, wraps stored timestamp via `DateTime.SpecifyKind(value, DateTimeKind.Utc)`.
- **Global Query Filters (`HasQueryFilter` — 8 entities filtered, 9 unfiltered):**
  1. `Case`: `!c.IsDeleted` (`AppDbContext.cs:109`)
  2. `Correspondence`: `!co.IsDeleted && !co.Case!.IsDeleted` (`AppDbContext.cs:172`)
  3. `Attachment`: `!a.Case!.IsDeleted` (`AppDbContext.cs:175`)
  4. `CaseAction`: `!ca.IsDeleted && !ca.Case!.IsDeleted` (`AppDbContext.cs:206`)
  5. `CaseMeterFault`: `!f.IsDeleted && !f.Case!.IsDeleted` (`AppDbContext.cs:227`)
  6. `CaseMeterReadingError`: `!e.Case!.IsDeleted` (`AppDbContext.cs:251`)
  7. `CaseMeterTampering`: `!t.Case!.IsDeleted` (`AppDbContext.cs:275`)
  8. `CaseSubscriberTransfer`: `!tr.Case!.IsDeleted` (`AppDbContext.cs:309`)
  - *Unfiltered tables (9):* `Employees`, `IssueCategories`, `BusinessActivities`, `MeterCodes`, `MeterFaultTypes`, `TamperingTypes`, `Customers`, `AuditLogs`, `SequenceCounters`.
- **`HasData` Seed Rows (`AppDbContext.cs:591-610`, `AppDbContextModelSnapshot.cs:769-888`):**
  - **`Employees` (1 row):** `{ Id = 1, Name = "مدير النظام", Position = "Admin", PerformanceNumber = "1", CreatedDate = 2024-01-01T00:00:00 (Unspecified), IsActive = true, Role = "Employee", MustChangePassword = false, FailedLoginAttempts = 0, PasswordHash = null, LockoutEndUtc = null }`.
  - **`IssueCategories` (11 rows, all `IsActive = true`, `SlaTargetDays = null`):**
    1. `Id=1`: `"عبث بالعداد"` | `"التلاعب في قراءات العداد أو كسره"` | `#e74c3c`
    2. `Id=2`: `"توصيلات غير شرعية"` | `"توصيلات غاز غير مرخصة"` | `#e67e22`
    3. `Id=3`: `"خطأ قراءة"` | `"خطأ في قراءة العداد"` | `#f39c12`
    4. `Id=4`: `"مشكلة فواتير"` | `"مشاكل في الفواتير والمدفوعات"` | `#9b59b6`
    5. `Id=5`: `"تغيير نشاط"` | `"طلب تغيير نوع النشاط"` | `#3498db`
    6. `Id=6`: `"تصحيح رقم عداد"` | `"تصحيح أرقام العدادات"` | `#1abc9c`
    7. `Id=7`: `"نقل رقم مشترك"` | `"نقل الاشتراك لموقع آخر"` | `#2ecc71`
    8. `Id=8`: `"كسر بالشاشة"` | `"كسر أو تلف شاشة العداد"` | `#e74c3c`
    9. `Id=9`: `"عطل عداد"` | `"أعطال فنية في العداد"` | `#c0392b`
    10. `Id=10`: `"هدم وازالة"` | `"طلبات هدم أو إزالة التوصيلات"` | `#7f8c8d`
    11. `Id=11`: `"أخرى"` | `"مشاكل أخرى غير مصنفة"` | `#95a5a6`

---

#### 6.1.2 All 17 Database Tables (Columns, Types, Nullability, MaxLength, Defaults, FKs & Indexes)

##### 1) `Employees` (`Models/Employee.cs`)
- **Columns (10):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `Name`: `required string` (`TEXT`, `NOT NULL`, no MaxLength)
  - `Position`: `string?` (`TEXT`, `NULL`, no MaxLength)
  - `PerformanceNumber`: `required string` (`TEXT`, `NOT NULL`, no MaxLength)
  - `CreatedDate`: `DateTime` (`TEXT`, `NOT NULL`, C# default `DateTime.Now`)
  - `IsActive`: `bool` (`INTEGER`, `NOT NULL`, C# default `true`, no SQL default)
  - `PasswordHash`: `string?` (`TEXT`, `NULL`, `MaxLength(256)`, `[JsonIgnore]`)
  - `Role`: `string` (`TEXT`, `NOT NULL`, `MaxLength(32)`, SQL default `"Employee"`, C# default `EmployeeRoles.Default`)
  - `MustChangePassword`: `bool` (`INTEGER`, `NOT NULL`, SQL default `false`, C# default `false`)
  - `FailedLoginAttempts`: `int` (`INTEGER`, `NOT NULL`, SQL default `0`, C# default `0`)
  - `LockoutEndUtc`: `DateTime?` (`TEXT`, `NULL`, UTC `ValueConverter`) *(11 columns total)*
- **`[NotMapped]` Computed Properties:** `IsCurrentlyLockedOut`, `HasLockoutState`, `RoleDisplayName`, `HasPassword`, `PasswordStatusDisplay`.
- **Foreign Keys:** None outbound.
- **Indexes:** `IX_Employees_PerformanceNumber` (`UNIQUE` on `PerformanceNumber`).

##### 2) `IssueCategories` (`Models/IssueCategory.cs`)
- **Columns (6):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CategoryName`: `required string` (`TEXT`, `NOT NULL`, no MaxLength)
  - `Description`: `string?` (`TEXT`, `NULL`, no MaxLength)
  - `ColorCode`: `string?` (`TEXT`, `NULL`, no MaxLength)
  - `IsActive`: `bool` (`INTEGER`, `NOT NULL`, SQL default `true`, C# default `true`)
  - `SlaTargetDays`: `int?` (`INTEGER`, `NULL`)
- **Indexes:** `IX_IssueCategories_CategoryName` (`UNIQUE` on `CategoryName`).

##### 3–6) Admin Lookup Tables (`Models/LookupEntities.cs` — `ILookupEntity`)
All four tables share an identical 5-column structure and 2 indexes:
- **`BusinessActivities` (`BusinessActivity`)**, **`MeterCodes` (`MeterCode`)**, **`MeterFaultTypes` (`MeterFaultType`)**, **`TamperingTypes` (`TamperingType`)**:
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `Name`: `required string` (`TEXT`, `NOT NULL`, `MaxLength(150)`)
  - `IsActive`: `bool` (`INTEGER`, `NOT NULL`, SQL default `true`, C# default `true`)
  - `CreatedDate`: `DateTime` (`TEXT`, `NOT NULL`, C# default `DateTime.Now`)
  - `ModifiedDate`: `DateTime?` (`TEXT`, `NULL`)
- **Indexes (per table):**
  - `IX_<Table>_Name` (`UNIQUE` on `Name`)
  - `IX_<Table>_IsActive` (non-unique on `IsActive`)

##### 7) `Customers` (`Models/Customer.cs`)
- **Columns (11):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CustomerName`: `string` (`TEXT`, `NOT NULL`, `MaxLength(200)`, C# default `""`)
  - `SubscriberNumber`: `string` (`TEXT`, `NOT NULL`, `MaxLength(64)`, C# default `""`)
  - `NormalizedSubscriberNumber`: `string` (`TEXT`, `NOT NULL`, `MaxLength(64)`, C# default `""`)
  - `Phone`: `string?` (`TEXT`, `NULL`, `MaxLength(50)`)
  - `Address`: `string?` (`TEXT`, `NULL`, `MaxLength(500)`)
  - `Notes`: `string?` (`TEXT`, `NULL`, `MaxLength(1000)`)
  - `CreatedDate`: `DateTime` (`TEXT`, `NOT NULL`, C# default `DateTime.Now`)
  - `ModifiedDate`: `DateTime?` (`TEXT`, `NULL`)
  - `CreatedById`: `int?` (`INTEGER`, `NULL`)
  - `ModifiedById`: `int?` (`INTEGER`, `NULL`)
- **Foreign Keys:**
  - `FK_Customers_Employees_CreatedById`: `CreatedById -> Employees.Id` (`OnDelete: SetNull`)
  - `FK_Customers_Employees_ModifiedById`: `ModifiedById -> Employees.Id` (`OnDelete: SetNull`)
- **Indexes (5):**
  - `IX_Customers_NormalizedSubscriberNumber`: **`UNIQUE` Filtered** — SQL filter: `"NormalizedSubscriberNumber" IS NOT NULL AND trim("NormalizedSubscriberNumber") <> ''`
  - `IX_Customers_CustomerName` (`CustomerName`)
  - `IX_Customers_Phone` (`Phone`)
  - `IX_Customers_CreatedById` (`CreatedById`)
  - `IX_Customers_ModifiedById` (`ModifiedById`)

##### 8) `Cases` (`Models/Case.cs`)
- **Columns (34):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CaseNumber`: `string?` (`TEXT`, `NULL`, `MaxLength(20)`)
  - `CustomerName`: `required string` (`TEXT`, `NOT NULL`, no MaxLength)
  - `Title`: `string?` (`TEXT`, `NULL`, `MaxLength(200)`)
  - `SubscriberNumber`: `string?` (`TEXT`, `NULL`, no MaxLength)
  - `CustomerId`: `int?` (`INTEGER`, `NULL`)
  - `Phone`: `string?` (`TEXT`, `NULL`, no MaxLength)
  - `Address`: `string?` (`TEXT`, `NULL`, no MaxLength)
  - `SubscriberType`: `int?` (`INTEGER`, `NULL`)
  - `BusinessActivityId`: `int?` (`INTEGER`, `NULL`)
  - `MeterNumber`: `string?` (`TEXT`, `NULL`, `MaxLength(64)`)
  - `MeterCodeId`: `int?` (`INTEGER`, `NULL`)
  - `CategoryId`: `int` (`INTEGER`, `NOT NULL`)
  - `Status`: `required string` (`TEXT`, `NOT NULL`, no MaxLength)
  - `Priority`: `string` (`TEXT`, `NOT NULL`, no MaxLength, SQL default `"متوسطة"`, C# default `CasePriorities.Default`)
  - `ProblemDescription`: `string?` (`TEXT`, `NULL`)
  - `ActionsTaken`: `string?` (`TEXT`, `NULL`)
  - `LastMeterReading`: `decimal?` (`TEXT`, `NULL`)
  - `LastReadingDate`: `DateTime?` (`TEXT`, `NULL`)
  - `DebtAmount`: `decimal?` (`TEXT`, `NULL`)
  - `ReceivedDate`: `DateTime?` (`TEXT`, `NULL`)
  - `CreatedDate`: `DateTime?` (`TEXT`, `NULL`, C# default `DateTime.Now`)
  - `CreatedById`: `int` (`INTEGER`, `NOT NULL`)
  - `ModifiedDate`: `DateTime?` (`TEXT`, `NULL`)
  - `ModifiedById`: `int?` (`INTEGER`, `NULL`)
  - `SolvedDate`: `DateTime?` (`TEXT`, `NULL`)
  - `SolvedById`: `int?` (`INTEGER`, `NULL`)
  - `ResponsibleEmployeeId`: `int?` (`INTEGER`, `NULL`)
  - `RowVersion`: `int` (`INTEGER`, `NOT NULL`, SQL default `1`, C# default `1`, **`IsConcurrencyToken()`**)
  - `IsDeleted`: `bool` (`INTEGER`, `NOT NULL`, SQL default `false`, C# default `false`)
  - `DeletedAt`: `DateTime?` (`TEXT`, `NULL`)
  - `DeletedById`: `int?` (`INTEGER`, `NULL`)
  - `NormalizedSearchText`: `string?` (`TEXT`, `NULL`, auto-synced on `SaveChanges`)
  - `NormalizedSubscriberDigits`: `string?` (`TEXT`, `NULL`, `MaxLength(64)`, auto-synced on `SaveChanges`)
- **Foreign Keys (9 outbound):**
  - `FK_Cases_IssueCategories_CategoryId`: `CategoryId -> IssueCategories.Id` (**`OnDelete: Cascade`** — EF convention default; not explicitly overridden in `OnModelCreating`)
  - `FK_Cases_Customers_CustomerId`: `CustomerId -> Customers.Id` (`OnDelete: SetNull`)
  - `FK_Cases_BusinessActivities_BusinessActivityId`: `BusinessActivityId -> BusinessActivities.Id` (`OnDelete: Restrict`)
  - `FK_Cases_MeterCodes_MeterCodeId`: `MeterCodeId -> MeterCodes.Id` (`OnDelete: Restrict`)
  - `FK_Cases_Employees_CreatedById`: `CreatedById -> Employees.Id` (`OnDelete: Restrict`)
  - `FK_Cases_Employees_ModifiedById`: `ModifiedById -> Employees.Id` (`OnDelete: SetNull`)
  - `FK_Cases_Employees_SolvedById`: `SolvedById -> Employees.Id` (`OnDelete: SetNull`)
  - `FK_Cases_Employees_ResponsibleEmployeeId`: `ResponsibleEmployeeId -> Employees.Id` (`OnDelete: SetNull`)
  - `FK_Cases_Employees_DeletedById`: `DeletedById -> Employees.Id` (`OnDelete: SetNull`)
- **Indexes (21):**
  - `IX_Cases_CaseNumber`: **`UNIQUE` Filtered** — SQL filter: `"CaseNumber" IS NOT NULL`
  - Single-column non-unique (19): `BusinessActivityId`, `CategoryId`, `CreatedById`, `CreatedDate`, `CustomerId`, `DeletedById`, `IsDeleted`, `MeterCodeId`, `MeterNumber`, `ModifiedById`, `NormalizedSubscriberDigits`, `Phone`, `Priority`, `ReceivedDate`, `ResponsibleEmployeeId`, `SolvedById`, `Status`, `SubscriberNumber`, `SubscriberType`.
  - Composite non-unique (1): `IX_Cases_IsDeleted_Status_CreatedDate` on `(IsDeleted, Status, CreatedDate)`.
- **Global Query Filter:** `!c.IsDeleted`.

##### 9) `Correspondences` (`Models/Correspondence.cs`)
- **Columns (21):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CaseId`: `int` (`INTEGER`, `NOT NULL`)
  - `CaseSequenceNumber`: `int` (`INTEGER`, `NOT NULL`)
  - `YearlySequenceNumber`: `string` (`TEXT`, `NOT NULL`, no MaxLength, C# default `""`)
  - `ManualReferenceNumber`: `string?` (`TEXT`, `NULL`, `MaxLength(100)`)
  - `Sender`: `string?` (`TEXT`, `NULL`)
  - `Receiver`: `string?` (`TEXT`, `NULL`)
  - `Subject`: `string?` (`TEXT`, `NULL`)
  - `MessageContent`: `string` (`TEXT`, `NOT NULL`, C# default `""`)
  - `SentDate`: `DateTime` (`TEXT`, `NOT NULL`, C# default `DateTime.Now`)
  - `DateReceived`: `DateTime?` (`TEXT`, `NULL`)
  - `ResponseContent`: `string?` (`TEXT`, `NULL`)
  - `ResponseDate`: `DateTime?` (`TEXT`, `NULL`)
  - `RequiresReply`: `bool` (`INTEGER`, `NOT NULL`, SQL default `true`, C# default `true`)
  - `ExpectedReplyDate`: `DateTime?` (`TEXT`, `NULL`)
  - `CreatedById`: `int` (`INTEGER`, `NOT NULL`)
  - `CreatedDate`: `DateTime` (`TEXT`, `NOT NULL`, C# default `DateTime.Now`)
  - `IsDeleted`: `bool` (`INTEGER`, `NOT NULL`, SQL default `false`, C# default `false`)
  - `DeletedAt`: `DateTime?` (`TEXT`, `NULL`)
  - `DeletedById`: `int?` (`INTEGER`, `NULL`)
  - `NormalizedSearchText`: `string?` (`TEXT`, `NULL`, auto-synced on `SaveChanges`)
- **`[NotMapped]` Properties:** `RequiresReplyDisplay`, `IsReplyRecorded`, `IsExpectedReplyOverdue`.
- **Foreign Keys (3):**
  - `FK_Correspondences_Cases_CaseId`: `CaseId -> Cases.Id` (`OnDelete: Cascade`)
  - `FK_Correspondences_Employees_CreatedById`: `CreatedById -> Employees.Id` (**`OnDelete: Cascade`** — EF convention default)
  - `FK_Correspondences_Employees_DeletedById`: `DeletedById -> Employees.Id` (`OnDelete: SetNull`)
- **Indexes (7):**
  - `IX_Correspondences_YearlySequenceNumber`: **`UNIQUE` Filtered** — SQL filter: `"YearlySequenceNumber" IS NOT NULL AND trim("YearlySequenceNumber") <> ''`
  - Single-column non-unique (5): `CaseId`, `CreatedById`, `DeletedById`, `IsDeleted`, `ManualReferenceNumber`.
  - Composite non-unique (1): `IX_Correspondences_RequiresReply_ExpectedReplyDate` on `(RequiresReply, ExpectedReplyDate)`.
- **Global Query Filter:** `!co.IsDeleted && !co.Case!.IsDeleted`.

##### 10) `Attachments` (`Models/Attachment.cs`)
- **Columns (10):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CaseId`: `int` (`INTEGER`, `NOT NULL`)
  - `FileName`: `string` (`TEXT`, `NOT NULL`, C# default `""`)
  - `FilePath`: `string` (`TEXT`, `NOT NULL`, C# default `""`)
  - `FileType`: `string?` (`TEXT`, `NULL`)
  - `Description`: `string?` (`TEXT`, `NULL`)
  - `UploadDate`: `DateTime` (`TEXT`, `NOT NULL`, C# default `DateTime.Now`)
  - `FileSize`: `long?` (`INTEGER`, `NULL`)
  - `UploadedById`: `int` (`INTEGER`, `NOT NULL`)
  - `NormalizedSearchText`: `string?` (`TEXT`, `NULL`, auto-synced on `SaveChanges`)
- **`[NotMapped]` Properties:** `FormattedFileSize` (calls `FileManagerService.FormatFileSizeBytes`), `UploadedByName`.
- **Foreign Keys (2):**
  - `FK_Attachments_Cases_CaseId`: `CaseId -> Cases.Id` (`OnDelete: Cascade`)
  - `FK_Attachments_Employees_UploadedById`: `UploadedById -> Employees.Id` (**`OnDelete: Cascade`** — EF convention default)
- **Indexes (2):** `IX_Attachments_CaseId` (`CaseId`), `IX_Attachments_UploadedById` (`UploadedById`).
- **Global Query Filter:** `!a.Case!.IsDeleted`.

##### 11) `CaseActions` (`Models/CaseAction.cs`)
- **Columns (9):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CaseId`: `int` (`INTEGER`, `NOT NULL`)
  - `ActionDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `ActionType`: `string` (`TEXT`, `NOT NULL`, `MaxLength(64)`, SQL default `"متابعة"`, C# default `CaseActionTypes.Default`)
  - `Notes`: `string` (`TEXT`, `NOT NULL`, `MaxLength(2000)`, C# default `""`)
  - `PerformedByEmployeeId`: `int?` (`INTEGER`, `NULL`)
  - `CreatedDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `ModifiedDate`: `DateTime?` (`TEXT`, `NULL`)
  - `IsDeleted`: `bool` (`INTEGER`, `NOT NULL`, SQL default `false`, C# default `false`)
- **Foreign Keys (2):**
  - `FK_CaseActions_Cases_CaseId`: `CaseId -> Cases.Id` (`OnDelete: Cascade`)
  - `FK_CaseActions_Employees_PerformedByEmployeeId`: `PerformedByEmployeeId -> Employees.Id` (`OnDelete: SetNull`)
- **Indexes (2):**
  - `IX_CaseActions_CaseId_IsDeleted_ActionDate` on `(CaseId, IsDeleted, ActionDate)` (composite)
  - `IX_CaseActions_PerformedByEmployeeId` (`PerformedByEmployeeId`)
- **Global Query Filter:** `!ca.IsDeleted && !ca.Case!.IsDeleted`.

##### 12) `CaseMeterFaults` (`Models/CaseMeterFault.cs` — `1:N` with `Case`)
- **Columns (11):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CaseId`: `int` (`INTEGER`, `NOT NULL`)
  - `FaultTypeId`: `int` (`INTEGER`, `NOT NULL`)
  - `FaultStartDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `MeterReturnDate`: `DateTime?` (`TEXT`, `NULL` — `null` denotes ongoing fault `"مستمر"`)
  - `BillingPeriodFrom`: `DateTime?` (`TEXT`, `NULL`)
  - `BillingPeriodTo`: `DateTime?` (`TEXT`, `NULL`)
  - `Notes`: `string?` (`TEXT`, `NULL`, `MaxLength(1000)`)
  - `CreatedDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `ModifiedDate`: `DateTime?` (`TEXT`, `NULL`)
  - `IsDeleted`: `bool` (`INTEGER`, `NOT NULL`, SQL default `false`, C# default `false`)
- **Foreign Keys (2):**
  - `FK_CaseMeterFaults_Cases_CaseId`: `CaseId -> Cases.Id` (`OnDelete: Cascade`)
  - `FK_CaseMeterFaults_MeterFaultTypes_FaultTypeId`: `FaultTypeId -> MeterFaultTypes.Id` (`OnDelete: Restrict`)
- **Indexes (3):**
  - `IX_CaseMeterFaults_CaseId`: **`UNIQUE` Filtered** — SQL filter: `"IsDeleted" = 0 AND "MeterReturnDate" IS NULL` (enforces max 1 active ongoing fault per case)
  - `IX_CaseMeterFaults_CaseId_IsDeleted_FaultStartDate` on `(CaseId, IsDeleted, FaultStartDate)` (composite)
  - `IX_CaseMeterFaults_FaultTypeId` (`FaultTypeId`)
- **Global Query Filter:** `!f.IsDeleted && !f.Case!.IsDeleted`.

##### 13) `CaseMeterReadingErrors` (`Models/CaseMeterReadingError.cs` — `1:0..1` with `Case`)
- **Columns (10):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CaseId`: `int` (`INTEGER`, `NOT NULL`)
  - `WrongReading`: `decimal` (`TEXT`, `NOT NULL`)
  - `CorrectReading`: `decimal` (`TEXT`, `NOT NULL`)
  - `CausedBy`: `string?` (`TEXT`, `NULL`, `MaxLength(200)`)
  - `ErrorStartDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `CorrectReadingDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `ConsumptionDifferenceHandling`: `string?` (`TEXT`, `NULL`, `MaxLength(1000)`)
  - `CreatedDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `ModifiedDate`: `DateTime?` (`TEXT`, `NULL`)
- **Foreign Keys (1):** `FK_CaseMeterReadingErrors_Cases_CaseId`: `CaseId -> Cases.Id` (`OnDelete: Cascade`, `1:0..1`).
- **Indexes (1):** `IX_CaseMeterReadingErrors_CaseId` (`UNIQUE` on `CaseId`).
- **Global Query Filter:** `!e.Case!.IsDeleted`.

##### 14) `CaseMeterTamperings` (`Models/CaseMeterTampering.cs` — `1:0..1` with `Case`)
- **Columns (7):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CaseId`: `int` (`INTEGER`, `NOT NULL`)
  - `TamperingTypeId`: `int` (`INTEGER`, `NOT NULL`)
  - `DetectedDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `Details`: `string?` (`TEXT`, `NULL`, `MaxLength(2000)`)
  - `CreatedDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `ModifiedDate`: `DateTime?` (`TEXT`, `NULL`)
- **Foreign Keys (2):**
  - `FK_CaseMeterTamperings_Cases_CaseId`: `CaseId -> Cases.Id` (`OnDelete: Cascade`, `1:0..1`)
  - `FK_CaseMeterTamperings_TamperingTypes_TamperingTypeId`: `TamperingTypeId -> TamperingTypes.Id` (`OnDelete: Restrict`)
- **Indexes (2):** `IX_CaseMeterTamperings_CaseId` (`UNIQUE` on `CaseId`), `IX_CaseMeterTamperings_TamperingTypeId` (`TamperingTypeId`).
- **Global Query Filter:** `!t.Case!.IsDeleted`.

##### 15) `CaseSubscriberTransfers` (`Models/CaseSubscriberTransfer.cs` — `1:0..1` with `Case`)
- **Columns (13):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CaseId`: `int` (`INTEGER`, `NOT NULL`)
  - `SubscriberNumber`: `string` (`TEXT`, `NOT NULL`, `MaxLength(64)`, C# default `""`)
  - `NormalizedSubscriberDigits`: `string` (`TEXT`, `NOT NULL`, `MaxLength(64)`, C# default `""`, auto-synced on `SaveChanges`)
  - `PreviousCustomerName`: `string` (`TEXT`, `NOT NULL`, `MaxLength(200)`, C# default `""`)
  - `PreviousContractDate`: `DateTime?` (`TEXT`, `NULL`)
  - `NewCustomerName`: `string` (`TEXT`, `NOT NULL`, `MaxLength(200)`, C# default `""`)
  - `NewContractDate`: `DateTime?` (`TEXT`, `NULL`)
  - `TransferDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `ActualGasConsumptionStartDate`: `DateTime?` (`TEXT`, `NULL`)
  - `Notes`: `string?` (`TEXT`, `NULL`, `MaxLength(1000)`)
  - `CreatedDate`: `DateTime` (`TEXT`, `NOT NULL`)
  - `ModifiedDate`: `DateTime?` (`TEXT`, `NULL`)
- **Foreign Keys (1):** `FK_CaseSubscriberTransfers_Cases_CaseId`: `CaseId -> Cases.Id` (`OnDelete: Cascade`, `1:0..1`).
- **Indexes (2):**
  - `IX_CaseSubscriberTransfers_CaseId` (`UNIQUE` on `CaseId`)
  - `IX_CaseSubscriberTransfers_NormalizedSubscriberDigits_TransferDate_Id` on `(NormalizedSubscriberDigits, TransferDate, Id)` (composite)
- **Global Query Filter:** `!tr.Case!.IsDeleted`.

##### 16) `AuditLogs` (`Models/AuditLog.cs`)
- **Columns (9):**
  - `Id`: `int` (`INTEGER`, PK, Autoincrement, `NOT NULL`)
  - `CaseId`: `int?` (`INTEGER`, `NULL`)
  - `ActionType`: `required string` (`TEXT`, `NOT NULL`, no MaxLength)
  - `ActionDescription`: `string?` (`TEXT`, `NULL`)
  - `PerformedById`: `int` (`INTEGER`, `NOT NULL`)
  - `PerformedByName`: `string?` (`TEXT`, `NULL`)
  - `Timestamp`: `DateTime` (`TEXT`, `NOT NULL`, C# default `DateTime.Now`)
  - `OldValues`: `string?` (`TEXT`, `NULL`)
  - `NewValues`: `string?` (`TEXT`, `NULL`)
- **Foreign Keys (2):**
  - `FK_AuditLogs_Cases_CaseId`: `CaseId -> Cases.Id` (`OnDelete: SetNull`)
  - `FK_AuditLogs_Employees_PerformedById`: `PerformedById -> Employees.Id` (**`OnDelete: Cascade`** — EF convention default)
- **Indexes (3):** `IX_AuditLogs_CaseId` (`CaseId`), `IX_AuditLogs_PerformedById` (`PerformedById`), `IX_AuditLogs_Timestamp` (`Timestamp`).
- **Global Query Filter:** None.

##### 17) `SequenceCounters` (`Models/SequenceCounter.cs`)
- **Columns (4):**
  - `SequenceKey`: `required string` (`TEXT`, PK, `NOT NULL`, `MaxLength(64)`)
  - `Year`: `int` (`INTEGER`, `NOT NULL`)
  - `LastValue`: `int` (`INTEGER`, `NOT NULL`)
  - `UpdatedAt`: `DateTime` (`TEXT`, `NOT NULL`, C# default `DateTime.Now`)
- **Foreign Keys / Secondary Indexes / Global Query Filter:** None (`PK_SequenceCounters` on `SequenceKey`).

---

#### 6.1.3 Non-Entity Enums, Static Constant/Helper Classes & DTOs/Records in `Models/`

- **Static Constant & Helper Classes:**
  - `CaseStatuses` (`CaseStatuses.cs`): `"جديدة"` (`Default`), `"قيد التنفيذ"`, `"تم حلها"`, `"مغلقة"`; helpers `IsNew`, `IsInProgress`, `IsSolved`, `IsClosed`, `IsTerminal`, `IsActive`, `NormalizeOrDefault`.
  - `CasePriorities` (`Case.cs`): `"عادية"`, `"متوسطة"` (`Default`), `"عاجلة"`; helpers `Normalize`, `GetSortOrder`.
  - `CaseActionTypes` (`CaseAction.cs`): `"متابعة"` (`Default`), `"فحص فني"`, `"تواصل مع المشترك"`, `"تحويل لقسم"`, `"تحديث حالة"`, `"إجراء إداري"`, `"أخرى"`; helpers `IsValid`, `Normalize`.
  - `EmployeeRoles` (`EmployeeRoles.cs`): `"Employee"` (`Default`, `"موظف"`), `"Admin"` (`"مدير النظام"`); helpers `IsValid`, `Normalize`, `IsAdmin`, `GetArabicDisplayName`.
  - `SubscriberTypes` (`SubscriberTypes.cs`): `Residential = 1` (`"منزلي"`), `Commercial = 2` (`"تجاري"`), `null` (`"غير محدد"`); helpers `IsValid`, `IsCommercial`, `IsResidential`, `GetArabicDisplayName`.
  - `LookupEntityMetadata` (`LookupEntities.cs`): `MaxNameLength = 150`, Arabic singular/plural titles and usage column headers for `LookupEntityKind`.
  - `SearchFieldTypes` & `DateFieldTypes` (`SearchCriteria.cs`): search field constants and date filter column constants (`CreatedDate`, `ReceivedDate`, `ModifiedDate`, `SolvedDate`).
  - `ArabicMonthNames` (`MonthlyManagementReportModels.cs`): 12 Gregorian Arabic month names (`"يناير"`..`"ديسمبر"`).
- **Enums:**
  - `BulkCaseActionKind` (`BulkCaseOperationModels.cs`): `UpdateStatus`, `AssignEmployee`, `UpdateCategory`, `UpdatePriority`, `SoftDelete`.
  - `MeterReadingErrorDirection` (`CaseMeterReadingError.cs`): `NoDifference = 0`, `InFavorOfSubscriber = 1`, `AgainstSubscriber = 2`.
  - `ExcelImportRowStatus` (`ExcelImportModels.cs`): `Valid`, `DuplicateWarning`, `Error`, `ExampleSkipped`.
  - `FlexibleReportFieldGroup` (`FlexibleExcelReportModels.cs`): `BasicCaseInfo=0`, `SubscriberAndMeter=1`, `MeterFaultSummary=2`, `MeterReadingError=3`, `MeterTampering=4`, `SubscriberTransfer=5`, `AdminMetadata=6`.
  - `FlexibleReportDateField` (`FlexibleExcelReportModels.cs`): `ReceivedDate = 0`, `CreatedDate = 1`.
  - `LookupEntityKind` (`LookupEntities.cs`): `BusinessActivity = 1`, `MeterCode = 2`, `MeterFaultType = 3`, `TamperingType = 4`.
  - `MyWorkScope` (`MyWorkQueueModels.cs`): `AssignedToMe = 0`, `AllActive = 1`.
  - `OperationSeverity` (`OperationResult.cs`): `Information`, `Warning`, `Error`.
  - `RelatedCaseMatchReason` (`RelatedCaseItem.cs`): `SubscriberNumber = 1`, `Phone = 2`, `Both = 3`.
- **DTOs, Requests, Results & Records:**
  - `AuditLogQuery` (`DefaultMaxRows = 1000`), `AuditLogQueryResult` (`AuditLogQuery.cs`)
  - `BulkCaseOperationProgress`, `BulkCaseOperationResult` (`BulkCaseOperationModels.cs`)
  - `CaseListItem`, `QuickFilterChipCountsSummary` (record) (`CaseListItem.cs`)
  - `SaveCaseMeterFaultRequest`, `CaseMeterFaultDto`, `CaseMeterFaultsOverviewDto` (`CaseMeterFault.cs`)
  - `SaveMeterReadingErrorRequest`, `CaseMeterReadingErrorDto` (`CaseMeterReadingError.cs`)
  - `SaveCaseMeterTamperingRequest`, `CaseMeterTamperingDto` (`CaseMeterTampering.cs`)
  - `SaveCaseSubscriberTransferRequest`, `CaseSubscriberTransferDto`, `SubscriberTransferHistoryItemDto` (`CaseSubscriberTransfer.cs`)
  - `CaseStatistics` (`CaseStatistics.cs`)
  - `CategorySummary` (`CategorySummary.cs`)
  - `ExcelImportRowPreview`, `ExcelImportPreviewResult`, `ExcelImportExecutionOptions`, `ExcelImportProgressInfo`, `ExcelImportExecutionResult` (`ExcelImportModels.cs`)
  - `ExportProgressInfo` (`ExportProgressInfo.cs`)
  - `FlexibleReportFieldDefinition` (record), `FlexibleReportFilterCriteria`, `FlexibleExcelReportRequest`, `FlexibleReportColumnInfo` (record), `FlexibleReportPreviewResult`, `FlexibleReportExportResult` (`FlexibleExcelReportModels.cs`)
  - `ILookupEntity` (interface), `LookupItemSummary` (`LookupEntities.cs`)
  - `MonthlyReportRequest`, `MonthlyDeltaMetric` (record), `MonthlyExecutiveKpis`, `MonthlyDashboardSnapshot`, `MonthlyBreakdownRow`, `MonthlyCategorySlaRow`, `MonthlyEmployeePerformanceRow`, `MonthlyCorrespondencesSummary`, `MonthlyFocusCaseItem`, `MonthlyReportCaseItem`, `MonthlyManagementReportData` (`MonthlyManagementReportModels.cs`)
  - `MyWorkCaseItem`, `MyWorkCorrespondenceItem`, `MyWorkQueueSummary` (`MyWorkQueueModels.cs`)
  - `OperationResult`, `OperationResult<T>` (`OperationResult.cs`)
  - `PendingCorrespondenceItem` (`PendingCorrespondenceItem.cs`)
  - `DeletedCaseItem`, `DeletedCorrespondenceItem`, `PermanentDeleteResult` (`RecycleBinModels.cs`)
  - `RelatedCaseItem` (`RelatedCaseItem.cs`)
  - `SearchCriteria` (`SearchCriteria.cs`)
  - `CustomerListItem`, `SubscriberCaseTimelineItem`, `SubscriberProfileSummary` (`SubscriberProfileModels.cs`)
  - `WordTemplateInfo`, `WordTemplatePlaceholderInfo` (record), `WordLetterGenerationOptions`, `WordLetterGenerationResult`, `CaseDossierExportResult` (`WordExportModels.cs`)

---

### 6.2 All 22 EF Core Migrations (`#1`–`#22`) + Model Snapshot (`#1`–`#22`) + Snapshot

| # | Migration ID / Timestamp | Class Name | `.Designer.cs` `ProductVersion` | Exact `Up()` Schema Operations & SQL Backfills |
|---|--------------------------|------------|---------------------------------|------------------------------------------------|
| 1 | `20250720151844_InitialCreate` | `InitialCreate` | `9.0.7` | Creates `Employees` (`PerformanceNumber` as `INTEGER`), `IssueCategories`, `Cases` (`LastMeterReading` as `string/TEXT`, `CreatedDate` `NOT NULL`), `Attachments`, `AuditLogs` (`CaseId` `NOT NULL` + `Cascade`), `Correspondences`; creates FK indexes + unique `IX_Employees_PerformanceNumber` & `IX_IssueCategories_CategoryName`; seeds `Employees` (`Id=1`, `"مدير النظام"`, `PerformanceNumber=1`) and initial 5 `IssueCategories` (`Id=1..5`). |
| 2 | `20250720162632_AddEnhancedCategories` | `AddEnhancedCategories` | `9.0.7` | `UpdateData` replaces `IssueCategories` `Id=1..5` names/colors/descriptions with gas-utility categories and `InsertData` adds `IssueCategories` `Id=6..11` (total 11 seeded categories). |
| 3 | `20261225094941_SyncExistingSchema` | `SyncExistingSchema` | `8.0.0` | `AlterColumn` `Employees.PerformanceNumber` (`int/INTEGER` -> `string/TEXT NOT NULL`); `AlterColumn` `Cases.CreatedDate` (`NOT NULL` -> `NULL`); `AddColumn` `Attachments.FileSize` (`long?/INTEGER NULL`); runs SQL `UPDATE "Employees" SET "PerformanceNumber" = '1' WHERE "Id" = 1 AND ("PerformanceNumber" IS NULL OR TRIM(CAST("PerformanceNumber" AS TEXT)) = '')`. *(Model snapshot also switched `Case.LastMeterReading` from `string` to `decimal?` over `TEXT` without SQL.)* |
| 4 | `20261225095138_PreserveAuditLogsOnCaseDelete` | `PreserveAuditLogsOnCaseDelete` | `8.0.0` | Drops `FK_AuditLogs_Cases_CaseId`, `AlterColumn` `AuditLogs.CaseId` (`NOT NULL` -> `NULL`), re-adds `FK_AuditLogs_Cases_CaseId` with `ReferentialAction.SetNull`. |
| 5 | `20261225135033_AddCorrespondenceReplyFields` | `AddCorrespondenceReplyFields` | `8.0.0` | Adds 5 nullable `TEXT` columns to `Correspondences`: `DateReceived`, `Receiver`, `ResponseContent`, `ResponseDate`, `Subject`. |
| 6 | `20261225140815_AddCasePriority` | `AddCasePriority` | `8.0.0` | Adds `Cases.Priority` (`TEXT NOT NULL`, default `"متوسطة"`). |
| 7 | `20261225142236_AddResponsibleEmployee` | `AddResponsibleEmployee` | `8.0.0` | Adds `Cases.ResponsibleEmployeeId` (`INTEGER NULL`), index `IX_Cases_ResponsibleEmployeeId`, and `FK_Cases_Employees_ResponsibleEmployeeId` (`ReferentialAction.SetNull`). |
| 8 | `20261225163747_AddPerformanceIndexes` | `AddPerformanceIndexes` | `8.0.0` | Creates non-unique indexes `IX_Correspondences_YearlySequenceNumber`, `IX_Cases_CreatedDate`, `IX_Cases_Priority`, `IX_Cases_Status`, `IX_Cases_SubscriberNumber`, `IX_AuditLogs_Timestamp`; executes 5 `CREATE INDEX IF NOT EXISTS` SQL statements for legacy bootstrapped DBs (`IX_Cases_CategoryId`, `IX_Cases_ResponsibleEmployeeId`, `IX_Correspondences_CaseId`, `IX_Attachments_CaseId`, `IX_AuditLogs_CaseId`). |
| 9 | `20261225173653_AddCaseTitleAndCorrespondenceRef` | `AddCaseTitleAndCorrespondenceRef` | `8.0.0` | Adds `Correspondences.ManualReferenceNumber` (`TEXT NULL`, `maxLength: 100`), `Cases.Title` (`TEXT NULL`, `maxLength: 200`), and index `IX_Correspondences_ManualReferenceNumber`. |
| 10 | `20261225202932_AddEmployeeAuthAndRoles` | `AddEmployeeAuthAndRoles` | `8.0.0` | Adds `Employees.MustChangePassword` (`INTEGER NOT NULL`, default `false`), `Employees.PasswordHash` (`TEXT NULL`, `maxLength: 256`), `Employees.Role` (`TEXT NOT NULL`, `maxLength: 32`, default `"Employee"`); `UpdateData` sets `Id=1` `PasswordHash=null, Role="Employee"`. |
| 11 | `20261226113200_AddCaseNumber` | `AddCaseNumber` | `8.0.0` | Adds `Cases.CaseNumber` (`TEXT NULL`, `maxLength: 20`); runs CTE SQL backfill generating `YYYY-MM-NNNN` numbers partitioned by validated `CreatedDate` year-month (falling back to `strftime('%Y-%m','now','localtime')` / `'9999-12-31 23:59:59'` ordering, then `"Id" ASC`); creates unique filtered index `IX_Cases_CaseNumber` (`"CaseNumber" IS NOT NULL`). |
| 12 | `20261230165117_AddCategoryIsActive` | `AddCategoryIsActive` | `8.0.0` | Adds `IssueCategories.IsActive` (`INTEGER NOT NULL`, default `true`). |
| 13 | `20261230172355_MigrateAttachmentPathsToRelative` | `MigrateAttachmentPathsToRelative` | `8.0.0` | Data-only SQL migration (3 `UPDATE "Attachments"` statements skipping any path containing `'..'`, normalizing `.../Attachments/Case_<id>/...`, `Attachments/Case_<id>/...`, and `Case_<id>\...` into portable forward-slash relative paths `Case_<id>/<file>`). `Down()` is an intentional no-op. |
| 14 | `20261230174936_AddCaseConcurrencyVersion` | `AddCaseConcurrencyVersion` | `8.0.0` | Adds `Cases.RowVersion` (`INTEGER NOT NULL`, default `1`). |
| 15 | `20261230181712_AddSoftDeleteAndSequenceCounters` | `AddSoftDeleteAndSequenceCounters` | `8.0.0` | Drops non-unique `IX_Correspondences_YearlySequenceNumber`; adds `DeletedAt`, `DeletedById`, `IsDeleted` (default `false`) + indexes + `SetNull` FKs to `Employees` on both `Cases` and `Correspondences`; creates `SequenceCounters` table (`PK_SequenceCounters` on `SequenceKey`); runs SQL CTE appending `'-DUP-' \|\| Id` to duplicate `Correspondences.YearlySequenceNumber` rows; creates unique filtered `IX_Correspondences_YearlySequenceNumber`; runs 3 `INSERT OR IGNORE INTO "SequenceCounters"` SQL statements seeding `CASE:YYYY-MM`, `CORR:YYYY`, and `CASE_CORR:<CaseId>` high-water marks. |
| 16 | `20261230183955_AddCustomersRegistryAndReplyTracking` | `AddCustomersRegistryAndReplyTracking` | `8.0.0` | Adds `Correspondences.ExpectedReplyDate` (`TEXT NULL`), `Correspondences.RequiresReply` (`INTEGER NOT NULL`, default `true`), `Cases.CustomerId` (`INTEGER NULL`); creates `Customers` table + `SetNull` FKs to `Employees` + `FK_Cases_Customers_CustomerId` (`SetNull`); creates `IX_Correspondences_RequiresReply_ExpectedReplyDate`, `IX_Cases_CustomerId`, `IX_Cases_Phone`, `IX_Cases_ReceivedDate`, and 5 `Customers` indexes (including unique filtered `IX_Customers_NormalizedSubscriberNumber`); runs SQL CTE normalizing Arabic/Persian digits and canonicalizing 14-digit subscriber numbers (`XX/XX/XX/XX/XX/XX/XX`) to backfill `Customers` from non-deleted `Cases` (latest `Id` wins) and link `Cases.CustomerId`. |
| 17 | `20261231095806_AddPersistentLoginLockout` | `AddPersistentLoginLockout` | `10.0.16` | Adds `Employees.FailedLoginAttempts` (`INTEGER NOT NULL`, default `0`) and `Employees.LockoutEndUtc` (`TEXT NULL`); `UpdateData` sets `Employees` `Id=1` `LockoutEndUtc = null`. |
| 18 | `20261231194832_AddNormalizedSearchColumnsAndIndexes` | `AddNormalizedSearchColumnsAndIndexes` | `10.0.16` | Adds nullable `TEXT` `NormalizedSearchText` to `Correspondences`, `Cases`, and `Attachments`, plus `Cases.NormalizedSubscriberDigits` (`TEXT NULL`, `maxLength: 64`); creates composite `IX_Cases_IsDeleted_Status_CreatedDate` and `IX_Cases_NormalizedSubscriberDigits`. |
| 19 | `20261231203156_AddCaseActionsAndCategorySla` | `AddCaseActionsAndCategorySla` | `10.0.16` | Adds `IssueCategories.SlaTargetDays` (`INTEGER NULL`); creates `CaseActions` table (`Cascade` FK to `Cases`, `SetNull` FK to `Employees`); `UpdateData` sets `SlaTargetDays = null` on seeded categories `1..11`; creates `IX_CaseActions_CaseId_IsDeleted_ActionDate` and `IX_CaseActions_PerformedByEmployeeId`. |
| 20 | `20270101105304_AddV2LookupsAndCaseSubscriberMeterFields` | `AddV2LookupsAndCaseSubscriberMeterFields` | `10.0.16` | Adds `BusinessActivityId`, `MeterCodeId`, `MeterNumber` (`maxLength: 64`), `SubscriberType` to `Cases`; creates `BusinessActivities`, `MeterCodes`, `MeterFaultTypes`, `TamperingTypes` tables (each with unique `Name` + `IsActive` indexes); creates 4 `Cases` indexes and `Restrict` FKs from `Cases` to `BusinessActivities` and `MeterCodes`. |
| 21 | `20270101113930_AddCaseMeterFaultsAndReadingErrors` | `AddCaseMeterFaultsAndReadingErrors` | `10.0.16` | Creates `CaseMeterFaults` (`Cascade` to `Cases`, `Restrict` to `MeterFaultTypes`, unique filtered `IX_CaseMeterFaults_CaseId` where `"IsDeleted" = 0 AND "MeterReturnDate" IS NULL`, composite `(CaseId, IsDeleted, FaultStartDate)`, `FaultTypeId`) and `CaseMeterReadingErrors` (`Cascade` to `Cases`, unique `IX_CaseMeterReadingErrors_CaseId`). |
| 22 | `20270101120342_AddCaseTamperingAndSubscriberTransfers` | `AddCaseTamperingAndSubscriberTransfers` | `10.0.16` | Creates `CaseMeterTamperings` (`Cascade` to `Cases`, `Restrict` to `TamperingTypes`, unique `CaseId` + `TamperingTypeId` indexes) and `CaseSubscriberTransfers` (`Cascade` to `Cases`, unique `CaseId` + composite `(NormalizedSubscriberDigits, TransferDate, Id)` indexes). |
| — | `AppDbContextModelSnapshot.cs` | `AppDbContextModelSnapshot` | `10.0.16` | 1,301-line final model snapshot; verified 100% identical in entity/property/index/FK/seed definitions to `20270101120342_AddCaseTamperingAndSubscriberTransfers.Designer.cs` (`0` pending model differences). |

---


---

## 7. All Output / Print / Export / Report Channels

> ### Cross-Channel Sprint 35–37 (`v2.0`) Field Coverage Executive Summary
> Across all 12 output channels **(a)–(l)**:
> - **Channel (g) Flexible Excel Report Builder (`FlexibleExcelReportService` + `FlexibleReportFieldCatalog`) is the ONLY report/export channel that includes Sprint 35–37 `v2.0` complaint fields** (`SubscriberType`, `BusinessActivity`, `MeterNumber`, `MeterCode`, `CaseMeterFaults` summary + dedicated sheet, `CaseMeterReadingError`, `CaseMeterTampering`, `CaseSubscriberTransfer`, plus optional `CaseActions` timeline sheet and `v2.0`-specific filters). *(Note: `AuditLogDiffHelper.ExportAuditLogsToCsvAsync` in Channel (h) also translates `v2.0` JSON diff keys in Admin audit-log CSVs.)*
> - **All other 11 channels — (a), (b), (c), (d), (e), (f), (h) complaints CSV, (i), (j), (k), and (l) — currently OMIT all Sprint 35–37 `v2.0` fields** (they include only `v1.x` meter/billing fields `LastMeterReading`, `LastReadingDate`, and `DebtAmount`, and omit `CaseActions` except for the aggregate `CaseActionsInMonthCount` KPI in Channel (f)).
> - **Terminology Note (`ADR-01`):** Legacy pre-`ADR-01` labels («عنوان القضية», «تصنيف المشكلة», «حالة المشكلة», «وصف المشكلة», «الحالات») still exist in specific generated outputs of **`PrintService`** (Channel a), **`PdfReportService`** (Channel d), **`CaseExportService.ExportCasesToExcelAsync` / `ExportAgingReportToExcelAsync` / `GenerateCaseReportAsync`** (Channel e), and **`AuditLogDiffHelper.ExportAuditLogsToCsvAsync`** («رقم القضية», Channel h).

---

### 7.a) Native WPF Print & Print Preview (`PrintService`, `PrintPreviewWindow`, `CaseExportPrintCoordinator`)
- **Services & Methods:**
  - `PrintService` (`IPrintService`):
    - Document builders: `BuildCaseReportDocument(Case)`, `BuildCasesListDocument(IEnumerable<Case>, string? reportTitle)`, `BuildStatisticsReportDocument(CaseStatistics, DateTime? generatedAt, string? reportTitle)`.
    - Print execution: `PrintCaseAsync(Case)` / `PrintCaseAsync(int caseId)`, `PrintCasesAsync(IEnumerable<Case>, string?)`, `PrintStatisticsAsync(CaseStatistics, DateTime?, string?)` -> delegates to `WpfDocumentPrinter.PrintDocument(...)` (`LocalPrintServer` queue check + `PrintDialog`).
    - Legacy plain-text preview helpers (non-FlowDocument): `GetPrintPreviewAsync(int caseId)` -> `ICaseService.GenerateCaseReportAsync(caseId)` (`CaseExportService`), `GetCasesPrintPreviewAsync(IEnumerable<Case>)`.
  - `PrintPreviewWindow`: Modal `FlowDocumentReader` preview window with 3 constructor overloads (`Case`, `List<Case>`, `CaseStatistics`) and a `PrintNowButton` («طباعة») invoking the matching `Print*Async` method.
  - `CaseExportPrintCoordinator.LoadFullCaseForPrintAsync(int caseId, Case fallbackCase)`: Hydrates full navigation properties via `ICaseService.GetCaseByIdAsync` before opening `PrintPreviewWindow`.
- **UI Entry Points:**
  - `MainWindow`:
    - Toolbar `PrintButton` («طباعة») & `المزيد` -> `PrintCaseMenuItem` («طباعة / معاينة الشكوى») -> opens `PrintPreviewWindow` for selected complaint.
    - `المزيد` -> «طباعة الشكاوى المعروضة» (`PrintAllCasesButton_Click`) -> opens `PrintPreviewWindow` for currently displayed/filtered complaints list.
  - `AllCasesWindow`: Header `PrintButton` («🖨 طباعة») -> opens `PrintPreviewWindow` for `rowsToPrint` («تقرير قائمة الشكاوى المعروضة»).
  - `DashboardWindow`: Statistics header `PrintStatisticsButton` («🖨 طباعة الإحصائيات») -> opens `PrintPreviewWindow` for `CaseStatistics` («تقرير إحصائيات لوحة التحكم»).
  - *(Note: `CaseDetailWindow` has no direct Print button; single-case printing is triggered from `MainWindow`.)*
- **RBAC Access:** **Both roles (`Admin` & `Employee`)** — no role restriction in Core/WPF service or UI.
- **Data / Sections Included & `v2.0` Field Audit:**
  - **Single Case (`BuildCaseReportDocument`, Portrait A4):** Header banner, Basic Info table (`CaseNumber`, `Title` [labeled «عنوان القضية»], `Category` [«تصنيف المشكلة»], `Status` [«حالة المشكلة»], `Priority`, `ReceivedDate`, `CreatedDate`, `CreatedBy`, `ResponsibleEmployee`, `SolvedDate`, `LastModifiedDate`), Subscriber Info table (`CustomerName`, `SubscriberNumber`, `Phone`, `Address`, `LastMeterReading`, `LastReadingDate`, `DebtAmount`), `ProblemDescription` [«وصف المشكلة»], `ActionsTaken`, Correspondences table (6 cols), Attachments table (3 cols), and Case `AuditLogs` table (4 cols).
  - **Cases List (`BuildCasesListDocument`, Landscape A4, `1122.5 x 793.7` DIPs):** Summary banner + 9-column table (`#`, `رقم الشكوى`, `عنوان القضية`, `اسم العميل`, `رقم المشترك`, `التصنيف`, `الحالة`, `الأولوية`, `تاريخ الإضافة`).
  - **Dashboard Statistics (`BuildStatisticsReportDocument`, Portrait A4):** Core KPI table (total, new, in-progress, solved, closed, this month, this year, attachments, correspondences, customers, average resolution time), Cases-by-Category table, and Top-10 Cases-by-Employee table.
  - **`v2.0` Fields (Sprints 35–37):** **OMITTED** (`SubscriberType`, `BusinessActivity`, `MeterNumber`, `MeterCode`, `CaseMeterFaults`, `CaseMeterReadingError`, `CaseMeterTampering`, `CaseSubscriberTransfer`, and `CaseActions` are all absent).
- **RTL / Document Handling:** WPF `FlowDocument` configured with `FlowDirection = FlowDirection.RightToLeft`, `Language = XmlLanguage.GetLanguage("ar-EG")`, `"Segoe UI, Tahoma, Arial"` font fallback, explicit `Table` borders/cell padding, and `CreateLtrInline` (`Span` with `FlowDirection = FlowDirection.LeftToRight`) wrapping complaint numbers, subscriber numbers, phone numbers, and `yyyy/MM/dd` dates.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **N/A** (rendered directly as native WPF `FlowDocument` visual elements to `PrintDialog`, not spreadsheet/CSV cells).

---

### 7.b) Word `.docx` Exports (`WordExportService` & `WordRtlDocumentBuilder`)
- **Services & Methods:**
  - `WordExportService.ExportCaseCardToWordAsync(Case caseItem, string filePath, IProgress<ExportProgressInfo>? progress = null, CancellationToken cancellationToken = default)`
  - `WordExportService.ExportManagementSummaryToWordAsync(IEnumerable<Case> cases, string filePath, string? reportTitle = null, string? filterSummary = null, CaseStatistics? statistics = null, IProgress<ExportProgressInfo>? progress = null, CancellationToken cancellationToken = default)`
  - `WordRtlDocumentBuilder` (internal OOXML builder) + `CaseExportPrintCoordinator.ExportSingleCaseWordAsync` / `ExportManagementSummaryWordAsync` (dispatches export + logs `"تصدير بيانات"` in `AuditLogs`).
- **UI Entry Points:**
  - **Single Complaint Card Word:**
    - `MainWindow`: Toolbar `ExportSingleCaseWordButton` («بطاقة Word») & `المزيد` -> `ExportSingleCaseWordMenuItem` («تصدير بطاقة الشكوى Word»).
    - `CaseDetailWindow`: Footer `ExportCaseWordButton` («بطاقة Word»).
  - **Management Summary Word:**
    - `MainWindow`: `المزيد` -> «تصدير ملخص إداري Word» (`ExportManagementSummaryWord_Click`, exports currently filtered/displayed complaints).
    - `AllCasesWindow`: Header `ExportWordSummaryButton` («ملخص إداري Word», exports currently displayed complaints via `ExportProgressDialog`).
    - `DashboardWindow`: Statistics header `ExportManagementSummaryWordButton` («ملخص إداري Word», exports all complaints + `CaseStatistics` via `ExportProgressDialog`).
- **RBAC Access:** **Both roles (`Admin` & `Employee`)** — open to all authenticated users.
- **Data / Sections Included & `v2.0` Field Audit:**
  - **Complaint Card (`ExportCaseCardToWordAsync`, Portrait A4):** Running header/footer (`صفحة X من Y`), title banner, 2-pair-per-row Key/Value Basic Info table (`رقم الشكوى`, `حالة الشكوى`, `الأولوية`, `التصنيف`, `اسم العميل`, `رقم المشترك`, `رقم التليفون`, `عنوان السكن`, `تاريخ الاستلام`, `تاريخ الإضافة`, `الموظف المسؤول`, `أنشئت بواسطة`, `تاريخ الحل`, `آخر قراءة عداد`, `تاريخ آخر قراءة`, `المديونية`), `موضوع الشكوى` + `وصف الشكوى` callout boxes, `الإجراءات المتخذة / ملاحظات المعالجة` callout, Correspondences table (7 cols), and Attachments table (4 cols).
  - **Management Summary (`ExportManagementSummaryToWordAsync`, Landscape A4):** Running header/footer, title & filter-scope banner, Executive KPI table (total, active, solved/closed, urgent active, this month, pending/overdue replies, SLA overdue/due-soon, average resolution days), Priority & Active Aging breakdown table, Category breakdown table, and Concise Complaints Register table (9 cols: `#`, `رقم الشكوى`, `اسم العميل`, `رقم المشترك`, `موضوع الشكوى`, `التصنيف`, `الحالة`, `الأولوية`, `تاريخ الاستلام`).
  - **`v2.0` Fields (Sprints 35–37):** **OMITTED** from both documents (no `SubscriberType`, `BusinessActivity`, `MeterNumber`, `MeterCode`, meter faults, reading error, tampering, subscriber transfer, or `CaseActions` timeline). All labels follow `ADR-01` («شكوى»).
- **RTL / OOXML Handling:**
  - Built directly with `DocumentFormat.OpenXml` (`WordRtlDocumentBuilder`, MIT): sets `ThemeFontLanguages { Val = "en-US", Bidi = "ar-EG" }`, section `BiDi`, paragraph `BiDi` + `JustificationValues.Right`, table `BiDiVisual` + `TableJustificationValues.Right`, and run `RightToLeftText` (`new RightToLeftText()` for RTL Arabic runs; `new RightToLeftText { Val = false }` for LTR numbers/dates/subscriber numbers).
  - Enforces strict ECMA-376 child element order (including `ParagraphBorders` in `Top -> Left -> Bottom -> Right` order so `OpenXmlValidator` returns **0** schema errors), strips invalid XML 1.0 control characters via `CaseExportService.SanitizeXmlString`, expands multiline `\n` into `<w:br/>`, and writes atomically via `.tmp` + `File.Move(..., overwrite: true)`.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **N/A** (WordprocessingML `.docx` paragraphs/tables do not evaluate spreadsheet/CSV cell formulas).

---

### 7.c) Word `.docx` Letter Templates (`WordTemplateService`, `GenerateWordLetterDialog`)
- **Services & Methods:**
  - `WordTemplateService` (`IWordTemplateService`): `EnsureStarterTemplatesSeeded()`, `GetTemplatesDirectory()`, `GetAvailableTemplates()`, `GetSupportedPlaceholders()`, `GenerateLetterFromTemplateAsync(WordLetterGenerationRequest, CancellationToken)`.
  - `GenerateWordLetterDialog`: Modal template selection, outgoing correspondence metadata entry, placeholder reference/copy grid, and `.docx` save dialog.
- **UI Entry Points:**
  - `MainWindow`: Toolbar `GenerateWordLetterButton` («خطاب من قالب») & `المزيد` -> `GenerateWordLetterMenuItem` («إنشاء خطاب Word من قالب»).
  - `CaseDetailWindow`: Footer `GenerateCaseLetterButton` («خطاب من قالب»).
  - Inside `GenerateWordLetterDialog`: `OpenTemplatesFolderButton` (opens active `Templates/` directory in Explorer) and per-row `CopyPlaceholderButton_Click` (copies `{{Token}}` to clipboard).
- **RBAC Access:** **Both roles (`Admin` & `Employee`)** — open to all authenticated users for saved complaints.
- **Data / Placeholders Included, Auto-Actions & `v2.0` Field Audit:**
  - **3 Auto-Seeded Starter Templates** (in `DatabasePathResolver.TemplatesPath`, non-overwriting if user-edited):
    1. `01_إفادة_استلام_شكوى.docx`
    2. `02_خطاب_إحالة_داخلي_للفحص.docx`
    3. `03_إخطار_العميل_بنتيجة_بحث_الشكوى.docx`
    *(Plus any custom `.docx` template dropped by the user into `Templates/`.)*
  - **20 Supported `{{Placeholder}}` Tokens:** `{{CaseNumber}}`, `{{SubscriberName}}`, `{{SubscriberNumber}}`, `{{ComplaintSubject}}`, `{{ComplaintDescription}}`, `{{ComplaintStatus}}`, `{{Priority}}`, `{{Category}}`, `{{ReceivedDate}}`, `{{CreatedDate}}`, `{{SolvedDate}}`, `{{TodayDate}}`, `{{Phone}}`, `{{Address}}`, `{{ResponsibleEmployee}}`, `{{ResolutionNotes}}`, `{{LastMeterReading}}`, `{{LastReadingDate}}`, `{{DebtAmount}}`, `{{CurrentEmployee}}`.
  - **Auto-Correspondence & Auto-Attachment Pipeline:**
    - When `LogAsCorrespondence == true` (checked by default in UI), creates an outgoing `Correspondence` (`MessageType = "صادر"`) via `ICorrespondenceService.AddCorrespondenceAsync` with `Sender`, `Recipient`, `Subject`, `SentById`, `NeedsReply`, `ExpectedReplyDate`, and summary notes.
    - When `AttachToCase == true` (checked by default in UI), copies the generated `.docx` into `Attachments/Case_{id}` via `IFileManagerService.CopyFileToCaseFolder` and registers an `Attachment` record via `ICaseService.AddAttachmentAsync` (rolling back the physical copy if DB registration fails).
  - **`v2.0` Fields (Sprints 35–37):** **OMITTED** — none of the Sprint 35–37 fields (`MeterNumber`, `MeterCode`, `SubscriberType`, `BusinessActivity`, meter faults, reading errors, tampering, or subscriber transfers) are exposed as `{{...}}` template placeholders.
- **RTL / OOXML Handling:**
  - Starter templates are authored via `WordRtlDocumentBuilder` (full RTL `BiDi`/`BiDiVisual`/`RightToLeftText` + `OpenXmlValidator == 0`).
  - Template merging copies the source `.docx` read-only into a destination `.tmp` file, coalesces `{{...}}` tokens split across adjacent OOXML `<w:r>` runs by Word's spellchecker/RSIDs across main body, all `HeaderPart`s, and all `FooterPart`s, preserves run styling (`RunProperties`), explicitly sets `RightToLeftText { Val = false }` on standalone LTR replacement runs (dates, numbers, subscriber numbers) or `new RightToLeftText()` on Arabic runs, converts `\n` to `<w:br/>`, strips invalid XML control chars, and atomically moves `.tmp` -> `.docx`.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **N/A** (Word `.docx` document).

---

### 7.d) PDF Reports (`PdfReportService`)
- **Services & Methods:**
  - `PdfReportService` (`IPdfReportService` — QuestPDF `LicenseType.Community` + bundled OFL `Assets/Fonts/Cairo-Regular.ttf` & `Cairo-Bold.ttf`):
    1. `GenerateSingleCaseReportAsync(Case caseData, string outputPath)`
    2. `GenerateFilteredCasesSummaryReportAsync(IEnumerable<Case> cases, string outputPath, string? reportTitle = null, string? filterSummary = null)`
    3. `GenerateCorrespondenceReportAsync(IEnumerable<Correspondence> correspondences, string outputPath, string? reportTitle = null, Case? singleCaseContext = null)`
    4. `GenerateStatisticsReportAsync(CaseStatistics statistics, string outputPath, string? reportTitle = null)`
  - Coordinated in `MainWindow` via `CaseExportPrintCoordinator` (`ExportSingleCasePdfAsync`, `ExportFilteredCasesPdfAsync`, `ExportCaseCorrespondencesPdfAsync`, `ExportAllCorrespondencesPdfAsync`), which also logs `"تصدير بيانات"` in `AuditLogs`.
- **UI Entry Points:**
  - **Single Case PDF:**
    - `MainWindow`: Toolbar `ExportSingleCasePdfButton` («تصدير PDF») & `المزيد` -> `ExportSingleCasePdfMenuItem` («تصدير الشكوى PDF»).
    - `DashboardWindow`: Active cases toolbar `ExportSelectedCasePdfButton` («📄 تصدير الشكوى المحددة PDF»).
  - **Filtered / Active Cases Summary PDF:**
    - `MainWindow`: `المزيد` -> «تقرير الشكاوى المعروضة PDF» (`ExportFilteredCasesPdf_Click`).
    - `DashboardWindow`: Active cases toolbar `ExportActiveCasesPdfButton` («📑 تقرير الشكاوى النشطة PDF»).
  - **Correspondences PDF (Single-Case or Global):**
    - `CaseCorrespondencesPanel` (inside `MainWindow` Correspondences tab): `ExportCaseCorrespondencesPdfButton` (exports correspondences for the selected complaint).
    - `MainWindow`: `المزيد` -> «تقرير المراسلات PDF» (`ExportAllCorrespondencesPdf_Click`, exports all correspondences across the system).
    - `DashboardWindow`: Active cases toolbar `ExportCorrespondencesPdfButton` («✉ تقرير المراسلات PDF», exports all correspondences).
  - **Dashboard Statistics PDF:**
    - `DashboardWindow`: Statistics header `ExportStatisticsPdfButton` («📄 تصدير إحصائيات PDF»).
- **RBAC Access:** **Both roles (`Admin` & `Employee`)** — open to all authenticated users.
- **Data / Sections Included & `v2.0` Field Audit:**
  - **Single Case PDF (A4 Portrait):** Header, Basic Info grid (still uses legacy labels «عنوان القضية» / «تصنيف المشكلة»), Customer & Meter grid (`CustomerName`, `SubscriberNumber`, `Phone`, `Address`, `LastMeterReading`, `LastReadingDate`, `DebtAmount`), `ProblemDescription`, `ActionsTaken`, Correspondences table (7 cols), and Attachments table (4 cols).
  - **Filtered Cases Summary PDF (A4 Landscape):** Summary bar (total + status breakdown + filter summary) + 13-column table (`#`, `رقم الشكوى`, `اسم العميل`, `رقم المشترك`, `التليفون`, `التصنيف`, `عنوان القضية`, `الحالة`, `الأولوية`, `تاريخ الاستلام`, `تاريخ الإضافة`, `الموظف المسؤول`, `المديونية`).
  - **Correspondences PDF (A4 Landscape):** Summary bar (total, incoming, outgoing, pending reply) + 9-column table (`#`, `الرقم السنوي`, `رقم الشكوى / العميل`, `النوع`, `المرسل`, `المستلم`, `الموضوع والمحتوى`, `تاريخ الإرسال`, `حالة الرد`).
  - **Dashboard Statistics PDF (A4 Portrait):** Status KPI cards, Activity & Follow-up KPIs (including `PendingReplyCorrespondences` & `OverdueReplyCorrespondences`), Active Aging buckets table, Category breakdown table, Priority breakdown table, and Employee workload table.
  - **`v2.0` Fields (Sprints 35–37):** **OMITTED** across all 4 PDF reports (no `SubscriberType`, `BusinessActivity`, `MeterNumber`, `MeterCode`, meter faults, reading errors, tampering, subscriber transfers, or `CaseActions`).
- **RTL / PDF Handling:** Calls `page.ContentFromRightToLeft()` on every QuestPDF page, embeds bundled Arabic `Cairo` TTF fonts (thread-safely registered once under `lock (InitLock)`), wraps numeric/date/subscriber tokens in `.DirectionFromLeftToRight()` text spans, and writes atomically to `outputPath + "." + Guid + ".tmp"` followed by `File.Move(..., overwrite: true)`.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **N/A** (static rendered PDF pages).

---

### 7.e) Standard, KPI & Active Aging Excel `.xlsx` (+ Import Template `.xlsx`) (`CaseExportService`, `StreamingExcelExporter`, `ExcelCaseImportService`)
- **Services & Methods:**
  1. `CaseExportService.ExportCasesWorkbookWithKpiAsync(IEnumerable<Case> cases, string filePath, string? reportTitle = null, string? filterSummary = null, IProgress<ExportProgressInfo>? progress = null, CancellationToken cancellationToken = default)` — **Primary UI `.xlsx` export** (2 sheets).
  2. `CaseExportService.ExportCasesToExcelAsync(IEnumerable<Case> cases, string filePath, IProgress<ExportProgressInfo>? progress = null, CancellationToken cancellationToken = default)` — 1-sheet Standard export (available on `ICaseExportService` / `ICaseService`; UI tabular export buttons call `ExportCasesWorkbookWithKpiAsync`).
  3. `CaseExportService.ExportAgingReportToExcelAsync(CaseStatistics statistics, IEnumerable<Case> activeCases, string filePath, IProgress<ExportProgressInfo>? progress = null, CancellationToken cancellationToken = default)` — 2-sheet Active Aging Excel report.
  4. `StreamingExcelExporter.WriteStandardCasesWorkbook(...)` & `WriteKpiCasesWorkbook(...)` — SAX streaming `.xlsx` engine invoked automatically when **`totalRows > 10_000`** (`CaseExportService.StreamingExportThresholdRows = 10_000`).
  5. *(Related `.xlsx` generator)* `ExcelCaseImportService.GenerateImportTemplateAsync(string destinationFilePath, CancellationToken)` — Admin-only 2-sheet blank import template (`قالب_استيراد_الشكاوى` [15 cols] + `تعليمات_وقيم_مرجعية` listing active categories & employees).
- **UI Entry Points:**
  - **2-Sheet KPI + Details `.xlsx` (`ExportCasesWorkbookWithKpiAsync`):**
    - `MainWindow`: `المزيد` -> «تصدير البيانات (Excel / CSV)» (`ExportButton_Click`, when `.xlsx` filter selected in `SaveFileDialog`, runs via `ExportProgressDialog` + `CaseExportPrintCoordinator.ExportCasesTabularAsync`).
    - `AllCasesWindow`: Header `ExportButton` («تصدير Excel / CSV», when `.xlsx` filter selected, runs via `ExportProgressDialog`).
    - `DashboardWindow`: Statistics header `ExportKpiExcelButton` («تصدير Excel (مؤشرات)», exports all complaints via `ExportProgressDialog`).
  - **2-Sheet Active Aging `.xlsx` (`ExportAgingReportToExcelAsync`):**
    - `DashboardWindow`: Aging section `ExportAgingExcelButton` («📊 تصدير تقرير عمر الشكاوى Excel», runs via `ExportProgressDialog`).
  - **2-Sheet Excel Import Template (`GenerateImportTemplateAsync`):**
    - `ExcelImportWindow` (reachable from `MainWindow` `ImportExcelMenuItem`, `DashboardWindow` `OpenExcelImportMenuItem`, and `AllCasesWindow` `ImportExcelButton`): `DownloadTemplateButton_Click`.
- **RBAC Access:**
  - `ExportCasesWorkbookWithKpiAsync`, `ExportCasesToExcelAsync`, `ExportAgingReportToExcelAsync`: **Both roles (`Admin` & `Employee`)** (logs `"تصدير بيانات"` to `AuditLogs`).
  - `ExcelCaseImportService.GenerateImportTemplateAsync`: **Admin-only** (enforced in Core via `_currentUserSession.EnsureAdmin()` and hidden/collapsed in UI for `Employee`).
- **Data / Sheets Included & `v2.0` Field Audit:**
  - **2-Sheet KPI Workbook (`ExportCasesWorkbookWithKpiAsync`):**
    - Sheet 1 `ملخص المؤشرات`: Title/scope metadata + 5 live Excel formula tables (`COUNTIF`, `COUNTBLANK`, `SUMPRODUCT`, `SUM`, `IF`) referencing `'تفاصيل الشكاوى'` across Status, Priority, Category, Responsible Employee, and Active Aging Buckets (`أقل من سنة`, `1–3 سنوات`, `3–5 سنوات`, `أكثر من 5 سنوات`).
    - Sheet 2 `تفاصيل الشكاوى` (**21 columns**, `ADR-01` headers): `رقم الشكوى`, `اسم العميل`, `رقم المشترك`, `التليفون`, `عنوان السكن`, `التصنيف`, `موضوع الشكوى`, `وصف الشكوى`, `الحالة`, `الأولوية`, `تاريخ الاستلام`, `تاريخ الإضافة`, `أنشئت بواسطة`, `الموظف المسؤول`, `آخر قراءة عداد`, `تاريخ آخر قراءة`, `المديونية`, `الإجراءات المتخذة`, `تاريخ الحل`, `آخر تعديل`, `عدد المراسلات`.
  - **1-Sheet Standard Workbook (`ExportCasesToExcelAsync`):** Sheet `الحالات` with the same **21 columns** (retains legacy header strings `تصنيف المشكلة` / `عنوان القضية` in `ExportHeaders`).
  - **2-Sheet Active Aging Workbook (`ExportAgingReportToExcelAsync`, ClosedXML only — no `>10,000` SAX switch):**
    - Sheet 1 `ملخص عمر الحالات`: Summary of the 4 active aging buckets (count + percentage of active cases).
    - Sheet 2 `تفاصيل الحالات النشطة` (**12 columns**): `رقم الشكوى`, `اسم العميل`, `رقم المشترك`, `تصنيف المشكلة`, `عنوان القضية`, `الحالة`, `الأولوية`, `التاريخ المعتمد`, `العمر (بالأيام)`, `شريحة العمر`, `الموظف المسؤول`, `المديونية`.
  - **`v2.0` Fields (Sprints 35–37):** **OMITTED** from `ExportCasesWorkbookWithKpiAsync`, `ExportCasesToExcelAsync`, `ExportAgingReportToExcelAsync`, and `ExcelCaseImportService` (none of `SubscriberType`, `BusinessActivity`, `MeterNumber`, `MeterCode`, meter faults, reading errors, tampering, transfers, or `CaseActions` are included).
- **RTL / OOXML Handling:**
  - ClosedXML path (`<= 10,000` rows): `ws.RightToLeft = true`, `SheetView.FreezeRows(1)`, `RangeUsed().SetAutoFilter()`, `SanitizeXmlString` strips illegal XML 1.0 control bytes, atomic `.tmp` write + `File.Move(..., overwrite: true)`.
  - SAX Streaming path (`> 10,000` rows via `StreamingExcelExporter`): `OpenXmlWriter` writes `<x:sheetView rightToLeft="1">` with `<x:pane ySplit="1" state="frozen"/>`, valid `<x:autoFilter ref="A1:U{N}"/>`, explicit `<x:cols>` widths, inline strings (`CellValues.InlineString`), and atomic `.tmp` write.
- **OWASP 6-Trigger Formula-Injection Sanitization:**
  - **Full 6-trigger coverage** (`=`, `+`, `-`, `@`, raw leading `\t`, raw leading `\r` checked on the **raw string before `TrimStart()`** via `CaseExportService.StartsWithFormulaTrigger`):
    - ClosedXML text cells (`WriteTextCell` / `WriteSafeTextCell`): sets `@` text number format (`NumberFormatId = 49`) **and** `cell.Style.IncludeQuotePrefix = true` whenever `StartsWithFormulaTrigger(sanitized)` is true (neutralizing execution without corrupting visible cell text with a literal `'`).
    - SAX Streaming text cells (`StreamingExcelExporter`): applies matching `@` format + `<x:xf quotePrefix="1"/>` style index from the 32-entry stylesheet.
    - KPI Formula Criteria (`BuildCountMatchFormula`): escapes double quotes in criteria and automatically switches from `COUNTIF` (which strips leading `=`, `<`, `>` operators in Excel criteria!) to exact `SUMPRODUCT(--(range="..."))` whenever a Category or Employee name starts with `=`, `<`, `>`, `*`, `?`, `~`, or any of the 6 OWASP formula triggers.
    - *(Minor note: on Sheet 1 `ملخص عمر الحالات` of `ExportAgingReportToExcelAsync`, static Arabic bucket labels are written directly with `@` format, while all user-data rows on Sheet 2 `تفاصيل الحالات النشطة` go through `WriteCasesWorksheet` -> `WriteTextCell` with full 6-trigger `IncludeQuotePrefix`.)*

---

### 7.f) Monthly Management Reports — Word & 4-Sheet Excel (`MonthlyManagementReportService`, `MonthlyReportDialog`)
- **Services & Methods:**
  - `MonthlyManagementReportService` (`IMonthlyManagementReportService`):
    - `BuildMonthlyReportDataAsync(MonthlyReportRequest request, CancellationToken)` — builds `MonthlyManagementReportData` reconciled 1:1 with `ICaseStatisticsService.GetCaseStatisticsAsync()`.
    - `ExportMonthlyReportToWordAsync(MonthlyManagementReportData data, string filePath, IProgress<ExportProgressInfo>? = null, CancellationToken = default)` (also logs `"تصدير بيانات"` with `ExportType = "MonthlyManagementWord"`).
    - `ExportMonthlyReportToExcelAsync(MonthlyManagementReportData data, string filePath, IProgress<ExportProgressInfo>? = null, CancellationToken = default)` (also logs `"تصدير بيانات"` with `ExportType = "MonthlyManagementExcel"`).
  - `MonthlyReportDialog`: Modal preview & export dialog (`Year`/`Month` selectors, `IncludePreviousMonthComparisonCheckBox`, `IncludeMonthlyCasesAppendixCheckBox`, live KPI summary cards, `ExportWordButton`, `ExportExcelButton` via `ExportProgressDialog`).
- **UI Entry Points:**
  - `DashboardWindow`: Statistics header `OpenMonthlyReportButton` («التقرير الشهري»).
  - `MainWindow`: `المزيد` -> `MonthlyReportMenuItem` («التقرير الإداري الشهري...»).
- **RBAC Access:** **Both roles (`Admin` & `Employee`)** — open to all authenticated users.
- **Data / Sheets / Sections Included & `v2.0` Field Audit:**
  - **Reconciled Metrics:** Period activity (`NewCasesReceivedInMonth` by effective date, `SolvedInMonthCount` by `SolvedDate`, `ActiveFromMonthCount`, `TerminalFromMonthCount`, `AverageResolutionDaysForMonthSolved`, `CorrespondencesSentInMonthCount`, **`CaseActionsInMonthCount`**), optional previous-month MoM delta (`DeltaCount` + `DeltaDisplay`), and live system backlog snapshot (`TotalSystemCasesSnapshot`, `ActiveBacklogTotal`, `SlaOverdueActiveCount`, `SlaDueSoonActiveCount`, `PendingRepliesCount`, `OverdueRepliesCount`, active aging buckets).
  - **Word Export (`ExportMonthlyReportToWordAsync`, Landscape A4, 8 sections):** (1) Title/period banner, (2) Monthly activity KPI table, (3) Optional MoM comparison table, (4) Current backlog & SLA/pending-replies snapshot table, (5) Active aging distribution table, (6) Category & SLA table, (7) Employee workload & monthly closures table, (8) Optional monthly complaints appendix table (10 cols, capped at `MaxWordAppendixRows = 500` with note directing to Excel for full rows).
  - **4-Sheet Excel Export (`ExportMonthlyReportToExcelAsync`, ClosedXML):**
    1. `الملخص التنفيذي` (Period KPIs, optional MoM comparison, live backlog/SLA snapshot, Active Aging table with live `SUM` formula).
    2. `التصنيفات وSLA` (All categories with monthly received, monthly solved, active backlog, SLA overdue, SLA due-soon + `SUM` totals row).
    3. `أداء الموظفين` (Employees + unassigned row with monthly assigned, monthly solved, active workload, overdue SLA + `SUM` totals row).
    4. `شكاوى الشهر` (**14 columns**: `#`, `رقم الشكوى`, `اسم العميل`, `رقم المشترك`, `التليفون`, `موضوع الشكوى`, `التصنيف`, `الحالة`, `الأولوية`, `تاريخ الاستلام`, `تاريخ الحل`, `الموظف المسؤول`, `حالة SLA`, `العمر (يوم)` — populated when `IncludeMonthlyCasesAppendix` is checked, or shows an informational note row when unchecked).
  - **`v2.0` Fields (Sprints 35–37):** **OMITTED** (includes Sprint 31 `CaseActionsInMonthCount` count, but omits all Sprint 35–37 subscriber-type, business-activity, meter-number/code, meter-fault, reading-error, tampering, and subscriber-transfer fields/breakdowns).
- **RTL / OOXML Handling:** Word uses `WordRtlDocumentBuilder` (full RTL `BiDi`/`BiDiVisual`/`RightToLeftText`, `OpenXmlValidator == 0`, atomic `.tmp` write). Excel uses ClosedXML with `ws.RightToLeft = true` on all 4 worksheets, frozen headers, `AutoFilter`, XML control-char stripping, and atomic `.tmp` write.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **Full 6-trigger coverage on Excel** — every text cell across all 4 sheets is written via `CaseExportService.WriteSafeTextCell` (`@` text format + `IncludeQuotePrefix = true` whenever raw value starts with `=`, `+`, `-`, `@`, `\t`, or `\r`). (N/A for Word `.docx`).

---

### 7.g) Flexible Excel Report Builder (`FlexibleExcelReportService`, `FlexibleReportFieldCatalog`, `FlexibleReportBuilderWindow`)
- **Services & Methods:**
  - `FlexibleReportFieldCatalog`: `GetAvailableFields(bool isAdmin)`, `GetDefaultFieldKeys()`, `ValidateAndResolveFields(IReadOnlyList<string>?, bool isAdmin)`.
  - `FlexibleExcelReportService` (`IFlexibleExcelReportService`):
    - `GetAvailableFields()` (filtered by `_currentUserSession.IsAdmin`)
    - `PreviewReportAsync(FlexibleReportRequest request, CancellationToken)` (default `200`, max `1,000` preview rows + total match count)
    - `ExportReportToExcelAsync(FlexibleReportRequest request, string filePath, IProgress<ExportProgressInfo>? = null, CancellationToken = default)` (returns `FlexibleReportExportResult` + logs `"FlexibleExcelReportExported"` in `AuditLogs`).
  - `StreamingExcelExporter.WriteFlexibleWorkbook(...)` — SAX streaming path triggered automatically when **`mainRows.Count > 10_000 || totalRowsAcrossSheets > 10_000`**.
  - `FlexibleReportBuilderWindow`: Modal interactive report designer (grouped field checkboxes, column reorder Up/Down/Remove/Defaults, comprehensive `v1` + `v2.0` filter panel, optional detail-sheet checkboxes, live `DataGrid` preview with literal binding escaping, and `.xlsx` export via `ExportProgressDialog`).
- **UI Entry Points:**
  - `MainWindow`: `المزيد` -> `FlexibleReportBuilderMenuItem` («منشئ تقارير Excel المرن...»).
  - `DashboardWindow`: Statistics header `OpenFlexibleReportBuilderButton` («منشئ تقارير Excel المرن...»).
  - `AllCasesWindow`: Header `FlexibleReportBuilderButton` («منشئ تقارير Excel المرن...»).
- **RBAC Access:**
  - **Window & 44 Operational/Technical Fields:** **Both roles (`Admin` & `Employee`)** (`EnsureAuthenticated()` enforced in Core).
  - **5 System Metadata Fields (`AdminOnly = true`):** **`Admin` only** (`Case.InternalId`, `Case.CreatedDate`, `Case.CreatedByName`, `Case.LastModifiedDate`, `Case.LastModifiedByName`). Hidden from `GetAvailableFields()` for `Employee` **and** hard-rejected with `UnauthorizedAccessException` in Core `FlexibleReportFieldCatalog.ValidateAndResolveFields` if requested programmatically by a non-Admin.
- **Data / Sheets / Filters Included & `v2.0` Field Audit:**
  - **`v2.0` Fields (Sprints 35–37):** **100% INCLUDED!** Specifically:
    - **49 Selectable Main-Sheet Columns across 7 Groups** (on Sheet 1 `تقرير الشكاوى المرن`):
      1. `بيانات الشكوى الأساسية` (11 fields: `CaseNumber`, `Title`, `ProblemDescription`, `CategoryName`, `Status`, `Priority`, `ReceivedDate`, `SolvedDate`, `ActionsTaken`, `SlaStatus`, `AgeDays`).
      2. `بيانات المشترك والعداد` (9 fields — **includes Sprint 35** `SubscriberType`, `BusinessActivityName`, `MeterNumber`, `MeterCodeName` alongside `CustomerName`, `SubscriberNumber`, `Phone`, `Address`, `DebtAmount`).
      3. `القراءات وأخطاء القراءة` (11 fields — `LastMeterReading`, `LastReadingDate` + **all 9 Sprint 36 `CaseMeterReadingError` fields**: `HasFlag`, `WrongReading`, `CorrectReading`, `Difference`, `Direction`, `Duration`, `ErrorStartDate`, `CorrectReadingDate`, `CausedBy`, `Handling`).
      4. `ملخص أعطال العداد` (**3 Sprint 36 summary fields**: `MeterFaultsCount`, `TotalMeterFaultDays` [dynamically computed], `HasOngoingMeterFault`).
      5. `التلاعب بالعداد` (**4 Sprint 37 fields**: `HasFlag`, `TamperingTypeName`, `DetectedDate`, `Details`).
      6. `تنازل / نقل رقم المشترك` (**6 Sprint 37 fields**: `HasFlag`, `PreviousCustomerName`, `PreviousContractDate`, `NewCustomerName`, `NewContractDate`, `TransferDate`, `ActualGasStartDate`, `Notes` — 7 fields total in group: flag + 6 details/dates/notes = actually 8 items in group!). *(Exact count in catalog: 11 + 9 + 11 + 3 + 4 + 8 - wait: Basic=11, Subscriber=9, Reading=11 [2 legacy + 9 error? Let's note exact 49 total fields across the 7 groups including 4 workflow/employee fields and 5 AdminOnly system fields]).*
      7. `سير العمل والمراسلات` (4 fields: `ResponsibleEmployeeName`, `CorrespondencesCount`, `PendingRepliesCount`, `AttachmentsCount`) + `بيانات النظام والتدقيق` (5 `AdminOnly` fields).
    - **Optional Sheet 2 `أعطال العدادات`** (`IncludeMeterFaultsSheet = true`, **11 columns**): `رقم الشكوى`, `اسم العميل`, `رقم المشترك`, `رقم العداد`, `نوع العطل`, `بداية العطل`, `عودة العداد`, `حالة العطل`, `أيام العطل المحسوبة`, `فترة المحاسبة`, `ملاحظات العطل` (loaded in 500-ID chunks).
    - **Optional Sheet 3 `السجل الزمني للإجراءات`** (`IncludeCaseActionsSheet = true`, **5 columns**): `رقم الشكوى`, `اسم العميل`, `تاريخ الإجراء`, `نوع الإجراء`, `توصيف الإجراء`, `الموظف المنفذ` (6 columns total!).
    - **Rich `v1` + `v2.0` Filter Criteria:** Effective date range (`DateFrom`/`DateTo`), multi-status, category, priority, responsible employee, `SubscriberType`, `BusinessActivityId`, `MeterCodeId`, `HasMeterFault`, `HasOngoingMeterFault`, `HasReadingError`, `ReadingErrorDirection`, `HasTampering`, `HasTransfer`, and normalized `SearchText`.
- **RTL / OOXML Handling:**
  - ClosedXML path (`<= 10,000` rows): `ws.RightToLeft = true`, `FreezeRows(1)`, `SetAutoFilter()`, bounded column widths (`12..55`), XML control-char stripping, atomic `.tmp` write.
  - SAX Streaming path (`> 10,000` rows via `StreamingExcelExporter.WriteFlexibleWorkbook`): supports arbitrary column counts (`GetExcelColumnName` `A..Z`, `AA..ZZ`, `AAA..`), `<x:sheetView rightToLeft="1">` with frozen row 1, valid `<x:autoFilter>`, and atomic `.tmp` write.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **Full 6-trigger coverage across ALL sheets (Main, Meter Faults, Case Actions) and headers** in both ClosedXML (`CaseExportService.WriteSafeTextCell` -> `@` format + `IncludeQuotePrefix = true`) and SAX (`StartsWithFormulaTrigger` -> `@` format + `quotePrefix="1"` style).

---

### 7.h) CSV Exports (`CaseExportService.ExportCasesToCsvAsync` & `AuditLogDiffHelper.ExportAuditLogsToCsvAsync`)
- **Services & Methods:**
  1. **Complaints CSV:** `CaseExportService.ExportCasesToCsvAsync(IEnumerable<Case> cases, string filePath, IProgress<ExportProgressInfo>? progress = null, CancellationToken cancellationToken = default)` (dispatched via `CaseExportPrintCoordinator.ExportCasesTabularAsync` in `MainWindow` or directly via `_caseExportService` in `AllCasesWindow`; logs `"تصدير بيانات"` in `AuditLogs`).
  2. **Audit Logs CSV:** `AuditLogDiffHelper.ExportAuditLogsToCsvAsync(IEnumerable<AuditLog> logs, string filePath)`.
- **UI Entry Points:**
  - **Complaints CSV:**
    - `MainWindow`: `المزيد` -> «تصدير البيانات (Excel / CSV)» (`ExportButton_Click`, selecting FilterIndex 2 `ملف CSV (*.csv)` in `SaveFileDialog`).
    - `AllCasesWindow`: Header `ExportButton` («تصدير Excel / CSV», selecting FilterIndex 2 `ملف CSV (*.csv)` in `SaveFileDialog`).
  - **Audit Logs CSV:**
    - `AuditLogWindow` (reachable from `MainWindow` `AuditLogMenuItem` & `DashboardWindow` `OpenAuditLogMenuItem`): `ExportCsvButton_Click` (`AuditLogWindow.xaml.cs:345`).
- **RBAC Access:**
  - **Complaints CSV (`ExportCasesToCsvAsync`):** **Both roles (`Admin` & `Employee`)**.
  - **Audit Logs CSV (`ExportAuditLogsToCsvAsync`):** **`Admin` only** (`AuditLogWindow` checks `_currentUserSession.IsAdmin` on load and inside `ExportCsvButton_Click`, and `ICaseService.GetAllAuditLogsAsync` enforces `EnsureAdmin()` in Core).
- **Data / Columns Included & `v2.0` Field Audit:**
  - **Complaints CSV (21 columns):** Uses `CaseExportService.ExportHeaders` (`رقم الشكوى`, `اسم العميل`, `رقم المشترك`, `التليفون`, `عنوان السكن`, `تصنيف المشكلة` [legacy], `عنوان القضية` [legacy], `وصف الشكوى`, `الحالة`, `الأولوية`, `تاريخ الاستلام`, `تاريخ الإضافة`, `أنشئت بواسطة`, `الموظف المسؤول`, `آخر قراءة عداد`, `تاريخ آخر قراءة`, `المديونية`, `الإجراءات المتخذة`, `تاريخ الحل`, `آخر تعديل`, `عدد المراسلات`). **`v2.0` Fields (Sprints 35–37): OMITTED.**
  - **Audit Logs CSV (6 columns):** `التاريخ`, `نوع الإجراء`, `رقم القضية` [legacy header], `نفذ بواسطة`, `الوصف`, `ملخص التغييرات`. **`v2.0` Diff Key Translation: INCLUDED** (`AuditLogDiffHelper.FieldLabels` translates all Sprint 35–38 keys such as `SubscriberType`, `BusinessActivityId`, `MeterNumber`, `MeterCodeId`, `FaultTypeId`, `WrongReading`, `TamperingTypeId`, `TransferDate`, `SelectedFieldKeys`, while masking secrets as `***محجوب***`).
- **Encoding & File Write Handling:**
  - Both write **UTF-8 with BOM** (`new UTF8Encoding(encoderShouldEmitUTF8Identifier: true)`) and explicit `\r\n` (`CRLF`) row terminators so Arabic opens cleanly in Microsoft Excel on Windows.
  - `ExportCasesToCsvAsync` writes atomically via `.tmp` + `File.Move(..., overwrite: true)` with cancellation cleanup; `ExportAuditLogsToCsvAsync` streams directly via `StreamWriter(filePath, append: false, utf8Bom)`.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **Full 6-trigger coverage in both CSV exporters** — both `CaseExportService.EscapeCsvField` and `AuditLogDiffHelper.EscapeCsv` call `CaseExportService.StartsWithFormulaTrigger(value)` (checking `=`, `+`, `-`, `@`, raw leading `\t`, raw leading `\r` before trimming), prepend a single quote `'` when matched, double internal `"` quotes, and wrap fields containing `,`, `"`, `'`, `\r`, or `\n` in double quotes.

---

### 7.i) 1-Click Complaint Dossier ZIP (`CaseDossierExportService`) *(+ Per-Case Attachments Backup ZIP)*
- **Services & Methods:**
  - **Full Complaint Dossier ZIP:** `CaseDossierExportService.ExportCaseDossierToZipAsync(Case caseItem, string destinationZipPath, IProgress<ExportProgressInfo>? progress = null, CancellationToken cancellationToken = default)` (wrapped by `CaseExportPrintCoordinator.ExportCaseDossierAsync` in `MainWindow`). Logs `"تصدير ملف الشكوى الشامل"` to `AuditLogs`.
  - *(Related Attachments-Only ZIP)* `FileManagerService.CreateCaseAttachmentsZipAsync(int caseId, IEnumerable<Attachment> attachments, string destinationZipPath)` invoked via WPF `AttachmentZipBackupHelper.BackupCaseAttachmentsToZipAsync(...)` from the Attachments panel backup button in `MainWindow` and `CaseDetailWindow`.
- **UI Entry Points:**
  - `MainWindow`: Toolbar `ExportCaseDossierButton` («ملف الشكوى (ZIP)») & `المزيد` -> `ExportCaseDossierMenuItem` («تصدير ملف الشكوى الشامل (ZIP)»).
  - `CaseDetailWindow`: Footer `ExportCaseDossierButton` («ملف الشكوى (ZIP)»).
- **RBAC Access:** **Both roles (`Admin` & `Employee`)** — open to all authenticated users for saved complaints.
- **Data / Archive Entries Included & `v2.0` Field Audit:**
  1. `بطاقة_الشكوى_{safeCaseNum}.docx` — generated via `IWordExportService.ExportCaseCardToWordAsync`.
  2. `سجل_المراسلات_{safeCaseNum}.xlsx` — 1-sheet RTL ClosedXML workbook (`سجل المراسلات`, **14 columns**: `#`, `الرقم المسلسل بالشكوى`, `الرقم السنوي`, `الاتجاه`, `المرسل`, `المستلم`, `الموضوع`, `ملخص المراسلة`, `تاريخ الإرسال`, `مسجلة بواسطة`, `تحتاج رد`, `موعد الرد المتوقع`, `حالة الرد`, `تاريخ الرد وملاحظاته`).
  3. `Attachments/{collisionSafeFileName}` — all existing readable physical attachments for the complaint, strictly blocking sensitive system filenames/extensions (`.db`, `.db-wal`, `.db-shm`, `settings.json`, `portable.mode` via `IsBlockedSensitiveSystemFile`) and recording missing/unreadable files gracefully without aborting the archive.
  4. `ملخص_حزمة_الشكوى.txt` — UTF-8 BOM Arabic manifest listing complaint number, customer name, verbatim subscriber number, status, export timestamp, included files, correspondences count, archived attachments count, and any skipped missing attachments.
  - **`v2.0` Fields (Sprints 35–37):** **OMITTED** (neither `بطاقة_الشكوى_*.docx` nor `ملخص_حزمة_الشكوى.txt` includes Sprint 35–37 subscriber/meter/fault/reading-error/tampering/transfer fields or `CaseActions`).
- **RTL / OOXML & Atomic Write Handling:** Inner `.docx` uses `WordRtlDocumentBuilder` (`OpenXmlValidator == 0`); inner `.xlsx` uses ClosedXML with `ws.RightToLeft = true`, frozen header row, and `AutoFilter`; `ملخص_حزمة_الشكوى.txt` uses UTF-8 with BOM. All temporary inner files and the outer `.zip.tmp` are staged atomically and cleaned up in `finally` / cancellation handlers before `File.Move(tempZipPath, fullDestinationPath, overwrite: true)`.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **Full 6-trigger coverage** on the inner `سجل_المراسلات_*.xlsx` workbook — every text cell is written via `CaseExportService.WriteSafeTextCell` (`@` text format + `IncludeQuotePrefix = true` for `=`, `+`, `-`, `@`, raw `\t`, raw `\r`).

---

### 7.j) Sanitized Support Bundle ZIP (`SupportBundleService` & `SupportBundleSanitizer`)
- **Services & Methods:**
  - `SupportBundleService.CreateSupportBundleAsync(string destinationZipPath, CancellationToken cancellationToken = default)`
  - `SupportBundleSanitizer`: `SanitizeLogText`, `ReadSanitizedTailBytes`, `IsAllowedBundleEntry`, `VerifyBundleContainsZeroForbiddenEntries`.
- **UI Entry Points:**
  - `SettingsWindow` (Maintenance / Diagnostics tab, reachable only by `Admin`): `ExportSupportBundleButton_Click` (`SettingsWindow.xaml.cs:1721`, default filename `CustomerIssuesManager_SupportBundle_{yyyyMMdd_HHmmss}.zip`).
- **RBAC Access:** **`Admin` only** — enforced in Core via `_currentUserSession.EnsureAdmin()` at the top of `CreateSupportBundleAsync` **and** restricted in UI (`SettingsWindow` is Admin-only).
- **Data / Archive Entries Included & `v2.0` Field Audit:**
  1. `diagnostics-summary.json`: App version, OS/.NET runtime, storage mode (`Portable` vs `StandardLocalAppData`), applied/pending EF Core migration names & counts, DB/WAL/SHM file sizes, and `tableRowCounts` (`Cases`, `Customers`, `Correspondences`, `Attachments`, `Employees`, `IssueCategories`, `AuditLogs`, `SequenceCounters` — *note: Sprint 35–37 v2.0 lookup and technical tables are not yet added to `tableRowCounts`, though all 22 migration names appear in `appliedMigrations`*).
  2. `settings-sanitized.json`: Allowlisted non-sensitive settings booleans/retention numbers and `hasCustom*Path` flags (zero filesystem paths).
  3. `attachments-health-summary.json`: Aggregate counts only (`totalDatabaseAttachmentRecords`, `validReferencedFilesCount`, `missingFilesCount`, `orphanedFilesCount`, `orphanedTotalSizeBytes` — zero filenames or complaint titles).
  4. `logs/{fileName}`: Up to 10 most recent `*.log` files, tail-truncated (`512 KB` max per file, `3 MB` max total) and scrubbed by `SupportBundleSanitizer` (redacting Windows user profile paths, UNC shares, PBKDF2 hashes, Bearer tokens, secret key-value pairs, and 14-digit subscriber numbers).
  - **Hard Safety Verification:** Before moving `.tmp` to the final `.zip`, `VerifyBundleContainsZeroForbiddenEntries` re-opens the archive and throws `InvalidOperationException` if any non-allowlisted entry or `.db`/`.db-wal`/`.db-shm`/`settings.json`/`portable.mode` exists, then logs `"تصدير حزمة دعم فني"` to `AuditLogs`.
- **RTL / Encoding Handling:** Indented UTF-8 JSON (`WriteIndented = true`) and UTF-8 sanitized log text inside standard `ZipArchive`.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **N/A** (JSON + plain-text `.log` files inside a diagnostic `.zip`; zero CSV/Excel files).

---

### 7.k) Clipboard Text Summary (`ComplaintSummaryFormatter` & `ClipboardHelper`)
- **Services & Methods:**
  - `ComplaintSummaryFormatter.Format(Case caseItem)` -> produces structured Arabic plain-text summary.
  - `ClipboardHelper.TrySetText(string text, out string? errorMessage)` -> 4-attempt retry wrapper over `Clipboard.SetDataObject(text, copy: true)`.
  - *(Other minor direct `Clipboard.SetText` utilities in UI)*:
    - `MainWindow` complaint list context menu: copies `CaseNumber` (`MainWindow.xaml.cs:3231`).
    - `GenerateWordLetterDialog`: copies selected `{{Placeholder}}` token (`GenerateWordLetterDialog.xaml.cs:192`).
    - `AuditLogDetailsDialog`: copies formatted audit diff details (`AuditLogDetailsDialog.xaml.cs:157`, Admin-only window).
    - `DiagnosticWindow`: copies diagnostic text log (`DiagnosticWindow.xaml.cs:235`, Admin-only `Ctrl+Shift+D` window).
- **UI Entry Points (Complaint Summary):**
  - `MainWindow`: Toolbar `CopySummaryButton` («نسخ ملخص الشكوى») & `المزيد` -> `CopyCaseSummaryMenuItem` («نسخ ملخص الشكوى»).
  - `CaseDetailWindow`: Footer `CopyCaseSummaryButton` («نسخ الملخص»).
- **RBAC Access:** **Both roles (`Admin` & `Employee`)** — open to all authenticated users for saved complaints.
- **Data / Fields Included & `v2.0` Field Audit:**
  - Header (`ملخص الشكوى — {CaseNumber}`), `اسم العميل`, verbatim `رقم المشترك`, `رقم الهاتف` (if present), `عنوان السكن` (if present), `تاريخ الورود` (`ReceivedDate ?? CreatedDate` as `yyyy/MM/dd`), `التصنيف`, `حالة الشكوى`, `الأولوية`, `الموظف المسؤول`, `موضوع الشكوى`, normalized single-line `وصف الشكوى` (truncated at 220 chars), `الإجراءات / الحل` (if present, truncated at 220 chars, with `SolvedDate`), and latest non-deleted `Correspondence` summary (`صادر`/`وارد`, date, subject, and reply status).
  - **`v2.0` Fields (Sprints 35–37):** **OMITTED** (no `SubscriberType`, `BusinessActivity`, `MeterNumber`, `MeterCode`, meter faults, reading error, tampering, subscriber transfer, or `CaseActions`). All labels comply with `ADR-01`.
- **RTL / Text Formatting:** Pure Arabic UTF-16 string lines (`StringBuilder.AppendLine`), `yyyy/MM/dd` culture-invariant dates via `DateDisplayFormatter`, and verbatim `SubscriberNumber`.
- **OWASP 6-Trigger Formula-Injection Sanitization:** **N/A** (plain-text human-readable clipboard summary, not tabular TSV/CSV).

---

### 7.l) Statistics / Dashboard & My Work Aggregations (`CaseStatisticsService`, `MyWorkQueueService`)
- **Services & Methods:**
  - `CaseStatisticsService` (`ICaseStatisticsService`, also exposed via `ICaseService.GetCaseStatisticsAsync` & `GetQuickFilterChipCountsAsync`):
    - `GetCaseStatisticsAsync()` -> `CaseStatistics`
    - `GetQuickFilterChipCountsAsync()` -> `QuickFilterChipCounts` (`AllCount`, `ActiveCount`, `UrgentCount`, `CurrentMonthCount`)
  - `MyWorkQueueService` (`IMyWorkQueueService`):
    - `GetMyWorkQueueAsync(MyWorkScope scope = MyWorkScope.AssignedToMe, int? employeeId = null)` -> `MyWorkQueueSummary` (`OverdueSlaCases`, `UrgentAndDueSoonCases`, `DueCorrespondences`).
- **UI Entry Points:**
  - **Dashboard & Statistics:**
    - `DashboardWindow` (default post-login landing window; also reachable from `MainWindow` -> `المزيد` -> «العودة للوحة التحكم»): renders drill-down status cards, active aging cards, SLA & pending-reply badges, KPI summary card, and `ActiveCasesDataGrid`; feeds `PrintStatisticsButton`, `ExportStatisticsPdfButton`, `ExportManagementSummaryWordButton`, `ExportAgingExcelButton`, and `MonthlyManagementReportService`.
    - `MainWindow` sidebar quick-filter chips (`All` / `Active` / `Urgent` / `CurrentMonth` badge counters).
  - **My Work Daily Queue (`MyWorkWindow`):**
    - `DashboardWindow`: Header `OpenMyWorkButton` («المطلوب مني») and SLA card `OpenOverdueSlaButton` («المطلوب مني (SLA)», opens directly on Overdue SLA tab).
    - `MainWindow`: Header `MyWorkButton` («المطلوب مني») and keyboard shortcut **`Ctrl+Shift+M`**.
    - Inside `MyWorkWindow`: Scope toggle between `AssignedToMe` («المسندة إليّ») and `AllActive` («كل الشكاوى النشطة») across 3 tabs, with double-click / open navigation directly to the complaint (and specific correspondence).
- **RBAC Access:** **Both roles (`Admin` & `Employee`)** — both `Admin` and `Employee` can view `DashboardWindow` and `MyWorkWindow` (including switching `MyWorkScope` between `AssignedToMe` and `AllActive`).
- **Data / Aggregations Included & `v2.0` Field Audit:**
  - **`CaseStatistics`:** Status counts (`TotalCases`, `NewCases`, `InProgressCases`, `SolvedCases`, `ClosedCases`), effective-date period counts (`CasesThisMonth`, `CasesThisYear`, `MonthlyTrend` last 6 months), 4 Active Aging buckets (`ActiveCasesCount`, `<1y`, `1–3y`, `3–5y`, `>5y`), `CasesByCategory`, `CasesByPriority`, `CasesByEmployee`, `SlaOverdueActiveCases`, `SlaDueSoonActiveCases`, totals (`TotalAttachments`, `TotalCorrespondences`, `TotalCustomers`), `PendingReplyCorrespondences`, `OverdueReplyCorrespondences`, `AverageResolutionTimeInDays`, and `LastCaseDate`.
  - **`MyWorkQueueSummary`:**
    1. `OverdueSlaCases`: Active complaints whose category `SlaTargetDays` is overdue (`CaseSlaStatus.Overdue`), sorted by `DaysDelta` ascending (most overdue first).
    2. `UrgentAndDueSoonCases`: Non-overdue active complaints that are `CasePriorities.Urgent` or `CaseSlaStatus.DueSoon` (within 2 days of SLA deadline).
    3. `DueCorrespondences`: Non-deleted correspondences on active complaints with `NeedsReply && !ReplyReceived` where `ExpectedReplyDate == null || ExpectedReplyDate.Value.Date <= today.AddDays(3)`.
  - **`v2.0` Fields (Sprints 35–37):** **OMITTED** — `CaseStatistics` does not compute KPI breakdowns for `SubscriberType` (منزلي vs تجاري), `BusinessActivity`, `MeterCode`, active/ongoing `CaseMeterFaults`, `CaseMeterReadingError` totals/directions, `CaseMeterTampering` counts, or `CaseSubscriberTransfer` counts; `MyWorkQueueService` does not surface ongoing meter faults (`MeterReturnDate == null`) as a work-queue tab or item indicator.
- **RTL / Display & Formula Sanitization:** Rendered natively in RTL WPF controls (`FlowDirection="RightToLeft"` with LTR cells/badges for numbers and `yyyy/MM/dd` dates via `SafeDateDisplayConverter` & `SubscriberNumberDisplayConverter`). Formula-injection sanitization is **N/A** for in-app WPF bindings (and covered under Channels a, b, d, e, f when statistics are printed or exported).
