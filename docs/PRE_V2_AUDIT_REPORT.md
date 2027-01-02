# Pre-v2.0 Stabilization — Deep Code & Bug Audit Report (`docs/PRE_V2_AUDIT_REPORT.md`)

> **Status:** **IN PROGRESS — SUB-PASSES A1 & A2-a COMPLETED** (87 / 365 files deep-audited; 8 findings logged: `AUD-001`–`AUD-008`). Remaining sub-passes: **A2-b (`Core/Services/`, 87 files)**, **A3 (`WPF`, 138 files)**, and **A4 (`Tests`, `packaging/`, `scripts/`, 53 files + Second Pass)**.  
> **Branch:** `stabilize/pre-v2.0-review` · **Baseline Commit:** `f8d9a239574be683bf8fda3b8a545b1d235e6021` · **Code Mutability:** Strictly Read-Only (zero code/XAML/schema/package edits during Batch A).

---

## 1. Executive Summary & Audit Progress

| Sub-Pass | Scope | Files | Status | Findings Logged |
| :---: | :--- | :---: | :---: | :--- |
| **A1** | Inventory & Baseline Checkpoint | 365 (manifest + baseline) | **Done** | 2 (`AUD-001`, `AUD-002`) |
| **A2-a** | Deep Audit — `Core` (`Data/`, `Models/`, `Migrations/`, `Assets/`, `.csproj`) | 87 | **Done** | 6 (`AUD-003`–`AUD-008`) |
| **A2-b** | Deep Audit — `Core/Services/` | 87 | Pending | — |
| **A3** | Deep Audit — `CustomerIssuesManager` (WPF) | 138 | Pending | — |
| **A4** | Deep Audit — Tests, `packaging/`, `scripts/` + Second Pass | 53 | Pending | — |

### 3-Tier Evidence & Severity Tally (Live — A1 + A2-a)
- **`Reproduced`:** `2` (`0` Critical · `2` High · `0` Medium · `0` Low) — `AUD-001`, `AUD-002`
- **`Confirmed by code reading`:** `4` (`0` Critical · `0` High · `4` Medium · `0` Low) — `AUD-003`, `AUD-004`, `AUD-005`, `AUD-006`
- **`Potential (Latent)`:** `2` (`0` Critical · `0` High · `1` Medium · `1` Low) — `AUD-007`, `AUD-008`
- **Design & Code-Quality Debt (Batch C candidates):** `3` tracked notes *(non-bug maintenance items)*
- **Findings Requiring Separate DB Migration Approval:** `1` (`AUD-005`; optional on `AUD-007`) · **Requiring NuGet Approval:** `0`

---

## 2. Top 10 Highest-Risk Findings (Live Interim Ranking — Finalized in A4)

| Rank | ID | Label | Severity | Location | Summary |
| :-: | :---: | :---: | :---: | :--- | :--- |
| 1 | **`AUD-001`** | **`Reproduced`** | **High** | `CustomerIssuesManager.Core/Services/BackupService.cs:3069` | `sourceConnection.BackupDatabase(destinationConnection)` intermittently throws `SQLite Error 5: 'database is locked'` under concurrent/recent SQLite activity (no busy timeout / retry loop around online backup). |
| 2 | **`AUD-002`** | **`Reproduced`** | **High** | `CustomerIssuesManager.Core.Tests/Sprint30CPerformanceOptimizationTests.cs:648` *(+ A3 sibling audit of 3 Progress dialogs)* | Unguarded `Progress<ExportProgressInfo>` ThreadPool callback races with `using var cts` disposal, throwing unhandled `ObjectDisposedException` on a ThreadPool thread and crashing `testhost.exe`. |
| 3 | **`AUD-005`** | **`Confirmed by code reading`** | **Medium** | `CustomerIssuesManager.Core/Data/AppDbContext.cs:406-462` & `InitialCreate.cs:95-194` | Four unconfigured non-nullable FKs (`Case.CategoryId`, `AuditLog.PerformedById`, `Correspondence.CreatedById`, `Attachment.UploadedById`) default to `ON DELETE CASCADE` in SQLite schema instead of `RESTRICT`. *(DB migration approval required)* |
| 4 | **`AUD-003`** | **`Confirmed by code reading`** | **Medium** | `CustomerIssuesManager.Core/Data/DatabasePathResolver.cs:326-330` | `NormalizeDirectory` calls `.TrimEnd('\\', '/')` unconditionally, corrupting Windows drive roots (e.g., `E:\` → `E:`) into drive-relative paths for Portable Mode / root-folder configs. |
| 5 | **`AUD-004`** | **`Confirmed by code reading`** | **Medium** | `CustomerIssuesManager.Core/Data/DatabasePathResolver.cs:247-263` | `ResolveDatabasePath` checks `Path.IsPathRooted` instead of `Path.IsPathFullyQualified`, letting leading-slash (`\foo.db`) or drive-relative (`C:foo.db`) paths escape `DataRootPath` / Portable Mode; also unguarded against malformed paths. |
| 6 | **`AUD-006`** | **`Confirmed by code reading`** | **Medium** | `CustomerIssuesManager.Core/Models/SearchCriteria.cs:32-47` | `SearchFieldTypes` retains forbidden `ADR-01` strings (`"عنوان القضية"`, `"تصنيف المشكلة"`, `"حالة المشكلة"`, `"وصف المشكلة"`) coupled to filter/export switch labels queued for A2-b. |
| 7 | **`AUD-007`** | **`Potential (Latent)`** | **Medium** | `CustomerIssuesManager.Core/Models/Case.cs:109` & `InitialCreate.cs:62` | `Cases.LastMeterReading` was created as free-form `TEXT` (`string`) in Migration `#1` and remapped to `decimal?` without data sanitization; any non-numeric legacy value throws `FormatException` during EF materialization. |
| 8 | **`AUD-008`** | **`Potential (Latent)`** | **Low** | `CustomerIssuesManager.Core/Models/Correspondence.cs:62-67` & `Employee.cs:40-44` | Hardcoded `DateTime.Today`/`DateTime.UtcNow` in `[NotMapped]` computed properties plus `DateTime.SpecifyKind(..., Utc)` mismatch on `Employee.IsCurrentlyLockedOut` if a `Local` `DateTime` is assigned in memory. |
| 9–10 | *Pending* | — | — | — | *To be ranked after completing Sub-Passes A2-b, A3, and A4.* |

---

## 3. Detailed Findings

### 3.1 `Reproduced` Findings

#### `AUD-001` — Intermittent `SQLite Error 5: 'database is locked'` during Atomic SQLite Backup
- **ID:** `AUD-001`
- **Label:** **`Reproduced`**
- **Severity:** `High`
- **Likelihood:** `Medium` (under concurrent/recent SQLite activity or back-to-back backup calls)
- **Dimension:** Backup / Restore & Data Safety / Concurrency
- **Location:** `CustomerIssuesManager.Core/Services/BackupService.cs:3047-3073` — `BackupService.CreateSqliteBackupFileAsync` (thrown at line `3069`: `sourceConnection.BackupDatabase(destinationConnection);`)
- **Root Cause:**
  1. `sourceConnectionString` (`BackupService.cs:3047-3052`) and `destinationConnectionString` (`3054-3059`) are opened with `Pooling = false` and **no explicit `DefaultTimeout` / `PRAGMA busy_timeout`**.
  2. `Microsoft.Data.Sqlite`'s `SqliteConnection.BackupDatabase(...)` executes `sqlite3_backup_step(-1)` in a single call and does not automatically retry when SQLite returns `SQLITE_BUSY` (5) / `SQLITE_LOCKED` (6) during transient WAL checkpointing, concurrent reads/writes, or adjacent pool clearing.
  3. The helper neither retries transient busy/locked errors with bounded backoff nor coordinates with `CaseDatabaseLocks` for the same DB path.
- **Trigger Condition / Failure Scenario:** Any automatic startup/exit/manual `.db` or `.zip` backup executed while another operation or WAL checkpoint briefly holds a SQLite lock on the active database file.
- **Impact:** Causes spurious backup failures in production and flaky Release test runs (reproduced in Baseline Run 2).
- **Reproduction Steps:** Run `dotnet test CustomerIssuesManager.sln -c Release --no-build` repeatedly; observed failure in `Sprint28ABackupSafetyAndLockoutTests.AtomicDbBackup_FailureCleansUpTmpAndPreservesLastValidBackupIntact` (`Sprint28ABackupSafetyAndLockoutTests.cs:154-171`) with `Microsoft.Data.Sqlite.SqliteException : SQLite Error 5: 'database is locked'.` at `BackupService.cs:3069`.
- **Proposed Fix:** Apply explicit `DefaultTimeout` / `PRAGMA busy_timeout` on source/destination backup connections, coordinate with `CaseDatabaseLocks` when appropriate, wrap `sourceConnection.BackupDatabase(destinationConnection)` in a bounded retry helper for transient `SQLITE_BUSY` (5) / `SQLITE_LOCKED` (6) while preserving immediate failure on corrupt headers (`SQLITE_NOTADB` = 26) and preserving `.tmp` cleanup, and add a deterministic concurrent-pressure regression test.
- **DB Migration / NuGet Approval Required:** **No.**

---

#### `AUD-002` — Process Crash (`testhost.exe`) from `Progress<T>` ThreadPool Callback Racing with `CancellationTokenSource.Dispose()`
- **ID:** `AUD-002`
- **Label:** **`Reproduced`**
- **Severity:** `High`
- **Likelihood:** `Medium` (race condition under ThreadPool scheduling in non-UI `SynchronizationContext`)
- **Dimension:** Concurrency / Async Lifecycle & Process Stability
- **Location:** `CustomerIssuesManager.Core.Tests/Sprint30CPerformanceOptimizationTests.cs:643-655` (crash originates at line `648`: `cts.Cancel();` inside `new Progress<ExportProgressInfo>(...)`)
- **Root Cause:**
  1. In xUnit (`SynchronizationContext.Current == null`), `System.Progress<T>.Report(...)` dispatches callbacks asynchronously via `ThreadPool.QueueUserWorkItem`.
  2. Multiple `ProcessedRows >= 250` progress reports are queued to the ThreadPool; the first cancels `cts`, causing the export to throw `OperationCanceledException` and the test to exit `using var cts` and dispose `cts`.
  3. Already-queued ThreadPool callbacks execute *after* `cts.Dispose()` and invoke `cts.Cancel()` without synchronization or `ObjectDisposedException` protection, crashing the entire process (`testhost.exe`).
- **Trigger Condition / Failure Scenario:** Progress callbacks fire on ThreadPool threads while cancellation unwinds and disposes the owning `CancellationTokenSource`.
- **Impact:** Immediate unhandled-exception process crash in `testhost.exe` (reproduced in Baseline Run 3 at test 331); sibling WPF dialogs (`ExportProgressDialog`, `BackupProgressDialog`, `AttachmentCopyProgressDialog`) queued for A3 verification.
- **Reproduction Steps:** Run `dotnet test CustomerIssuesManager.sln -c Release --no-build` repeatedly; `testhost.exe` aborts with unhandled `ObjectDisposedException` at `Sprint30CPerformanceOptimizationTests.cs:648`.
- **Proposed Fix:** Replace `new Progress<ExportProgressInfo>(...)` in the test with a synchronous `IProgress<ExportProgressInfo>` helper (or guard cancellation with an atomic flag + disposal lock), and complete the A3/A4 sibling audit of all `new Progress<` usages across WPF and Core.
- **DB Migration / NuGet Approval Required:** **No.**

---

### 3.2 `Confirmed by code reading` Findings

#### `AUD-003` — `DatabasePathResolver.NormalizeDirectory` Corrupts Windows Drive-Root Paths (`E:\` → `E:`)
- **ID:** `AUD-003`
- **Label:** **`Confirmed by code reading`**
- **Severity:** `Medium`
- **Likelihood:** `Low–Medium` (triggers whenever app or configured storage root is a Windows drive root such as USB root `E:\` or `D:\`)
- **Dimension:** Storage Modes (`%LocalAppData%` / Portable Mode) & Path Resolution
- **Location:** `CustomerIssuesManager.Core/Data/DatabasePathResolver.cs:326-330` — `DatabasePathResolver.NormalizeDirectory(string directory)` (called by `AppBaseDirectory`, `LocalApplicationDataPath`, `IsPortableModeEnabled`, `GetDataRootPath`, `ResolveRootDirectory`, `SetTestProcessFallbackPaths`, `UseTestPathOverrides`)
- **Root Cause:**
  ```csharp
  private static string NormalizeDirectory(string directory)
  {
      return Path.GetFullPath(directory.Trim())
          .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
  }
  ```
  For a Windows drive root (`"C:\\"`, `"D:\\"`, `"E:\\"`), `Path.GetFullPath` returns `"E:\\"`, and `.TrimEnd('\\', '/')` strips the mandatory root separator, leaving **`"E:"`** — which Windows treats as a **drive-relative path** (relative to the process's per-drive current working directory), not the root directory of drive `E:`.
- **Trigger Condition / Failure Scenario:**
  1. Portable Mode installed directly on the root of a USB drive (`E:\CustomerIssuesManager.exe` + `E:\portable.mode`), or `baseDirectory` / `localAppDataDirectory` set to a drive root (`C:\` or `D:\`).
  2. `IsPortableModeEnabled(@"C:\")` computes `Path.Combine("C:", "portable.mode")` → `"C:portable.mode"`, so `File.Exists` probes `<CurrentWorkingDirectory>\portable.mode` instead of `C:\portable.mode`.
  3. `GetDefaultDatabasePath(@"C:\")` computes `Path.GetFullPath(Path.Combine("C:", "CustomerIssues.db"))` → `<CurrentWorkingDirectory>\CustomerIssues.db` instead of `C:\CustomerIssues.db`!
- **Impact:** Mis-detects `portable.mode` and reads/writes `CustomerIssues.db`, `Backups/`, `Attachments/`, `Logs/`, `Templates/`, and `settings.json` in the wrong directory (current working directory on that drive) whenever a drive root is used.
- **Reproduction Steps:** Call `DatabasePathResolver.GetDefaultDatabasePath(@"C:\")` while `Environment.CurrentDirectory` is `C:\Projects\cust_c`; it returns `C:\Projects\cust_c\CustomerIssues.db` instead of `C:\CustomerIssues.db`.
- **Proposed Fix:** In `NormalizeDirectory`, obtain `var full = Path.GetFullPath(directory.Trim()); var root = Path.GetPathRoot(full);` and only trim trailing separators when `full.Length > (root?.Length ?? 0)` so drive roots (`C:\`, `E:\`) retain their trailing backslash while non-root folders still strip trailing slashes cleanly. Also guard `ToPortableRelativePathIfUnderBase` (`:296-306`) against double backslashes when `rootDirectory` ends with `\`. Add unit tests for drive-root and UNC paths.
- **DB Migration / NuGet Approval Required:** **No.**

---

#### `AUD-004` — `DatabasePathResolver.ResolveDatabasePath` Uses `Path.IsPathRooted` Instead of `Path.IsPathFullyQualified` and Lacks Malformed-Path Guards
- **ID:** `AUD-004`
- **Label:** **`Confirmed by code reading`**
- **Severity:** `Medium`
- **Likelihood:** `Low–Medium` (triggers on manual/edited `settings.json` or external DB configuration containing rooted-but-not-fully-qualified or malformed paths)
- **Dimension:** Storage Modes & Path Safety
- **Location:** `CustomerIssuesManager.Core/Data/DatabasePathResolver.cs:247-263` — `DatabasePathResolver.ResolveDatabasePath(string? configuredPath, string? baseDirectory)` (inconsistent with `ResolveBackupsDirectory:202`, `ResolveAttachmentsDirectory:232`, and `ToPortableRelativePathIfUnderBase:301`)
- **Root Cause:**
  1. `ResolveDatabasePath` line `260` checks `Path.IsPathRooted(candidate)` instead of `Path.IsPathFullyQualified(candidate)` (used by `ResolveBackupsDirectory` and `ResolveAttachmentsDirectory`). On Windows, `Path.IsPathRooted` returns `true` for root-relative (`\CustomerIssues.db`, `/Data/CustomerIssues.db`) and drive-relative (`C:CustomerIssues.db`) paths even though they are **not** fully qualified.
  2. Unlike `ToPortableRelativePathIfUnderBase` (`:317`), `ResolveDatabasePath` (`:261-262`), `ResolveBackupsDirectory` (`:204,214`), `ResolveAttachmentsDirectory` (`:234,244`), and `NormalizeDirectory` (`:328`) do not guard against invalid path syntax (`ArgumentException`, `NotSupportedException`, `PathTooLongException`) when reading external paths from `settings.json`.
  3. Line `251` checks `candidate.Contains("Data Source=", ...)` only, missing valid SQLite connection string aliases (`DataSource=`, `Filename=`).
- **Trigger Condition / Failure Scenario:** A configured DB path of `\CustomerIssues.db` or `C:custom.db` bypasses `DataRootPath` (breaking Portable Mode / `%LocalAppData%` / test isolation) and resolves to `C:\CustomerIssues.db` or `<CurrentWorkingDirectory>\custom.db`; a corrupted `settings.json` path containing invalid characters (`"`, `<`, `|`, malformed UNC) throws an unhandled exception during path resolution.
- **Impact:** Breaks Portable Mode / base-directory containment on non-fully-qualified rooted paths and can prevent startup/settings load if a malformed path is persisted.
- **Reproduction Steps:** Call `DatabasePathResolver.ResolveDatabasePath(@"\CustomerIssues.db", @"D:\PortableApp")`; returns `C:\CustomerIssues.db` (current drive root) instead of `D:\PortableApp\CustomerIssues.db` (whereas `ResolveBackupsDirectory(@"\Backups", @"D:\PortableApp")` returns `D:\PortableApp\Backups`).
- **Proposed Fix:** Align `ResolveDatabasePath` with `ResolveBackupsDirectory`/`ResolveAttachmentsDirectory` using `Path.IsPathFullyQualified(candidate)` (trimming leading directory separators for root-relative paths, and rejecting or handling drive-relative `X:...` paths safely), support `DataSource=`/`Filename=` when parsing connection strings, and add unit tests covering `\foo.db`, `C:foo.db`, UNC `\\server\share\foo.db`, and invalid path characters.
- **DB Migration / NuGet Approval Required:** **No.**

---

#### `AUD-005` — Unconfigured EF Core Foreign Keys Default to `ON DELETE CASCADE` on `Case.CategoryId`, `AuditLog.PerformedById`, `Correspondence.CreatedById`, and `Attachment.UploadedById`
- **ID:** `AUD-005`
- **Label:** **`Confirmed by code reading`**
- **Severity:** `Medium` *(latent high-impact data-loss hazard at the database schema level)*
- **Likelihood:** `Low` *(depends on whether service-layer guards block all hard deletes — to be cross-verified in A2-b)*
- **Dimension:** Database Schema & Referential Integrity
- **Location:**
  - `CustomerIssuesManager.Core/Data/AppDbContext.cs:406-462` (`AppDbContext.OnModelCreating`)
  - `CustomerIssuesManager.Core/Migrations/20250720151844_InitialCreate.cs:95-194` (`FK_Cases_IssueCategories_CategoryId`, `FK_Attachments_Employees_UploadedById`, `FK_AuditLogs_Employees_PerformedById`, `FK_Correspondences_Employees_CreatedById`)
  - `CustomerIssuesManager.Core/Migrations/AppDbContextModelSnapshot.cs:955-1208`
- **Root Cause:**
  In `AppDbContext.OnModelCreating`, explicit `DeleteBehavior.Restrict` was configured for `Case.CreatedById`, `Case.BusinessActivityId`, `Case.MeterCodeId`, `CaseMeterFault.FaultTypeId`, and `CaseMeterTampering.TamperingTypeId`, and `DeleteBehavior.SetNull` was configured for `AuditLog.CaseId` (specifically to preserve audit trails). However, four required foreign keys were omitted from Fluent API configuration, so EF Core defaulted all four to **`DeleteBehavior.Cascade`** in SQLite:
  1. `Cases.CategoryId → IssueCategories.Id` (`ON DELETE CASCADE`)
  2. `AuditLogs.PerformedById → Employees.Id` (`ON DELETE CASCADE`)
  3. `Correspondences.CreatedById → Employees.Id` (`ON DELETE CASCADE`)
  4. `Attachments.UploadedById → Employees.Id` (`ON DELETE CASCADE`)
- **Trigger Condition / Failure Scenario:** Any code path, maintenance operation, or future feature that executes a hard delete on an `IssueCategory` or an `Employee` (for example, an employee who created 0 Cases — so `Case.CreatedById` `RESTRICT` does **not** block — yet authored Correspondences, uploaded Attachments, or triggered AuditLog rows) will silently cascade-delete all linked Cases/Correspondences/Attachments/AuditLogs via SQLite `PRAGMA foreign_keys = ON`.
- **Impact:** Potential catastrophic silent loss of complaints, correspondences, attachment metadata (leaving orphaned files on disk), and audit logs (violating `AuditLogs` preservation guarantee).
- **Reproduction Steps:** Inspect `AppDbContextModelSnapshot.cs:962`, `983`, `1007`, and `1192` — all four relationships declare `.OnDelete(DeleteBehavior.Cascade)`. Deleting an `Employee` who owns 0 `Cases` but 1 `AuditLog`/`Correspondence`/`Attachment` immediately deletes those child records in SQLite without error.
- **Proposed Fix:**
  1. *(Code/Service verification in A2-b):* Confirm `EmployeeService` and `CaseService` category deletion block hard-delete whenever any `Case`, `Correspondence`, `Attachment`, or `AuditLog` references the target entity (preferring `IsActive = false`).
  2. *(Database-level hardening — requires approval):* Configure `.OnDelete(DeleteBehavior.Restrict)` in `AppDbContext.OnModelCreating` for all 4 FKs and generate a **new forward-only EF Core migration** (`#23`, never editing `InitialCreate.cs`), verified against an isolated `v1.0.0` DB copy with pre/post row-count assertions.
- **DB Migration / NuGet Approval Required:** **YES — DB migration approval required** for the schema-level FK change (involves SQLite table rebuilds on `Cases`, `AuditLogs`, `Correspondences`, `Attachments`); service-layer guard hardening requires no migration.

---

#### `AUD-006` — `SearchFieldTypes` Retains Forbidden Legacy Arabic Terms («عنوان القضية», «تصنيف المشكلة», «حالة المشكلة», «وصف المشكلة») Violating `ADR-01`
- **ID:** `AUD-006`
- **Label:** **`Confirmed by code reading`**
- **Severity:** `Medium` *(policy compliance violation of locked `ADR-01` — zero «قضية» — coupled to live filter/export string matches)*
- **Likelihood:** `High` *(constants are public API in `Core.Models` and matched by string literals in Core services)*
- **Dimension:** Locked Arabic UI Terminology (`ADR-01`) & Search Consistency
- **Location:** `CustomerIssuesManager.Core/Models/SearchCriteria.cs:32-47` — `SearchFieldTypes`:
  - Line `37`: `public const string Title = "عنوان القضية";` *(forbidden «القضية»; must be «موضوع الشكوى»)*
  - Line `40`: `public const string Address = "العنوان";` *(ambiguous; `ADR-01` requires «عنوان السكن»)*
  - Line `41`: `public const string Category = "تصنيف المشكلة";` *(legacy «المشكلة»; should be «تصنيف الشكوى»)*
  - Line `42`: `public const string Status = "حالة المشكلة";` *(legacy «المشكلة»; should be «حالة الشكوى»)*
  - Line `44`: `public const string ProblemDescription = "وصف المشكلة";` *(legacy «المشكلة»; should be «وصف الشكوى»)*
- **Root Cause:** `SearchFieldTypes` was never updated when `ADR-01` standardized all complaint terminology onto «شكوى / موضوع الشكوى / عنوان السكن». Quick cross-check also shows sibling hardcoded literals (`"عنوان القضية"`, `"تصنيف المشكلة"`, `"حالة المشكلة"`, `"وصف المشكلة"`) in `CaseFilterHelper.cs:433,444`, `CaseExportService.cs:67,68,78,80,147,151,152,154,643`, `PdfReportService.cs:457,461,464,495,681`, and `CaseService.cs:848` (all queued for full audit in Sub-Pass A2-b).
- **Trigger Condition / Failure Scenario:** Any UI filter or export/report using `SearchFieldTypes` displays forbidden «القضية»/«المشكلة» wording, and any caller passing the `ADR-01`-compliant string `"موضوع الشكوى"` into a filter expecting `SearchFieldTypes.Title` (`"عنوان القضية"`) will silently miss the title branch.
- **Impact:** Direct violation of locked `ADR-01` rule (zero «قضية») and risk of filter-key mismatch between modern UI labels and legacy string constants.
- **Reproduction Steps:** Inspect `CustomerIssuesManager.Core/Models/SearchCriteria.cs:37-44`.
- **Proposed Fix:** Update `SearchFieldTypes` constants to `ADR-01` canonical terms (`"موضوع الشكوى"`, `"عنوان السكن"`, `"تصنيف الشكوى"`, `"حالة الشكوى"`, `"وصف الشكوى"`) in lockstep with `CaseFilterHelper` (supporting legacy aliases defensively if any persisted/test inputs use them), `CaseExportService`, `PdfReportService`, `CaseService`, and WPF views after completing A2-b/A3.
- **DB Migration / NuGet Approval Required:** **No.**

---

### 3.3 `Potential (Latent)` Findings

#### `AUD-007` — Unsanitized Legacy `Cases.LastMeterReading` (`TEXT` → `decimal?`) Crashes EF Core Materialization on Non-Numeric Legacy Values
- **ID:** `AUD-007`
- **Label:** **`Potential (Latent)`**
- **Severity:** `Medium`
- **Likelihood:** `Low` *(only affects upgraded legacy databases containing non-numeric strings in `Cases.LastMeterReading`, e.g., `""`, `"غير متاح"`, `"123 م3"`, or Eastern Arabic digits `"١٢٣"`)*
- **Dimension:** Upgrade & Legacy Data Compatibility / SQLite Type Safety
- **Location:**
  - `CustomerIssuesManager.Core/Models/Case.cs:109` (`Case.LastMeterReading`)
  - `CustomerIssuesManager.Core/Migrations/20250720151844_InitialCreate.cs:62` (`LastMeterReading = table.Column<string>(type: "TEXT", nullable: true)`)
  - `CustomerIssuesManager.Core/Migrations/AppDbContextModelSnapshot.cs:186` (`b.Property<decimal?>("LastMeterReading").HasColumnType("TEXT")`)
- **Root Cause:** Migration `#1` (`InitialCreate.cs:62`) defined `Cases.LastMeterReading` as `string` (`TEXT`). The CLR property was later changed to `decimal?` (still SQLite `TEXT`) without any migration sanitizing pre-existing non-numeric text values. When `Microsoft.Data.Sqlite` materializes a `decimal?` from a `TEXT` column, `SqliteDataReader.GetDecimal` calls `decimal.Parse(..., CultureInfo.InvariantCulture)`, which throws an unhandled `FormatException` on empty strings or non-numeric text.
- **Trigger Condition / Failure Scenario:** Opening a legacy database where at least one `Cases` row has `LastMeterReading = ''` or free text (e.g., `"غير محدد"` or `"١٢٥٠"`); any EF Core query loading that `Case` entity (detail view, edit, export, report) throws `FormatException`.
- **Impact:** Prevents viewing, editing, or exporting affected legacy complaints (and fails bulk reports/exports touching those rows).
- **Reproduction Steps:** Insert a `Cases` row via SQLite with `LastMeterReading = ''` or `'غير متاح'` and query `db.Cases.FirstAsync()` through `AppDbContext`; EF Core throws `FormatException` during materialization.
- **Proposed Fix:** Add a defensive `ValueConverter<decimal?, string?>` on `Case.LastMeterReading` (and optionally `Case.DebtAmount`) in `AppDbContext.OnModelCreating` that parses using `InvariantCulture` after normalizing Arabic digits/trimming and falls back to `null` (with warning log if feasible) instead of throwing `FormatException` on corrupt legacy text — requiring **zero DB migration**.
- **DB Migration / NuGet Approval Required:** **No** (if fixed via EF `ValueConverter`; **YES** only if a SQL data-cleanup migration were chosen instead).

---

#### `AUD-008` — Hardcoded `DateTime.Today`/`DateTime.UtcNow` and `DateTimeKind.Local` Re-Tagging Mismatch in `[NotMapped]` Model Properties
- **ID:** `AUD-008`
- **Label:** **`Potential (Latent)`**
- **Severity:** `Low`
- **Likelihood:** `Low`
- **Dimension:** Time Handling, `DateTime.Kind` Safety & Testability
- **Location:**
  - `CustomerIssuesManager.Core/Models/Correspondence.cs:62-67` (`Correspondence.IsExpectedReplyOverdue`)
  - `CustomerIssuesManager.Core/Models/Employee.cs:40-44` (`Employee.IsCurrentlyLockedOut`)
- **Root Cause:**
  1. `Correspondence.IsExpectedReplyOverdue` compares `ExpectedReplyDate.Value.Date < DateTime.Today` directly (unlike `PendingCorrespondenceItem.ComputeExpectedReplyStatus` which accepts an optional `referenceToday`).
  2. `Employee.IsCurrentlyLockedOut` evaluates `DateTime.SpecifyKind(LockoutEndUtc.Value, DateTimeKind.Utc) > DateTime.UtcNow`. Unlike `AppDbContext.cs:330-335`'s `utcNullableDateTimeConverter` — which correctly converts `DateTimeKind.Local` via `.ToUniversalTime()` — `IsCurrentlyLockedOut` unconditionally calls `DateTime.SpecifyKind(..., DateTimeKind.Utc)`, which re-tags a `Local` `DateTime` as `Utc` without applying the local timezone offset (e.g., +2h in Cairo time), and hardcodes `DateTime.UtcNow`.
- **Trigger Condition / Failure Scenario:**
  - If an in-memory `Employee` has `LockoutEndUtc` populated from a `DateTimeKind.Local` value (prior to DB round-trip), `IsCurrentlyLockedOut` miscomputes lockout expiry by the local UTC offset.
  - Boundary tests near midnight/DST cannot deterministically test `Correspondence.IsExpectedReplyOverdue` without mutating system clock.
- **Impact:** Minor time-drift / testability fragility; low production likelihood as long as `AuthService` consistently assigns `DateTime.UtcNow` (to be verified in A2-b).
- **Reproduction Steps:** Construct `new Employee { Name = "x", PerformanceNumber = "1", LockoutEndUtc = DateTime.Now.AddMinutes(-1) }` on a UTC+2 machine: `IsCurrentlyLockedOut` returns `true` (treats local time as UTC +2h in the future) even though lockout expired 1 minute ago.
- **Proposed Fix:** In `Employee.IsCurrentlyLockedOut`, mirror `AppDbContext`'s conversion (`LockoutEndUtc.Value.Kind == DateTimeKind.Local ? LockoutEndUtc.Value.ToUniversalTime() : DateTime.SpecifyKind(LockoutEndUtc.Value, DateTimeKind.Utc)`) and provide optional `IsExpectedReplyOverdueAsOf(DateTime referenceToday)` / `IsCurrentlyLockedOutAt(DateTime utcNow)` helpers.
- **DB Migration / NuGet Approval Required:** **No.**

---

### 3.4 Design & Code-Quality Debt (Batch C / Future Candidates — Non-Bug)

1. **`CustomerIssuesManager.Core/Data/AppDbContext.cs:47-72` (`SynchronizeNormalizedSearchColumns`):** Automatically synchronizes `Case`, `Correspondence`, `Attachment`, and `CaseSubscriberTransfer` normalized search columns on `SaveChanges`, but does not auto-sync `Customer.NormalizedSubscriberNumber` (currently relies on service callers). Verify all `Customer` write paths in A2-b; candidate for Batch C centralization.
2. **`CustomerIssuesManager.Core/Data/AppDbContext.cs:589` & `Migrations/20261225202932_AddEmployeeAuthAndRoles.cs:37-42`:** Default seeded employee `Id = 1` (`Name = "مدير النظام"`, `Position = "Admin"`) is seeded with `Role = "Employee"` (`EmployeeRoles.Default`) and `PasswordHash = null`, relying on runtime first-run promotion (`AuthService` / `InitialAdminSetupDialog`). Verify in A2-b that legacy/fresh DB promotion has no gaps.
3. **`CustomerIssuesManager.Core/CustomerIssuesManager.Core.csproj:5-12`:** Package version metadata is still `1.3.0` (expected prior to Sprint 40 `v2.0.0` release bump) and assembly `<Description>` contains «مشاكل العملاء» (internal assembly metadata, non-UI).
4. **Queued from A1:** Duplicate `NotificationService.cs` filenames in both `CustomerIssuesManager.Core/Services/` and `CustomerIssuesManager/Services/` (check in A2-b/A3); duplicated export/print/report actions across WPF windows (Batch D).

---

## 4. Second-Pass Sibling Audit Queue & Batch B Approval Gate

### 4.1 Sibling Patterns Queued for A2-b / A3 / A4 Second Pass
1. **SQLite `BackupDatabase` / raw `SqliteConnection` without busy-timeout or retry** *(sibling of `AUD-001`)* — scan all `SqliteConnection` and `BackupDatabase` usages across `Core` and `Tests`.
2. **`Progress<T>` + `CancellationTokenSource.Dispose()` races** *(sibling of `AUD-002`)* — audit `ExportProgressDialog.xaml.cs`, `BackupProgressDialog.xaml.cs`, `AttachmentCopyProgressDialog.xaml.cs`, and all `new Progress<` usages across `Core`, `WPF`, and `Tests`.
3. **Locked `ADR-01` Arabic terminology violations («قضية»/«مشكلة»)** *(sibling of `AUD-006`)* — preliminary grep flagged `CaseFilterHelper.cs:433,444`, `CaseExportService.cs:67-80,147-154,643`, `PdfReportService.cs:457-495,681`, `CaseService.cs:848`; audit in full during A2-b and A3.
4. **SQLite `decimal`-as-`TEXT` LINQ queries** *(observed across `Case.DebtAmount`, `Case.LastMeterReading`, `CaseMeterReadingError.WrongReading/CorrectReading`)* — verify in A2-b that no EF Core query performs SQL-side `OrderBy`/`Sum`/`Min`/`Max`/range comparisons directly on `decimal` columns without client evaluation or numeric cast.
5. **Delete guards for `IssueCategory` and `Employee`** *(sibling of `AUD-005`)* — verify in A2-b whether `CaseService`/`EmployeeService` ever hard-delete `IssueCategory` or `Employee` rows that have child `Cases`, `Correspondences`, `Attachments`, or `AuditLogs`.
6. **`Customer.NormalizedSubscriberNumber` & `Employee` Id=1 admin promotion** — verify write paths in A2-b (`CaseService`, `AuthService`, `EmployeeService`).

### 4.2 Approval Gate (After A4 Completes)
- [x] Sub-Pass A1 (`Inventory & Baseline` — 365 files enumerated) complete
- [x] Sub-Pass A2-a (`Core Data/Models/Migrations/Assets/.csproj` — 87 files) complete
- [ ] Sub-Pass A2-b (`Core/Services/` — 87 files) complete
- [ ] Sub-Pass A3 (`WPF` — 138 files) complete
- [ ] Sub-Pass A4 (`Tests`, `packaging/`, `scripts/` — 53 files + Second Pass) complete
- [ ] User approves Batch B fix list from finalized `docs/PRE_V2_AUDIT_REPORT.md`
